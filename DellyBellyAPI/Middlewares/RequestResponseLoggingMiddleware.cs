using System.Diagnostics;
using System.Diagnostics.Metrics;
using DellyBelly.Domain.Entities;
using DellyBelly.Shared.Helpers;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace DellyBelly.API.Middlewares;

public sealed class RequestResponseLoggingMiddleware(RequestDelegate next,
    OperationalLogs logs, ILogger<RequestResponseLoggingMiddleware> logger)
{
    private static readonly Histogram<double> Duration = OperationalLogs.Meter.CreateHistogram<double>("api.handler.ms");

    public async Task Invoke(HttpContext context)
    {
        var start = Stopwatch.GetTimestamp();
        var id = Guid.NewGuid().ToString("N");
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["X-Correlation-ID"] = id;
            return Task.CompletedTask;
        });
        var entry = new ApiLog
        {
            Method = context.Request.Method is "GET" or "POST" or "PUT" or "PATCH" or "OPTIONS" or "HEAD" or "DELETE" ? context.Request.Method : "OTHER",
            Path = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched",
            RequestTime = DateTimeHelper.GetIndianTime(),
            StatusCode = 500
        };
        try
        {
            await next(context);
            entry.StatusCode = context.Response.StatusCode;
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            entry.StatusCode = 499;
        }
        catch (Exception ex)
        {
            entry.StatusCode = ex switch
            {
                UploadRejectedException upload => upload.Status,
                BadHttpRequestException bad => bad.StatusCode,
                DbUpdateConcurrencyException or DbUpdateException { InnerException: SqlException { Number: 2601 or 2627 } } => 409,
                SqlException { Number: 52200 or -2 or 1205 } or TimeoutException or OperationCanceledException => 503,
                InvalidDataException => 400,
                _ => 500
            };
            logger.LogWarning("Request {Id} failed with {Status} ({Type})", id, entry.StatusCode, ex.GetType().Name);
            if (context.Response.HasStarted) { context.Abort(); return; }
            context.Response.Clear();
            context.Response.StatusCode = entry.StatusCode;
            var message = ex is UploadRejectedException rejected ? rejected.Message : entry.StatusCode switch
            {
                409 => "Conflicting change. Refresh and try again.",
                503 => "Temporarily unavailable. Check the result before retrying.",
                < 500 => "Invalid request.",
                _ => "Unable to complete the request."
            };
            await context.Response.WriteAsJsonAsync(new { message, correlationId = id });
        }
        finally
        {
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Duration.Record(ms, new KeyValuePair<string, object?>("route", entry.Path),
                new KeyValuePair<string, object?>("status", entry.StatusCode));
            entry.Duration = $"{ms:F0} ms";
            entry.ResponseTime = DateTimeHelper.GetIndianTime();
            // Never put security events or mutations in a lossy operational queue.
            if (entry.Method is not ("GET" or "HEAD") || entry.StatusCode >= 400 ||
                entry.Path.Contains("auth", StringComparison.OrdinalIgnoreCase) ||
                entry.Path.Contains("permission", StringComparison.OrdinalIgnoreCase))
                await logs.Persist([entry], true, CancellationToken.None);
            else logs.Enqueue(entry);
        }
    }
}

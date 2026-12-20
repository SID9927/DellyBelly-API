using System.Diagnostics;
using DellyBelly.Infrastructure.Data;
using DellyBelly.Domain.Entities;
using DellyBelly.Shared.Helpers;

namespace DellyBelly.API.Middlewares;

public sealed class RequestResponseLoggingMiddleware(RequestDelegate next,
    IServiceScopeFactory scopes, ILogger<RequestResponseLoggingMiddleware> logger)
{
    public async Task Invoke(HttpContext context)
    {
        var start = Stopwatch.GetTimestamp();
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
        finally
        {
            entry.Duration = $"{Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms";
            entry.ResponseTime = DateTimeHelper.GetIndianTime();
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                db.ApiLogs.Add(entry);
                await db.SaveChangesAsync(context.RequestAborted);
            }
            catch (Exception) { logger.LogWarning("API metadata write failed"); }
        }
    }
}

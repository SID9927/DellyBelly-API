using System.Diagnostics.Metrics;
using System.Threading.Channels;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;

namespace DellyBelly.API.Middlewares;

public sealed class OperationalLogs(IServiceScopeFactory scopes, ILogger<OperationalLogs> logger) : BackgroundService
{
    internal static readonly Meter Meter = new("DellyBelly.Api");
    private static readonly Counter<long> Lost = Meter.CreateCounter<long>("api.logs.lost");
    private static readonly Counter<long> Written = Meter.CreateCounter<long>("api.logs.written");
    private readonly Channel<ApiLog> queue = Channel.CreateBounded<ApiLog>(
        new BoundedChannelOptions(512) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private long dropped;

    public void Enqueue(ApiLog entry)
    {
        if (queue.Writer.TryWrite(entry)) return;
        Lost.Add(1);
        if (Interlocked.Increment(ref dropped) % 100 == 1)
            logger.LogWarning("Operational log queue full or stopping. Dropped {Count}", Interlocked.Read(ref dropped));
    }

    public async Task Persist(IReadOnlyList<ApiLog> batch, bool mandatory, CancellationToken deadline)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.ApiLogs.AddRange(batch);
            await db.SaveChangesAsync(deadline);
            Written.Add(batch.Count);
        }
        catch (Exception ex)
        {
            Lost.Add(batch.Count);
            // Preserve the event in the host log when SQL is unavailable. Only route
            // templates, server timestamps and status are eligible for this fallback.
            if (mandatory)
                foreach (var row in batch)
                    logger.LogCritical("Audit fallback {Method} {Route} {Status} {Time}",
                        row.Method, row.Path, row.StatusCode, row.RequestTime);
            logger.Log(mandatory ? LogLevel.Critical : LogLevel.Warning,
                "Log persistence failed. Mandatory {Mandatory}, count {Count}, type {Type}",
                mandatory, batch.Count, ex.GetType().Name);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<ApiLog>(32);
        while (await queue.Reader.WaitToReadAsync(stoppingToken))
        {
            await Task.Delay(150, stoppingToken);
            do
            {
                batch.Clear();
                while (batch.Count < 32 && queue.Reader.TryRead(out var item)) batch.Add(item);
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                budget.CancelAfter(TimeSpan.FromSeconds(4));
                await Persist(batch, false, budget.Token);
            } while (queue.Reader.Count > 0);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        queue.Writer.TryComplete();
        try
        {
            if (ExecuteTask != null) await ExecuteTask.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Log drain deadline reached with {Remaining} queued", queue.Reader.Count);
        }
        finally { await base.StopAsync(cancellationToken); }
    }
}

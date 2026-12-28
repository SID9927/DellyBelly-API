using DellyBelly.Application.Interfaces;
using DellyBelly.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace DellyBelly.API.Middlewares;

// Single-threaded, idle-friendly outbox worker for Resend Marketing contact sync.
// Completely dormant when Marketing:Enabled is false.
public sealed class ContactSyncWorker(
    IServiceScopeFactory scopes,
    IResendMarketingClient marketing,
    ILogger<ContactSyncWorker> logger) : BackgroundService
{
    public async Task<int> ProcessOnceAsync(CancellationToken cancel)
    {
        if (!marketing.IsContactSyncEnabled) return 0;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var now = DateTime.UtcNow;

        // Recover stale leases left behind by an IIS recycle.
        var stale = await db.ContactSyncOutbox
            .Where(o => o.Status == "Processing" && o.LockedUntilUtc != null && o.LockedUntilUtc < now)
            .ToListAsync(cancel);
        foreach (var row in stale)
        {
            row.Status = row.AttemptCount >= 4 ? "DeadLetter" : "Retry";
            row.LockedUntilUtc = null;
            row.NextAttemptAtUtc = now;
            row.UpdatedAtUtc = now;
        }
        if (stale.Count > 0) await db.SaveChangesAsync(cancel);

        var due = await db.ContactSyncOutbox
            .Where(o => (o.Status == "Pending" || o.Status == "Retry") && o.NextAttemptAtUtc <= now)
            .OrderBy(o => o.Id)
            .Take(10)
            .ToListAsync(cancel);
        if (due.Count == 0) return 0;

        foreach (var row in due)
        {
            row.Status = "Processing";
            row.LockedUntilUtc = now.AddMinutes(2);
            row.AttemptCount += 1;
            row.UpdatedAtUtc = now;
        }
        await db.SaveChangesAsync(cancel);

        int synced = 0;
        foreach (var row in due)
        {
            var unsubscribed = row.Action is "Unsubscribe" or "Suppress";
            var key = $"contact-sync-{row.Id}-{row.Action}-{row.AttemptCount}";
            var res = await marketing.UpsertContactAsync(row.Email, unsubscribed, key, cancel);
            row.LockedUntilUtc = null;
            row.UpdatedAtUtc = DateTime.UtcNow;
            if (res.Success)
            {
                row.Status = "Synced";
                row.ProviderContactId = res.ProviderId ?? row.ProviderContactId;
                row.LastErrorCategory = null;
                synced++;
            }
            else if (res.ErrorCategory == "ClientRejected" || row.AttemptCount >= 4)
            {
                row.Status = "DeadLetter";
                row.LastErrorCategory = res.ErrorCategory;
            }
            else
            {
                row.Status = "Retry";
                row.LastErrorCategory = res.ErrorCategory;
                var backoffMinutes = Math.Pow(2, row.AttemptCount);
                row.NextAttemptAtUtc = DateTime.UtcNow.AddMinutes(backoffMinutes);
            }
        }
        await db.SaveChangesAsync(cancel);
        return synced;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (marketing.IsContactSyncEnabled)
                    await ProcessOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Contact sync iteration failed ({Type}).", ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        }
    }
}

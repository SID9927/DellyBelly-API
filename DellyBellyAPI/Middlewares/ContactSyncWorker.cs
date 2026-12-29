using DellyBelly.Application.Interfaces;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace DellyBelly.API.Middlewares;

// Single-threaded, idle-friendly outbox worker for Resend Marketing contact sync.
// Completely dormant when Marketing:ContactSyncEnabled is false.
// Uses atomic lease claiming + lease-ownership verification with NO open SQL transactions during external HTTP calls.
public sealed class ContactSyncWorker(
    IServiceScopeFactory scopes,
    IResendMarketingClient marketing,
    ILogger<ContactSyncWorker> logger) : BackgroundService
{
    private const int MaxAttempts = 4;

    // SQL Server ContactSyncOutbox timestamp columns are DATETIME2(3).
    // Normalize UTC timestamps and lease tokens to exact millisecond precision
    // so strict equality checks (o.LockedUntilUtc == leaseToken) match every time.
    private static DateTime TruncateToMilliseconds(DateTime utc) =>
        new(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);

    public async Task<int> ProcessOnceAsync(CancellationToken cancel)
    {
        if (!marketing.IsContactSyncEnabled) return 0;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var now = TruncateToMilliseconds(DateTime.UtcNow);

        // 1. Recover expired processing leases left behind by an IIS recycle or worker crash.
        if (db.Database.IsRelational())
        {
            await db.ContactSyncOutbox
                .Where(o => o.Status == "Processing" && o.LockedUntilUtc != null && o.LockedUntilUtc < now && o.AttemptCount >= MaxAttempts)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, "DeadLetter")
                    .SetProperty(x => x.LockedUntilUtc, (DateTime?)null)
                    .SetProperty(x => x.LastErrorCategory, "LeaseExpiredMaxAttempts")
                    .SetProperty(x => x.UpdatedAtUtc, now), cancel);

            await db.ContactSyncOutbox
                .Where(o => o.Status == "Processing" && o.LockedUntilUtc != null && o.LockedUntilUtc < now && o.AttemptCount < MaxAttempts)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, "Retry")
                    .SetProperty(x => x.LockedUntilUtc, (DateTime?)null)
                    .SetProperty(x => x.NextAttemptAtUtc, now)
                    .SetProperty(x => x.UpdatedAtUtc, now), cancel);
        }
        else
        {
            var stale = await db.ContactSyncOutbox
                .Where(o => o.Status == "Processing" && o.LockedUntilUtc != null && o.LockedUntilUtc < now)
                .ToListAsync(cancel);
            foreach (var row in stale)
            {
                row.Status = row.AttemptCount >= MaxAttempts ? "DeadLetter" : "Retry";
                row.LockedUntilUtc = null;
                row.NextAttemptAtUtc = now;
                row.UpdatedAtUtc = now;
            }
            if (stale.Count > 0) await db.SaveChangesAsync(cancel);
        }

        // 2. Fetch candidate IDs only, then atomically claim each row with a unique lease token timestamp.
        var candidateIds = await db.ContactSyncOutbox
            .AsNoTracking()
            .Where(o => (o.Status == "Pending" || o.Status == "Retry") && o.NextAttemptAtUtc <= now)
            .OrderBy(o => o.Id)
            .Take(10)
            .Select(o => o.Id)
            .ToListAsync(cancel);
        if (candidateIds.Count == 0) return 0;

        var claimed = new List<(ContactSyncOutbox Row, DateTime LeaseToken)>();
        long tickOffset = 0;
        foreach (var id in candidateIds)
        {
            // Unique millisecond lease token per claimed row (exact DATETIME2(3) match).
            var leaseToken = TruncateToMilliseconds(now.AddMinutes(2).AddMilliseconds(++tickOffset));
            if (db.Database.IsRelational())
            {
                var updated = await db.ContactSyncOutbox
                    .Where(o => o.Id == id && (o.Status == "Pending" || o.Status == "Retry") && o.NextAttemptAtUtc <= now)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.Status, "Processing")
                        .SetProperty(x => x.LockedUntilUtc, leaseToken)
                        .SetProperty(x => x.AttemptCount, x => x.AttemptCount + 1)
                        .SetProperty(x => x.UpdatedAtUtc, now), cancel);
                if (updated != 1) continue; // Claimed by another concurrent worker.
                var row = await db.ContactSyncOutbox.AsNoTracking().FirstAsync(o => o.Id == id, cancel);
                claimed.Add((row, leaseToken));
            }
            else
            {
                var row = await db.ContactSyncOutbox.FirstOrDefaultAsync(o => o.Id == id, cancel);
                if (row == null || (row.Status != "Pending" && row.Status != "Retry")) continue;
                row.Status = "Processing";
                row.LockedUntilUtc = leaseToken;
                row.AttemptCount += 1;
                row.UpdatedAtUtc = now;
                await db.SaveChangesAsync(cancel);
                claimed.Add((row, leaseToken));
            }
        }
        if (claimed.Count == 0) return 0;

        int synced = 0;
        foreach (var (row, leaseToken) in claimed)
        {
            try
            {
                var normalized = row.Email.Trim().ToLowerInvariant();
                var isUnsubscribe = row.Action is "Unsubscribe" or "Suppress";

                // 3. Re-check latest consent state and newer outbox actions BEFORE external API mutation.
                if (!isUnsubscribe)
                {
                    var sub = await db.NewsletterSubscriptions.AsNoTracking()
                        .FirstOrDefaultAsync(s => s.Id == row.SubscriptionId || s.Email.ToLower() == normalized, cancel);
                    var hasNewerUnsubscribe = await db.ContactSyncOutbox.AsNoTracking()
                        .AnyAsync(o => o.Id > row.Id && o.Email.ToLower() == normalized && (o.Action == "Unsubscribe" || o.Action == "Suppress"), cancel);

                    if (sub == null || !sub.IsActive || hasNewerUnsubscribe)
                    {
                        await CompleteWithLeaseAsync(db, row.Id, leaseToken, "Synced", row.ProviderContactId, "SupersededByUnsubscribe", null, logger, cancel);
                        continue;
                    }
                }

                // Stable operation identifier across retries (never changes per attempt).
                var opKey = $"contact-sync-{row.Id}-{row.Action}";
                // NO SQL transaction is held during this external HTTP call.
                var res = await marketing.UpsertContactAsync(row.Email, isUnsubscribe, opKey, cancel);

                // 4. Reconcile consent changes that occurred IN FLIGHT during the provider request.
                if (!isUnsubscribe && res.Success)
                {
                    var latestSub = await db.NewsletterSubscriptions.AsNoTracking()
                        .FirstOrDefaultAsync(s => s.Id == row.SubscriptionId || s.Email.ToLower() == normalized, cancel);
                    if (latestSub != null && !latestSub.IsActive)
                    {
                        var alreadyQueuedUnsub = await db.ContactSyncOutbox.AsNoTracking()
                            .AnyAsync(o => o.Email.ToLower() == normalized
                                           && (o.Action == "Unsubscribe" || o.Action == "Suppress")
                                           && (o.Status == "Pending" || o.Status == "Processing" || o.Status == "Retry"), cancel);
                        if (!alreadyQueuedUnsub)
                        {
                            var unsubNow = TruncateToMilliseconds(DateTime.UtcNow);
                            db.ContactSyncOutbox.Add(new ContactSyncOutbox
                            {
                                SubscriptionId = latestSub.Id,
                                Email = normalized,
                                Action = "Unsubscribe",
                                Status = "Pending",
                                NextAttemptAtUtc = unsubNow,
                                UpdatedAtUtc = unsubNow
                            });
                            await db.SaveChangesAsync(cancel);
                        }
                        await CompleteWithLeaseAsync(db, row.Id, leaseToken, "Synced", res.ProviderId ?? row.ProviderContactId, "SupersededByUnsubscribe", null, logger, cancel);
                        continue;
                    }
                }

                // 5. Persist final outcome with exact lease-ownership verification.
                if (res.Success)
                {
                    var saved = await CompleteWithLeaseAsync(
                        db, row.Id, leaseToken, "Synced",
                        res.ProviderId ?? row.ProviderContactId,
                        res.ErrorCategory, null, logger, cancel);
                    if (saved) synced++;
                }
                else if (res.ErrorCategory is "ClientRejected" or "Unauthorized" || row.AttemptCount >= MaxAttempts)
                {
                    await CompleteWithLeaseAsync(db, row.Id, leaseToken, "DeadLetter", row.ProviderContactId, res.ErrorCategory, null, logger, cancel);
                }
                else
                {
                    var nextAttempt = TruncateToMilliseconds(res.RetryAfterSeconds.HasValue
                        ? DateTime.UtcNow.AddSeconds(Math.Clamp(res.RetryAfterSeconds.Value, 1, 3600))
                        : DateTime.UtcNow.AddMinutes(Math.Pow(2, row.AttemptCount)));
                    await CompleteWithLeaseAsync(db, row.Id, leaseToken, "Retry", row.ProviderContactId, res.ErrorCategory, nextAttempt, logger, cancel);
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Outbox row {Id} processing failed ({Type}).", row.Id, ex.GetType().Name);
                var status = row.AttemptCount >= MaxAttempts ? "DeadLetter" : "Retry";
                var nextAttempt = status == "Retry"
                    ? TruncateToMilliseconds(DateTime.UtcNow.AddMinutes(Math.Pow(2, row.AttemptCount)))
                    : (DateTime?)null;
                await CompleteWithLeaseAsync(db, row.Id, leaseToken, status, row.ProviderContactId, "WorkerException", nextAttempt, logger, cancel);
            }
        }
        return synced;
    }

    private static async Task<bool> CompleteWithLeaseAsync(
        ApplicationDbContext db,
        long id,
        DateTime leaseToken,
        string status,
        string? providerContactId,
        string? errorCategory,
        DateTime? nextAttemptAtUtc,
        ILogger logger,
        CancellationToken cancel)
    {
        var now = TruncateToMilliseconds(DateTime.UtcNow);
        if (db.Database.IsRelational())
        {
            var affected = await db.ContactSyncOutbox
                .Where(o => o.Id == id && o.Status == "Processing" && o.LockedUntilUtc == leaseToken)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, status)
                    .SetProperty(x => x.LockedUntilUtc, (DateTime?)null)
                    .SetProperty(x => x.ProviderContactId, x => providerContactId ?? x.ProviderContactId)
                    .SetProperty(x => x.LastErrorCategory, errorCategory)
                    .SetProperty(x => x.NextAttemptAtUtc, x => nextAttemptAtUtc ?? x.NextAttemptAtUtc)
                    .SetProperty(x => x.UpdatedAtUtc, now), cancel);
            if (affected != 1)
                logger.LogWarning("Outbox lease completion affected {Affected} rows for row {Id} (targetStatus={Status}).", affected, id, status);
            return affected == 1;
        }

        var row = await db.ContactSyncOutbox.FirstOrDefaultAsync(o => o.Id == id, cancel);
        if (row == null || row.Status != "Processing" || row.LockedUntilUtc != leaseToken)
        {
            logger.LogWarning("Outbox lease completion rejected for row {Id} (targetStatus={Status}).", id, status);
            return false;
        }
        row.Status = status;
        row.LockedUntilUtc = null;
        if (providerContactId != null) row.ProviderContactId = providerContactId;
        row.LastErrorCategory = errorCategory;
        if (nextAttemptAtUtc.HasValue) row.NextAttemptAtUtc = nextAttemptAtUtc.Value;
        row.UpdatedAtUtc = now;
        await db.SaveChangesAsync(cancel);
        return true;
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

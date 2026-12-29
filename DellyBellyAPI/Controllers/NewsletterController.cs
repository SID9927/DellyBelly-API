using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using DellyBelly.Application.Interfaces;
using DellyBelly.Application.Services;
using DellyBellyAPI.DTOs;
using DellyBelly.Shared.Helpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace DellyBellyAPI.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class NewsletterController : ControllerBase
    {
        private const int MaxHtmlBytes = 256 * 1024; // 256 KiB cap for email HTML (1 GB SQL / 256 MB RAM safety)
        private const int MaxEditorJsonBytes = 256 * 1024; // 256 KiB cap for structured JSON to protect 1 GB SQL / 256 MB RAM.
        private static readonly ConcurrentDictionary<int, DateTime> LastTestEmailUtc = new();
        private static readonly SemaphoreSlim BackfillGate = new(1, 1);

        private readonly ApplicationDbContext _context;
        private readonly IEmailService _emailService;
        private readonly IResendMarketingClient _marketing;
        private readonly IConfiguration _config;

        public NewsletterController(
            ApplicationDbContext context,
            IEmailService emailService,
            IResendMarketingClient marketing,
            IConfiguration config)
        {
            _context = context;
            _emailService = emailService;
            _marketing = marketing;
            _config = config;
        }

        [HttpPost("subscribe")]
        [AllowAnonymous]
        public async Task<IActionResult> Subscribe([FromBody] NewsletterSubscribeDto dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Email))
                return BadRequest(new { message = "Email is required." });

            var emailLower = dto.Email.Trim().ToLowerInvariant();
            var existing = await _context.NewsletterSubscriptions
                .FirstOrDefaultAsync(s => s.Email.ToLower() == emailLower);

            if (existing != null)
            {
                if (existing.IsActive)
                    return Ok(new { message = "You are already subscribed to our newsletter!" });

                // Never automatically resubscribe opted-out contacts from public endpoints.
                return Ok(new { message = "This email previously unsubscribed. Please contact support to re-enable updates." });
            }

            var activeCount = await _context.NewsletterSubscriptions.CountAsync(s => s.IsActive);
            if (activeCount >= _marketing.MaxContacts)
                return StatusCode(429, new { message = "Newsletter contact capacity reached on the current plan." });

            var subscription = new NewsletterSubscription
            {
                Email = emailLower,
                IsActive = true,
                SubscribedAt = DateTimeHelper.GetIndianTime()
            };
            _context.NewsletterSubscriptions.Add(subscription);
            await _context.SaveChangesAsync();

            _context.ContactSyncOutbox.Add(new ContactSyncOutbox
            {
                SubscriptionId = subscription.Id,
                Email = emailLower,
                Action = "Subscribe",
                Status = _marketing.IsContactSyncEnabled ? "Pending" : "DeadLetter",
                LastErrorCategory = _marketing.IsContactSyncEnabled ? null : "ContactSyncDisabled",
                NextAttemptAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            });
            await _context.SaveChangesAsync();

            string welcomeBody = EmailTemplateHelper.GetNewsletterTemplate(
                "<h3>Thank you for joining our Delly Belly family!</h3><p>We're thrilled to have you here. We'll notify you about our fresh daily bakes, special cake offers, and seasonal treats.</p><p>Welcome to the sweetest community in town!</p>",
                "Welcome to Delly Belly! 🥐");
            await _emailService.SendEmailAsync(emailLower, "Welcome to Delly Belly! 🥐", welcomeBody, "Newsletter Subscription");

            return Ok(new { message = "Thank you for subscribing to Delly Belly updates!" });
        }

        [HttpPost("unsubscribe")]
        [AllowAnonymous]
        public async Task<IActionResult> Unsubscribe([FromBody] NewsletterSubscribeDto dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Email))
                return BadRequest(new { message = "Email is required." });

            var emailLower = dto.Email.Trim().ToLowerInvariant();
            var existing = await _context.NewsletterSubscriptions
                .FirstOrDefaultAsync(s => s.Email.ToLower() == emailLower);
            if (existing != null && existing.IsActive)
            {
                existing.IsActive = false;
                _context.ContactSyncOutbox.Add(new ContactSyncOutbox
                {
                    SubscriptionId = existing.Id,
                    Email = emailLower,
                    Action = "Unsubscribe",
                    Status = _marketing.IsContactSyncEnabled ? "Pending" : "DeadLetter",
                    LastErrorCategory = _marketing.IsContactSyncEnabled ? null : "ContactSyncDisabled",
                    NextAttemptAtUtc = DateTime.UtcNow,
                    UpdatedAtUtc = DateTime.UtcNow
                });
                await _context.SaveChangesAsync();
            }
            return Ok(new { message = "If that address was subscribed, it has been unsubscribed." });
        }

        [HttpGet("subscribers")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetSubscribers()
        {
            var subscribers = await _context.NewsletterSubscriptions
                .AsNoTracking()
                .OrderByDescending(s => s.SubscribedAt)
                .ToListAsync();
            return Ok(subscribers);
        }

        [HttpGet("sync-preview")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetSyncPreview()
        {
            var all = await _context.NewsletterSubscriptions.AsNoTracking().ToListAsync();
            var active = all.Where(s => s.IsActive).ToList();
            var uniqueActive = active.Select(s => s.Email.Trim().ToLowerInvariant()).Distinct().Count();
            var duplicates = active.Count - uniqueActive;
            return Ok(new
            {
                marketingEnabled = _marketing.IsEnabled,
                contactSyncEnabled = _marketing.IsContactSyncEnabled,
                targetSegment = (_config["Marketing:ExpectedSegmentName"] ?? "Delly Belly Newsletter").Trim(),
                maxContacts = _marketing.MaxContacts,
                totalLocal = all.Count,
                eligibleActive = uniqueActive,
                optedOutExcluded = all.Count - active.Count,
                duplicateActiveExcluded = duplicates,
                remainingCapacity = Math.Max(0, _marketing.MaxContacts - uniqueActive),
                exceedsPlanLimit = uniqueActive > _marketing.MaxContacts,
                selectiveDeliverySupported = false,
                selectiveDeliveryReason = "Resend Broadcasts API targets an entire segment and does not support arbitrary per-campaign subscriber ID lists."
            });
        }

        [HttpGet("sync-status")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetSyncStatus()
        {
            var counts = await _context.ContactSyncOutbox
                .AsNoTracking()
                .GroupBy(o => o.Status)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToListAsync();
            var suppressedCount = await _context.ContactSyncOutbox
                .AsNoTracking()
                .CountAsync(o => o.LastErrorCategory == "UnsubscribedAtProvider" || o.LastErrorCategory == "SupersededByUnsubscribe");
            var lastSyncedAtUtc = await _context.ContactSyncOutbox
                .AsNoTracking()
                .Where(o => o.Status == "Synced")
                .MaxAsync(o => (DateTime?)o.UpdatedAtUtc);
            int Get(string s) => counts.FirstOrDefault(c => c.Status == s)?.Count ?? 0;
            return Ok(new
            {
                marketingEnabled = _marketing.IsEnabled,
                contactSyncEnabled = _marketing.IsContactSyncEnabled,
                targetSegment = (_config["Marketing:ExpectedSegmentName"] ?? "Delly Belly Newsletter").Trim(),
                pending = Get("Pending"),
                processing = Get("Processing"),
                retry = Get("Retry"),
                synced = Get("Synced"),
                deadLetter = Get("DeadLetter"),
                suppressed = suppressedCount,
                lastSyncedAtUtc
            });
        }

        // Super Admin-only manual backfill / reconciliation. Never runs automatically on startup.
        // Returns aggregate counts only — zero PII / zero email addresses.
        [HttpPost("sync-enqueue")]
        [Authorize(Access.SuperOnly)]
        public async Task<IActionResult> EnqueueSubscriberSync([FromBody] SyncEnqueueDto? dto, CancellationToken cancel)
        {
            var dryRun = dto?.DryRun ?? true;
            var confirmed = dto?.Confirmed ?? false;
            var targetSegment = (_config["Marketing:ExpectedSegmentName"] ?? "Delly Belly Newsletter").Trim();

            if (!dryRun && !confirmed)
                return BadRequest(new { message = "Explicit confirmation is required before enqueueing subscriber synchronization." });

            if (!dryRun && !_marketing.IsContactSyncEnabled)
                return StatusCode(503, new { message = "Contact synchronization is disabled in this environment." });

            if (!await BackfillGate.WaitAsync(0, cancel))
                return Conflict(new { message = "Another synchronization backfill request is already in progress." });

            try
            {
                async Task<IActionResult> RunBackfillAsync()
                {
                    var useTx = _context.Database.IsRelational() && !dryRun;
                    if (useTx)
                        _context.ChangeTracker.Clear(); // Ensure retries never re-insert previously tracked outbox rows.
                    await using var tx = useTx
                        ? await _context.Database.BeginTransactionAsync(cancel)
                        : null;

                    // Cross-instance database-level coordination using SQL Server sp_getapplock (zero schema changes).
                    // Read-only dryRun previews skip locking and transactions completely.
                    if (useTx && tx != null)
                    {
                        var conn = _context.Database.GetDbConnection();
                        await using var lockCmd = conn.CreateCommand();
                        lockCmd.Transaction = Microsoft.EntityFrameworkCore.Storage.DbContextTransactionExtensions.GetDbTransaction(tx);
                        lockCmd.CommandText = """
                            DECLARE @rc INT;
                            EXEC @rc = sp_getapplock
                                @Resource = N'DellyBelly_ContactSyncBackfill',
                                @LockMode = N'Exclusive',
                                @LockOwner = N'Transaction',
                                @LockTimeout = 0;
                            SELECT @rc;
                            """;
                        var lockRc = Convert.ToInt32(await lockCmd.ExecuteScalarAsync(cancel));
                        if (lockRc < 0)
                        {
                            await tx.RollbackAsync(cancel);
                            return Conflict(new { message = "Another synchronization backfill request is already in progress." });
                        }
                    }

                    var allSubs = await _context.NewsletterSubscriptions.AsNoTracking()
                        .OrderBy(s => s.Id)
                        .ToListAsync(cancel);
                    var allOutbox = await _context.ContactSyncOutbox.AsNoTracking()
                        .OrderByDescending(o => o.Id)
                        .ToListAsync(cancel);

                    // Case-insensitive deduplication: prefer inactive (opted-out) if any duplicate row is inactive.
                    var byEmail = new Dictionary<string, NewsletterSubscription>(StringComparer.OrdinalIgnoreCase);
                    int duplicateExcluded = 0;
                    foreach (var sub in allSubs)
                    {
                        var key = (sub.Email ?? string.Empty).Trim().ToLowerInvariant();
                        if (string.IsNullOrWhiteSpace(key)) continue;
                        if (!byEmail.TryGetValue(key, out var existing))
                        {
                            byEmail[key] = sub;
                        }
                        else
                        {
                            duplicateExcluded++;
                            // Consent safety: an opted-out duplicate wins over an active duplicate.
                            if (existing.IsActive && !sub.IsActive)
                                byEmail[key] = sub;
                        }
                    }

                    var outboxByEmail = allOutbox
                        .GroupBy(o => (o.Email ?? string.Empty).Trim().ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

                    var activeUniqueCount = byEmail.Values.Count(s => s.IsActive);
                    var exceedsPlanLimit = activeUniqueCount > _marketing.MaxContacts;

                    var toEnqueue = new List<ContactSyncOutbox>();
                    int eligibleSubscribe = 0;
                    int eligibleUnsubscribe = 0;
                    int previouslyDisabledRequeued = 0;
                    int alreadyQueuedOrSynced = 0;
                    int optedOutExcluded = 0;
                    var nowUtc = DateTime.UtcNow;

                    foreach (var (email, sub) in byEmail)
                    {
                        outboxByEmail.TryGetValue(email, out var rows);
                        rows ??= [];
                        var latest = rows.FirstOrDefault();

                        if (sub.IsActive)
                        {
                            // Never block unsubscribes on plan cap — skip only Subscribe inserts when exceeding MaxContacts.
                            if (exceedsPlanLimit) continue;

                            // Skip if a Subscribe operation is already active/in-flight or synced.
                            if (latest != null
                                && latest.Action == "Subscribe"
                                && latest.Status is "Pending" or "Processing" or "Retry" or "Synced")
                            {
                                alreadyQueuedOrSynced++;
                                continue;
                            }

                            var wasDisabled = latest != null && latest.Status == "DeadLetter" && latest.LastErrorCategory == "ContactSyncDisabled";
                            if (wasDisabled) previouslyDisabledRequeued++;
                            eligibleSubscribe++;
                            toEnqueue.Add(new ContactSyncOutbox
                            {
                                SubscriptionId = sub.Id,
                                Email = email,
                                Action = "Subscribe",
                                Status = "Pending",
                                NextAttemptAtUtc = nowUtc,
                                UpdatedAtUtc = nowUtc
                            });
                        }
                        else
                        {
                            optedOutExcluded++;
                            // Reconcile previously disabled unsubscribes OR previously synced subscribes without a subsequent unsubscribe.
                            var hasActiveOrSyncedUnsub = latest != null
                                && (latest.Action is "Unsubscribe" or "Suppress")
                                && latest.Status is "Pending" or "Processing" or "Retry" or "Synced";
                            if (hasActiveOrSyncedUnsub)
                            {
                                alreadyQueuedOrSynced++;
                                continue;
                            }

                            var hasDisabledUnsub = rows.Any(o => (o.Action is "Unsubscribe" or "Suppress") && o.Status == "DeadLetter" && o.LastErrorCategory == "ContactSyncDisabled");
                            var hadSyncedSub = rows.Any(o => o.Action == "Subscribe" && o.Status == "Synced");
                            if (!hasDisabledUnsub && !hadSyncedSub)
                                continue;

                            if (hasDisabledUnsub) previouslyDisabledRequeued++;
                            eligibleUnsubscribe++;
                            toEnqueue.Add(new ContactSyncOutbox
                            {
                                SubscriptionId = sub.Id,
                                Email = email,
                                Action = "Unsubscribe",
                                Status = "Pending",
                                NextAttemptAtUtc = nowUtc,
                                UpdatedAtUtc = nowUtc
                            });
                        }
                    }

                    if (!dryRun && toEnqueue.Count > 0)
                    {
                        _context.ContactSyncOutbox.AddRange(toEnqueue);
                        await _context.SaveChangesAsync(cancel);
                    }

                    if (tx != null)
                        await tx.CommitAsync(cancel);

                    return Ok(new
                    {
                        dryRun,
                        contactSyncEnabled = _marketing.IsContactSyncEnabled,
                        targetSegment,
                        maxContacts = _marketing.MaxContacts,
                        totalLocalSubscribers = allSubs.Count,
                        eligibleSubscribeCount = eligibleSubscribe,
                        eligibleUnsubscribeCount = eligibleUnsubscribe,
                        optedOutExcluded,
                        previouslyDisabledRequeued,
                        alreadyQueuedOrSynced,
                        duplicateLocalExcluded = duplicateExcluded,
                        exceedsPlanLimit,
                        enqueuedCount = dryRun ? 0 : toEnqueue.Count
                    });
                }

                // Required when EF Core SqlServerRetryingExecutionStrategy (EnableRetryOnFailure) is active.
                if (_context.Database.IsRelational() && !dryRun)
                    return await _context.Database.CreateExecutionStrategy().ExecuteAsync(RunBackfillAsync);

                return await RunBackfillAsync();
            }
            finally
            {
                BackfillGate.Release();
            }
        }

        [HttpGet("dashboard-summary")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetDashboardSummary()
        {
            var subs = await _context.NewsletterSubscriptions.AsNoTracking().ToListAsync();
            var activeCount = subs.Count(s => s.IsActive);
            var campaigns = await _context.NewsletterCampaigns.AsNoTracking().ToListAsync();
            var outbox = await _context.ContactSyncOutbox
                .AsNoTracking()
                .GroupBy(o => o.Status)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToListAsync();
            int SyncGet(string s) => outbox.FirstOrDefault(c => c.Status == s)?.Count ?? 0;

            return Ok(new
            {
                marketingEnabled = _marketing.IsEnabled,
                maxContacts = _marketing.MaxContacts,
                selectiveDeliverySupported = false,
                selectiveDeliveryReason = "Resend Broadcasts API targets an entire segment; individual recipient selection is disabled to prevent accidental sends.",
                subscribers = new
                {
                    total = subs.Count,
                    active = activeCount,
                    unsubscribed = subs.Count - activeCount
                },
                campaigns = new
                {
                    draft = campaigns.Count(c => !c.IsArchived && c.Status == "Draft"),
                    scheduled = campaigns.Count(c => !c.IsArchived && c.Status == "Scheduled"),
                    sent = campaigns.Count(c => !c.IsArchived && c.Status == "Sent"),
                    failed = campaigns.Count(c => !c.IsArchived && c.Status == "Failed"),
                    ambiguous = campaigns.Count(c => !c.IsArchived && c.Status == "Ambiguous"),
                    canceled = campaigns.Count(c => !c.IsArchived && c.Status == "Canceled"),
                    expired = campaigns.Count(c => !c.IsArchived && c.Status == "Expired"),
                    archived = campaigns.Count(c => c.IsArchived)
                },
                sync = new
                {
                    pending = SyncGet("Pending"),
                    processing = SyncGet("Processing"),
                    retry = SyncGet("Retry"),
                    synced = SyncGet("Synced"),
                    deadLetter = SyncGet("DeadLetter")
                }
            });
        }

        [HttpGet("campaigns")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetCampaigns(
            [FromQuery] string? search = null,
            [FromQuery] string? status = null,
            [FromQuery] bool includeArchived = false,
            [FromQuery] DateTime? fromUtc = null,
            [FromQuery] DateTime? toUtc = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50)
        {
            var query = _context.NewsletterCampaigns.AsNoTracking().AsQueryable();

            if (!includeArchived)
                query = query.Where(c => !c.IsArchived);
            if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(status, "archived", StringComparison.OrdinalIgnoreCase))
                    query = query.Where(c => c.IsArchived);
                else
                    query = query.Where(c => c.Status == status);
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLowerInvariant();
                query = query.Where(c => c.Subject.ToLower().Contains(term));
            }
            if (fromUtc.HasValue)
                query = query.Where(c => c.CreatedAtUtc >= fromUtc.Value.ToUniversalTime());
            if (toUtc.HasValue)
                query = query.Where(c => c.CreatedAtUtc <= toUtc.Value.ToUniversalTime());

            var safePage = Math.Max(1, page);
            var safeSize = Math.Clamp(pageSize, 1, 100);

            var list = await query
                .OrderByDescending(c => c.UpdatedAtUtc)
                .Skip((safePage - 1) * safeSize)
                .Take(safeSize)
                .Select(c => new
                {
                    c.Id,
                    c.IdempotencyKey,
                    c.Subject,
                    c.PreviewText,
                    c.TemplateKey,
                    c.Status,
                    c.IsArchived,
                    c.ArchivedAtUtc,
                    c.ScheduledAtUtc,
                    c.ExpiresAtUtc,
                    c.ProviderBroadcastId,
                    c.RecipientCount,
                    c.CreatedByAdminId,
                    c.CreatedAtUtc,
                    c.UpdatedAtUtc,
                    rowVersion = c.RowVersion != null ? Convert.ToBase64String(c.RowVersion) : null,
                    c.LastErrorCategory,
                    hasEditorJson = c.EditorContentJson != null
                })
                .ToListAsync();
            return Ok(list);
        }

        [HttpGet("campaigns/{id:int}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetCampaign(int id)
        {
            var campaign = await _context.NewsletterCampaigns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
            return campaign == null ? NotFound() : Ok(campaign);
        }

        [HttpPost("campaigns")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> CreateCampaign([FromBody] CampaignUpsertDto dto)
        {
            if (string.IsNullOrWhiteSpace(dto.Subject) || string.IsNullOrWhiteSpace(dto.Content))
                return BadRequest(new { message = "Subject and content are required." });

            if (System.Text.Encoding.UTF8.GetByteCount(dto.Content) > MaxHtmlBytes)
                return BadRequest(new { message = "Email HTML exceeds the 256 KiB safety limit." });

            if (HtmlSanitizerHelper.ContainsBase64Image(dto.Content))
                return BadRequest(new { message = "Base64 embedded images are not allowed in emails. Use public HTTPS image URLs." });

            if (dto.EditorContentJson != null && System.Text.Encoding.UTF8.GetByteCount(dto.EditorContentJson) > MaxEditorJsonBytes)
                return BadRequest(new { message = "Editor content exceeds the 256 KiB safety limit." });

            var key = string.IsNullOrWhiteSpace(dto.IdempotencyKey)
                ? Guid.NewGuid().ToString("N")
                : dto.IdempotencyKey.Trim();

            var existing = await _context.NewsletterCampaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.IdempotencyKey == key);
            if (existing != null) return Ok(existing);

            var sanitizedHtml = HtmlSanitizerHelper.SanitizeEmailHtml(dto.Content);
            var recipientCount = await _context.NewsletterSubscriptions.CountAsync(s => s.IsActive);
            var campaign = new NewsletterCampaign
            {
                IdempotencyKey = key,
                Subject = dto.Subject.Trim(),
                PreviewText = string.IsNullOrWhiteSpace(dto.PreviewText) ? null : dto.PreviewText.Trim()[..Math.Min(180, dto.PreviewText.Trim().Length)],
                TemplateKey = string.IsNullOrWhiteSpace(dto.TemplateKey) ? null : dto.TemplateKey.Trim()[..Math.Min(64, dto.TemplateKey.Trim().Length)],
                HtmlContent = ResendMarketingService.EnsureUnsubscribeTag(sanitizedHtml),
                EditorContentJson = dto.EditorContentJson,
                Status = "Draft",
                IsArchived = false,
                RecipientCount = recipientCount,
                CreatedByAdminId = TryGetAdminId(),
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow,
                RowVersion = _context.Database.IsRelational() ? null : NewTestRowVersion()
            };
            _context.NewsletterCampaigns.Add(campaign);
            await _context.SaveChangesAsync();
            return CreatedAtAction(nameof(GetCampaign), new { id = campaign.Id }, campaign);
        }

        [HttpPut("campaigns/{id:int}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> UpdateCampaign(int id, [FromBody] CampaignUpsertDto dto)
        {
            if (string.IsNullOrWhiteSpace(dto.Subject) || string.IsNullOrWhiteSpace(dto.Content))
                return BadRequest(new { message = "Subject and content are required." });

            if (System.Text.Encoding.UTF8.GetByteCount(dto.Content) > MaxHtmlBytes)
                return BadRequest(new { message = "Email HTML exceeds the 256 KiB safety limit." });

            if (HtmlSanitizerHelper.ContainsBase64Image(dto.Content))
                return BadRequest(new { message = "Base64 embedded images are not allowed in emails. Use public HTTPS image URLs." });

            if (dto.EditorContentJson != null && System.Text.Encoding.UTF8.GetByteCount(dto.EditorContentJson) > MaxEditorJsonBytes)
                return BadRequest(new { message = "Editor content exceeds the 256 KiB safety limit." });

            var expectedVersion = TryDecodeRowVersion(dto.ExpectedRowVersion);
            if (expectedVersion == null)
                return BadRequest(new { message = "A valid 8-byte expectedRowVersion (base64) is required to update a draft." });

            var trimmedSubject = dto.Subject.Trim();
            var preview = string.IsNullOrWhiteSpace(dto.PreviewText) ? null : dto.PreviewText.Trim()[..Math.Min(180, dto.PreviewText.Trim().Length)];
            var templateKey = string.IsNullOrWhiteSpace(dto.TemplateKey) ? null : dto.TemplateKey.Trim()[..Math.Min(64, dto.TemplateKey.Trim().Length)];
            var sanitizedHtml = ResendMarketingService.EnsureUnsubscribeTag(HtmlSanitizerHelper.SanitizeEmailHtml(dto.Content));
            var recipientCount = await _context.NewsletterSubscriptions.CountAsync(s => s.IsActive);
            var nowUtc = DateTime.UtcNow;

            if (_context.Database.IsRelational())
            {
                var affected = await _context.NewsletterCampaigns
                    .Where(c => c.Id == id && !c.IsArchived && c.Status == "Draft" && c.RowVersion == expectedVersion)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(c => c.Subject, trimmedSubject)
                        .SetProperty(c => c.PreviewText, preview)
                        .SetProperty(c => c.TemplateKey, c => templateKey ?? c.TemplateKey)
                        .SetProperty(c => c.HtmlContent, sanitizedHtml)
                        .SetProperty(c => c.EditorContentJson, c => dto.EditorContentJson ?? c.EditorContentJson)
                        .SetProperty(c => c.RecipientCount, recipientCount)
                        .SetProperty(c => c.UpdatedAtUtc, nowUtc));

                if (affected != 1)
                {
                    var current = await _context.NewsletterCampaigns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
                    if (current == null) return NotFound();
                    if (current.IsArchived) return Conflict(new { message = "Restore the archived campaign before editing." });
                    if (current.Status != "Draft") return Conflict(new { message = "Only draft campaigns can be edited." });
                    return Conflict(new
                    {
                        message = "This draft was modified elsewhere. Your unsaved edits are preserved; reload the latest version before overwriting.",
                        serverRowVersion = current.RowVersion != null ? Convert.ToBase64String(current.RowVersion) : null,
                        serverUpdatedAtUtc = current.UpdatedAtUtc
                    });
                }

                var updated = await _context.NewsletterCampaigns.AsNoTracking().FirstAsync(c => c.Id == id);
                return Ok(updated);
            }

            var campaign = await _context.NewsletterCampaigns.FirstOrDefaultAsync(c => c.Id == id);
            if (campaign == null) return NotFound();
            if (campaign.IsArchived)
                return Conflict(new { message = "Restore the archived campaign before editing." });
            if (campaign.Status != "Draft")
                return Conflict(new { message = "Only draft campaigns can be edited." });

            if (campaign.RowVersion == null || !campaign.RowVersion.AsSpan().SequenceEqual(expectedVersion))
            {
                return Conflict(new
                {
                    message = "This draft was modified elsewhere. Your unsaved edits are preserved; reload the latest version before overwriting.",
                    serverRowVersion = campaign.RowVersion != null ? Convert.ToBase64String(campaign.RowVersion) : null,
                    serverUpdatedAtUtc = campaign.UpdatedAtUtc
                });
            }

            campaign.Subject = trimmedSubject;
            campaign.PreviewText = preview;
            campaign.TemplateKey = templateKey ?? campaign.TemplateKey;
            campaign.HtmlContent = sanitizedHtml;
            if (dto.EditorContentJson != null)
                campaign.EditorContentJson = dto.EditorContentJson;
            campaign.RecipientCount = recipientCount;
            campaign.UpdatedAtUtc = nowUtc;
            campaign.RowVersion = NewTestRowVersion();
            await _context.SaveChangesAsync();
            return Ok(campaign);
        }

        [HttpPost("campaigns/{id:int}/duplicate")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> DuplicateCampaign(int id)
        {
            var source = await _context.NewsletterCampaigns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
            if (source == null) return NotFound();

            var recipientCount = await _context.NewsletterSubscriptions.CountAsync(s => s.IsActive);
            var copySubject = source.Subject.EndsWith(" (Copy)", StringComparison.OrdinalIgnoreCase)
                ? source.Subject
                : $"{source.Subject} (Copy)";
            if (copySubject.Length > 255) copySubject = copySubject[..255];

            var copy = new NewsletterCampaign
            {
                IdempotencyKey = $"dup-{Guid.NewGuid():N}",
                Subject = copySubject,
                PreviewText = source.PreviewText,
                TemplateKey = source.TemplateKey,
                HtmlContent = source.HtmlContent,
                EditorContentJson = source.EditorContentJson,
                Status = "Draft",
                IsArchived = false,
                RecipientCount = recipientCount,
                CreatedByAdminId = TryGetAdminId(),
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            };
            _context.NewsletterCampaigns.Add(copy);
            await _context.SaveChangesAsync();
            return CreatedAtAction(nameof(GetCampaign), new { id = copy.Id }, copy);
        }

        [HttpPost("campaigns/{id:int}/archive")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> ArchiveCampaign(int id)
        {
            var campaign = await _context.NewsletterCampaigns.FirstOrDefaultAsync(c => c.Id == id);
            if (campaign == null) return NotFound();
            if (campaign.Status is "Sending" or "Scheduled" or "Ambiguous")
                return Conflict(new { message = $"Cannot archive a campaign in status '{campaign.Status}'. Cancel or reconcile it first." });

            campaign.IsArchived = true;
            campaign.ArchivedAtUtc = DateTime.UtcNow;
            campaign.UpdatedAtUtc = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return Ok(campaign);
        }

        [HttpPost("campaigns/{id:int}/restore")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> RestoreCampaign(int id)
        {
            var campaign = await _context.NewsletterCampaigns.FirstOrDefaultAsync(c => c.Id == id);
            if (campaign == null) return NotFound();

            campaign.IsArchived = false;
            campaign.ArchivedAtUtc = null;
            campaign.UpdatedAtUtc = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return Ok(campaign);
        }

        [HttpPost("campaigns/{id:int}/retry")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> RetryCampaign(int id)
        {
            var campaign = await _context.NewsletterCampaigns.FirstOrDefaultAsync(c => c.Id == id);
            if (campaign == null) return NotFound();
            if (campaign.Status != "Failed")
                return Conflict(new { message = "Only Failed campaigns can be moved back to Draft for safe review. Ambiguous campaigns must be reconciled first." });

            campaign.Status = "Draft";
            campaign.LastErrorCategory = null;
            campaign.UpdatedAtUtc = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return Ok(campaign);
        }

        [HttpPost("campaigns/{id:int}/send")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> SendCampaign(int id, [FromBody] CampaignSendDto dto, CancellationToken cancel)
        {
            if (dto.TargetIds != null && dto.TargetIds.Count > 0)
            {
                return BadRequest(new
                {
                    message = "Selective recipient targeting is not supported by Resend Broadcasts API (which sends to an entire segment). Remove individual selection or use a dedicated segment."
                });
            }

            var campaign = await _context.NewsletterCampaigns.FirstOrDefaultAsync(c => c.Id == id, cancel);
            if (campaign == null) return NotFound();
            if (campaign.IsArchived)
                return Conflict(new { message = "Restore the archived campaign before sending." });
            if (campaign.Status is "Sending" or "Sent" or "Scheduled" or "Ambiguous")
                return Conflict(new { message = $"Campaign cannot be sent from status '{campaign.Status}'." });
            if (campaign.Status == "Canceled")
                return Conflict(new { message = "Canceled campaigns cannot be sent. Create a new draft." });

            if (!_marketing.IsBroadcastEnabled)
                return StatusCode(503, new { message = "Marketing broadcasts are disabled in this environment." });

            DateTime? scheduledUtc = dto.ScheduledAtUtc?.ToUniversalTime();
            DateTime? expiresUtc = dto.ExpiresAtUtc?.ToUniversalTime();
            if (scheduledUtc.HasValue && !_marketing.IsScheduledDispatchEnabled)
                return StatusCode(503, new { message = "Scheduled broadcast dispatch is disabled in this environment." });
            if (expiresUtc.HasValue && expiresUtc.Value <= DateTime.UtcNow)
            {
                campaign.Status = "Expired";
                campaign.LastErrorCategory = "ExpiredBeforeSend";
                campaign.UpdatedAtUtc = DateTime.UtcNow;
                await _context.SaveChangesAsync(cancel);
                return BadRequest(new { message = "Campaign has already expired." });
            }
            if (scheduledUtc.HasValue && expiresUtc.HasValue && scheduledUtc.Value >= expiresUtc.Value)
                return BadRequest(new { message = "Scheduled time must be earlier than expiry time." });

            var recipientCount = await _context.NewsletterSubscriptions.CountAsync(s => s.IsActive, cancel);
            if (recipientCount == 0)
                return BadRequest(new { message = "No active opted-in subscribers found." });
            if (recipientCount > _marketing.MaxContacts)
                return BadRequest(new { message = $"Active subscribers ({recipientCount}) exceed plan limit ({_marketing.MaxContacts})." });

            if (_context.Database.IsRelational())
            {
                var claimed = await _context.NewsletterCampaigns
                    .Where(c => c.Id == id && !c.IsArchived && (c.Status == "Draft" || c.Status == "Failed"))
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(c => c.Status, "Sending")
                        .SetProperty(c => c.RecipientCount, recipientCount)
                        .SetProperty(c => c.ScheduledAtUtc, scheduledUtc)
                        .SetProperty(c => c.ExpiresAtUtc, expiresUtc)
                        .SetProperty(c => c.UpdatedAtUtc, DateTime.UtcNow), cancel);
                if (claimed != 1)
                    return Conflict(new { message = "Campaign was already claimed by another request." });
                await _context.Entry(campaign).ReloadAsync(cancel);
            }
            else
            {
                campaign.RecipientCount = recipientCount;
                campaign.ScheduledAtUtc = scheduledUtc;
                campaign.ExpiresAtUtc = expiresUtc;
                campaign.Status = "Sending";
                campaign.UpdatedAtUtc = DateTime.UtcNow;
                await _context.SaveChangesAsync(cancel);
            }

            var fromEmail = _config["EmailSettings:FromEmail"] ?? "hello@dellybelly.in";
            var styledHtml = EmailTemplateHelper.GetNewsletterTemplate(
                ResendMarketingService.EnsureUnsubscribeTag(campaign.HtmlContent),
                campaign.Subject,
                campaign.PreviewText);

            var createRes = await _marketing.CreateBroadcastAsync(
                new BroadcastScheduleRequest(fromEmail, campaign.Subject, styledHtml, _marketing.SegmentId, $"create-{campaign.IdempotencyKey}", scheduledUtc),
                cancel);

            if (!createRes.Success)
            {
                campaign.Status = createRes.Ambiguous ? "Ambiguous" : "Failed";
                campaign.LastErrorCategory = createRes.ErrorCategory;
                campaign.UpdatedAtUtc = DateTime.UtcNow;
                await _context.SaveChangesAsync(cancel);
                return StatusCode(createRes.Ambiguous ? 502 : 400, new { message = "Provider broadcast failed.", status = campaign.Status, error = campaign.LastErrorCategory });
            }

            campaign.ProviderBroadcastId = createRes.ProviderId;
            if (scheduledUtc.HasValue)
            {
                campaign.Status = "Scheduled";
                campaign.LastErrorCategory = null;
                campaign.UpdatedAtUtc = DateTime.UtcNow;
                await _context.SaveChangesAsync(cancel);
                return Ok(campaign);
            }

            var sendRes = await _marketing.SendBroadcastAsync(createRes.ProviderId!, $"send-{campaign.IdempotencyKey}", cancel);
            campaign.Status = sendRes.Success ? "Sent" : (sendRes.Ambiguous ? "Ambiguous" : "Failed");
            campaign.LastErrorCategory = sendRes.ErrorCategory;
            campaign.UpdatedAtUtc = DateTime.UtcNow;
            await _context.SaveChangesAsync(cancel);
            return sendRes.Success ? Ok(campaign) : StatusCode(sendRes.Ambiguous ? 502 : 400, campaign);
        }

        [HttpPost("campaigns/{id:int}/reschedule")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> RescheduleCampaign(int id, [FromBody] CampaignSendDto dto, CancellationToken cancel)
        {
            if (!_marketing.IsScheduledDispatchEnabled)
                return StatusCode(503, new { message = "Scheduled broadcast dispatch is disabled in this environment." });

            if (!dto.ScheduledAtUtc.HasValue)
                return BadRequest(new { message = "New scheduled time is required." });

            var newScheduleUtc = dto.ScheduledAtUtc.Value.ToUniversalTime();
            var newExpiryUtc = dto.ExpiresAtUtc?.ToUniversalTime();
            if (newScheduleUtc <= DateTime.UtcNow)
                return BadRequest(new { message = "Scheduled time must be in the future." });
            if (newExpiryUtc.HasValue && newScheduleUtc >= newExpiryUtc.Value)
                return BadRequest(new { message = "Scheduled time must be earlier than expiry time." });

            var campaign = await _context.NewsletterCampaigns.FirstOrDefaultAsync(c => c.Id == id, cancel);
            if (campaign == null) return NotFound();
            if (campaign.Status != "Scheduled" || string.IsNullOrWhiteSpace(campaign.ProviderBroadcastId))
                return Conflict(new { message = "Only scheduled campaigns with a provider broadcast ID can be rescheduled." });

            var cancelRes = await _marketing.CancelBroadcastAsync(campaign.ProviderBroadcastId, cancel);
            if (!cancelRes.Success)
                return StatusCode(cancelRes.Ambiguous ? 502 : 400, new { message = "Could not cancel existing schedule; no duplicate was created.", error = cancelRes.ErrorCategory });

            var fromEmail = _config["EmailSettings:FromEmail"] ?? "hello@dellybelly.in";
            var styledHtml = EmailTemplateHelper.GetNewsletterTemplate(
                ResendMarketingService.EnsureUnsubscribeTag(campaign.HtmlContent),
                campaign.Subject,
                campaign.PreviewText);

            var createRes = await _marketing.CreateBroadcastAsync(
                new BroadcastScheduleRequest(fromEmail, campaign.Subject, styledHtml, _marketing.SegmentId, $"resched-{campaign.IdempotencyKey}-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}", newScheduleUtc),
                cancel);
            if (!createRes.Success)
            {
                campaign.Status = createRes.Ambiguous ? "Ambiguous" : "Failed";
                campaign.LastErrorCategory = createRes.ErrorCategory;
                campaign.UpdatedAtUtc = DateTime.UtcNow;
                await _context.SaveChangesAsync(cancel);
                return StatusCode(createRes.Ambiguous ? 502 : 400, campaign);
            }

            campaign.ProviderBroadcastId = createRes.ProviderId;
            campaign.ScheduledAtUtc = newScheduleUtc;
            campaign.ExpiresAtUtc = newExpiryUtc;
            campaign.LastErrorCategory = null;
            campaign.UpdatedAtUtc = DateTime.UtcNow;
            await _context.SaveChangesAsync(cancel);
            return Ok(campaign);
        }

        [HttpPost("campaigns/{id:int}/cancel")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> CancelCampaign(int id, CancellationToken cancel)
        {
            var campaign = await _context.NewsletterCampaigns.FirstOrDefaultAsync(c => c.Id == id, cancel);
            if (campaign == null) return NotFound();
            if (campaign.Status != "Scheduled" || string.IsNullOrWhiteSpace(campaign.ProviderBroadcastId))
                return Conflict(new { message = "Only scheduled campaigns can be canceled." });

            var res = await _marketing.CancelBroadcastAsync(campaign.ProviderBroadcastId, cancel);
            if (!res.Success)
                return StatusCode(res.Ambiguous ? 502 : 400, new { message = "Could not cancel broadcast.", error = res.ErrorCategory });

            campaign.Status = "Canceled";
            campaign.UpdatedAtUtc = DateTime.UtcNow;
            await _context.SaveChangesAsync(cancel);
            return Ok(campaign);
        }

        [HttpPost("campaigns/{id:int}/reconcile")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> ReconcileCampaign(int id, CancellationToken cancel)
        {
            var campaign = await _context.NewsletterCampaigns.FirstOrDefaultAsync(c => c.Id == id, cancel);
            if (campaign == null) return NotFound();
            if (string.IsNullOrWhiteSpace(campaign.ProviderBroadcastId))
                return BadRequest(new { message = "No provider broadcast ID to reconcile." });

            var res = await _marketing.GetBroadcastAsync(campaign.ProviderBroadcastId, cancel);
            if (!res.Success)
                return StatusCode(502, new { message = "Reconciliation failed.", error = res.ErrorCategory });

            campaign.Status = res.ProviderStatus?.ToLowerInvariant() switch
            {
                "sent" => "Sent",
                "scheduled" => "Scheduled",
                "canceled" => "Canceled",
                "draft" => "Draft",
                _ => campaign.Status
            };
            campaign.LastErrorCategory = null;
            campaign.UpdatedAtUtc = DateTime.UtcNow;
            await _context.SaveChangesAsync(cancel);
            return Ok(campaign);
        }

        [HttpPost("campaigns/{id:int}/test-email")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> SendTestEmail(int id, [FromBody] TestEmailDto dto)
        {
            var testEnabled = bool.TryParse(_config["Newsletter:TestEmailEnabled"], out var te) && te;
            if (!testEnabled)
                return StatusCode(503, new { message = "Test email sending is disabled in this environment." });

            if (string.IsNullOrWhiteSpace(dto.RecipientEmail))
                return BadRequest(new { message = "Recipient email is required." });

            var target = dto.RecipientEmail.Trim().ToLowerInvariant();
            var allowlistRaw = _config["Newsletter:AllowedTestRecipients"] ?? string.Empty;
            var allowlist = allowlistRaw
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToLowerInvariant())
                .ToHashSet();
            if (!allowlist.Contains(target))
                return StatusCode(403, new { message = "Recipient is not in the authorized Newsletter:AllowedTestRecipients allowlist." });

            if (LastTestEmailUtc.TryGetValue(id, out var last) && (DateTime.UtcNow - last).TotalSeconds < 30)
                return StatusCode(429, new { message = "Please wait 30 seconds before sending another test email for this campaign." });

            var campaign = await _context.NewsletterCampaigns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
            if (campaign == null) return NotFound();

            LastTestEmailUtc[id] = DateTime.UtcNow;
            var html = EmailTemplateHelper.GetNewsletterTemplate(campaign.HtmlContent, $"[TEST] {campaign.Subject}", campaign.PreviewText);
            await _emailService.SendEmailAsync(target, $"[TEST] {campaign.Subject}", html, "Newsletter Test");
            return Ok(new { message = $"Test email queued for {target}." });
        }

        // --- Custom Reusable Templates (soft-archived, never physically deleted) ---
        [HttpGet("templates")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetTemplates()
        {
            // Exclude large HtmlContent/EditorContentJson from listing payload; load individual item via GET /templates/{id}.
            var list = await _context.NewsletterTemplates
                .AsNoTracking()
                .Where(t => !t.IsArchived)
                .OrderByDescending(t => t.UpdatedAtUtc)
                .Select(t => new
                {
                    t.Id,
                    t.Name,
                    t.Category,
                    t.Description,
                    t.IsSystem,
                    t.IsArchived,
                    t.CreatedByAdminId,
                    t.CreatedAtUtc,
                    t.UpdatedAtUtc,
                    rowVersion = t.RowVersion != null ? Convert.ToBase64String(t.RowVersion) : null
                })
                .ToListAsync();
            return Ok(list);
        }

        [HttpGet("templates/{id:int}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetTemplate(int id)
        {
            var tpl = await _context.NewsletterTemplates
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == id && !t.IsArchived);
            return tpl == null ? NotFound() : Ok(tpl);
        }

        [HttpPost("templates")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> CreateTemplate([FromBody] TemplateUpsertDto dto)
        {
            if (string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.HtmlContent))
                return BadRequest(new { message = "Template name and content are required." });

            if (System.Text.Encoding.UTF8.GetByteCount(dto.HtmlContent) > MaxHtmlBytes)
                return BadRequest(new { message = "Template HTML exceeds the 256 KiB safety limit." });

            if (HtmlSanitizerHelper.ContainsBase64Image(dto.HtmlContent))
                return BadRequest(new { message = "Base64 embedded images are not allowed in templates. Use public HTTPS image URLs." });

            if (dto.EditorContentJson != null && System.Text.Encoding.UTF8.GetByteCount(dto.EditorContentJson) > MaxEditorJsonBytes)
                return BadRequest(new { message = "Template JSON exceeds the 256 KiB safety limit." });

            var tpl = new NewsletterTemplate
            {
                Name = dto.Name.Trim()[..Math.Min(120, dto.Name.Trim().Length)],
                Category = string.IsNullOrWhiteSpace(dto.Category) ? "Custom" : dto.Category.Trim()[..Math.Min(64, dto.Category.Trim().Length)],
                Description = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description.Trim()[..Math.Min(255, dto.Description.Trim().Length)],
                HtmlContent = HtmlSanitizerHelper.SanitizeEmailHtml(dto.HtmlContent),
                EditorContentJson = dto.EditorContentJson,
                IsSystem = false,
                IsArchived = false,
                CreatedByAdminId = TryGetAdminId(),
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow,
                RowVersion = _context.Database.IsRelational() ? null : NewTestRowVersion()
            };
            _context.NewsletterTemplates.Add(tpl);
            await _context.SaveChangesAsync();
            return Ok(tpl);
        }

        [HttpPut("templates/{id:int}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> UpdateTemplate(int id, [FromBody] TemplateUpsertDto dto)
        {
            if (string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.HtmlContent))
                return BadRequest(new { message = "Template name and content are required." });

            if (System.Text.Encoding.UTF8.GetByteCount(dto.HtmlContent) > MaxHtmlBytes)
                return BadRequest(new { message = "Template HTML exceeds the 256 KiB safety limit." });

            if (HtmlSanitizerHelper.ContainsBase64Image(dto.HtmlContent))
                return BadRequest(new { message = "Base64 embedded images are not allowed in templates." });

            if (dto.EditorContentJson != null && System.Text.Encoding.UTF8.GetByteCount(dto.EditorContentJson) > MaxEditorJsonBytes)
                return BadRequest(new { message = "Template JSON exceeds the 256 KiB safety limit." });

            var expectedVersion = TryDecodeRowVersion(dto.ExpectedRowVersion);
            if (expectedVersion == null)
                return BadRequest(new { message = "A valid 8-byte expectedRowVersion (base64) is required to update a template." });

            var name = dto.Name.Trim()[..Math.Min(120, dto.Name.Trim().Length)];
            var category = string.IsNullOrWhiteSpace(dto.Category) ? null : dto.Category.Trim()[..Math.Min(64, dto.Category.Trim().Length)];
            var desc = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description.Trim()[..Math.Min(255, dto.Description.Trim().Length)];
            var sanitized = HtmlSanitizerHelper.SanitizeEmailHtml(dto.HtmlContent);
            var nowUtc = DateTime.UtcNow;

            if (_context.Database.IsRelational())
            {
                var affected = await _context.NewsletterTemplates
                    .Where(t => t.Id == id && !t.IsSystem && !t.IsArchived && t.RowVersion == expectedVersion)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(t => t.Name, name)
                        .SetProperty(t => t.Category, t => category ?? t.Category)
                        .SetProperty(t => t.Description, desc)
                        .SetProperty(t => t.HtmlContent, sanitized)
                        .SetProperty(t => t.EditorContentJson, t => dto.EditorContentJson ?? t.EditorContentJson)
                        .SetProperty(t => t.UpdatedAtUtc, nowUtc));
                if (affected != 1)
                {
                    var current = await _context.NewsletterTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id);
                    if (current == null) return NotFound();
                    if (current.IsSystem) return Conflict(new { message = "System templates cannot be overwritten. Save as a custom template." });
                    return Conflict(new
                    {
                        message = "This template was modified elsewhere. Reload before overwriting.",
                        serverRowVersion = current.RowVersion != null ? Convert.ToBase64String(current.RowVersion) : null,
                        serverUpdatedAtUtc = current.UpdatedAtUtc
                    });
                }
                return Ok(await _context.NewsletterTemplates.AsNoTracking().FirstAsync(t => t.Id == id));
            }

            var tpl = await _context.NewsletterTemplates.FirstOrDefaultAsync(t => t.Id == id);
            if (tpl == null) return NotFound();
            if (tpl.IsSystem) return Conflict(new { message = "System templates cannot be overwritten. Save as a custom template." });
            if (tpl.RowVersion == null || !tpl.RowVersion.AsSpan().SequenceEqual(expectedVersion))
                return Conflict(new { message = "This template was modified elsewhere. Reload before overwriting." });

            tpl.Name = name;
            tpl.Category = category ?? tpl.Category;
            tpl.Description = desc;
            tpl.HtmlContent = sanitized;
            if (dto.EditorContentJson != null)
                tpl.EditorContentJson = dto.EditorContentJson;
            tpl.UpdatedAtUtc = nowUtc;
            tpl.RowVersion = NewTestRowVersion();
            await _context.SaveChangesAsync();
            return Ok(tpl);
        }

        [HttpPost("templates/{id:int}/archive")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> ArchiveTemplate(int id)
        {
            var tpl = await _context.NewsletterTemplates.FirstOrDefaultAsync(t => t.Id == id);
            if (tpl == null) return NotFound();
            if (tpl.IsSystem) return Conflict(new { message = "System templates cannot be archived." });

            tpl.IsArchived = true;
            tpl.UpdatedAtUtc = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return Ok(tpl);
        }

        // Legacy endpoint retained strictly to return honest rejection — never falls back to transactional /emails.
        [HttpPost("broadcast")]
        [Authorize(Access.Administration)]
        public IActionResult Broadcast()
        {
            return StatusCode(410, new { message = "Legacy per-recipient broadcast is retired. Use /api/newsletter/campaigns with Resend Broadcasts API." });
        }

        // Super Admin-only boolean diagnostic. NEVER returns actual secret values, prefixes, or lengths.
        [HttpGet("config-health")]
        [Authorize(Access.SuperOnly)]
        public IActionResult GetConfigHealth()
        {
            var env = _config["ASPNETCORE_ENVIRONMENT"] ?? _config["DOTNET_ENVIRONMENT"] ?? string.Empty;
            var allowedEnv = _config["Marketing:AllowedEnvironment"] ?? "Production";
            var envAllowed = string.Equals(env, allowedEnv, StringComparison.OrdinalIgnoreCase);

            var webhookSecret = _config["Resend:WebhookSecret"]?.Trim();
            var webhookConfigured = IsValidWebhookSecret(webhookSecret);
            var marketingKeyConfigured = _marketing.HasDedicatedApiKey;
            var segmentConfigured = !string.IsNullOrWhiteSpace(_marketing.SegmentId);
            var transactionalConfigured = !string.IsNullOrWhiteSpace(_config["EmailSettings:AppPassword"]);
            var testEmailEnabled = bool.TryParse(_config["Newsletter:TestEmailEnabled"], out var te) && te;

            return Ok(new
            {
                environment = env,
                allowedEnvironment = allowedEnv,
                environmentAllowed = envAllowed,
                marketingApiKeyConfigured = marketingKeyConfigured,
                segmentConfigured,
                webhookSecretConfigured = webhookConfigured,
                transactionalEmailKeyConfigured = transactionalConfigured,
                marketingEnabled = _marketing.IsEnabled,
                contactSyncEnabled = _marketing.IsContactSyncEnabled,
                broadcastEnabled = _marketing.IsBroadcastEnabled,
                scheduledDispatchEnabled = _marketing.IsScheduledDispatchEnabled,
                testEmailEnabled,
                maxContacts = _marketing.MaxContacts,
                maxRequestsPerSecond = _marketing.MaxRequestsPerSecond,
                configurationComplete = envAllowed && marketingKeyConfigured && segmentConfigured && webhookConfigured,
                liveConnectivityNote = "Configuration presence only. Use GET /api/newsletter/connectivity-check to verify segment access."
            });
        }

        // Separate Super Admin-only read-only connectivity check using GET /segments/{segmentId}.
        // Never exposes secrets or subscriber data.
        [HttpGet("connectivity-check")]
        [Authorize(Access.SuperOnly)]
        public async Task<IActionResult> CheckConnectivity(CancellationToken cancel)
        {
            var expectedName = (_config["Marketing:ExpectedSegmentName"] ?? "Delly Belly Newsletter").Trim();
            var configured = _marketing.IsConfigured;
            if (!configured)
            {
                return StatusCode(503, new
                {
                    configured = false,
                    reachable = false,
                    segmentIdMatches = false,
                    segmentNameMatches = false,
                    expectedSegmentName = expectedName,
                    errorCategory = "MarketingNotConfigured"
                });
            }

            var res = await _marketing.ValidateSegmentAsync(cancel);
            if (!res.Success)
            {
                return StatusCode(502, new
                {
                    configured = true,
                    reachable = false,
                    segmentIdMatches = false,
                    segmentNameMatches = false,
                    expectedSegmentName = expectedName,
                    httpStatus = res.HttpStatus,
                    errorCategory = res.ErrorCategory
                });
            }

            var segmentIdMatches = string.Equals(res.ProviderId?.Trim(), _marketing.SegmentId, StringComparison.Ordinal);
            var actualName = res.ProviderStatus?.Trim();
            var segmentNameMatches = string.Equals(actualName, expectedName, StringComparison.OrdinalIgnoreCase);

            return Ok(new
            {
                configured = true,
                reachable = true,
                segmentIdMatches,
                segmentNameMatches,
                expectedSegmentName = expectedName,
                actualSegmentName = actualName,
                httpStatus = res.HttpStatus,
                errorCategory = segmentIdMatches && segmentNameMatches ? null : "SegmentMismatch"
            });
        }

        private static bool IsValidWebhookSecret(string? secret)
        {
            if (string.IsNullOrWhiteSpace(secret) || !secret.StartsWith("whsec_", StringComparison.Ordinal))
                return false;
            try { return Convert.FromBase64String(secret["whsec_".Length..]).Length > 0; }
            catch { return false; }
        }

        [HttpGet("quota")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetQuotaStatus()
        {
            var status = await _emailService.GetQuotaStatusAsync();
            var sharedKeyNote = "Local EmailLogs estimate for this environment's database only. QA and Production share the same Resend API key, so the Resend dashboard total includes all environments.";
            var note = string.IsNullOrWhiteSpace(status.Note) ? sharedKeyNote : $"{status.Note} {sharedKeyNote}";
            return Ok(new
            {
                remaining = status.RemainingDaily,
                provider = status.Provider,
                isAvailable = status.IsAvailable,
                usageScope = "local_database_estimate",
                configuredDailyLimit = status.ConfiguredDailyLimit,
                configuredMonthlyLimit = status.ConfiguredMonthlyLimit,
                sentToday = status.SentToday,
                sentThisMonth = status.SentThisMonth,
                remainingDaily = status.RemainingDaily,
                remainingMonthly = status.RemainingMonthly,
                note
            });
        }

        private static long _testRowVersionSeq = 1;
        private static byte[] NewTestRowVersion() => BitConverter.GetBytes(System.Threading.Interlocked.Increment(ref _testRowVersionSeq));

        private static byte[]? TryDecodeRowVersion(string? base64)
        {
            if (string.IsNullOrWhiteSpace(base64)) return null;
            try
            {
                var bytes = Convert.FromBase64String(base64.Trim());
                return bytes.Length == 8 ? bytes : null;
            }
            catch
            {
                return null;
            }
        }

        private int? TryGetAdminId()
        {
            var claim = User?.FindFirstValue(ClaimTypes.NameIdentifier);
            return int.TryParse(claim, out var id) ? id : null;
        }
    }

    public class BroadcastDto
    {
        public string Subject { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public List<int>? TargetIds { get; set; }
    }

    public class CampaignUpsertDto
    {
        public string? IdempotencyKey { get; set; }
        public string Subject { get; set; } = string.Empty;
        public string? PreviewText { get; set; }
        public string? TemplateKey { get; set; }
        public string Content { get; set; } = string.Empty;
        public string? EditorContentJson { get; set; }
        public string? ExpectedRowVersion { get; set; }
    }

    public class CampaignSendDto
    {
        public DateTime? ScheduledAtUtc { get; set; }
        public DateTime? ExpiresAtUtc { get; set; }
        public List<int>? TargetIds { get; set; }
    }

    public class TestEmailDto
    {
        public string RecipientEmail { get; set; } = string.Empty;
    }

    public class SyncEnqueueDto
    {
        public bool DryRun { get; set; } = true;
        public bool Confirmed { get; set; }
    }

    public class TemplateUpsertDto
    {
        public string Name { get; set; } = string.Empty;
        public string? Category { get; set; }
        public string? Description { get; set; }
        public string HtmlContent { get; set; } = string.Empty;
        public string? EditorContentJson { get; set; }
        public string? ExpectedRowVersion { get; set; }
    }
}

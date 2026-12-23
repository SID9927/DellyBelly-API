using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using DellyBelly.Application.Interfaces;
using DellyBelly.Application.Services;
using DellyBellyAPI.DTOs;
using DellyBelly.Shared.Helpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Security.Claims;
using System.Threading.Tasks;

namespace DellyBellyAPI.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class NewsletterController : ControllerBase
    {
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
                Status = _marketing.IsEnabled ? "Pending" : "DeadLetter",
                LastErrorCategory = _marketing.IsEnabled ? null : "MarketingDisabled",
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
                    Status = _marketing.IsEnabled ? "Pending" : "DeadLetter",
                    LastErrorCategory = _marketing.IsEnabled ? null : "MarketingDisabled",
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
                maxContacts = _marketing.MaxContacts,
                totalLocal = all.Count,
                eligibleActive = uniqueActive,
                optedOutExcluded = all.Count - active.Count,
                duplicateActiveExcluded = duplicates,
                remainingCapacity = Math.Max(0, _marketing.MaxContacts - uniqueActive),
                exceedsPlanLimit = uniqueActive > _marketing.MaxContacts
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
            int Get(string s) => counts.FirstOrDefault(c => c.Status == s)?.Count ?? 0;
            return Ok(new
            {
                marketingEnabled = _marketing.IsEnabled,
                pending = Get("Pending"),
                processing = Get("Processing"),
                retry = Get("Retry"),
                synced = Get("Synced"),
                deadLetter = Get("DeadLetter")
            });
        }

        [HttpGet("campaigns")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetCampaigns()
        {
            var list = await _context.NewsletterCampaigns
                .AsNoTracking()
                .OrderByDescending(c => c.CreatedAtUtc)
                .Take(50)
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

            var key = string.IsNullOrWhiteSpace(dto.IdempotencyKey)
                ? Guid.NewGuid().ToString("N")
                : dto.IdempotencyKey.Trim();

            var existing = await _context.NewsletterCampaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.IdempotencyKey == key);
            if (existing != null) return Ok(existing);

            var recipientCount = await _context.NewsletterSubscriptions.CountAsync(s => s.IsActive);
            var campaign = new NewsletterCampaign
            {
                IdempotencyKey = key,
                Subject = dto.Subject.Trim(),
                HtmlContent = ResendMarketingService.EnsureUnsubscribeTag(dto.Content),
                Status = "Draft",
                RecipientCount = recipientCount,
                CreatedByAdminId = TryGetAdminId(),
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow
            };
            _context.NewsletterCampaigns.Add(campaign);
            await _context.SaveChangesAsync();
            return CreatedAtAction(nameof(GetCampaign), new { id = campaign.Id }, campaign);
        }

        [HttpPut("campaigns/{id:int}")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> UpdateCampaign(int id, [FromBody] CampaignUpsertDto dto)
        {
            var campaign = await _context.NewsletterCampaigns.FirstOrDefaultAsync(c => c.Id == id);
            if (campaign == null) return NotFound();
            if (campaign.Status != "Draft")
                return Conflict(new { message = "Only draft campaigns can be edited." });

            campaign.Subject = dto.Subject.Trim();
            campaign.HtmlContent = ResendMarketingService.EnsureUnsubscribeTag(dto.Content);
            campaign.UpdatedAtUtc = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return Ok(campaign);
        }

        [HttpPost("campaigns/{id:int}/send")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> SendCampaign(int id, [FromBody] CampaignSendDto dto, CancellationToken cancel)
        {
            var campaign = await _context.NewsletterCampaigns.FirstOrDefaultAsync(c => c.Id == id, cancel);
            if (campaign == null) return NotFound();
            if (campaign.Status is "Sending" or "Sent" or "Scheduled" or "Ambiguous")
                return Conflict(new { message = $"Campaign cannot be sent from status '{campaign.Status}'." });
            if (campaign.Status == "Canceled")
                return Conflict(new { message = "Canceled campaigns cannot be sent. Create a new draft." });

            if (!_marketing.IsEnabled)
                return StatusCode(503, new { message = "Marketing broadcasts are disabled in this environment." });

            DateTime? scheduledUtc = dto.ScheduledAtUtc?.ToUniversalTime();
            DateTime? expiresUtc = dto.ExpiresAtUtc?.ToUniversalTime();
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
                    .Where(c => c.Id == id && (c.Status == "Draft" || c.Status == "Failed"))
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
                campaign.Subject);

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

        // Legacy endpoint retained strictly to return honest rejection — never falls back to transactional /emails.
        [HttpPost("broadcast")]
        [Authorize(Access.Administration)]
        public IActionResult Broadcast()
        {
            return StatusCode(410, new { message = "Legacy per-recipient broadcast is retired. Use /api/newsletter/campaigns with Resend Broadcasts API." });
        }

        [HttpGet("quota")]
        [Authorize(Access.Administration)]
        public async Task<IActionResult> GetQuotaStatus()
        {
            var status = await _emailService.GetQuotaStatusAsync();
            return Ok(new
            {
                remaining = status.RemainingDaily,
                provider = status.Provider,
                isAvailable = status.IsAvailable,
                configuredDailyLimit = status.ConfiguredDailyLimit,
                configuredMonthlyLimit = status.ConfiguredMonthlyLimit,
                sentToday = status.SentToday,
                sentThisMonth = status.SentThisMonth,
                remainingDaily = status.RemainingDaily,
                remainingMonthly = status.RemainingMonthly,
                note = status.Note
            });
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
        public string Content { get; set; } = string.Empty;
    }

    public class CampaignSendDto
    {
        public DateTime? ScheduledAtUtc { get; set; }
        public DateTime? ExpiresAtUtc { get; set; }
    }
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DellyBelly.Domain.Entities;
using DellyBelly.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace DellyBellyAPI.Controllers
{
    [ApiController]
    [Route("api/webhooks/resend")]
    public class ResendWebhookController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly IConfiguration _config;
        private readonly IMemoryCache _seen;

        public ResendWebhookController(ApplicationDbContext context, IConfiguration config, IMemoryCache seen)
        {
            _context = context;
            _config = config;
            _seen = seen;
        }

        public static bool VerifySvixSignature(
            string rawBody,
            string? svixId,
            string? svixTimestamp,
            string? svixSignature,
            string? webhookSecret,
            DateTimeOffset nowUtc,
            out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(webhookSecret) || !webhookSecret.StartsWith("whsec_", StringComparison.Ordinal))
            {
                error = "WebhookNotConfigured";
                return false;
            }
            if (string.IsNullOrWhiteSpace(svixId) || string.IsNullOrWhiteSpace(svixTimestamp) || string.IsNullOrWhiteSpace(svixSignature))
            {
                error = "MissingSignatureHeaders";
                return false;
            }
            if (!long.TryParse(svixTimestamp, out var unixSec))
            {
                error = "InvalidTimestamp";
                return false;
            }
            var eventTime = DateTimeOffset.FromUnixTimeSeconds(unixSec);
            if ((nowUtc - eventTime).Duration() > TimeSpan.FromMinutes(5))
            {
                error = "TimestampOutOfTolerance";
                return false;
            }

            byte[] secretBytes;
            try { secretBytes = Convert.FromBase64String(webhookSecret["whsec_".Length..]); }
            catch { error = "InvalidSecretFormat"; return false; }

            var signedContent = Encoding.UTF8.GetBytes($"{svixId}.{svixTimestamp}.{rawBody}");
            using var hmac = new HMACSHA256(secretBytes);
            var expected = hmac.ComputeHash(signedContent);

            foreach (var part in svixSignature.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!part.StartsWith("v1,", StringComparison.Ordinal)) continue;
                try
                {
                    var provided = Convert.FromBase64String(part[3..]);
                    if (CryptographicOperations.FixedTimeEquals(expected, provided))
                        return true;
                }
                catch { /* ignore malformed candidate signature */ }
            }
            error = "SignatureMismatch";
            return false;
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> Receive(CancellationToken cancel)
        {
            var secret = _config["Resend:WebhookSecret"];
            string rawBody;
            using (var reader = new StreamReader(Request.Body, Encoding.UTF8))
                rawBody = await reader.ReadToEndAsync(cancel);

            var svixId = Request.Headers["svix-id"].ToString();
            var svixTs = Request.Headers["svix-timestamp"].ToString();
            var svixSig = Request.Headers["svix-signature"].ToString();

            if (!VerifySvixSignature(rawBody, svixId, svixTs, svixSig, secret, DateTimeOffset.UtcNow, out var err))
                return err == "WebhookNotConfigured"
                    ? StatusCode(503, new { message = "Webhook endpoint disabled." })
                    : Unauthorized(new { message = "Invalid webhook signature.", error = err });

            return await ProcessVerifiedEventAsync(rawBody, svixId, cancel);
        }

        [NonAction]
        public async Task<IActionResult> ProcessVerifiedEventAsync(string rawBody, string svixId, CancellationToken cancel)
        {
            var dedupeKey = $"resend-wh:{svixId}";
            if (_seen.TryGetValue(dedupeKey, out _))
                return Ok(new { duplicate = true });

            JsonDocument doc;
            try { doc = JsonDocument.Parse(rawBody); }
            catch { return BadRequest(new { message = "Invalid JSON payload." }); }

            using (doc)
            {
                var root = doc.RootElement;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                if (!root.TryGetProperty("data", out var data))
                    return Ok(new { ignored = true });

                string? email = null;
                var shouldSuppress = false;
                var source = "ignored";
                var expectedEnv = (_config["Marketing:AllowedEnvironment"] ?? "Production").Trim().ToLowerInvariant();
                var eventEnv = TryExtractEnvironmentTag(data);

                switch (type)
                {
                    case "email.bounced":
                    case "email.complained":
                        if (data.TryGetProperty("to", out var toArr) && toArr.ValueKind == JsonValueKind.Array && toArr.GetArrayLength() > 0)
                            email = toArr[0].GetString();

                        // Strict isolation: events explicitly tagged from another environment (e.g. staging/qa)
                        // MUST NEVER suppress production subscribers.
                        if (!string.IsNullOrWhiteSpace(eventEnv) && !string.Equals(eventEnv, expectedEnv, StringComparison.OrdinalIgnoreCase))
                        {
                            _seen.Set(dedupeKey, true, TimeSpan.FromHours(24));
                            return Ok(new
                            {
                                processed = false,
                                ignored = true,
                                reason = "NonProductionEvent",
                                eventType = type,
                                eventEnvironment = eventEnv
                            });
                        }

                        var broadcastId = data.TryGetProperty("broadcast_id", out var bcEl) ? bcEl.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(eventEnv))
                        {
                            source = "production_email";
                            shouldSuppress = true;
                        }
                        else if (!string.IsNullOrWhiteSpace(broadcastId)
                                 && await _context.NewsletterCampaigns.AsNoTracking()
                                     .AnyAsync(c => c.ProviderBroadcastId == broadcastId, cancel))
                        {
                            source = "production_broadcast";
                            shouldSuppress = true;
                        }
                        else
                        {
                            // Unresolved untagged event: DO NOT automatically deactivate a production subscriber.
                            // Persist sanitized metadata in existing ApiLogs (no email addresses, no secrets).
                            var nowUtc = DateTime.UtcNow;
                            var safeSvix = (svixId ?? string.Empty).Length > 80 ? svixId[..80] : (svixId ?? string.Empty);
                            _context.ApiLogs.Add(new ApiLog
                            {
                                RequestTime = nowUtc,
                                ResponseTime = nowUtc,
                                Duration = "0 ms",
                                Method = "WEBHOOK",
                                Path = "/api/webhooks/resend/unresolved",
                                StatusCode = 202,
                                ResponseBody = $"event={type};svix={safeSvix};reason=UnverifiedEnvironment;hasBroadcastId={!string.IsNullOrWhiteSpace(broadcastId)}"
                            });
                            await _context.SaveChangesAsync(cancel);
                            _seen.Set(dedupeKey, true, TimeSpan.FromHours(24));
                            return Ok(new
                            {
                                processed = false,
                                unresolved = true,
                                reason = "UnverifiedEnvironment",
                                eventType = type,
                                source = "unresolved_untagged"
                            });
                        }
                        break;

                    case "contact.updated":
                        email = data.TryGetProperty("email", out var em) ? em.GetString() : null;
                        // Global unsubscribe is honored regardless of tags. Never auto-reactivate opted-out contacts.
                        shouldSuppress = data.TryGetProperty("unsubscribed", out var unsub) && unsub.ValueKind == JsonValueKind.True;
                        source = shouldSuppress ? "global_unsubscribe" : "ignored_opt_in";
                        break;
                }

                var updatedRows = 0;
                if (shouldSuppress && !string.IsNullOrWhiteSpace(email))
                {
                    var normalized = email.Trim().ToLowerInvariant();
                    if (_context.Database.IsRelational())
                    {
                        // Atomic idempotent transition: concurrent or post-restart replays update 0 rows.
                        updatedRows = await _context.NewsletterSubscriptions
                            .Where(s => s.Email.ToLower() == normalized && s.IsActive)
                            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false), cancel);
                    }
                    else
                    {
                        var sub = await _context.NewsletterSubscriptions
                            .FirstOrDefaultAsync(s => s.Email.ToLower() == normalized, cancel);
                        if (sub != null && sub.IsActive)
                        {
                            sub.IsActive = false;
                            await _context.SaveChangesAsync(cancel);
                            updatedRows = 1;
                        }
                    }
                }

                // Only mark event as processed AFTER DB persistence succeeds so transient errors allow safe retry.
                _seen.Set(dedupeKey, true, TimeSpan.FromHours(24));
                return Ok(new { processed = shouldSuppress, updated = updatedRows > 0, eventType = type, source });
            }
        }

        private static string? TryExtractEnvironmentTag(JsonElement data)
        {
            if (!data.TryGetProperty("tags", out var tags)) return null;

            if (tags.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in tags.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object
                        && item.TryGetProperty("name", out var n)
                        && string.Equals(n.GetString(), "environment", StringComparison.OrdinalIgnoreCase)
                        && item.TryGetProperty("value", out var v))
                    {
                        var val = v.GetString()?.Trim().ToLowerInvariant();
                        return string.IsNullOrWhiteSpace(val) ? null : val;
                    }
                }
            }
            else if (tags.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in tags.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "environment", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = prop.Value.GetString()?.Trim().ToLowerInvariant();
                        return string.IsNullOrWhiteSpace(val) ? null : val;
                    }
                }
            }
            return null;
        }
    }
}

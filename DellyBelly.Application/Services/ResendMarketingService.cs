using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DellyBelly.Application.Interfaces;
using Microsoft.Extensions.Configuration;

namespace DellyBelly.Application.Services
{
    public sealed class ResendMarketingService : IResendMarketingClient
    {
        private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20) };
        private readonly HttpClient _http;
        private readonly IConfiguration _config;
        private readonly SemaphoreSlim _rateGate = new(1, 1);
        private DateTime _nextAllowedUtc = DateTime.MinValue;

        public ResendMarketingService(IConfiguration config, HttpClient? httpClient = null)
        {
            _config = config;
            _http = httpClient ?? Client;
        }

        private static bool Flag(IConfiguration config, string key) =>
            bool.TryParse(config[key], out var value) && value;

        public bool HasDedicatedApiKey => !string.IsNullOrWhiteSpace(ApiKey);
        public string SegmentId => _config["Marketing:SegmentId"]?.Trim() ?? string.Empty;
        public int MaxContacts => Math.Clamp(int.TryParse(_config["Marketing:MaxContacts"], out var mc) ? mc : 1000, 1, 1000);
        public int MaxRequestsPerSecond => Math.Clamp(int.TryParse(_config["Marketing:MaxRequestsPerSecond"], out var rps) ? rps : 5, 1, 8);

        // Strict isolation: NEVER fall back to transactional EmailSettings:AppPassword.
        private string ApiKey => _config["Marketing:ApiKey"]?.Trim() ?? string.Empty;

        public bool IsConfigured => HasDedicatedApiKey
            && !string.IsNullOrWhiteSpace(SegmentId)
            && EnvironmentAllowed();

        public bool IsEnabled => Flag(_config, "Marketing:Enabled") && IsConfigured;

        // Independent fail-closed controls (all default to false and require master Marketing:Enabled + config).
        public bool IsContactSyncEnabled => IsEnabled && Flag(_config, "Marketing:ContactSyncEnabled");
        public bool IsBroadcastEnabled => IsEnabled && Flag(_config, "Marketing:BroadcastEnabled");
        public bool IsScheduledDispatchEnabled => IsBroadcastEnabled && Flag(_config, "Marketing:ScheduledDispatchEnabled");

        private bool EnvironmentAllowed()
        {
            var env = _config["ASPNETCORE_ENVIRONMENT"] ?? _config["DOTNET_ENVIRONMENT"] ?? string.Empty;
            var allowed = _config["Marketing:AllowedEnvironment"] ?? "Production";
            return string.Equals(env, allowed, StringComparison.OrdinalIgnoreCase);
        }

        public async Task<MarketingResult> ValidateSegmentAsync(CancellationToken cancel)
        {
            if (!IsConfigured)
                return new MarketingResult(false, false, null, null, "MarketingNotConfigured", 0);
            return await SendAsync(HttpMethod.Get, $"/segments/{Uri.EscapeDataString(SegmentId)}", null, null, cancel);
        }

        private async Task PaceAsync(CancellationToken cancel)
        {
            // Keep at least 2 req/sec transactional headroom beneath Resend's 10 req/sec team limit.
            var maxMarketingRps = MaxRequestsPerSecond;
            var minGap = TimeSpan.FromMilliseconds(1000.0 / maxMarketingRps);
            await _rateGate.WaitAsync(cancel);
            try
            {
                var wait = _nextAllowedUtc - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, cancel);
                _nextAllowedUtc = DateTime.UtcNow + minGap;
            }
            finally { _rateGate.Release(); }
        }

        public async Task<MarketingResult> UpsertContactAsync(string email, bool unsubscribed, string idempotencyKey, CancellationToken cancel)
        {
            if (!IsContactSyncEnabled) return Disabled("ContactSyncDisabled");
            var normalized = email.Trim().ToLowerInvariant();
            if (unsubscribed)
            {
                // Update existing contact directly using current Contacts API (never auto-creates unsubscribed duplicates).
                return await SendAsync(
                    HttpMethod.Patch,
                    $"/contacts/{Uri.EscapeDataString(normalized)}",
                    new Dictionary<string, object> { ["unsubscribed"] = true },
                    null,
                    cancel);
            }

            // 1. Create or retrieve contact in global Contacts store (POST /contacts).
            var created = await SendAsync(
                HttpMethod.Post,
                "/contacts",
                new Dictionary<string, object> { ["email"] = normalized, ["unsubscribed"] = false },
                idempotencyKey,
                cancel);
            if (!created.Success || string.IsNullOrWhiteSpace(created.ProviderId))
                return created;

            // 2. Link contact to dedicated segment (POST /contacts/{id}/segments/{segment_id}).
            var linked = await SendAsync(
                HttpMethod.Post,
                $"/contacts/{Uri.EscapeDataString(created.ProviderId)}/segments/{Uri.EscapeDataString(SegmentId)}",
                new { },
                null,
                cancel);
            return linked.Success
                ? new MarketingResult(true, false, created.ProviderId, linked.ProviderStatus, null, linked.HttpStatus)
                : linked;
        }

        // Note: Broadcast API does not guarantee Idempotency-Key deduplication on all plans;
        // atomic SQL campaign claiming + persisted ProviderBroadcastId prevent duplicate sends.
        public async Task<MarketingResult> CreateBroadcastAsync(BroadcastScheduleRequest req, CancellationToken cancel)
        {
            if (!IsBroadcastEnabled) return Disabled("BroadcastDisabled");
            if (req.ScheduledAtUtc.HasValue && !IsScheduledDispatchEnabled)
                return Disabled("ScheduledDispatchDisabled");
            var html = EnsureUnsubscribeTag(req.HtmlBody);
            var payload = new Dictionary<string, object>
            {
                ["from"] = $"Delly Belly Bakery <{req.FromEmail}>",
                ["subject"] = req.Subject,
                ["html"] = html,
                ["segment_id"] = req.SegmentId
            };
            if (req.ScheduledAtUtc.HasValue)
                payload["scheduled_at"] = req.ScheduledAtUtc.Value.ToUniversalTime().ToString("O");
            return await SendAsync(HttpMethod.Post, "/broadcasts", payload, req.IdempotencyKey, cancel);
        }

        public async Task<MarketingResult> SendBroadcastAsync(string broadcastId, string idempotencyKey, CancellationToken cancel)
        {
            if (!IsBroadcastEnabled) return Disabled("BroadcastDisabled");
            return await SendAsync(HttpMethod.Post, $"/broadcasts/{Uri.EscapeDataString(broadcastId)}/send", new { }, idempotencyKey, cancel);
        }

        public async Task<MarketingResult> CancelBroadcastAsync(string broadcastId, CancellationToken cancel)
        {
            if (!IsConfigured) return Disabled("MarketingNotConfigured");
            return await SendAsync(HttpMethod.Post, $"/broadcasts/{Uri.EscapeDataString(broadcastId)}/cancel", new { }, null, cancel);
        }

        public async Task<MarketingResult> GetBroadcastAsync(string broadcastId, CancellationToken cancel)
        {
            if (!IsConfigured) return Disabled("MarketingNotConfigured");
            return await SendAsync(HttpMethod.Get, $"/broadcasts/{Uri.EscapeDataString(broadcastId)}", null, null, cancel);
        }

        public static string EnsureUnsubscribeTag(string html)
        {
            if (html.Contains("{{{RESEND_UNSUBSCRIBE_URL}}}", StringComparison.Ordinal))
                return html;
            return html + "<hr style=\"border:none;border-top:1px solid #eee;margin:24px 0\"/>"
                + "<p style=\"font-size:12px;color:#777;text-align:center\">"
                + "Don't want these updates? <a href=\"{{{RESEND_UNSUBSCRIBE_URL}}}\">Unsubscribe</a>.</p>";
        }

        private async Task<MarketingResult> SendAsync(HttpMethod method, string path, object? body, string? idempotencyKey, CancellationToken cancel)
        {
            await PaceAsync(cancel);
            using var req = new HttpRequestMessage(method, "https://api.resend.com" + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
            if (!string.IsNullOrWhiteSpace(idempotencyKey))
                req.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
            if (body != null)
                req.Content = JsonContent.Create(body);

            try
            {
                using var resp = await _http.SendAsync(req, cancel);
                var status = (int)resp.StatusCode;
                string? id = null;
                string? providerStatus = null;
                if (resp.IsSuccessStatusCode)
                {
                    try
                    {
                        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(cancel), cancellationToken: cancel);
                        if (doc.RootElement.TryGetProperty("id", out var idEl)) id = idEl.GetString();
                        if (doc.RootElement.TryGetProperty("status", out var stEl)) providerStatus = stEl.GetString();
                        else if (doc.RootElement.TryGetProperty("name", out var nameEl)) providerStatus = nameEl.GetString();
                    }
                    catch { /* Do not treat unparseable success body as failure. */ }
                    return new MarketingResult(true, false, id, providerStatus, null, status);
                }
                var category = status == 429 ? "RateLimited"
                    : status >= 500 ? "ProviderServerError"
                    : status is 401 or 403 ? "Unauthorized"
                    : status == 404 ? "NotFound"
                    : "ClientRejected";
                return new MarketingResult(false, status >= 500, null, null, category, status);
            }
            catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
            {
                return new MarketingResult(false, true, null, null, "Timeout", 0);
            }
            catch (HttpRequestException)
            {
                return new MarketingResult(false, true, null, null, "NetworkError", 0);
            }
        }

        private static MarketingResult Disabled(string reason = "MarketingDisabled") => new(false, false, null, null, reason, 0);
    }
}

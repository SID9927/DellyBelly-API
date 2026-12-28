using DellyBelly.Application.Interfaces;
using DellyBelly.Infrastructure.Data;
using DellyBelly.Domain.Entities;
using DellyBelly.Shared.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text.Json;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;

namespace DellyBelly.Application.Services
{
    /**
     * GmailEmailService
     * ─────────────────────────────────────────────────────────────────────────────
     * Universal Email Engine for Delly Belly.
     * Uses Standard Gmail SMTP with SSL (Safe for Production).
     * Now features Global Quota Tracking sync'd via Database.
     * ─────────────────────────────────────────────────────────────────────────────
     */
    public class GmailEmailService : IEmailService
    {
        private static readonly HttpClient ResendHttpClient = new()
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        private readonly IConfiguration _config;
        private readonly ApplicationDbContext _context;

        public GmailEmailService(IConfiguration config, ApplicationDbContext context)
        {
            _config = config;
            _context = context;
        }

        public async Task<bool> SendEmailAsync(string toEmail, string subject, string body, string purpose, bool isHtml = true)
        {
            bool isSuccess = false;
            try
            {
                var fromEmail = _config["EmailSettings:FromEmail"];
                if (string.IsNullOrWhiteSpace(fromEmail))
                {
                    Console.Error.WriteLine("Email operation failed.");
                    return false;
                }

                var host = _config["EmailSettings:Host"] ?? string.Empty;
                var apiKey = _config["EmailSettings:AppPassword"] ?? string.Empty;

                if (host.Contains("resend", StringComparison.OrdinalIgnoreCase)
                    || apiKey.StartsWith("re_", StringComparison.Ordinal))
                {
                    var envTag = NormalizeEnvironmentTag(
                        _config["EmailSettings:EnvironmentTag"]
                        ?? _config["ASPNETCORE_ENVIRONMENT"]
                        ?? _config["DOTNET_ENVIRONMENT"]);
                    isSuccess = await SendViaResendApiAsync(fromEmail, apiKey, toEmail, subject, body, isHtml, envTag);
                    return isSuccess;
                }

                using var client = GetSmtpClient();
                using var mailMessage = new MailMessage
                {
                    From = new MailAddress(fromEmail, "Delly Belly Bakery"),
                    Subject = subject,
                    Body = body,
                    IsBodyHtml = isHtml
                };
                mailMessage.To.Add(toEmail);

                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await client.SendMailAsync(mailMessage, budget.Token);
                isSuccess = true;
                return true;
            }
            catch (Exception)
            {
                Console.Error.WriteLine("Email operation failed.");
                return false;
            }
            finally
            {
                if (!isSuccess) Console.Error.WriteLine("Email was not accepted. Check provider availability and configuration.");
                // Always log the attempt to history
                await LogEmailAsync(toEmail, subject, purpose, isSuccess);
            }
        }

        public static string NormalizeEnvironmentTag(string? rawEnvironment)
        {
            if (string.IsNullOrWhiteSpace(rawEnvironment)) return "unknown";
            var chars = rawEnvironment.Trim().ToLowerInvariant()
                .Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_')
                .ToArray();
            var normalized = new string(chars);
            return normalized.Length > 64 ? normalized[..64] : normalized;
        }

        public static Dictionary<string, object> BuildResendEmailPayload(
            string fromEmail,
            string toEmail,
            string subject,
            string body,
            bool isHtml,
            string environmentTag) => new()
        {
            ["from"] = $"Delly Belly Bakery <{fromEmail}>",
            ["to"] = new[] { toEmail },
            ["subject"] = subject,
            [isHtml ? "html" : "text"] = body,
            ["tags"] = new[]
            {
                new Dictionary<string, string>
                {
                    ["name"] = "environment",
                    ["value"] = NormalizeEnvironmentTag(environmentTag)
                }
            }
        };

        private static async Task<bool> SendViaResendApiAsync(
            string fromEmail,
            string apiKey,
            string toEmail,
            string subject,
            string body,
            bool isHtml,
            string environmentTag)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            var payload = BuildResendEmailPayload(fromEmail, toEmail, subject, body, isHtml, environmentTag);
            request.Content = JsonContent.Create(payload);

            using var response = await ResendHttpClient.SendAsync(request);
            if (response.IsSuccessStatusCode)
            {
                try
                {
                    using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
                    if (doc.RootElement.TryGetProperty("id", out var idProp))
                        Console.Error.WriteLine($"Email accepted status={(int)response.StatusCode} providerId={idProp.GetString()}");
                }
                catch { /* Keep acceptance intact if body cannot be parsed. */ }
                return true;
            }

            var status = (int)response.StatusCode;
            Console.Error.WriteLine(status == 429
                ? "Email rate limited by provider (HTTP 429)."
                : $"Email rejected by provider (HTTP {status}).");
            return false;
        }

        public Task<int> SendBroadcastAsync(IEnumerable<string> toEmails, string subject, string body, string purpose)
        {
            // Never fall back to transactional /emails for newsletter broadcasts.
            throw new NotSupportedException("Bulk broadcasts must use the Resend Broadcasts API via newsletter campaigns.");
        }

        public async Task LogEmailAsync(string recipient, string subject, string purpose, bool success)
        {
            try 
            {
                var log = new EmailLog 
                { 
                    Recipient = recipient, 
                    Subject = subject, 
                    Purpose = purpose, 
                    SentAt = DateTimeHelper.GetIndianTime(), // Using Indian time helper
                    IsSuccess = success
                };
                _context.EmailLogs.Add(log);
                try { await _context.SaveChangesAsync(); }
                finally { _context.Entry(log).State = EntityState.Detached; }
            }
            catch (Exception)
            {
                Console.Error.WriteLine("Email operation failed.");
            }
        }

        public async Task<EmailQuotaStatus> GetQuotaStatusAsync()
        {
            var dailyLimit = int.TryParse(_config["Email:DailyLimit"], out var d) ? Math.Max(0, d) : 100;
            var monthlyLimit = int.TryParse(_config["Email:MonthlyLimit"], out var m) ? Math.Max(0, m) : 3000;
            try
            {
                var nowIst = DateTimeHelper.GetIndianTime();
                var today = nowIst.Date;
                var monthStart = new DateTime(nowIst.Year, nowIst.Month, 1);

                var sentToday = await _context.EmailLogs
                    .AsNoTracking()
                    .Where(l => l.SentAt >= today && l.IsSuccess)
                    .CountAsync();
                var sentThisMonth = await _context.EmailLogs
                    .AsNoTracking()
                    .Where(l => l.SentAt >= monthStart && l.IsSuccess)
                    .CountAsync();

                return new EmailQuotaStatus(
                    Provider: "Resend",
                    IsAvailable: true,
                    ConfiguredDailyLimit: dailyLimit,
                    ConfiguredMonthlyLimit: monthlyLimit,
                    SentToday: sentToday,
                    SentThisMonth: sentThisMonth,
                    RemainingDaily: Math.Max(0, dailyLimit - sentToday),
                    RemainingMonthly: Math.Max(0, monthlyLimit - sentThisMonth),
                    Note: "Calculated from recorded successful sends in EmailLogs against configured Resend Free limits.");
            }
            catch
            {
                // Fail closed: never invent remaining quota when tracking data is unavailable.
                return new EmailQuotaStatus(
                    Provider: "Resend",
                    IsAvailable: false,
                    ConfiguredDailyLimit: dailyLimit,
                    ConfiguredMonthlyLimit: monthlyLimit,
                    SentToday: null,
                    SentThisMonth: null,
                    RemainingDaily: null,
                    RemainingMonthly: null,
                    Note: "Usage unavailable because EmailLogs could not be queried.");
            }
        }

        public async Task<int> GetRemainingQuotaAsync()
        {
            var status = await GetQuotaStatusAsync();
            return status.RemainingDaily ?? -1;
        }

        private SmtpClient GetSmtpClient()
        {
            var host = _config["EmailSettings:Host"] ?? "smtp-relay.brevo.com";
            var portString = _config["EmailSettings:Port"] ?? "587";
            var port = int.TryParse(portString, out int p) ? p : 587;

            // Brevo SMTP uses your Brevo account email as login, NOT the From address
            var smtpUsername = _config["EmailSettings:SmtpUsername"] 
                               ?? _config["EmailSettings:FromEmail"];

            return new SmtpClient
            {
                Host = host,
                Port = port,
                EnableSsl = true,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                UseDefaultCredentials = false,
                Credentials = new NetworkCredential(
                    smtpUsername,
                    _config["EmailSettings:AppPassword"]
                )
            };
        }
    }
}

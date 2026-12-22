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
                    isSuccess = await SendViaResendApiAsync(fromEmail, apiKey, toEmail, subject, body, isHtml);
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

        private static async Task<bool> SendViaResendApiAsync(
            string fromEmail,
            string apiKey,
            string toEmail,
            string subject,
            string body,
            bool isHtml)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            var payload = new Dictionary<string, object>
            {
                ["from"] = $"Delly Belly Bakery <{fromEmail}>",
                ["to"] = new[] { toEmail },
                ["subject"] = subject,
                [isHtml ? "html" : "text"] = body
            };
            request.Content = JsonContent.Create(payload);

            using var response = await ResendHttpClient.SendAsync(request);
            if (response.IsSuccessStatusCode)
                return true;

            Console.Error.WriteLine("Email operation failed.");
            return false;
        }

        public async Task<int> SendBroadcastAsync(IEnumerable<string> toEmails, string subject, string body, string purpose)
        {
            int successCount = 0;
            foreach (var email in toEmails.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var success = await SendEmailAsync(email, subject, body, purpose);
                if (success) successCount++;
                await Task.Delay(100); 
            }
            return successCount;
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

        public async Task<int> GetRemainingQuotaAsync()
        {
            try
            {
                var today = DateTimeHelper.GetIndianTime().Date;
                var sentTodayCount = await _context.EmailLogs
                    .Where(l => l.SentAt >= today && l.IsSuccess)
                    .CountAsync();

                return Math.Max(0, 10000 - sentTodayCount); // Max quota depends on provider now
            }
            catch
            {
                return 10000;
            }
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

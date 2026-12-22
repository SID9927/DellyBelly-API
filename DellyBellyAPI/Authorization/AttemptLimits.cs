using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;

namespace DellyBelly.API.Authorization;

// Bounded, process-local sliding windows. Only accepted reservations count.
// A denied request never extends a cooldown or changes the account.
public sealed class AttemptLimits(IConfiguration configuration)
{
    private readonly Dictionary<string, List<long>> windows = new();
    private readonly TimeSpan period = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("Limits:Minutes", 15), 1, 60));
    private static readonly Lazy<string> Dummy = new(() => BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString()));

    public bool PasswordMatches(string supplied, string? hash)
    {
        var missing = string.IsNullOrEmpty(hash);
        return BCrypt.Net.BCrypt.Verify(supplied, missing ? Dummy.Value : hash) && !missing;
    }

    public bool Take(string policy, string identity, int fallback, out int wait)
    {
        var cap = Math.Clamp(configuration.GetValue("Limits:" + policy, fallback), 1, 1000);
        var key = Key(policy, identity);
        lock (windows)
        {
            long now = Environment.TickCount64;
            long cutoff = now - (long)period.TotalMilliseconds;
            wait = 60;
            if (!windows.TryGetValue(key, out var hits))
            {
                if (windows.Count >= 8192)
                {
                    foreach (var pair in windows.Where(x => x.Value[^1] <= cutoff).ToArray())
                        windows.Remove(pair.Key);
                    if (windows.Count >= 8192) return false;
                }
                windows.Add(key, hits = []);
            }
            hits.RemoveAll(t => t <= cutoff);
            if (hits.Count >= cap)
            {
                wait = Math.Max(1, (int)Math.Ceiling((hits[0] - cutoff) / 1000d));
                return false;
            }
            hits.Add(now);
            return true;
        }
    }

    public void Clear(string policy, string identity)
    {
        lock (windows) windows.Remove(Key(policy, identity));
    }

    private static string Key(string policy, string identity) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(policy + ":" + identity.Trim().ToUpperInvariant())));

    public static ObjectResult Reject(HttpContext context, int wait)
    {
        context.Response.Headers.RetryAfter = wait.ToString();
        return new ObjectResult(new { message = "Too many attempts. Please try again later." }) { StatusCode = 429 };
    }

    public static string Client(HttpContext context) =>
        context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown";
}

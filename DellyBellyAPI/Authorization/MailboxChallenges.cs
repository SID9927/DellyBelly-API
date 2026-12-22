using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DellyBelly.API.Authorization;

// Use a private persistent volume with exclusive file locks shared by every API instance.
public sealed class MailboxChallenges(IConfiguration config)
{
    private sealed record Code(string Value, DateTime Expires, int Attempts);
    private readonly Lazy<(string Root, IDataProtectionProvider Provider)> storage = new(() =>
    {
        var root = config["Mailbox:Directory"] ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DellyBelly", "Mailbox");
        if (!Path.IsPathFullyQualified(root)) throw new InvalidOperationException("Absolute mailbox directory required.");
        return (root, DataProtectionProvider.Create(Directory.CreateDirectory(Path.Combine(root, "keys")),
            options => options.SetApplicationName("DellyBelly.Mailbox")));
    });

    public bool Process(GoogleIdentity identity, string value, bool issue)
    {
        var (root, provider) = storage.Value;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new[] { identity.Subject, identity.Email }))));
        var protector = provider.CreateProtector("GoogleMailbox.v1", key);
        var path = Path.Combine(root, key + ".challenge");
        if (!issue && !File.Exists(path)) return false;
        if (issue && Random.Shared.Next(32) == 0)
        {
            foreach (var old in Directory.EnumerateFiles(root, "*.challenge"))
            {
                try
                {
                    using var expired = new FileStream(old, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete);
                    if (File.GetLastWriteTimeUtc(expired.SafeFileHandle) < DateTime.UtcNow.AddHours(-1))
                        File.Delete(old);
                }
                catch (IOException) { /* Busy or already removed. */ }
            }
        }
        using var file = new FileStream(path, issue ? FileMode.OpenOrCreate : FileMode.Open,
            FileAccess.ReadWrite, FileShare.None);
        void Write(Code? code)
        {
            file.Position = 0;
            file.SetLength(0);
            if (code != null) file.Write(protector.Protect(JsonSerializer.SerializeToUtf8Bytes(code)));
            file.Flush(true);
        }
        if (issue)
        {
            Write(new(value, DateTime.UtcNow.AddMinutes(10), Math.Clamp(config.GetValue("Limits:Verify", 5), 1, 5)));
            return true;
        }
        if (file.Length is 0 or > 4096) return false;
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        Code? pending;
        try { pending = JsonSerializer.Deserialize<Code>(protector.Unprotect(bytes)); }
        catch (CryptographicException) { return false; }
        if (pending == null || pending.Expires <= DateTime.UtcNow) { Write(null); return false; }
        var valid = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(pending.Value), Encoding.UTF8.GetBytes(value));
        Write(valid || pending.Attempts <= 1 ? null : pending with { Attempts = pending.Attempts - 1 });
        return valid;
    }
}

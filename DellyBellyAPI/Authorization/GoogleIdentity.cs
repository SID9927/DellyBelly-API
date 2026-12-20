using Google.Apis.Auth;

namespace DellyBelly.API.Authorization;

public record GoogleIdentity(string Subject, string Email, string First, string Last, bool OwnsMailbox);

public interface IGoogleIdentity
{
    Task<GoogleIdentity?> Verify(string credential);
}

public sealed class GoogleIdentityVerifier(IConfiguration config) : IGoogleIdentity
{
    public async Task<GoogleIdentity?> Verify(string credential)
    {
        var client = config["GoogleSettings:ClientId"];
        if (string.IsNullOrWhiteSpace(client) || string.IsNullOrWhiteSpace(credential)) return null;
        try
        {
            var proof = await GoogleJsonWebSignature.ValidateAsync(credential,
                new GoogleJsonWebSignature.ValidationSettings { Audience = new[] { client } });
            if (!proof.EmailVerified || string.IsNullOrWhiteSpace(proof.Email) ||
                string.IsNullOrWhiteSpace(proof.Subject)) return null;
            var email = proof.Email.Trim().ToLowerInvariant();
            return new(proof.Subject, email, proof.GivenName ?? proof.Name ?? "", proof.FamilyName ?? "",
                email.EndsWith("@gmail.com", StringComparison.Ordinal) || !string.IsNullOrEmpty(proof.HostedDomain));
        }
        catch (InvalidJwtException) { return null; }
    }
}

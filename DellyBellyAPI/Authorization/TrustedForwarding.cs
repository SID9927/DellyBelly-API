namespace DellyBelly.API.Authorization;

public static class TrustedForwarding
{
    public static void Apply(IApplicationBuilder app, string? trustedProxy)
    {
        if (!string.IsNullOrWhiteSpace(trustedProxy))
        {
            var forwarding = new ForwardedHeadersOptions
            {
                ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor,
                ForwardLimit = 1
            };
            forwarding.KnownIPNetworks.Clear();
            forwarding.KnownProxies.Clear();
            forwarding.KnownProxies.Add(System.Net.IPAddress.Parse(trustedProxy));
            app.UseForwardedHeaders(forwarding);
        }
    }
}

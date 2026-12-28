using Microsoft.AspNetCore.Cors.Infrastructure;

public static class BrowserCors
{
    public const string Policy = "BrowserClients";

    public static CorsPolicy ForEnvironment(string environment)
    {
        string[] origins = environment.ToLowerInvariant() switch
        {
            "development" => ["http://localhost:5173", "http://127.0.0.1:5173",
                              "http://localhost:4173", "http://127.0.0.1:4173"],
            "staging" => ["https://delly-belly-qa.pages.dev", "https://delly-belly.netlify.app"],
            "production" => ["https://www.dellybelly.in"],
            _ => []
        };

        // Customer and CMS clients send explicit bearer tokens, never cross-site cookies.
        return new CorsPolicyBuilder()
            .WithOrigins(origins)
            .WithMethods("GET", "HEAD", "POST", "PUT", "PATCH", "DELETE")
            .WithHeaders("Authorization", "Content-Type", "If-None-Match", "X-Tunnel-Skip-Anti-Phishing-Page")
            .Build();
    }

    public static void UseBrowserCors(this WebApplication app)
    {
        // Keep shared caches from reusing an origin-specific response for other callers.
        app.Use((context, next) =>
        {
            context.Response.Headers.Append("Vary", "Origin");
            return next(context);
        });
        app.UseCors(Policy);
    }
}

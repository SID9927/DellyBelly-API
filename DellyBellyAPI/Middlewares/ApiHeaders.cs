namespace DellyBelly.API.Middlewares;

public sealed class ApiHeaders(RequestDelegate next)
{
    public Task Invoke(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers.TryAdd("X-Content-Type-Options", "nosniff");
                headers.TryAdd("X-Frame-Options", "DENY");
                headers.TryAdd("Content-Security-Policy", "default-src 'none'; frame-ancestors 'none'; base-uri 'none'");
                headers.TryAdd("Referrer-Policy", "no-referrer");
                if (context.Request.IsHttps)
                    headers.TryAdd("Strict-Transport-Security", "max-age=86400");
                return Task.CompletedTask;
            });
        }
        return next(context);
    }
}

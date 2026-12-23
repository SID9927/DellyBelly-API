using Microsoft.Extensions.Caching.Memory;

// Only cache small public bodies after current visibility and version have been checked.
public sealed class PhotoCache : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 4 * 1024 * 1024 });

    public async Task<byte[]?> Read(string version, Func<Task<byte[]?>> fetch)
    {
        if (cache.TryGetValue(version, out byte[]? hit)) return hit;
        var body = await fetch();
        if (body is { Length: > 0 and <= 524288 })
            cache.Set(version, body, new MemoryCacheEntryOptions()
                .SetSize(body.Length + 256).SetAbsoluteExpiration(TimeSpan.FromMinutes(3)));
        return body;
    }

    public void Dispose() => cache.Dispose();
}

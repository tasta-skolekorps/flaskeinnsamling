using Microsoft.Extensions.Caching.Memory;

namespace Flaskeinnsamling.Api.Rodeark;

/// <summary>Web Mercator map tiles (256 px PNG), greyscale or colour. Returns null when a tile can't be loaded.</summary>
public interface ITileSource
{
    Task<byte[]?> GetTileAsync(int z, int x, int y, bool color, CancellationToken ct);
}

/// <summary>No tiles: maps get a plain background. Used when Rodeark:Tiles is "off" (tests).</summary>
public sealed class BlankTileSource : ITileSource
{
    public Task<byte[]?> GetTileAsync(int z, int x, int y, bool color, CancellationToken ct) => Task.FromResult<byte[]?>(null);
}

/// <summary>
/// Kartverket tiles: topograatone (greyscale) or topo (colour). The tile server resets connections
/// under load, so requests run with limited concurrency, retries and a timeout, and tiles are cached in memory.
/// </summary>
public sealed class KartverketTileSource(IHttpClientFactory httpFactory, ILogger<KartverketTileSource> logger) : ITileSource, IDisposable
{
    public const string HttpClientName = "kartverket";
    public const string UrlTemplate = "https://cache.kartverket.no/v1/wmts/1.0.0/{0}/default/webmercator/{1}/{2}/{3}.png";
    public const int MaxZoom = 18;

    // On top of the standard resilience handler's own retries (ServiceDefaults).
    private const int Attempts = 2;
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _gate = new(4);
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 64 * 1024 * 1024 });

    public async Task<byte[]?> GetTileAsync(int z, int x, int y, bool color, CancellationToken ct)
    {
        // The URL is also the cache key, and it includes the layer, so greyscale and colour tiles never mix.
        var url = string.Format(System.Globalization.CultureInfo.InvariantCulture, UrlTemplate, color ? "topo" : "topograatone", z, y, x);
        if (_cache.TryGetValue(url, out byte[]? cached)) return cached;

        await _gate.WaitAsync(ct);
        try
        {
            for (var attempt = 1; attempt <= Attempts; attempt++)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(AttemptTimeout);
                    using var response = await httpFactory.CreateClient(HttpClientName).GetAsync(url, timeout.Token);
                    if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
                    response.EnsureSuccessStatusCode();
                    var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token);
                    _cache.Set(url, bytes, new MemoryCacheEntryOptions { Size = bytes.Length, SlidingExpiration = TimeSpan.FromDays(1) });
                    return bytes;
                }
                // Also covers the standard resilience handler giving up (retries exhausted, open circuit).
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    if (attempt == Attempts)
                    {
                        logger.LogWarning(e, "Tile {Z}/{X}/{Y} failed after {Attempts} attempts", z, x, y, Attempts);
                        return null;
                    }
                    await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), ct);
                }
            }
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _gate.Dispose();
        _cache.Dispose();
    }
}

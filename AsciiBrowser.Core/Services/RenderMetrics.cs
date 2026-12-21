namespace AsciiBrowser.Core.Services;

/// <summary>Counters for navigation time, DOM extraction, image conversion, frame composition, frame size and cache hits.</summary>
public sealed class RenderMetrics
{
    private readonly object _lock = new();
    private long _navigations, _frames, _frameBytes, _cacheHits, _cacheMisses;
    private double _navMs, _extractMs, _artMs, _composeMs;

    public void AddNavigation(double ms)
    {
        lock (_lock) { _navigations++; _navMs += ms; }
    }

    public void AddFrame(double extractMs, double artMs, double composeMs)
    {
        lock (_lock) { _frames++; _extractMs += extractMs; _artMs += artMs; _composeMs += composeMs; }
    }

    public void AddFrameBytes(long bytes)
    {
        lock (_lock) { _frameBytes += bytes; }
    }

    public void AddCache(bool hit)
    {
        lock (_lock) { if (hit) _cacheHits++; else _cacheMisses++; }
    }

    public object Snapshot(int activeSessions)
    {
        lock (_lock)
        {
            double frames = Math.Max(1, _frames);
            double lookups = _cacheHits + _cacheMisses;
            return new
            {
                activeSessions,
                frames = _frames,
                navigations = _navigations,
                avgNavMs = Math.Round(_navMs / Math.Max(1, _navigations), 1),
                avgExtractMs = Math.Round(_extractMs / frames, 1),
                avgArtMs = Math.Round(_artMs / frames, 1),
                avgComposeMs = Math.Round(_composeMs / frames, 1),
                avgFrameBytes = Math.Round(_frameBytes / frames),
                cacheHitRate = lookups > 0 ? Math.Round(_cacheHits / lookups, 3) : (double?)null,
            };
        }
    }
}

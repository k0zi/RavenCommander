using System.Diagnostics;

namespace RavenCommander.Core.Operations;

/// <summary>
/// F03: a token bucket shared by every running copy. The limit can change at any time; 0 means unlimited.
/// A transfer takes its bytes first and then waits until the bucket is back to zero, so the average
/// rate stays at the limit and at most one second of burst builds up while idle.
/// </summary>
[Requirement("F03")]
public sealed class TransferRateLimiter
{
    private readonly Lock _gate = new();
    private long _rate;
    private double _available;
    private long _last = Stopwatch.GetTimestamp();

    /// <summary>Bytes per second; 0 (or less) removes the limit.</summary>
    public long BytesPerSecond
    {
        get => Volatile.Read(ref _rate);
        set
        {
            lock (_gate)
            {
                _rate = Math.Max(0, value);
                _available = 0;
                _last = Stopwatch.GetTimestamp();
            }
        }
    }

    /// <summary>Read size for one step: about a tenth of a second of data, so progress and pausing stay responsive.</summary>
    public int ChunkSize(int max)
    {
        var rate = BytesPerSecond;
        return rate <= 0 ? max : (int)Math.Clamp(rate / 10, 4096, max);
    }

    public async ValueTask WaitAsync(long bytes, CancellationToken cancellationToken)
    {
        TimeSpan delay;
        lock (_gate)
        {
            if (_rate <= 0)
                return;
            var now = Stopwatch.GetTimestamp();
            _available = Math.Min(_rate, _available + (now - _last) * (double)_rate / Stopwatch.Frequency);
            _last = now;
            _available -= bytes;
            if (_available >= 0)
                return;
            delay = TimeSpan.FromSeconds(-_available / _rate);
        }
        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
    }
}

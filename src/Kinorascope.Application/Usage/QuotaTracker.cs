using Kinorascope.Domain.Usage;

namespace Kinorascope.Application.Usage;

/// <summary>
/// Holds the most recent quota snapshot in memory for the always-visible quota widget and the Quota Guard.
/// Thread-safe singleton; persisted snapshots are written by <see cref="UsageRecorder"/>.
/// </summary>
public sealed class QuotaTracker
{
    private readonly Lock _gate = new();
    private QuotaSnapshot? _latest;

    /// <summary>Raised whenever a newer snapshot arrives.</summary>
    public event EventHandler<QuotaSnapshot>? Changed;

    /// <summary>Gets the latest snapshot, if any.</summary>
    public QuotaSnapshot? Latest
    {
        get
        {
            lock (_gate)
            {
                return _latest;
            }
        }
    }

    /// <summary>Records a snapshot when it is newer than the current one.</summary>
    /// <param name="snapshot">The snapshot.</param>
    public void Record(QuotaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            if (_latest is not null && _latest.CapturedAtUtc > snapshot.CapturedAtUtc)
            {
                return;
            }

            _latest = snapshot;
        }

        Changed?.Invoke(this, snapshot);
    }
}

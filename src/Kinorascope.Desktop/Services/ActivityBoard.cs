namespace Kinorascope.Desktop.Services;

/// <summary>A long piece of work started from a page or in the background, as the notification-area panel names it.</summary>
public enum ActivityKind
{
    /// <summary><em>Sync libraries</em>.</summary>
    LibrarySync = 0,

    /// <summary>The scan of one library.</summary>
    LibraryScan = 1,

    /// <summary>The file health check.</summary>
    HealthCheck = 2,

    /// <summary>The film series check on TMDB.</summary>
    FilmSeriesCheck = 3,

    /// <summary>The series completeness check on TMDB.</summary>
    CompletenessCheck = 4,

    /// <summary>The analysis of films picked in the catalogue (frames, technical score, Claude's verdict).</summary>
    CatalogAnalysis = 5,

    /// <summary>A helper tool downloaded from Settings → Media tools.</summary>
    ToolDownload = 6,

    /// <summary>TMDB data refreshed in the background before it gets too old.</summary>
    TmdbRefresh = 7,
}

/// <summary>What one running activity reports.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Subject">What it works on (a library, a film), when known.</param>
/// <param name="Detail">The page's own progress line, when known.</param>
/// <param name="Share">Progress 0–1, when known.</param>
/// <param name="UsesClaude">Whether it asks Claude (the panel then shows the quota).</param>
/// <param name="StartedUtc">When it started.</param>
public sealed record ActivitySnapshot(ActivityKind Kind, string? Subject, string? Detail, double? Share, bool UsesClaude, DateTime StartedUtc);

/// <summary>
/// The work running in the app that has no runner of its own — a sync, a check, a catalogue analysis, a download: each page reports
/// its activity here while it runs, and the notification-area panel shows what is running now. Thread-safe.
/// </summary>
public sealed class ActivityBoard
{
    private readonly Lock _gate = new();
    private readonly List<Activity> _running = [];

    /// <summary>Gets what runs now, oldest first.</summary>
    public IReadOnlyList<ActivitySnapshot> Current
    {
        get
        {
            lock (_gate)
            {
                return [.. _running.Select(activity => activity.Snapshot)];
            }
        }
    }

    /// <summary>Starts an activity; disposing it ends it.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="subject">What it works on, when known.</param>
    /// <param name="usesClaude">Whether it asks Claude.</param>
    /// <returns>The activity, to report its progress and to end it.</returns>
    public Activity Begin(ActivityKind kind, string? subject = null, bool usesClaude = false)
    {
        var activity = new Activity(this, new ActivitySnapshot(kind, subject, null, null, usesClaude, DateTime.UtcNow));
        lock (_gate)
        {
            _running.Add(activity);
        }

        return activity;
    }

    private void End(Activity activity)
    {
        lock (_gate)
        {
            _running.Remove(activity);
        }
    }

    /// <summary>One running activity.</summary>
    public sealed class Activity : IDisposable
    {
        private readonly ActivityBoard _board;
        private ActivitySnapshot _snapshot;

        internal Activity(ActivityBoard board, ActivitySnapshot snapshot)
        {
            _board = board;
            _snapshot = snapshot;
        }

        internal ActivitySnapshot Snapshot
        {
            get
            {
                lock (_board._gate)
                {
                    return _snapshot;
                }
            }
        }

        /// <summary>Reports the progress.</summary>
        /// <param name="detail">The progress line (the page's own text).</param>
        /// <param name="share">Progress 0–1, when known.</param>
        /// <param name="subject">What it works on now, when it changed.</param>
        public void Report(string? detail, double? share = null, string? subject = null)
        {
            lock (_board._gate)
            {
                _snapshot = _snapshot with
                {
                    Detail = detail,
                    Share = share is { } value && double.IsFinite(value) ? Math.Clamp(value, 0, 1) : null,
                    Subject = subject ?? _snapshot.Subject,
                };
            }
        }

        /// <inheritdoc />
        public void Dispose() => _board.End(this);
    }
}

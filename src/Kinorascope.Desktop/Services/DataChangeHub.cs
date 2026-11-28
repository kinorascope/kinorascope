using System.Windows.Threading;
using Kinorascope.Application.Jobs;
using Kinorascope.Domain.Common;
using Kinorascope.Domain.Jobs;

namespace Kinorascope.Desktop.Services;

/// <summary>
/// Tells the pages that the catalogue's data changed: a sync,
/// a check of the files, the films or the series, a removal, an extension change, the end of an analysis job. The shell reloads the
/// page on screen (a second later, once for a burst of changes) and marks the others to reload when they are opened. Raised on the UI
/// thread.
/// </summary>
public sealed class DataChangeHub
{
    private readonly Lock _gate = new();
    private readonly Dictionary<AnalysisJobId, JobStatus> _jobs = [];

    /// <summary>Initializes a new instance of the <see cref="DataChangeHub"/> class.</summary>
    /// <param name="jobs">The job runner (a job that stops running changed the scores).</param>
    public DataChangeHub(JobRunner jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        jobs.Changed += OnJobChanged;
    }

    /// <summary>Raised on the UI thread after the data changed; the argument says what changed (for the log).</summary>
    public event EventHandler<string>? Changed;

    /// <summary>Tells the pages that the data changed.</summary>
    /// <param name="reason">What changed (for the log).</param>
    public void Notify(string reason)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Changed?.Invoke(this, reason);
        }
        else
        {
            dispatcher.BeginInvoke(DispatcherPriority.Background, () => Changed?.Invoke(this, reason));
        }
    }

    private void OnJobChanged(object? sender, JobSnapshot snapshot)
    {
        bool stopped;
        lock (_gate)
        {
            stopped = _jobs.TryGetValue(snapshot.JobId, out var before) && before == JobStatus.Running && snapshot.Status != JobStatus.Running;
            _jobs[snapshot.JobId] = snapshot.Status;
        }

        if (stopped)
        {
            Notify($"analysis job {snapshot.Name} {snapshot.Status}");
        }
    }
}

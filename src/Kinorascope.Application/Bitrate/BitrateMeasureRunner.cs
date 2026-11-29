using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Settings;
using Kinorascope.Domain.Common;

namespace Kinorascope.Application.Bitrate;

/// <summary>One measurement in the line.</summary>
/// <param name="Command">What to measure.</param>
public sealed record BitrateJob(MeasureBitrateCommand Command)
{
    /// <summary>Gets the key (the file, and whether only sound is added).</summary>
    public string Key => Command.Target.Key + (Command.OnlyAudio ? ":sound" : string.Empty);

    /// <summary>Gets the title shown.</summary>
    public string Title => Command.Target.Title;
}

/// <summary>The measurement in progress.</summary>
/// <param name="Job">The job.</param>
/// <param name="Share">Share done (0–1).</param>
/// <param name="Elapsed">Time so far.</param>
/// <param name="Remaining">Likely time left, once known.</param>
public sealed record BitrateJobProgress(BitrateJob Job, double Share, TimeSpan Elapsed, TimeSpan? Remaining);

/// <summary>A measurement that failed.</summary>
/// <param name="Job">The job.</param>
/// <param name="Error">Why.</param>
public sealed record BitrateJobFailure(BitrateJob Job, string Error);

/// <summary>What the measurement line is doing.</summary>
/// <param name="Current">The measurement in progress.</param>
/// <param name="Waiting">The measurements waiting, in order.</param>
/// <param name="Failed">Failed measurements (kept until measured again).</param>
/// <param name="Done">Measurements finished since the line started.</param>
public sealed record BitrateRunnerSnapshot(BitrateJobProgress? Current, IReadOnlyList<BitrateJob> Waiting, IReadOnlyList<BitrateJobFailure> Failed, int Done)
{
    /// <summary>Gets the idle snapshot.</summary>
    public static BitrateRunnerSnapshot Empty { get; } = new(null, [], [], 0);

    /// <summary>Gets a value indicating whether a measurement runs or waits.</summary>
    public bool IsRunning => Current is not null || Waiting.Count > 0;

    /// <summary>Returns whether a file is measured or waits.</summary>
    /// <param name="key">The target's key.</param>
    /// <returns><see langword="true"/> when it is in the line.</returns>
    public bool Contains(string key) =>
        Current?.Job.Command.Target.Key == key || Waiting.Any(job => job.Command.Target.Key == key);
}

/// <summary>
/// The measurement line: measurements run one at a time on a background task — the page that asked can be left; each
/// in its own short scope (<see cref="MeasureBitrateHandler"/>). <see cref="Measured"/> tells the pages to reload.
/// </summary>
/// <param name="scopeFactory">Scopes.</param>
/// <param name="clock">Clock.</param>
/// <param name="logger">Logger.</param>
public sealed class BitrateMeasureRunner(IServiceScopeFactory scopeFactory, IClock clock, ILogger<BitrateMeasureRunner> logger)
{
    private readonly Lock _gate = new();
    private readonly List<BitrateJob> _waiting = [];
    private readonly Dictionary<string, BitrateJobFailure> _failed = [];
    private readonly CancellationTokenSource _shutdown = new();
    private BitrateJobProgress? _current;
    private CancellationTokenSource? _currentCancellation;
    private Task? _loop;
    private bool _looping;
    private int _done;

    /// <summary>Raised when a measurement was stored (the target).</summary>
    public event EventHandler<BitrateTarget>? Measured;

    /// <summary>Raised when the line changed (start, progress, end).</summary>
    public event EventHandler? Changed;

    /// <summary>Gets the current snapshot.</summary>
    public BitrateRunnerSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return new BitrateRunnerSnapshot(_current, [.. _waiting], [.. _failed.Values], _done);
            }
        }
    }

    /// <summary>Puts measurements into the line (one already waiting gets the new request; the one running is left as it is).</summary>
    /// <param name="jobs">The measurements.</param>
    /// <param name="first">Whether they go before the waiting ones.</param>
    public void Enqueue(IReadOnlyList<BitrateJob> jobs, bool first = false)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        lock (_gate)
        {
            if (_shutdown.IsCancellationRequested)
            {
                return;
            }

            var added = new List<BitrateJob>();
            foreach (var job in jobs.DistinctBy(job => job.Key))
            {
                if (_current?.Job.Key == job.Key)
                {
                    continue;
                }

                _failed.Remove(job.Key);
                _waiting.RemoveAll(waiting => waiting.Key == job.Key);
                added.Add(job);
            }

            if (first)
            {
                _waiting.InsertRange(0, added);
            }
            else
            {
                _waiting.AddRange(added);
            }

            if (!_looping && _waiting.Count > 0)
            {
                _looping = true;
                _done = 0;
                _loop = Task.Run(LoopAsync, CancellationToken.None);
            }
        }

        logger.LogInformation("Bitrate graphs: {Count} file(s) put into the measurement line: {Titles}", jobs.Count, string.Join(" | ", jobs.Select(job => job.Title)));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Takes a file out of the line; a running measurement stops and stores nothing.</summary>
    /// <param name="key">The target's key.</param>
    public void Cancel(string key)
    {
        CancellationTokenSource? stop = null;
        lock (_gate)
        {
            _waiting.RemoveAll(job => job.Command.Target.Key == key);
            _failed.Remove(key);
            if (_current?.Job.Command.Target.Key == key)
            {
                stop = _currentCancellation;
            }
        }

        Cancellations.Cancel(stop);

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Stops the running measurement and empties the line.</summary>
    public void CancelAll()
    {
        CancellationTokenSource? stop;
        lock (_gate)
        {
            _waiting.Clear();
            _failed.Clear();
            stop = _currentCancellation;
        }

        Cancellations.Cancel(stop);
        logger.LogInformation("Bitrate graphs: the measurement line was stopped by the user");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Stops everything for the app exit.</summary>
    /// <returns>A task that completes when the line ended.</returns>
    public async Task ShutdownAsync()
    {
        Task? loop;
        CancellationTokenSource? current;
        lock (_gate)
        {
            _waiting.Clear();
            current = _currentCancellation;
            loop = _loop;
        }

        Cancellations.Cancel(_shutdown, current);

        if (loop is not null)
        {
            try
            {
                await loop.WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                logger.LogWarning("The bitrate measurement line did not stop within 15 s");
            }
        }
    }

    private async Task LoopAsync()
    {
        while (true)
        {
            BitrateJob job;
            CancellationTokenSource cancellation;
            lock (_gate)
            {
                if (_waiting.Count == 0 || _shutdown.IsCancellationRequested)
                {
                    _looping = false;
                    _current = null;
                    break;
                }

                job = _waiting[0];
                _waiting.RemoveAt(0);
                cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                _currentCancellation = cancellation;
                _current = new BitrateJobProgress(job, 0, TimeSpan.Zero, null);
            }

            Changed?.Invoke(this, EventArgs.Empty);
            var started = clock.UtcNow;
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var handler = scope.ServiceProvider.GetRequiredService<MeasureBitrateHandler>();
                var progress = new Progress(this, job, started);
                await handler.HandleAsync(job.Command, progress, cancellation.Token).ConfigureAwait(false);
                lock (_gate)
                {
                    _done++;
                }

                Measured?.Invoke(this, job.Command.Target);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                logger.LogInformation("Bitrate graph of {Title}: measurement cancelled", job.Title);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Bitrate graph of {Title} failed", job.Title);
                lock (_gate)
                {
                    _failed[job.Key] = new BitrateJobFailure(job, ex.Message);
                }
            }
            finally
            {
                lock (_gate)
                {
                    _current = null;
                    _currentCancellation = null;
                }

                cancellation.Dispose();
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void OnProgress(BitrateJob job, double share, DateTime started)
    {
        var elapsed = clock.UtcNow - started;
        TimeSpan? remaining = share > 0.03 && elapsed > TimeSpan.FromSeconds(1) ? elapsed * ((1 - share) / share) : null;
        lock (_gate)
        {
            if (_current?.Job != job)
            {
                return;
            }

            _current = new BitrateJobProgress(job, Math.Clamp(share, 0, 1), elapsed, remaining);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class Progress(BitrateMeasureRunner owner, BitrateJob job, DateTime started) : IProgress<double>
    {
        public void Report(double value) => owner.OnProgress(job, value, started);
    }
}

/// <summary>
/// A finished encode gets its original's and its own graph measured (Settings → <i>Measure the original and the encode when an encode
/// finishes</i>): the original only while its place still holds it and it has no current graph, the encode when it has none.
/// </summary>
/// <param name="scopeFactory">Scopes.</param>
/// <param name="runner">The measurement line.</param>
/// <param name="settings">Settings.</param>
/// <param name="logger">Logger.</param>
public sealed class BitrateAfterEncode(IServiceScopeFactory scopeFactory, BitrateMeasureRunner runner, ISettingsStore settings, ILogger<BitrateAfterEncode> logger)
{
    /// <summary>Queues the measurements of a finished encode.</summary>
    /// <param name="entry">The encode.</param>
    /// <returns>A task.</returns>
    public async Task OnEncodedAsync(TranscodeEntryId entry)
    {
        if (!settings.Current.Bitrate.MeasureAfterEncode)
        {
            return;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var compare = await scope.ServiceProvider.GetRequiredService<GetBitrateCompareHandler>().HandleAsync(entry, CancellationToken.None).ConfigureAwait(false);
            if (compare is null)
            {
                return;
            }

            var jobs = new List<BitrateJob>();
            if (!compare.OriginalReplaced && compare.Original.State is BitrateState.NotMeasured or BitrateState.Outdated)
            {
                jobs.Add(new BitrateJob(new MeasureBitrateCommand(compare.Original.Target)));
            }

            if (compare.Encode.State is BitrateState.NotMeasured or BitrateState.Outdated)
            {
                jobs.Add(new BitrateJob(new MeasureBitrateCommand(compare.Encode.Target)));
            }

            if (jobs.Count > 0)
            {
                runner.Enqueue(jobs);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Queueing the bitrate graphs of encode {Entry} failed", entry);
        }
    }
}

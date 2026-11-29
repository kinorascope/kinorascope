using Kinorascope.Application.Abstractions;

namespace Kinorascope.Application.Collection;

/// <summary>The TMDB data of one page, guarded by <see cref="TmdbCheckGate"/>.</summary>
public enum TmdbLane
{
    /// <summary>The series of the page <i>Completeness</i>.</summary>
    Series = 0,

    /// <summary>The films and film series of the page <i>Film series</i>.</summary>
    Films = 1,
}

/// <summary>
/// Keeps the background refresh of TMDB data (<see cref="TmdbDataAgeRunner"/>) away from the checks the user starts: the user's
/// check of a page waits for nothing but another check of that page — a background refresh of the same page is cancelled and gives
/// way (it saves per entry and tries again later); a background refresh never starts while a check of its page runs. A decision of the
/// user on the page (a confirmed match, a link) also stops the background refresh of that page first, so it never writes over the
/// decision with an entry it read before. One gate for the app (singleton).
/// </summary>
public sealed class TmdbCheckGate
{
    private readonly Lane[] _lanes = [new(), new()];

    /// <summary>Enters a check the user started (or one that runs after a sync): stops a background refresh of the page and waits for it.</summary>
    /// <param name="lane">The page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The lease; dispose it when the check ends.</returns>
    public async Task<IDisposable> EnterCheckAsync(TmdbLane lane, CancellationToken cancellationToken)
    {
        var state = _lanes[(int)lane];
        CancellationTokenSource? background;
        lock (state)
        {
            state.ChecksWaiting++;
            background = state.Background;
        }

        // After the lock: the refresh's ending runs on this thread (Cancellations).
        Cancellations.Cancel(background);

        try
        {
            await state.Semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (state)
            {
                state.ChecksWaiting--;
            }
        }

        lock (state)
        {
            state.CheckRunning = true;
        }

        return new CheckLease(state);
    }

    /// <summary>
    /// Stops a background refresh of the page before the user's decision is saved, and waits until it has let go (it saves the entry it
    /// is on first). A check of the page that runs is not waited for.
    /// </summary>
    /// <param name="lane">The page.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public Task PauseBackgroundAsync(TmdbLane lane, CancellationToken cancellationToken)
    {
        var state = _lanes[(int)lane];
        Task released;
        CancellationTokenSource background;
        lock (state)
        {
            if (state.Background is null)
            {
                return Task.CompletedTask;
            }

            background = state.Background;
            released = state.BackgroundReleased!.Task;
        }

        Cancellations.Cancel(background);
        return released.WaitAsync(cancellationToken);
    }

    /// <summary>Enters the background refresh of a page, unless a check of the page runs or waits.</summary>
    /// <param name="lane">The page.</param>
    /// <param name="stoppingToken">The app's stopping token.</param>
    /// <returns>The lease (its token is cancelled when a check or a decision of the page comes), or <see langword="null"/> when the page is busy.</returns>
    public BackgroundLease? TryEnterBackground(TmdbLane lane, CancellationToken stoppingToken)
    {
        var state = _lanes[(int)lane];
        lock (state)
        {
            if (state.ChecksWaiting > 0 || !state.Semaphore.Wait(0))
            {
                return null;
            }

            state.Background = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            state.BackgroundReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return new BackgroundLease(state, state.Background.Token);
        }
    }

    /// <summary>Returns whether a check of the page runs (the user's, or one after a sync).</summary>
    /// <param name="lane">The page.</param>
    /// <returns><see langword="true"/> while it runs.</returns>
    public bool IsCheckRunning(TmdbLane lane)
    {
        var state = _lanes[(int)lane];
        lock (state)
        {
            return state.CheckRunning || state.ChecksWaiting > 0;
        }
    }

    /// <summary>The background refresh's hold on a page.</summary>
    public sealed class BackgroundLease : IDisposable
    {
        private readonly Lane _state;
        private bool _disposed;

        internal BackgroundLease(Lane state, CancellationToken token)
        {
            _state = state;
            Token = token;
        }

        /// <summary>Gets the token that is cancelled when the app stops or a check or a decision of the page comes.</summary>
        public CancellationToken Token { get; }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            TaskCompletionSource? released;
            lock (_state)
            {
                _state.Background?.Dispose();
                _state.Background = null;
                released = _state.BackgroundReleased;
                _state.BackgroundReleased = null;
                _state.Semaphore.Release();
            }

            released?.TrySetResult();
        }
    }

    /// <summary>One page's state.</summary>
    internal sealed class Lane
    {
        /// <summary>Gets the one holder of the page: a check or the background refresh.</summary>
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        /// <summary>Gets or sets the background refresh's cancellation, while it holds the page.</summary>
        public CancellationTokenSource? Background { get; set; }

        /// <summary>Gets or sets what completes when the background refresh lets go.</summary>
        public TaskCompletionSource? BackgroundReleased { get; set; }

        /// <summary>Gets or sets the checks waiting for the page.</summary>
        public int ChecksWaiting { get; set; }

        /// <summary>Gets or sets a value indicating whether a check holds the page.</summary>
        public bool CheckRunning { get; set; }
    }

    private sealed class CheckLease(Lane state) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            lock (state)
            {
                state.CheckRunning = false;
                state.Semaphore.Release();
            }
        }
    }
}

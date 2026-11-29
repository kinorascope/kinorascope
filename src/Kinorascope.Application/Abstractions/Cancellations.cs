namespace Kinorascope.Application.Abstractions;

/// <summary>
/// Cancels outside a lock. <see cref="CancellationTokenSource.Cancel()"/> runs the registered callbacks — and the continuations of the work
/// it stops — on the calling thread, so it is never called while a lock is held: the stopped work's ending takes its own locks, and a
/// sampler holding one of them while it waits for the runner's lock made the two wait for each other (the encode queue's <i>Stop –
/// continue later</i>, 2026-11-29). The runners take the source under their lock and cancel it here, after the lock.
/// </summary>
public static class Cancellations
{
    /// <summary>Cancels a source taken under a lock, after the lock; a source the ended work already disposed is skipped.</summary>
    /// <param name="sources">The sources (null ones are skipped).</param>
    public static void Cancel(params ReadOnlySpan<CancellationTokenSource?> sources)
    {
        foreach (var source in sources)
        {
            try
            {
                source?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The work ended and disposed its source between the lock and this call: there is nothing left to stop.
            }
        }
    }
}

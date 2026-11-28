namespace Kinorascope.Application.Health;

/// <summary>
/// Counts the file health checks running in this process (the Health page's and a film page's <em>Check now</em>), so that the
/// downloaded tools are not removed while FFmpeg reads a file for one.
/// </summary>
public sealed class HealthCheckActivity
{
    private int _running;

    /// <summary>Gets a value indicating whether a health check runs.</summary>
    public bool IsRunning => Volatile.Read(ref _running) > 0;

    /// <summary>Marks a health check as running until the returned object is disposed.</summary>
    /// <returns>The mark.</returns>
    public IDisposable Begin()
    {
        Interlocked.Increment(ref _running);
        return new Mark(this);
    }

    private sealed class Mark(HealthCheckActivity activity) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref activity._running);
            }
        }
    }
}

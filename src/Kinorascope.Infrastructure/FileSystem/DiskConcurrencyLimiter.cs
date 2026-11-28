using System.Collections.Concurrent;
using Kinorascope.Application.Abstractions;
using Kinorascope.Application.Settings;

namespace Kinorascope.Infrastructure.FileSystem;

/// <summary>Limits concurrent reads per physical disk — HDD-friendly scans and captures.</summary>
/// <param name="resolver">Physical disk resolver.</param>
/// <param name="settings">Settings (reads per disk).</param>
public sealed class DiskConcurrencyLimiter(PhysicalDiskResolver resolver, ISettingsStore settings) : IDiskConcurrencyLimiter
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _semaphores = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public async Task<IDisposable> AcquireAsync(string path, CancellationToken cancellationToken)
    {
        var key = resolver.GetDiskKey(path);
        var semaphore = _semaphores.GetOrAdd(key, _ => new SemaphoreSlim(Math.Clamp(settings.Current.MediaTools.ReadConcurrencyPerDisk, 1, 16)));
        await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Lease(semaphore);
    }

    private sealed class Lease(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                semaphore.Release();
            }
        }
    }
}

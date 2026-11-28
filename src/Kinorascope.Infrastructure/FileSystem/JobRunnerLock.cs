using Kinorascope.Application.Jobs;
using Kinorascope.Infrastructure.Configuration;

namespace Kinorascope.Infrastructure.FileSystem;

/// <summary>
/// <see cref="IJobRunnerLock"/> as an exclusively opened file <c>&lt;DataFolder&gt;/job-runner.lock</c>: released by the
/// operating system when the process ends, so a crash never blocks the next start.
/// </summary>
/// <param name="layout">The data folder layout.</param>
/// <param name="fileSystem">The guarded file system.</param>
public sealed class JobRunnerLock(DataFolderLayout layout, GuardedFileSystem fileSystem) : IJobRunnerLock
{
    /// <summary>Gets the lock file path.</summary>
    public string LockPath => Path.Combine(layout.Root, "job-runner.lock");

    /// <inheritdoc />
    public IDisposable? TryAcquire() => fileSystem.TryOpenExclusiveLock(LockPath);
}

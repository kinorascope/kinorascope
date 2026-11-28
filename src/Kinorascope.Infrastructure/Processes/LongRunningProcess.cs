using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Kinorascope.Infrastructure.Processes;

/// <summary>How to start a long-running tool (an encode that takes hours).</summary>
/// <param name="FileName">Executable path.</param>
/// <param name="Arguments">Arguments (passed via <see cref="ProcessStartInfo.ArgumentList"/>).</param>
/// <param name="WorkingDirectory">Working directory (data folder).</param>
/// <param name="ProcessorLimit">Number of logical processors the process may use (the user's "leave N cores free"), or all.</param>
public sealed record LongProcessRequest(string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory, int? ProcessorLimit = null);

/// <summary>A sample of a running tool's resource use (for the encode monitor).</summary>
/// <param name="ProcessId">Process id.</param>
/// <param name="Name">Executable name.</param>
/// <param name="CpuTime">Total processor time so far.</param>
/// <param name="WorkingSetBytes">Memory in use.</param>
/// <param name="ReadBytes">Bytes read so far (all I/O).</param>
/// <param name="WriteBytes">Bytes written so far (all I/O).</param>
/// <param name="Threads">Thread count.</param>
/// <param name="Priority">Priority class.</param>
/// <param name="HighQos">Whether the process was marked High QoS (not throttled to the efficiency cores).</param>
/// <param name="Processors">Logical processors it may use.</param>
/// <param name="IsSuspended">Whether it is suspended (paused).</param>
public sealed record ProcessSample(
    int ProcessId,
    string Name,
    TimeSpan CpuTime,
    long WorkingSetBytes,
    long ReadBytes,
    long WriteBytes,
    int Threads,
    string Priority,
    bool HighQos,
    int Processors,
    bool IsSuspended);

/// <summary>
/// A tool process that runs for hours (re-encoding): no timeout, line callbacks, <b>below-normal priority with High
/// QoS</b> — Windows would otherwise run the child of a minimised or tray app on the efficiency cores only (measured on a 12-core
/// desktop processor: 4.4 instead of 21–23 fps) — suspend / resume for pause, and a process-tree kill on cancellation. Every process is
/// put into one job object of the app that kills it when the app ends in any way (crash, debugger stop, Task Manager), so an
/// encoder never keeps running on its own.
/// </summary>
public sealed partial class LongRunningProcess : IDisposable
{
    private const int StderrTailLines = 200;
    private static readonly Lazy<IntPtr> KillOnCloseJob = new(CreateKillOnCloseJob);
    private readonly Process _process;
    private readonly Queue<string> _stderrTail = new();
    private readonly ILogger _logger;
    private int _disposed;
    private int _processors = Environment.ProcessorCount;
    private bool _highQos;

    private LongRunningProcess(Process process, ILogger logger)
    {
        _process = process;
        _logger = logger;
    }

    /// <summary>Gets a value indicating whether the process is suspended.</summary>
    public bool IsSuspended { get; private set; }

    /// <summary>Gets the process id.</summary>
    public int ProcessId => _process.Id;

    /// <summary>Gets the logical processors the process may use.</summary>
    public int Processors => _processors;

    /// <summary>Gets the processor time the process used so far (also after it ended), when it can be read.</summary>
    public TimeSpan? ProcessorTime
    {
        get
        {
            try
            {
                return _process.TotalProcessorTime;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                return null;
            }
        }
    }

    /// <summary>Starts a process.</summary>
    /// <param name="request">What to run.</param>
    /// <param name="onOutputLine">Called for every stdout line (e.g. FFmpeg <c>-progress</c>).</param>
    /// <param name="logger">Logger.</param>
    /// <param name="onErrorLine">Called for every stderr line (e.g. the encode log), besides keeping the last lines.</param>
    /// <returns>The running process.</returns>
    public static LongRunningProcess Start(LongProcessRequest request, Action<string>? onOutputLine, ILogger logger, Action<string>? onErrorLine = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(logger);
        var startInfo = new ProcessStartInfo(request.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = request.WorkingDirectory,
        };
        foreach (var argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var running = new LongRunningProcess(process, logger);
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                onOutputLine?.Invoke(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            lock (running._stderrTail)
            {
                running._stderrTail.Enqueue(e.Data);
                while (running._stderrTail.Count > StderrTailLines)
                {
                    running._stderrTail.Dequeue();
                }
            }

            onErrorLine?.Invoke(e.Data);
        };

        logger.LogDebug("Starting {FileName} {Arguments}", Path.GetFileName(request.FileName), string.Join(' ', request.Arguments.Select(Quote)));
        process.Start();
        running.AttachToJob();
        running.ApplySchedulingPolicy(request.ProcessorLimit);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return running;
    }

    /// <summary>
    /// Runs a heavy tool step to completion (a VMAF measurement, a whole decode) the way of an encode — below normal priority, High QoS,
    /// in the app's job — with a time limit: run through <see cref="ExternalProcessRunner"/>, VMAF of a 4K clip ran five times slower
    /// while the app was in the background and a fixed ten minutes stopped two whole-clip verifications.
    /// </summary>
    /// <param name="request">What to run.</param>
    /// <param name="timeout">The time limit; the process tree is killed when it expires.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="cancellationToken">Cancellation token (kills the process tree and throws).</param>
    /// <returns>The result: stdout, the last stderr lines, whether the time limit stopped it, the wall-clock and processor time.</returns>
    public static async Task<ProcessResult> RunAsync(LongProcessRequest request, TimeSpan timeout, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(logger);
        var output = new StringBuilder();
        var stopwatch = Stopwatch.StartNew();
        using var process = Start(request, line =>
        {
            lock (output)
            {
                output.AppendLine(line);
            }
        }, logger);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        int exitCode;
        var timedOut = false;
        try
        {
            exitCode = await process.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // WaitAsync has killed the process tree.
            timedOut = true;
            exitCode = -1;
            logger.LogWarning("{FileName} was stopped after its time limit of {Timeout}", Path.GetFileName(request.FileName), timeout);
        }

        stopwatch.Stop();
        string text;
        lock (output)
        {
            text = output.ToString();
        }

        return new ProcessResult(exitCode, text, string.Join(Environment.NewLine, process.StandardErrorTail()), timedOut, stopwatch.Elapsed, process.ProcessorTime);
    }

    /// <summary>Returns the last lines the process wrote to stderr.</summary>
    /// <returns>The lines.</returns>
    public IReadOnlyList<string> StandardErrorTail()
    {
        lock (_stderrTail)
        {
            return [.. _stderrTail];
        }
    }

    /// <summary>Samples the resource use of the process (cheap; the encode monitor calls it about once a second).</summary>
    /// <returns>The sample, or <see langword="null"/> when the process has ended.</returns>
    public ProcessSample? Sample()
    {
        try
        {
            if (_process.HasExited)
            {
                return null;
            }

            _process.Refresh();
            NativeMethods.GetProcessIoCounters(_process.Handle, out var io);
            return new ProcessSample(
                _process.Id,
                Path.GetFileName(_process.StartInfo.FileName),
                _process.TotalProcessorTime,
                _process.WorkingSet64,
                (long)io.ReadTransferCount,
                (long)io.WriteTransferCount,
                _process.Threads.Count,
                _process.PriorityClass.ToString(),
                _highQos,
                _processors,
                IsSuspended);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns the bytes the process has read so far — only its I/O counters, without refreshing the rest of its data, so it can run
    /// beside <see cref="Sample"/> (the progress of a tool step that reads one file through and prints nothing, e.g. dovi_tool).
    /// </summary>
    /// <returns>The bytes read, or <see langword="null"/> when the process has ended or cannot be read.</returns>
    public long? BytesRead()
    {
        try
        {
            if (_process.HasExited)
            {
                return null;
            }

            return NativeMethods.GetProcessIoCounters(_process.Handle, out var io) ? (long)io.ReadTransferCount : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Waits for the process to exit; cancellation kills the process tree and throws.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The exit code.</returns>
    public async Task<int> WaitAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill();
            throw;
        }

        // Make sure the asynchronous readers drained the streams.
        _process.WaitForExit();
        return _process.ExitCode;
    }

    /// <summary>Suspends every thread of the process (pause).</summary>
    public void Suspend()
    {
        if (!IsSuspended && !_process.HasExited && NativeMethods.NtSuspendProcess(_process.Handle) == 0)
        {
            IsSuspended = true;
        }
    }

    /// <summary>Resumes a suspended process.</summary>
    public void Resume()
    {
        if (IsSuspended && !_process.HasExited && NativeMethods.NtResumeProcess(_process.Handle) == 0)
        {
            IsSuspended = false;
        }
    }

    /// <summary>Kills the process tree (a suspended process is resumed first so that it can end cleanly).</summary>
    public void Kill()
    {
        try
        {
            if (_process.HasExited)
            {
                return;
            }

            Resume();
            _process.Kill(entireProcessTree: true);

            // Kill is asynchronous: wait (bounded) so that the caller's cleanup does not hit files the process still holds.
            _process.WaitForExit(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogDebug(ex, "Process already exited while killing it");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Kill();
            _process.Dispose();
        }
    }

    private void ApplySchedulingPolicy(int? processorLimit)
    {
        try
        {
            _process.PriorityClass = ProcessPriorityClass.BelowNormal;
            if (processorLimit is { } limit && limit > 0 && limit < Environment.ProcessorCount && limit < 63)
            {
                // The first logical processors are the P-core threads on a hybrid CPU, so the free ones are the E-cores first.
                _process.ProcessorAffinity = (IntPtr)((1L << limit) - 1);
                _processors = limit;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(ex, "Could not lower the priority of process {ProcessId}", _process.Id);
        }

        // High QoS: opt out of execution-speed throttling (EcoQoS), documented in "Quality of Service" (learn.microsoft.com).
        var state = new NativeMethods.ProcessPowerThrottlingState
        {
            Version = NativeMethods.ProcessPowerThrottlingCurrentVersion,
            ControlMask = NativeMethods.ProcessPowerThrottlingExecutionSpeed,
            StateMask = 0,
        };
        if (!NativeMethods.SetProcessInformation(_process.Handle, NativeMethods.ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<NativeMethods.ProcessPowerThrottlingState>()))
        {
            _logger.LogWarning("Could not mark process {ProcessId} as High QoS (Win32 error {Error}); a minimised app may run it on the efficiency cores",
                _process.Id, Marshal.GetLastPInvokeError());
        }
        else
        {
            _highQos = true;
        }
    }

    private void AttachToJob()
    {
        var job = KillOnCloseJob.Value;
        if (job == IntPtr.Zero || !NativeMethods.AssignProcessToJobObject(job, _process.Handle))
        {
            _logger.LogDebug("Process {ProcessId} was not added to the kill-on-close job (Win32 error {Error})", _process.Id, Marshal.GetLastPInvokeError());
        }
    }

    private static IntPtr CreateKillOnCloseJob()
    {
        // The handle lives as long as the app; when the app ends, Windows closes it and kills every process in the job.
        var job = NativeMethods.CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var limits = new NativeMethods.JobObjectExtendedLimitInformation
        {
            BasicLimitInformation = new NativeMethods.JobObjectBasicLimitInformation { LimitFlags = NativeMethods.JobObjectLimitKillOnJobClose },
        };
        return NativeMethods.SetInformationJobObject(job, NativeMethods.JobObjectExtendedLimitInformationClass, ref limits, (uint)Marshal.SizeOf<NativeMethods.JobObjectExtendedLimitInformation>())
            ? job
            : IntPtr.Zero;
    }

    private static string Quote(string argument) =>
        argument.Length > 400 ? $"<{argument.Length} chars>" : argument.Contains(' ', StringComparison.Ordinal) ? $"\"{argument}\"" : argument;

    private static partial class NativeMethods
    {
        public const int ProcessPowerThrottling = 4;
        public const uint ProcessPowerThrottlingCurrentVersion = 1;
        public const uint ProcessPowerThrottlingExecutionSpeed = 0x1;
        public const int JobObjectExtendedLimitInformationClass = 9;
        public const uint JobObjectLimitKillOnJobClose = 0x2000;

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool SetProcessInformation(IntPtr process, int informationClass, ref ProcessPowerThrottlingState information, uint size);

        [LibraryImport("ntdll.dll")]
        public static partial int NtSuspendProcess(IntPtr process);

        [LibraryImport("ntdll.dll")]
        public static partial int NtResumeProcess(IntPtr process);

        [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        public static partial IntPtr CreateJobObjectW(IntPtr attributes, string? name);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool SetInformationJobObject(IntPtr job, int informationClass, ref JobObjectExtendedLimitInformation information, uint size);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool GetProcessIoCounters(IntPtr process, out IoCounters counters);

        [StructLayout(LayoutKind.Sequential)]
        public struct ProcessPowerThrottlingState
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JobObjectBasicLimitInformation
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct JobObjectExtendedLimitInformation
        {
            public JobObjectBasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }
    }
}

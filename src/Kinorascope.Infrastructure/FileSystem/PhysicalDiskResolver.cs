using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace Kinorascope.Infrastructure.FileSystem;

/// <summary>
/// Maps a path to the physical disk that holds it (several drive letters can share one disk, which a disk
/// limiter must know). Uses <c>IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS</c> on the volume device opened with zero
/// access rights (a metadata query, nothing is read or written). Falls back to the drive letter.
/// </summary>
/// <param name="logger">Logger.</param>
public sealed partial class PhysicalDiskResolver(ILogger<PhysicalDiskResolver> logger)
{
    private readonly ConcurrentDictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns a key that identifies the physical disk of a path, e.g. <c>disk0</c>, or the drive root.</summary>
    /// <param name="path">Absolute path.</param>
    /// <returns>The disk key.</returns>
    public string GetDiskKey(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path)) ?? path;
        return _cache.GetOrAdd(root, Resolve);
    }

    private string Resolve(string root)
    {
        if (root.Length >= 2 && root[1] == ':' && TryGetDiskNumber(root[0], out var diskNumber))
        {
            logger.LogDebug("Drive {Root} is on physical disk {DiskNumber}", root, diskNumber);
            return $"disk{diskNumber}";
        }

        return root.ToUpperInvariant();
    }

    private static bool TryGetDiskNumber(char driveLetter, out uint diskNumber)
    {
        diskNumber = 0;
        using var handle = NativeMethods.CreateFile(
            $@"\\.\{driveLetter}:", 0, NativeMethods.FileShareReadWrite, IntPtr.Zero, NativeMethods.OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return false;
        }

        var extents = default(NativeMethods.VolumeDiskExtents);
        var ok = NativeMethods.DeviceIoControl(
            handle, NativeMethods.IoctlVolumeGetVolumeDiskExtents, IntPtr.Zero, 0, ref extents,
            (uint)Marshal.SizeOf<NativeMethods.VolumeDiskExtents>(), out _, IntPtr.Zero);
        if (!ok || extents.NumberOfDiskExtents < 1)
        {
            return false;
        }

        diskNumber = extents.FirstExtent.DiskNumber;
        return true;
    }

    private static partial class NativeMethods
    {
        public const uint FileShareReadWrite = 0x00000001 | 0x00000002;
        public const uint OpenExisting = 3;
        public const uint IoctlVolumeGetVolumeDiskExtents = 0x00560000;

        [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        public static partial SafeFileHandle CreateFile(
            string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool DeviceIoControl(
            SafeFileHandle device, uint ioControlCode, IntPtr inBuffer, uint inBufferSize, ref VolumeDiskExtents outBuffer,
            uint outBufferSize, out uint bytesReturned, IntPtr overlapped);

        [StructLayout(LayoutKind.Sequential)]
        public struct DiskExtent
        {
            public uint DiskNumber;
            public long StartingOffset;
            public long ExtentLength;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct VolumeDiskExtents
        {
            public uint NumberOfDiskExtents;
            public DiskExtent FirstExtent;
        }
    }
}

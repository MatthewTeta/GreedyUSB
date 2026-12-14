using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using GreedyUSB.Core.Interop;

namespace GreedyUSB.Core;

/// <summary>Reads identifying information about a volume. All handles are closed before returning.</summary>
public static class DriveProbe
{
    public static DriveIdentity? TryProbe(DriveInfo drive)
    {
        try
        {
            if (drive.DriveType is not (DriveType.Removable or DriveType.Fixed))
                return null;
            if (!drive.IsReady)
                return null;

            var root = drive.RootDirectory.FullName;          // "E:\"
            var letter = root[..2].ToUpperInvariant();

            var label = new StringBuilder(261);
            var fs = new StringBuilder(261);
            if (!Native.GetVolumeInformationW(root, label, label.Capacity, out uint serial, out _, out _, fs, fs.Capacity))
                return null;

            var (bus, model, hwSerial) = QueryStorageDevice(letter);

            return new DriveIdentity
            {
                Letter = letter,
                Label = label.ToString(),
                VolumeSerial = $"{serial >> 16:X4}-{serial & 0xFFFF:X4}",
                FileSystem = fs.ToString(),
                Model = model,
                HardwareSerial = hwSerial,
                BusType = bus,
                IsRemovable = drive.DriveType == DriveType.Removable,
                TotalSize = SafeTotalSize(drive),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return null;
        }
    }

    private static long SafeTotalSize(DriveInfo drive)
    {
        try { return drive.TotalSize; }
        catch (IOException) { return 0; }
    }

    private static (string Bus, string Model, string Serial) QueryStorageDevice(string letter)
    {
        using var handle = Native.OpenVolume(letter);
        if (handle.IsInvalid)
            return ("Unknown", "", "");

        var query = new Native.STORAGE_PROPERTY_QUERY();
        var buffer = new byte[1024];
        if (!Native.DeviceIoControl(handle, Native.IOCTL_STORAGE_QUERY_PROPERTY, ref query,
                Marshal.SizeOf<Native.STORAGE_PROPERTY_QUERY>(), buffer, buffer.Length, out int returned, IntPtr.Zero)
            || returned < 32)
            return ("Unknown", "", "");

        // STORAGE_DEVICE_DESCRIPTOR offsets
        int vendorOffset = BitConverter.ToInt32(buffer, 12);
        int productOffset = BitConverter.ToInt32(buffer, 16);
        int serialOffset = BitConverter.ToInt32(buffer, 24);
        int busType = BitConverter.ToInt32(buffer, 28);

        var vendor = ReadAnsi(buffer, vendorOffset, returned);
        var product = ReadAnsi(buffer, productOffset, returned);
        var serial = ReadAnsi(buffer, serialOffset, returned);
        var model = string.Join(' ', new[] { vendor, product }.Where(s => s.Length > 0));
        return (BusName(busType), model, serial);
    }

    private static string ReadAnsi(byte[] buffer, int offset, int length)
    {
        if (offset <= 0 || offset >= length)
            return "";
        int end = offset;
        while (end < length && buffer[end] != 0)
            end++;
        return Encoding.ASCII.GetString(buffer, offset, end - offset).Trim();
    }

    private static string BusName(int busType) => busType switch
    {
        1 => "Scsi",
        2 => "Atapi",
        3 => "Ata",
        4 => "Ieee1394",
        5 => "Ssa",
        6 => "Fibre",
        7 => "Usb",
        8 => "Raid",
        9 => "iScsi",
        10 => "Sas",
        11 => "Sata",
        12 => "Sd",
        13 => "Mmc",
        14 => "Virtual",
        15 => "FileBackedVirtual",
        16 => "Spaces",
        17 => "NVMe",
        18 => "SCM",
        19 => "Ufs",
        _ => "Unknown",
    };
}

public static class DiskSpace
{
    /// <summary>Bytes available to the caller on the volume containing <paramref name="directory"/> (works for UNC too).</summary>
    public static long GetAvailableBytes(string directory)
    {
        if (!Native.GetDiskFreeSpaceExW(directory, out ulong available, out _, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return (long)Math.Min(available, long.MaxValue);
    }
}

public static class IoPriority
{
    /// <summary>
    /// Puts the calling thread into background processing mode (low I/O and CPU priority).
    /// Must be disposed on the same thread.
    /// </summary>
    public static IDisposable? EnterBackgroundMode() =>
        Native.SetThreadPriority(Native.GetCurrentThread(), Native.THREAD_MODE_BACKGROUND_BEGIN)
            ? new Scope()
            : null;

    private sealed class Scope : IDisposable
    {
        public void Dispose() =>
            Native.SetThreadPriority(Native.GetCurrentThread(), Native.THREAD_MODE_BACKGROUND_END);
    }
}

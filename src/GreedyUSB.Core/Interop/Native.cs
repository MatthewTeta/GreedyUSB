using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GreedyUSB.Core.Interop;

internal static class Native
{
    public const uint FILE_SHARE_READ = 0x1;
    public const uint FILE_SHARE_WRITE = 0x2;
    public const uint OPEN_EXISTING = 3;

    public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

    public const int THREAD_MODE_BACKGROUND_BEGIN = 0x00010000;
    public const int THREAD_MODE_BACKGROUND_END = 0x00020000;

    public const uint CR_SUCCESS = 0;

    public const uint CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE = 0;
    public const uint CM_NOTIFY_FILTER_TYPE_DEVICEHANDLE = 1;

    public const uint CM_NOTIFY_ACTION_DEVICEINTERFACEARRIVAL = 0;
    public const uint CM_NOTIFY_ACTION_DEVICEINTERFACEREMOVAL = 1;
    public const uint CM_NOTIFY_ACTION_DEVICEQUERYREMOVE = 2;
    public const uint CM_NOTIFY_ACTION_DEVICEQUERYREMOVEFAILED = 3;
    public const uint CM_NOTIFY_ACTION_DEVICEREMOVEPENDING = 4;
    public const uint CM_NOTIFY_ACTION_DEVICEREMOVECOMPLETE = 5;

    public static readonly Guid GUID_DEVINTERFACE_VOLUME = new("53f5630d-b6bf-11d0-94f2-00a0c91efb8b");

    [StructLayout(LayoutKind.Sequential)]
    public struct STORAGE_PROPERTY_QUERY
    {
        public int PropertyId;          // StorageDeviceProperty = 0
        public int QueryType;           // PropertyStandardQuery = 0
        public int AdditionalParameters;
    }

    /// <summary>CM_NOTIFY_FILTER: 16-byte header + 400-byte union (WCHAR InstanceId[200]).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 416)]
    public struct CM_NOTIFY_FILTER
    {
        [FieldOffset(0)] public uint cbSize;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(8)] public uint FilterType;
        [FieldOffset(12)] public uint Reserved;
        [FieldOffset(16)] public Guid ClassGuid;
        [FieldOffset(16)] public IntPtr hTarget;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate uint CmNotifyCallback(IntPtr hNotify, IntPtr context, uint action, IntPtr eventData, uint eventDataSize);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFile(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool DeviceIoControl(
        SafeFileHandle device, uint ioControlCode, ref STORAGE_PROPERTY_QUERY inBuffer, int inBufferSize,
        [Out] byte[] outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetVolumeInformationW(
        string rootPathName, StringBuilder? volumeNameBuffer, int volumeNameSize,
        out uint volumeSerialNumber, out uint maximumComponentLength, out uint fileSystemFlags,
        StringBuilder? fileSystemNameBuffer, int fileSystemNameSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetDiskFreeSpaceExW(
        string directoryName, out ulong freeBytesAvailable, out ulong totalNumberOfBytes, out ulong totalNumberOfFreeBytes);

    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetThreadPriority(IntPtr thread, int priority);

    [DllImport("CfgMgr32.dll")]
    public static extern uint CM_Register_Notification(
        ref CM_NOTIFY_FILTER filter, IntPtr context, CmNotifyCallback callback, out IntPtr notifyContext);

    [DllImport("CfgMgr32.dll")]
    public static extern uint CM_Unregister_Notification(IntPtr notifyContext);

    public static SafeFileHandle OpenVolume(string letter) =>
        // Zero access rights: enough for IOCTL_STORAGE_QUERY_PROPERTY and device notifications,
        // and cannot modify the volume.
        CreateFile(@"\\.\" + letter.TrimEnd('\\'), 0, FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
}

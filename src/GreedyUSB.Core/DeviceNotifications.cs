using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using GreedyUSB.Core.Interop;

namespace GreedyUSB.Core;

/// <summary>
/// Signals when any volume device interface arrives or leaves. Uses CM_Register_Notification,
/// which works from a service without a window or service control handler.
/// </summary>
public sealed class VolumeArrivalWatcher : IDisposable
{
    private readonly Native.CmNotifyCallback _callback;   // must stay alive while registered
    private readonly Action _onChange;
    private IntPtr _registration;

    private VolumeArrivalWatcher(Action onChange)
    {
        _onChange = onChange;
        _callback = Callback;
    }

    public static VolumeArrivalWatcher? TryCreate(Action onChange, out string? error)
    {
        var watcher = new VolumeArrivalWatcher(onChange);
        var filter = new Native.CM_NOTIFY_FILTER
        {
            cbSize = (uint)Marshal.SizeOf<Native.CM_NOTIFY_FILTER>(),
            FilterType = Native.CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE,
            ClassGuid = Native.GUID_DEVINTERFACE_VOLUME,
        };
        uint cr = Native.CM_Register_Notification(ref filter, IntPtr.Zero, watcher._callback, out watcher._registration);
        if (cr != Native.CR_SUCCESS)
        {
            error = $"CM_Register_Notification failed (CONFIGRET {cr})";
            return null;
        }
        error = null;
        return watcher;
    }

    private uint Callback(IntPtr hNotify, IntPtr context, uint action, IntPtr eventData, uint eventDataSize)
    {
        if (action is Native.CM_NOTIFY_ACTION_DEVICEINTERFACEARRIVAL or Native.CM_NOTIFY_ACTION_DEVICEINTERFACEREMOVAL)
        {
            try { _onChange(); }
            catch { /* never let exceptions cross into native code */ }
        }
        return 0;
    }

    public void Dispose()
    {
        var reg = Interlocked.Exchange(ref _registration, IntPtr.Zero);
        if (reg != IntPtr.Zero)
            Native.CM_Unregister_Notification(reg);
        GC.KeepAlive(_callback);
    }
}

/// <summary>
/// Watches one volume for eject requests (query-remove) and surprise removal while a backup runs.
/// When Windows asks to remove the device, <c>onRemovalRequested</c> runs synchronously on the
/// notification thread; it must cancel the backup and wait until every handle on the volume is
/// closed. The watcher then closes its own volume handle so the eject can proceed.
/// </summary>
public sealed class DeviceRemovalWatcher : IDisposable
{
    private readonly Native.CmNotifyCallback _callback;
    private readonly Action _onRemovalRequested;
    private SafeFileHandle? _volume;
    private IntPtr _registration;
    private int _fired;

    private DeviceRemovalWatcher(Action onRemovalRequested)
    {
        _onRemovalRequested = onRemovalRequested;
        _callback = Callback;
    }

    public bool RemovalRequested => Volatile.Read(ref _fired) != 0;

    public static DeviceRemovalWatcher? TryCreate(string letter, Action onRemovalRequested, out string? error)
    {
        var watcher = new DeviceRemovalWatcher(onRemovalRequested);
        var handle = Native.OpenVolume(letter);
        if (handle.IsInvalid)
        {
            error = $"Could not open volume {letter} (Win32 error {Marshal.GetLastWin32Error()})";
            handle.Dispose();
            return null;
        }
        watcher._volume = handle;

        var filter = new Native.CM_NOTIFY_FILTER
        {
            cbSize = (uint)Marshal.SizeOf<Native.CM_NOTIFY_FILTER>(),
            FilterType = Native.CM_NOTIFY_FILTER_TYPE_DEVICEHANDLE,
            hTarget = handle.DangerousGetHandle(),
        };
        uint cr = Native.CM_Register_Notification(ref filter, IntPtr.Zero, watcher._callback, out watcher._registration);
        if (cr != Native.CR_SUCCESS)
        {
            error = $"CM_Register_Notification failed for {letter} (CONFIGRET {cr})";
            handle.Dispose();
            return null;
        }
        error = null;
        return watcher;
    }

    private uint Callback(IntPtr hNotify, IntPtr context, uint action, IntPtr eventData, uint eventDataSize)
    {
        switch (action)
        {
            case Native.CM_NOTIFY_ACTION_DEVICEQUERYREMOVE:
            case Native.CM_NOTIFY_ACTION_DEVICEREMOVEPENDING:
            case Native.CM_NOTIFY_ACTION_DEVICEREMOVECOMPLETE:
                if (Interlocked.Exchange(ref _fired, 1) == 0)
                {
                    try { _onRemovalRequested(); }
                    catch { /* never let exceptions cross into native code */ }
                }
                CloseVolume();
                break;
        }
        // Always allow the removal; we never veto an eject.
        return 0;
    }

    private void CloseVolume() => Interlocked.Exchange(ref _volume, null)?.Dispose();

    /// <summary>Must not be called from inside the notification callback.</summary>
    public void Dispose()
    {
        var reg = Interlocked.Exchange(ref _registration, IntPtr.Zero);
        if (reg != IntPtr.Zero)
            Native.CM_Unregister_Notification(reg);   // waits for in-flight callbacks
        CloseVolume();
        GC.KeepAlive(_callback);
    }
}

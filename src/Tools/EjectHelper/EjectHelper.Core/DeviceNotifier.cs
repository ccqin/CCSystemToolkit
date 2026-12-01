using System.Runtime.InteropServices;

namespace EjectHelper.Core;

/// <summary>
/// 热插拔通知：CM_Register_Notification 订阅磁盘 / 卷设备接口的到达与移除（Win10 1709+）。
/// 回调在系统线程上跑，这里只做"举手"——订阅方自己把刷新排到界面线程并做防抖，
/// 也不要在回调里 Dispose（CM_Unregister_Notification 会等回调结束，在回调线程上调用就死锁了）。
/// 注册失败（老系统）不抛：IsActive = false，界面退回手动刷新。
/// </summary>
public sealed class DeviceNotifier : IDisposable
{
    // 委托必须被托管引用持有，否则原生回调进来时它已经被 GC
    private readonly Native.CM_NOTIFY_CALLBACK _callback;
    private readonly List<IntPtr> _registrations = [];

    public bool IsActive => _registrations.Count > 0;

    /// <summary>有设备接口到达 / 移除（任意设备，不限于列表里的）。</summary>
    public event Action? Changed;

    public DeviceNotifier()
    {
        _callback = OnNotification;
        Register(Native.GUID_DEVINTERFACE_DISK);
        Register(Native.GUID_DEVINTERFACE_VOLUME);
    }

    private void Register(Guid classGuid)
    {
        var filter = new Native.CM_NOTIFY_FILTER
        {
            cbSize = 416,
            FilterType = 0, // CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE
            Flags = 0,
            Reserved = 0,
            ClassGuid = classGuid,
        };
        if (Native.CM_Register_Notification(ref filter, IntPtr.Zero, _callback, out var context) == Native.CR_SUCCESS
            && context != IntPtr.Zero)
            _registrations.Add(context);
    }

    private int OnNotification(IntPtr hNotify, IntPtr context, int action, IntPtr eventData, int eventDataSize)
    {
        // 0 = 设备接口到达，1 = 设备接口移除；别在这个线程上做任何重活
        if (action is 0 or 1) Changed?.Invoke();
        return 0;
    }

    public void Dispose()
    {
        foreach (var registration in _registrations)
            Native.CM_Unregister_Notification(registration);
        _registrations.Clear();
        GC.SuppressFinalize(this);
    }
}

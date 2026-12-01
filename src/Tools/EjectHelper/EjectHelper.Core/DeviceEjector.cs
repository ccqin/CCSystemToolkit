using System.Text;

namespace EjectHelper.Core;

public enum EjectOutcome
{
    /// <summary>系统接受了弹出请求，设备已下线。</summary>
    Success,
    /// <summary>系统拒绝（veto）：有未关闭的句柄、驱动拒绝等，Detail 里是原因。</summary>
    Vetoed,
    /// <summary>调用本身失败（CONFIGRET 非 0 且不是 veto）。</summary>
    Failed,
    /// <summary>系统没把这个设备标记为可移动，没有可弹出的节点。</summary>
    NotEjectable,
    /// <summary>设备已经不在了（已拔出 / 已弹出）。</summary>
    Gone,
}

/// <summary>弹出结果。Message 给人看的一句话，Hint 是下一步建议（没有就空）。</summary>
public sealed record EjectResult(EjectOutcome Outcome, int Code, string Detail, string Message, string Hint)
{
    public bool Ok => Outcome == EjectOutcome.Success;
}

/// <summary>
/// 设备级安全弹出：CM_Request_Device_Eject——任务栏"安全删除硬件"用的是同一个调用。
/// 控制台里的交互进程不需要管理员（微软文档：只有非交互进程 / 远程会话才要求 SeLoadDriverPrivilege）。
/// 不要用 IOCTL_STORAGE_EJECT_MEDIA：那是给光驱 / 磁带这类"可移动介质"弹介质用的，对 U 盘、移动硬盘无效。
/// </summary>
public static class DeviceEjector
{
    public static EjectResult Eject(StorageDevice device)
    {
        if (device.EjectDeviceId is not { } targetId || device.EjectDevInst == 0)
            return new EjectResult(EjectOutcome.NotEjectable, 0, "",
                "系统没有把这个设备标记为可移动，无法安全弹出。", "直接拔出前请先确认没有程序在读写它。");

        // 现查节点：设备可能已被拔掉，重新枚举后 devInst 也会变
        var cr = Native.CM_Locate_DevNodeW(out var devInst, targetId, Native.CM_LOCATE_DEVNODE_NORMAL);
        if (cr == Native.CR_NO_SUCH_DEVNODE)
            return new EjectResult(EjectOutcome.Gone, cr, "", "设备已经不在了（已拔出或已弹出）。", "");
        if (cr != Native.CR_SUCCESS)
            return Failed(cr, "CM_Locate_DevNodeW", "设备节点定位失败，刷新一下列表再试。");

        // 给了 vetoName 缓冲系统就不弹自己的提示框，原因由这里转成中文
        var vetoName = new StringBuilder(260);
        cr = Native.CM_Request_Device_EjectW(devInst, out var vetoType, vetoName, vetoName.Capacity, 0);
        if (cr == Native.CR_SUCCESS)
        {
            var offline = WaitUntilOffline(targetId, TimeSpan.FromSeconds(4));
            return new EjectResult(EjectOutcome.Success, 0, "",
                offline ? "已安全弹出，可以拔了。" : "弹出请求已被系统接受。", "");
        }
        if (cr == Native.CR_REMOVE_VETOED)
            return DescribeVeto(vetoType, vetoName.ToString());
        return Failed(cr, "CM_Request_Device_Eject", cr == Native.CR_ACCESS_DENIED
            ? "权限不足：以管理员身份重启后再试。"
            : "如果有程序正在使用这个设备，先点「查占用」看看是谁。");
    }

    /// <summary>
    /// 等设备"离线"。弹出成功后节点不一定从设备树消失：实测读卡器 / U 盘会带着 CM_PROB_HELD_FOR_EJECT
    /// 留在树上（"离线等待拔出"），直到物理拔掉；也有直接找不到的。两种都算弹好了。
    /// </summary>
    private static bool WaitUntilOffline(string deviceId, TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (true)
        {
            if (IsOffline(deviceId)) return true;
            if (Environment.TickCount64 >= deadline) return false;
            Thread.Sleep(100);
        }
    }

    private static bool IsOffline(string deviceId)
    {
        if (Native.CM_Locate_DevNodeW(out var devInst, deviceId, Native.CM_LOCATE_DEVNODE_NORMAL) != Native.CR_SUCCESS)
            return true;
        if (Native.CM_Get_DevNode_Status(out _, out var problem, devInst, 0) != Native.CR_SUCCESS) return true;
        return problem is Native.CM_PROB_HELD_FOR_EJECT or Native.CM_PROB_PHANTOM or Native.CM_PROB_DEVICE_NOT_THERE;
    }

    private static EjectResult Failed(int cr, string api, string hint) => new(EjectOutcome.Failed, cr, api,
        $"弹出请求失败（{api} 返回 0x{cr:X2}）。", hint);

    /// <summary>PNP_VETO_TYPE（cfg.h，0–13）翻成中文 + 下一步建议。</summary>
    private static EjectResult DescribeVeto(int vetoType, string rawName)
    {
        // vetoName 有时带着尾巴上的乱码（实测卷 ID 后面跟了一个无关字符），只取开头的可打印 ASCII
        var who = new string(rawName.TakeWhile(c => c >= ' ' && c < 0x7F).ToArray());
        var isVolumeOrDisk = who.StartsWith("STORAGE\\Volume", StringComparison.OrdinalIgnoreCase)
            || who.StartsWith("USBSTOR", StringComparison.OrdinalIgnoreCase)
            || who.Contains("\\DISK&", StringComparison.OrdinalIgnoreCase);
        var (detail, hint) = vetoType switch
        {
            0 => ("系统拒绝了弹出，原因未知", "稍等几秒再试；仍然不行就点「查占用」看看有没有程序在用。"),
            1 => ("设备不支持即插即用的弹出操作（旧式设备）", ""),
            2 => ("有句柄正在关闭，还没关完", "等两三秒再弹一次。"),
            3 => ($"被应用程序拒绝：{who}", "先关掉这个程序（在任务管理器里找），再弹。"),
            4 => ($"被服务拒绝：{who}", "这个设备正被一个 Windows 服务使用，通常停不掉。"),
            5 => ("仍有程序打开着这个设备上的文件、目录或分区本身（未关闭的句柄）", "点「查占用」看是哪些进程，关掉它们再弹。"),
            // 实测 NTFS 移动硬盘最常见的就是这个：卷设备带 ID 拒绝——根因是上面还有打开的句柄
            6 when isVolumeOrDisk => ("卷 / 磁盘拒绝了弹出——通常是还有程序打开着上面的文件或目录", "点「查占用」看是哪些进程，关掉它们（或强制关闭它们的句柄）再弹。"),
            6 => ("设备自己拒绝了弹出", "某些 U 盘 / 读卡器的固件不支持弹出请求，等指示灯不再闪后可直接拔。"),
            7 => ($"驱动拒绝了弹出：{who}", ""),
            8 => ("设备不支持弹出操作", "系统没把这个设备当作可弹出的设备。"),
            9 => ("供电不足，无法弹出", ""),
            10 => ("设备不能被禁用", ""),
            11 => ($"旧式驱动不支持弹出：{who}", ""),
            12 => ("权限不足", "以管理员身份重启后再试。"),
            13 => ("设备已经被移除", "刷新一下列表。"),
            _ => ($"系统拒绝了弹出（veto 类型 {vetoType}）{who}", ""),
        };
        return new EjectResult(EjectOutcome.Vetoed, vetoType, who, $"弹出被拒绝：{detail}。", hint);
    }
}

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Toolkit.App.Services;

/// <summary>
/// 单实例：程序已经在运行时，再次启动只是把那个实例的窗口请到前台，然后自己退出
/// （「关闭按钮 = 最小化到托盘」之后，用户以为程序关了又去双击 exe，不该开出第二个）。
/// 提权重启是「先启动新进程、旧进程再退出」，新进程会等一小会儿，看旧实例是不是正在退出。
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SingleInstance
{
    // Local\ = 只在当前登录会话里有效，不同用户互不影响
    private const string MutexName = @"Local\SystemToolkit.SingleInstance";
    private const string ActivateEventName = @"Local\SystemToolkit.Activate";
    private const string MainWindowTitle = "系统管理工具集";

    /// <summary>前一个实例没放手的等待时间：正常情况下它只在提权重启时短暂存在</summary>
    private static readonly TimeSpan TakeOverTimeout = TimeSpan.FromSeconds(4);

    private static Mutex? _mutex;
    private static EventWaitHandle? _activateEvent;
    private static RegisteredWaitHandle? _registration;

    /// <summary>另一个实例要求把窗口拿到前台。在线程池线程上触发，界面要切回主线程。</summary>
    public static event Action? ActivationRequested;

    /// <summary>
    /// 争取成为唯一的实例。返回 true = 本实例是唯一的（或者前一个正在退出，已经接管了它）；
    /// false = 已经有一个在跑，已经请它把窗口拿到前台，调用方直接退出。
    /// </summary>
    public static bool TryBecomePrimary()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            try
            {
                if (!_mutex.WaitOne(TakeOverTimeout))
                {
                    // 等了这么久还没放手：确实有一个在跑
                    GrantForegroundRights();
                    if (EventWaitHandle.TryOpenExisting(ActivateEventName, out var evt))
                    {
                        using (evt) evt.Set();
                    }
                    return false;
                }
            }
            catch (AbandonedMutexException)
            {
                // 前一个实例没正常释放就没了（被结束、崩溃）：所有权已经归本实例
            }
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _registration = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent, (_, _) => ActivationRequested?.Invoke(), null, Timeout.Infinite, executeOnlyOnce: false);
        return true;
    }

    /// <summary>
    /// 把「可以把自己切到前台」的权利让给已经在跑的那个实例。Windows 不许后台进程抢前台，
    /// 新启动的这个进程有这份权利（是用户亲手启动的），不让出去的话旧实例只会闪一下任务栏。
    /// </summary>
    private static void GrantForegroundRights()
    {
        var hwnd = FindWindow(null, MainWindowTitle);
        if (hwnd == IntPtr.Zero) return;
        if (GetWindowThreadProcessId(hwnd, out var pid) != 0) AllowSetForegroundWindow(pid);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);
}

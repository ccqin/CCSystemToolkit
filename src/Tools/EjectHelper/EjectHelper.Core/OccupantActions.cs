using System.Diagnostics;
using System.Runtime.InteropServices;

namespace EjectHelper.Core;

public sealed record ActionResult(bool Ok, string Message);

public sealed record ForceCloseResult(int Closed, int Skipped, int Failed, string Message)
{
    public bool Ok => Closed > 0 && Failed == 0;
}

/// <summary>清理占用的几种手段，按"温和 → 粗暴"排列。</summary>
public static class OccupantActions
{
    /// <summary>优雅关闭：给主窗口发关闭消息，等它自己退出。资源管理器不适用（它的主窗口是任务栏，关了也不退出）。</summary>
    public static ActionResult GracefulClose(LockingProcess process, int waitMilliseconds = 5000)
    {
        try
        {
            using var proc = Process.GetProcessById(process.Pid);
            if (proc.HasExited) return new ActionResult(true, $"{process.ProcessName} 已经退出。");
            if (!proc.CloseMainWindow())
                return new ActionResult(false, $"{process.ProcessName} 没有可以关闭的主窗口（后台进程 / 服务只能结束）。");
            if (proc.WaitForExit(waitMilliseconds)) return new ActionResult(true, $"{process.ProcessName} 已关闭。");
            return new ActionResult(false, $"{process.ProcessName} 收到关闭请求后 {waitMilliseconds / 1000} 秒内没有退出（可能弹了确认框，或有未保存的内容）。");
        }
        catch (ArgumentException)
        {
            return new ActionResult(true, $"{process.ProcessName} 已经退出。");
        }
        catch (Exception ex)
        {
            return new ActionResult(false, $"关闭 {process.ProcessName} 失败：{ex.Message}");
        }
    }

    /// <summary>结束进程（不动进程树里的子进程）。</summary>
    public static ActionResult Kill(LockingProcess process)
    {
        try
        {
            using var proc = Process.GetProcessById(process.Pid);
            if (!proc.HasExited) proc.Kill();
            if (proc.WaitForExit(5000)) return new ActionResult(true, $"已结束 {process.ProcessName}（PID {process.Pid}）。");
            return new ActionResult(false, $"{process.ProcessName} 结束后 5 秒内没有退出。");
        }
        catch (ArgumentException)
        {
            return new ActionResult(true, $"{process.ProcessName} 已经退出。");
        }
        catch (Exception ex)
        {
            return new ActionResult(false, $"结束 {process.ProcessName} 失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 强制关闭该进程里指向这个设备的句柄（DuplicateHandle + DUPLICATE_CLOSE_SOURCE）。
    /// 对方进程可能因此出错——这是 Unlocker / USB Safely Remove 的做法，界面上必须二次确认。
    /// </summary>
    public static ForceCloseResult ForceCloseHandles(LockingProcess process, StorageDevice device)
    {
        var targets = VolumeHandleScanner.BuildTargets(device);
        var current = Native.GetCurrentProcess();
        var hp = Native.OpenProcess(Native.PROCESS_DUP_HANDLE, false, process.Pid);
        if (hp == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            return new ForceCloseResult(0, 0, process.Handles.Count,
                $"打不开 {process.ProcessName}（PID {process.Pid}）的句柄表（错误 {error}）"
                + (Privilege.IsElevated() ? "：它是受保护的系统进程。" : "：需要管理员权限。"));
        }

        try
        {
            int closed = 0, skipped = 0, failed = 0;
            foreach (var hit in process.Handles)
            {
                // 先复制一份过来核对名字：从扫描到现在，这个句柄值可能已经被对方关掉又分给了别的东西
                if (!Native.DuplicateHandle(hp, hit.Handle, current, out var check, 0, false, Native.DUPLICATE_SAME_ACCESS))
                {
                    skipped++;
                    continue;
                }
                try
                {
                    var name = Native.GetFileType(check) == Native.FILE_TYPE_DISK ? VolumeHandleScanner.QueryName(check) : null;
                    if (name is null || !targets.Any(t => t.Matches(name)))
                    {
                        skipped++;
                        continue;
                    }
                }
                finally
                {
                    Native.CloseHandle(check);
                }

                // DUPLICATE_CLOSE_SOURCE 关掉对方进程里的源句柄；顺手复制到本进程的那份要立刻关掉
                if (Native.DuplicateHandle(hp, hit.Handle, current, out var dup, 0, false,
                        Native.DUPLICATE_CLOSE_SOURCE | Native.DUPLICATE_SAME_ACCESS))
                {
                    if (dup != IntPtr.Zero) Native.CloseHandle(dup);
                    closed++;
                }
                else
                {
                    failed++;
                }
            }

            var message = $"已强制关闭 {process.ProcessName} 的 {closed} 个句柄";
            if (skipped > 0) message += $"，{skipped} 个已经不存在或换了对象（跳过）";
            if (failed > 0) message += $"，{failed} 个关闭失败";
            return new ForceCloseResult(closed, skipped, failed, message + "。");
        }
        finally
        {
            Native.CloseHandle(hp);
        }
    }

    /// <summary>重启资源管理器：资源管理器打开的目录句柄是"设备正在使用"最常见的来源。</summary>
    public static ActionResult RestartExplorer()
    {
        var explorers = Process.GetProcessesByName("explorer");
        var oldIds = explorers.Select(p => p.Id).ToHashSet();
        try
        {
            // 先礼貌地发关闭消息（它会保存窗口布局），等 3 秒，还活着的强杀
            foreach (var p in explorers)
            {
                try { p.CloseMainWindow(); } catch { /* 关不掉就下面杀 */ }
            }
            var deadline = Environment.TickCount64 + 3000;
            while (Environment.TickCount64 < deadline && explorers.Any(p => !p.HasExited))
                Thread.Sleep(150);
            foreach (var p in explorers)
            {
                try { if (!p.HasExited) p.Kill(); } catch { /* 已经退了 */ }
            }

            // Win11 有时会在资源管理器退出后自动拉起一个新的：等一下，已经有了就别再开窗口
            var restarted = false;
            deadline = Environment.TickCount64 + 2000;
            while (Environment.TickCount64 < deadline)
            {
                restarted = Process.GetProcessesByName("explorer").Any(p => !oldIds.Contains(p.Id));
                if (restarted) break;
                Thread.Sleep(200);
            }
            if (!restarted)
            {
                var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            }
            return new ActionResult(true, "资源管理器已重启（打开的文件夹窗口会关闭，任务栏会闪一下）。");
        }
        catch (Exception ex)
        {
            return new ActionResult(false, "重启资源管理器失败：" + ex.Message);
        }
        finally
        {
            foreach (var p in explorers) p.Dispose();
        }
    }
}

using System.Runtime.InteropServices;

namespace EjectHelper.Core;

/// <summary>把 PID 翻成服务显示名（EnumServicesStatusEx；svchost 里的服务靠它才看得出是谁）。结果缓存 10 秒。</summary>
internal static class ServiceMap
{
    private static readonly object Lock = new();
    private static Dictionary<int, string>? _cache;
    private static long _cacheTicks;

    public static string? GetServiceName(int pid)
    {
        var map = Get();
        return map.TryGetValue(pid, out var name) ? name : null;
    }

    private static Dictionary<int, string> Get()
    {
        lock (Lock)
        {
            if (_cache is not null && Environment.TickCount64 - _cacheTicks < 10_000) return _cache;
            _cache = Query() ?? [];
            _cacheTicks = Environment.TickCount64;
            return _cache;
        }
    }

    private static Dictionary<int, string>? Query()
    {
        var scm = Native.OpenSCManagerW(null, null, Native.SC_MANAGER_ENUMERATE_SERVICE);
        if (scm == IntPtr.Zero) return null;
        try
        {
            var size = 128 * 1024;
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var buf = Marshal.AllocHGlobal(size);
                try
                {
                    var resume = 0;
                    if (!Native.EnumServicesStatusExW(scm, Native.SC_STATUS_PROCESS_INFO, Native.SERVICE_WIN32,
                            Native.SERVICE_STATE_ALL, buf, size, out var needed, out var returned, ref resume, null))
                    {
                        var error = Marshal.GetLastWin32Error();
                        if (error is not (Native.ERROR_INSUFFICIENT_BUFFER or Native.ERROR_MORE_DATA)) return null;
                        size = needed + 16 * 1024;
                        continue;
                    }

                    // ENUM_SERVICE_STATUS_PROCESSW：两个指针 + SERVICE_STATUS_PROCESS(40 字节)，dwProcessId 在第 8 个 DWORD
                    var entrySize = 2 * IntPtr.Size + 40;
                    var map = new Dictionary<int, string>();
                    for (var i = 0; i < returned; i++)
                    {
                        var entry = buf + i * entrySize;
                        var pid = Marshal.ReadInt32(entry, 2 * IntPtr.Size + 28);
                        var display = Marshal.PtrToStringUni(Marshal.ReadIntPtr(entry, IntPtr.Size));
                        if (pid > 0 && !string.IsNullOrEmpty(display)) map[pid] = display;
                    }
                    return map;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            return null;
        }
        finally
        {
            Native.CloseServiceHandle(scm);
        }
    }
}

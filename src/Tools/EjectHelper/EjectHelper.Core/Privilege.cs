using System.Runtime.InteropServices;

namespace EjectHelper.Core;

/// <summary>进程令牌相关：是否提权、打开 SeDebugPrivilege。</summary>
internal static class Privilege
{
    /// <summary>当前进程是否以管理员身份运行（TokenElevation）。</summary>
    public static bool IsElevated()
    {
        if (!Native.OpenProcessToken(Native.GetCurrentProcess(), Native.TOKEN_QUERY, out var token)) return false;
        try
        {
            return Native.GetTokenInformation(token, Native.TokenElevation, out var elevation, 4, out _)
                && elevation.TokenIsElevated != 0;
        }
        finally
        {
            Native.CloseHandle(token);
        }
    }

    /// <summary>
    /// 提权运行时打开 SeDebugPrivilege，让 OpenProcess(PROCESS_DUP_HANDLE) 能打开服务 / SYSTEM 进程。
    /// 非管理员没有这个特权，返回 false（扫描照常做，只是那些进程查不了）。
    /// </summary>
    public static bool TryEnableDebugPrivilege()
    {
        if (!IsElevated()) return false;
        if (!Native.OpenProcessToken(Native.GetCurrentProcess(), Native.TOKEN_ADJUST_PRIVILEGES, out var token))
            return false;
        try
        {
            if (!Native.LookupPrivilegeValueW(null, "SeDebugPrivilege", out var luid)) return false;
            var tp = new Native.TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Privileges = new Native.LUID_AND_ATTRIBUTES { Luid = luid, Attributes = Native.SE_PRIVILEGE_ENABLED },
            };
            if (!Native.AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) return false;
            // 返回 true 但 LastError = ERROR_NOT_ALL_ASSIGNED(1300) 表示特权没给
            return Marshal.GetLastWin32Error() == 0;
        }
        finally
        {
            Native.CloseHandle(token);
        }
    }
}

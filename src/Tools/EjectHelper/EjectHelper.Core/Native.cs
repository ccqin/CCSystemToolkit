using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace EjectHelper.Core;

/// <summary>
/// 本工具用到的全部原生声明（setupapi / cfgmgr32 / kernel32 / ntdll）。
/// 常量数值取自 Windows SDK 10.0.26100 头文件（winioctl.h / cfgmgr32.h），不是凭记忆写的。
/// </summary>
internal static class Native
{
    // ===== setupapi：设备接口枚举 =====
    internal const uint DIGCF_PRESENT = 0x2;
    internal const uint DIGCF_DEVICEINTERFACE = 0x10;
    internal const uint DIGCF_ALLCLASSES = 0x4;
    internal const uint SPDRP_DEVICEDESC = 0x0;
    internal const uint SPDRP_FRIENDLYNAME = 0xC;
    internal static readonly Guid GUID_DEVINTERFACE_DISK = new("53F56307-B6BF-11D0-94F2-00A0C91EFB8B");
    internal static readonly Guid GUID_DEVINTERFACE_VOLUME = new("53F5630D-B6BF-11D0-94F2-00A0C91EFB8B");

    [StructLayout(LayoutKind.Sequential)]
    internal struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public nuint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public nuint Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    internal static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    internal static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfoData, ref Guid interfaceClassGuid,
        uint memberIndex, ref SP_DEVICE_INTERFACE_DATA data);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data,
        IntPtr detailData, uint detailSize, out uint requiredSize, ref SP_DEVINFO_DATA devInfoData);

    [DllImport("setupapi.dll")]
    internal static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string deviceId, IntPtr hwndParent, uint openFlags,
        ref SP_DEVINFO_DATA data);

    /// <summary>取设备注册表属性；DEVICEDESC / FRIENDLYNAME 的"@inf,%id%;名称"间接字符串会被解析成最终名称。</summary>
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, uint property,
        out uint propertyRegDataType, IntPtr propertyBuffer, uint propertyBufferSize, out uint requiredSize);

    // ===== cfgmgr32：设备树属性 / 弹出 / 通知 =====
    internal const int CR_SUCCESS = 0x00;
    internal const int CR_NO_SUCH_DEVNODE = 0x0D;
    internal const int CR_REMOVE_VETOED = 0x17;
    internal const int CR_BUFFER_SMALL = 0x1A;
    internal const int CR_ACCESS_DENIED = 0x33;

    internal const uint CM_DRP_DEVICEDESC = 0x0;
    internal const uint CM_DRP_FRIENDLYNAME = 0xD;
    internal const uint CM_DRP_CAPABILITIES = 0x10;
    internal const uint CM_DRP_ENUMERATOR_NAME = 0x17;
    internal const uint CM_DRP_REMOVAL_POLICY = 0x20;

    internal const uint CM_DEVCAP_REMOVABLE = 0x4;
    internal const uint CM_LOCATE_DEVNODE_NORMAL = 0;

    /// <summary>DEVPKEY（DEVPKEY_Device_BusReportedDeviceDesc 用来取 USB 总线上报的产品名）。</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct DEVPROPKEY
    {
        public Guid FormatId;
        public uint Pid;
    }

    internal static readonly DEVPROPKEY DEVPKEY_Device_BusReportedDeviceDesc = new()
    {
        FormatId = new Guid("540B947E-8B40-45BC-A8A2-6A0B894CBDA2"), Pid = 4,
    };

    /// <summary>CM_NOTIFY_FILTER：大小 416（联合体里最大的是 WCHAR InstanceId[200]）。</summary>
    [StructLayout(LayoutKind.Explicit, Size = 416, CharSet = CharSet.Unicode)]
    internal struct CM_NOTIFY_FILTER
    {
        [FieldOffset(0)] public uint cbSize;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(8)] public int FilterType;   // CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE = 0
        [FieldOffset(12)] public uint Reserved;
        [FieldOffset(16)] public Guid ClassGuid;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate int CM_NOTIFY_CALLBACK(IntPtr hNotify, IntPtr context, int action, IntPtr eventData, int eventDataSize);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_IDW")]
    internal static extern int CM_Get_Device_IDW(uint devInst, StringBuilder buffer, int bufferLen, uint flags);

    [DllImport("cfgmgr32.dll")]
    internal static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_DevNode_Registry_PropertyW")]
    internal static extern int CM_Get_DevNode_Registry_PropertyW(uint devInst, uint property, out uint regDataType,
        IntPtr buffer, ref uint length, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_DevNode_PropertyW")]
    internal static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY key, out uint propertyType,
        IntPtr buffer, ref uint bufferSize, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Request_Device_EjectW")]
    internal static extern int CM_Request_Device_EjectW(uint devInst, out int vetoType, StringBuilder vetoName,
        int nameLength, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Locate_DevNodeW")]
    internal static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll")]
    internal static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);

    // cfg.h CM_PROB_*：弹出后设备节点会带着 HELD_FOR_EJECT 留在设备树里（本机实测）
    internal const uint CM_PROB_DEVICE_NOT_THERE = 0x18;
    internal const uint CM_PROB_PHANTOM = 0x2D;
    internal const uint CM_PROB_HELD_FOR_EJECT = 0x2F;

    [DllImport("cfgmgr32.dll")]
    internal static extern int CM_Register_Notification(ref CM_NOTIFY_FILTER filter, IntPtr context,
        CM_NOTIFY_CALLBACK callback, out IntPtr notifyContext);

    [DllImport("cfgmgr32.dll")]
    internal static extern int CM_Unregister_Notification(IntPtr notifyContext);

    // ===== kernel32：设备 IOCTL / 卷信息 / 进程与句柄 =====
    internal const uint FILE_SHARE_READ = 1;
    internal const uint FILE_SHARE_WRITE = 2;
    internal const uint OPEN_EXISTING = 3;
    internal const int ERROR_INSUFFICIENT_BUFFER = 122;
    internal const int ERROR_MORE_DATA = 234;

    // winioctl.h（IOCTL_STORAGE_BASE = 0x2D，IOCTL_DISK_BASE = 0x07，IOCTL_VOLUME_BASE = 0x56）
    internal const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400;          // FILE_ANY_ACCESS
    internal const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x2D1080;       // FILE_ANY_ACCESS
    internal const uint IOCTL_STORAGE_GET_HOTPLUG_INFO = 0x2D0C14;        // FILE_ANY_ACCESS
    internal const uint IOCTL_DISK_GET_DRIVE_GEOMETRY = 0x70000;          // FILE_ANY_ACCESS（不带 EX 的；EX 版在 0 权限句柄上被拒）
    internal const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x560000;  // FILE_ANY_ACCESS

    internal const uint DRIVE_REMOVABLE = 2;
    internal const uint DRIVE_FIXED = 3;

    internal const uint PROCESS_DUP_HANDLE = 0x40;
    internal const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    internal const uint DUPLICATE_CLOSE_SOURCE = 1;
    internal const uint DUPLICATE_SAME_ACCESS = 2;
    internal const uint FILE_TYPE_DISK = 1;

    internal const uint TOKEN_ADJUST_PRIVILEGES = 0x20;
    internal const uint SE_PRIVILEGE_ENABLED = 2;

    [StructLayout(LayoutKind.Sequential)]
    internal struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct LUID_AND_ATTRIBUTES
    {
        public LUID Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID_AND_ATTRIBUTES Privileges;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? inBuf, int inSize,
        IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll")]
    internal static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    internal static extern uint GetLogicalDrives();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern uint QueryDosDeviceW(string name, StringBuilder buf, int max);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool GetVolumeInformationW(string root, StringBuilder name, int nameLen, out uint serial,
        out uint maxLen, out uint flags, StringBuilder fs, int fsLen);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool GetDiskFreeSpaceExW(string dir, out ulong freeAvail, out ulong total, out ulong totalFree);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    internal static extern uint GetDriveTypeW(string root);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool DuplicateHandle(IntPtr srcProc, IntPtr src, IntPtr dstProc, out IntPtr dst,
        uint access, bool inherit, uint options);

    [DllImport("kernel32.dll")]
    internal static extern uint GetFileType(IntPtr h);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool QueryFullProcessImageNameW(IntPtr hProc, uint flags, StringBuilder buf, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool OpenProcessToken(IntPtr hProc, uint access, out IntPtr token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool LookupPrivilegeValueW(string? system, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    internal static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES newState,
        int len, IntPtr prev, IntPtr retLen);

    [StructLayout(LayoutKind.Sequential)]
    internal struct TOKEN_ELEVATION
    {
        public uint TokenIsElevated;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    internal static extern bool GetTokenInformation(IntPtr token, int tokenInformationClass, out TOKEN_ELEVATION info,
        int len, out int returnLen);

    // ===== advapi32：服务枚举（把 PID 翻成服务显示名） =====
    internal const uint SC_MANAGER_ENUMERATE_SERVICE = 0x4;
    internal const int SC_STATUS_PROCESS_INFO = 0;
    internal const uint SERVICE_WIN32 = 0x30;
    internal const uint SERVICE_STATE_ALL = 3;
    internal const int TOKEN_QUERY = 0x8;
    internal const int TokenElevation = 20;

    [StructLayout(LayoutKind.Sequential)]
    internal struct SERVICE_STATUS_PROCESS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
        public uint dwProcessId;
        public uint dwServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ENUM_SERVICE_STATUS_PROCESSW
    {
        public IntPtr lpServiceName;
        public IntPtr lpDisplayName;
        public SERVICE_STATUS_PROCESS ServiceStatusProcess;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern IntPtr OpenSCManagerW(string? machine, string? database, uint desiredAccess);

    [DllImport("advapi32.dll")]
    internal static extern bool CloseServiceHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern bool EnumServicesStatusExW(IntPtr hSCManager, int infoLevel, uint dwServiceType,
        uint dwServiceState, IntPtr services, int cbBufSize, out int bytesNeeded, out int servicesReturned,
        ref int resumeHandle, string? groupName);

    // ===== ntdll：系统句柄表 / 对象名 =====
    /// <summary>SystemExtendedHandleInformation（条目带 ObjectTypeIndex，比老的 SystemHandleInformation 好过滤类型）。</summary>
    internal const int SystemExtendedHandleInformation = 64;
    internal const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);

    /// <summary>NtQueryObject 的 OBJECT_INFORMATION_CLASS：1 = ObjectNameInformation。</summary>
    internal const int ObjectNameInformation = 1;

    /// <summary>NtQueryInformationFile 的 FILE_INFORMATION_CLASS：5 = FileStandardInformation（判断是不是目录）。</summary>
    internal const int FileStandardInformation = 5;

    [StructLayout(LayoutKind.Sequential)]
    internal struct IO_STATUS_BLOCK
    {
        public nint Status;
        public nint Information;
    }

    [DllImport("ntdll.dll")]
    internal static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int returnLen);

    [DllImport("ntdll.dll")]
    internal static extern int NtQueryObject(IntPtr h, int cls, IntPtr buf, int len, out int returnLen);

    [DllImport("ntdll.dll")]
    internal static extern int NtQueryInformationFile(IntPtr h, out IO_STATUS_BLOCK iosb, IntPtr buf, int len, int cls);
}

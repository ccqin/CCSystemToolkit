using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace EjectHelper.Core;

/// <summary>
/// 枚举可弹出的存储设备：SetupAPI 列磁盘接口 → IOCTL 查总线 / 热插拔 / 存储描述符 →
/// 沿设备树父链找带 CM_DEVCAP_REMOVABLE 的祖先（弹出目标）→ 盘符按"卷的磁盘区间"归到磁盘 → 按弹出目标分组。
/// 不用 WMI：毫秒级，UAS（磁盘节点是 SCSI\DISK…）、多槽读卡器、多分区都能正确归到一个设备。
/// 方案参考开源 UsbEject（Simon Mourier）。
/// </summary>
public static class DeviceScanner
{
    private sealed class DiskEntry
    {
        public string Path = "";
        public uint DevInst;
        public string DeviceId = "";
        public int DiskNumber = -1;
        public uint BusType;
        public bool RemovableMedia, DeviceHotplug;
        public long Size;
        public string Vendor = "", Product = "", Serial = "";
        public string? EjectDeviceId;
        public uint EjectDevInst;
        public string EjectTargetName = "", BusReportedName = "", Chain = "";

        /// <summary>各步 IOCTL 的失败原因（诊断输出用）。</summary>
        public readonly List<string> Errors = [];

        /// <summary>设备管理器里的显示名（已解析）。</summary>
        public string Name = "";
    }

    public static List<StorageDevice> Scan()
    {
        var disks = EnumerateDisks();
        using var props = new DevicePropertyReader();
        foreach (var d in disks) Fill(d, props);

        var candidates = disks.Where(IsCandidate).ToList();
        if (candidates.Count == 0) return [];

        // 盘符 → 磁盘号 → 卷
        var wantedDisks = candidates.Select(d => d.DiskNumber).Where(n => n >= 0).ToHashSet();
        var volumesByDisk = MapVolumes(wantedDisks);

        var devices = new List<StorageDevice>();
        foreach (var group in candidates.GroupBy(d => d.EjectDevInst != 0 ? "e" + d.EjectDevInst : "d" + d.DevInst))
        {
            var first = group.First();
            var device = new StorageDevice
            {
                EjectDeviceId = first.EjectDeviceId,
                EjectDevInst = first.EjectDevInst,
                EjectTargetName = first.EjectTargetName,
                BusReportedName = first.BusReportedName,
                DeviceChain = first.Chain,
                Disks = group.Select(ToDiskInfo).OrderBy(d => d.Size > 0 ? 0 : 1).ToList(),
            };
            foreach (var d in group)
                if (d.DiskNumber >= 0 && volumesByDisk.TryGetValue(d.DiskNumber, out var vols))
                    device.Volumes.AddRange(vols);
            device.Volumes.Sort((a, b) => string.CompareOrdinal(a.DriveLetter, b.DriveLetter));
            devices.Add(device);
        }
        return devices.OrderBy(d => d.DriveLettersText, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// 诊断：每个磁盘节点一行（包括内置盘），说明它为什么进 / 不进可弹出列表。
    /// </summary>
    public static List<string> DescribeAllDisks()
    {
        var rows = new List<string>();
        using var props = new DevicePropertyReader();
        foreach (var d in EnumerateDisks())
        {
            Fill(d, props);
            rows.Add($"{d.DeviceId}  磁盘#{d.DiskNumber}  总线={StorageDevice.BusTypeToText(d.BusType)}({d.BusType})  " +
                     $"可移动介质={d.RemovableMedia}  热插拔={d.DeviceHotplug}  容量={StorageDevice.FormatBytes(d.Size)}  " +
                     $"弹出目标={(d.EjectDeviceId ?? "无")}  候选={IsCandidate(d)}" +
                     (d.Errors.Count > 0 ? "  失败：" + string.Join(",", d.Errors) : ""));
        }
        return rows;
    }

    private static DiskInfo ToDiskInfo(DiskEntry d) => new()
    {
        DeviceId = d.DeviceId,
        DevInst = d.DevInst,
        DiskNumber = d.DiskNumber,
        Name = d.Name,
        BusType = d.BusType,
        RemovableMedia = d.RemovableMedia,
        DeviceHotplug = d.DeviceHotplug,
        Size = d.Size,
        Vendor = d.Vendor,
        Product = d.Product,
        Serial = d.Serial,
    };

    /// <summary>显示名 = 存储描述符的 厂商 + 产品（"磁盘管理"里也是这么拼的）；都没有时退回设备管理器里的友好名。</summary>
    private static string ComposeDiskName(DiskEntry d, DevicePropertyReader props)
    {
        var composed = string.Join(" ", new[] { d.Vendor, d.Product }.Where(s => s.Length > 0));
        return composed.Length > 0 ? composed : props.GetName(d.DeviceId);
    }

    /// <summary>
    /// 读"已解析"的设备名：SetupDiGetDeviceRegistryProperty 会把"@inf,%id%;名称"这种间接字符串翻成最终名称；
    /// CM_DRP_FRIENDLYNAME / CM_DRP_DEVICEDESC 给的是原文（USB 设备往往是间接形式，直接显示就是空的）。
    /// 一个设备信息集管所有查询，用完 Dispose。
    /// </summary>
    private sealed class DevicePropertyReader : IDisposable
    {
        private readonly IntPtr _set;

        public DevicePropertyReader()
        {
            var anyClass = Guid.Empty;
            _set = Native.SetupDiGetClassDevs(ref anyClass, IntPtr.Zero, IntPtr.Zero,
                Native.DIGCF_ALLCLASSES | Native.DIGCF_PRESENT);
        }

        /// <summary>友好名，没有就设备描述；设备不存在 / 打不开给空串。</summary>
        public string GetName(string deviceId)
        {
            if (_set == new IntPtr(-1) || deviceId.Length == 0) return "";
            var did = new Native.SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<Native.SP_DEVINFO_DATA>() };
            if (!Native.SetupDiOpenDeviceInfoW(_set, deviceId, IntPtr.Zero, 0, ref did)) return "";
            var friendly = GetString(did, Native.SPDRP_FRIENDLYNAME);
            return friendly.Length > 0 ? friendly : GetString(did, Native.SPDRP_DEVICEDESC);
        }

        private string GetString(Native.SP_DEVINFO_DATA did, uint property)
        {
            Native.SetupDiGetDeviceRegistryPropertyW(_set, ref did, property, out _, IntPtr.Zero, 0, out var required);
            if (required == 0) return "";
            var buf = Marshal.AllocHGlobal((int)required);
            try
            {
                if (!Native.SetupDiGetDeviceRegistryPropertyW(_set, ref did, property, out _, buf, required, out _))
                    return "";
                var text = Marshal.PtrToStringUni(buf) ?? "";
                var end = text.IndexOf('\0');
                return end >= 0 ? text[..end] : text;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        public void Dispose()
        {
            if (_set != new IntPtr(-1)) Native.SetupDiDestroyDeviceInfoList(_set);
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>列出当前在位的磁盘设备接口（GUID_DEVINTERFACE_DISK），拿到接口路径和设备节点。</summary>
    private static List<DiskEntry> EnumerateDisks()
    {
        var disks = new List<DiskEntry>();
        var guid = Native.GUID_DEVINTERFACE_DISK;
        var set = Native.SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero,
            Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
        if (set == new IntPtr(-1))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "枚举磁盘设备接口失败（SetupDiGetClassDevs）。");
        try
        {
            for (uint index = 0; ; index++)
            {
                var ifd = new Native.SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<Native.SP_DEVICE_INTERFACE_DATA>() };
                if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref ifd))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (index == 0 && error != 259) // 第一项就不是 ERROR_NO_MORE_ITEMS = 枚举本身出错
                        throw new Win32Exception(error, "枚举磁盘设备接口失败（SetupDiEnumDeviceInterfaces）。");
                    break;
                }
                var did = new Native.SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<Native.SP_DEVINFO_DATA>() };
                Native.SetupDiGetDeviceInterfaceDetailW(set, ref ifd, IntPtr.Zero, 0, out var required, ref did);
                if (required == 0) continue;
                var buf = Marshal.AllocHGlobal((int)required);
                try
                {
                    // cbSize = sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W)：C 的 sizeof 含尾部填充，x64 上是 8。
                    // 网上常见的"4 + sizeof(WCHAR) = 6"在本机实测报 1784（ERROR_INVALID_USER_BUFFER）。
                    Marshal.WriteInt32(buf, 8);
                    if (!Native.SetupDiGetDeviceInterfaceDetailW(set, ref ifd, buf, required, out _, ref did)) continue;
                    var path = Marshal.PtrToStringUni(buf + 4) ?? "";
                    var id = new StringBuilder(1024);
                    var deviceId = Native.CM_Get_Device_IDW(did.DevInst, id, id.Capacity, 0) == Native.CR_SUCCESS
                        ? id.ToString() : "";
                    disks.Add(new DiskEntry { Path = path, DevInst = did.DevInst, DeviceId = deviceId });
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
        }
        finally
        {
            Native.SetupDiDestroyDeviceInfoList(set);
        }
        return disks;
    }

    /// <summary>补齐一个磁盘节点的属性：存储描述符、磁盘号、热插拔、容量、显示名、弹出目标。</summary>
    private static void Fill(DiskEntry d, DevicePropertyReader props)
    {
        // 以 0 访问权限打开：普通用户打不开磁盘接口的读权限（内置盘、USB 盘都报 5），
        // 而下面几个 IOCTL 在 0 权限句柄上就能用（本机实测，Windows 26300）。
        using var h = Native.CreateFileW(d.Path, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
            IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            d.Errors.Add($"open={Marshal.GetLastWin32Error()}");
        }
        else
        {
            // STORAGE_PROPERTY_QUERY{ PropertyId = StorageDeviceProperty, QueryType = PropertyStandardQuery,
            // AdditionalParameters } 全零。输入缓冲必须给满 12 字节：只给 8 字节（头文件里 STORAGE_PROPERTY_HEADER
            // 的大小）本机实测报 24（ERROR_BAD_LENGTH）——驱动按 STORAGE_PROPERTY_QUERY 的长度校验。
            if (TryIoctl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, new byte[12], 4096, out var desc, out var error)
                && desc.Length >= 36)
            {
                // STORAGE_DEVICE_DESCRIPTOR：RemovableMedia@10，VendorIdOffset@12，ProductIdOffset@16，
                // SerialNumberOffset@24，BusType@28（偏移按头文件顺序核对过）
                d.RemovableMedia = desc[10] != 0;
                d.BusType = BitConverter.ToUInt32(desc, 28);
                d.Vendor = ReadAsciiZ(desc, BitConverter.ToInt32(desc, 12));
                d.Product = ReadAsciiZ(desc, BitConverter.ToInt32(desc, 16));
                d.Serial = ReadAsciiZ(desc, BitConverter.ToInt32(desc, 24));
            }
            else d.Errors.Add($"desc={error}/{desc.Length}");

            if (TryIoctl(h, Native.IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 12, out var num, out _))
            {
                if (num.Length >= 8) d.DiskNumber = BitConverter.ToInt32(num, 4);
                else d.Errors.Add($"devnum-len={num.Length}");
            }
            else d.Errors.Add($"devnum={Marshal.GetLastWin32Error()}");

            if (TryIoctl(h, Native.IOCTL_STORAGE_GET_HOTPLUG_INFO, null, 8, out var hot, out _))
            {
                if (hot.Length >= 7)
                {
                    d.DeviceHotplug = hot[6] != 0; // STORAGE_HOTPLUG_INFO.DeviceHotplug
                    if (desc.Length < 36) d.RemovableMedia = hot[4] != 0; // 没读到描述符时用 MediaRemovable
                }
                else d.Errors.Add($"hotplug-len={hot.Length}");
            }
            else d.Errors.Add($"hotplug={Marshal.GetLastWin32Error()}");

            // DISK_GEOMETRY：Cylinders@0、TracksPerCylinder@12、SectorsPerTrack@16、BytesPerSector@20。
            // （GET_DRIVE_GEOMETRY_EX 在 0 权限句柄上被拒绝，报 5；不带 EX 的这个可以用。）
            if (TryIoctl(h, Native.IOCTL_DISK_GET_DRIVE_GEOMETRY, null, 24, out var geo, out _) && geo.Length >= 24)
            {
                var cylinders = BitConverter.ToInt64(geo, 0);
                var tracks = BitConverter.ToUInt32(geo, 12);
                var sectors = BitConverter.ToUInt32(geo, 16);
                var bytesPerSector = BitConverter.ToUInt32(geo, 20);
                if (cylinders > 0 && tracks > 0 && sectors > 0 && bytesPerSector > 0)
                    d.Size = cylinders * tracks * sectors * bytesPerSector;
            }
            else d.Errors.Add($"geo={Marshal.GetLastWin32Error()}");
        }

        d.Name = ComposeDiskName(d, props);
        FindEjectTarget(d);
        if (d.EjectDevInst != 0)
        {
            d.EjectTargetName = props.GetName(d.EjectDeviceId ?? "");
            d.BusReportedName = GetBusReportedName(d.EjectDevInst)
                ?? (Native.CM_Get_Parent(out var grand, d.EjectDevInst, 0) == Native.CR_SUCCESS ? GetBusReportedName(grand) : null)
                ?? "";
        }
    }

    /// <summary>沿父链往上，自己或祖先里第一个带 CM_DEVCAP_REMOVABLE 的节点就是弹出目标（与 UsbEject 同逻辑）。</summary>
    private static void FindEjectTarget(DiskEntry d)
    {
        var chain = new StringBuilder();
        var current = d.DevInst;
        for (var depth = 0; depth < 16 && current != 0; depth++)
        {
            var caps = GetDevNodeUInt(current, Native.CM_DRP_CAPABILITIES);
            var id = GetDeviceId(current);
            var removable = (caps & Native.CM_DEVCAP_REMOVABLE) != 0;
            chain.Append(' ', depth * 2).Append(depth == 0 ? "磁盘 " : "↑ ").Append(id)
                .Append(removable ? "  [可移动 → 弹出目标]" : "").AppendLine();
            if (removable)
            {
                d.EjectDevInst = current;
                d.EjectDeviceId = id;
                break;
            }
            if (Native.CM_Get_Parent(out var parent, current, 0) != Native.CR_SUCCESS) break;
            current = parent;
        }
        d.Chain = chain.ToString().TrimEnd();
    }

    /// <summary>
    /// 候选条件：USB / 1394 / SD / MMC 总线，或设备报告可热插拔 / 介质可移动，或设备树上有可弹出的祖先。
    /// 内置的 SATA / NVMe 盘三者都不满足，不会出现在列表里。VHD / ImDisk 这类虚拟盘要同时有可弹出祖先才算。
    /// </summary>
    private static bool IsCandidate(DiskEntry d)
    {
        var hotplugBus = d.BusType is 7 or 4 or 12 or 13; // BusTypeUsb / 1394 / Sd / Mmc
        var removable = hotplugBus || d.DeviceHotplug || d.RemovableMedia || d.EjectDevInst != 0;
        var virtualDisk = d.BusType is 14 or 15; // BusTypeVirtual / FileBackedVirtual
        return removable && (!virtualDisk || d.EjectDevInst != 0);
    }

    /// <summary>每个盘符 → 它所在磁盘的编号（按卷的磁盘区间，跨盘的卷会把多个磁盘号都带上）。</summary>
    private static Dictionary<int, List<VolumeInfo>> MapVolumes(HashSet<int> wantedDisks)
    {
        var result = new Dictionary<int, List<VolumeInfo>>();
        var mask = Native.GetLogicalDrives();
        for (var i = 0; i < 26; i++)
        {
            if ((mask & (1u << i)) == 0) continue;
            var letter = ((char)('A' + i)).ToString();
            var root = letter + @":\";
            if (Native.GetDriveTypeW(root) == 4) continue; // 网络盘不碰：查询可能卡住

            var onDisks = GetVolumeDisks(letter).Where(wantedDisks.Contains).ToArray();
            if (onDisks.Length == 0) continue;
            var volume = BuildVolume(letter, root);
            foreach (var diskNumber in onDisks)
            {
                if (!result.TryGetValue(diskNumber, out var list)) result[diskNumber] = list = [];
                list.Add(volume);
            }
        }
        return result;
    }

    private static int[] GetVolumeDisks(string letter)
    {
        using var h = Native.CreateFileW(@"\\.\" + letter + ":", 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
            IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return [];

        // VOLUME_DISK_EXTENTS：NumberOfDiskExtents@0，DISK_EXTENT[从 8 开始，每个 24 字节，DiskNumber 在开头]
        if (TryIoctl(h, Native.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 8 + 24 * 32, out var ext, out _)
            && ext.Length >= 8)
        {
            var count = BitConverter.ToInt32(ext, 0);
            var numbers = new List<int>(count);
            for (var i = 0; i < count && 8 + (i + 1) * 24 <= ext.Length; i++)
                numbers.Add(BitConverter.ToInt32(ext, 8 + i * 24));
            if (numbers.Count > 0) return numbers.ToArray();
        }
        // 退路：IOCTL_STORAGE_GET_DEVICE_NUMBER（单盘卷）
        return TryIoctl(h, Native.IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 12, out var num, out _) && num.Length >= 8
            ? [BitConverter.ToInt32(num, 4)]
            : [];
    }

    private static VolumeInfo BuildVolume(string letter, string root)
    {
        var nt = new StringBuilder(1024);
        var ntDevice = Native.QueryDosDeviceW(letter + ":", nt, nt.Capacity) > 0 ? nt.ToString() : "";

        var label = new StringBuilder(261);
        var fs = new StringBuilder(261);
        var hasInfo = Native.GetVolumeInformationW(root, label, label.Capacity, out _, out _, out _, fs, fs.Capacity);
        Native.GetDiskFreeSpaceExW(root, out var free, out var total, out _);

        return new VolumeInfo
        {
            DriveLetter = letter + ":",
            RootPath = root,
            NtDevice = ntDevice,
            VolumeLabel = hasInfo ? label.ToString() : "",
            FileSystem = hasInfo ? fs.ToString() : "",
            TotalBytes = (long)total,
            FreeBytes = (long)free,
            IsRemovableDriveType = Native.GetDriveTypeW(root) == Native.DRIVE_REMOVABLE,
        };
    }

    // ===== cfgmgr32 属性读取小工具 =====

    private static string GetDeviceId(uint devInst)
    {
        var sb = new StringBuilder(1024);
        return Native.CM_Get_Device_IDW(devInst, sb, sb.Capacity, 0) == Native.CR_SUCCESS ? sb.ToString() : "";
    }

    private static string GetDevNodeString(uint devInst, uint property)
    {
        var length = 0u;
        var cr = Native.CM_Get_DevNode_Registry_PropertyW(devInst, property, out _, IntPtr.Zero, ref length, 0);
        if (length == 0) return "";
        var buf = Marshal.AllocHGlobal((int)length);
        try
        {
            cr = Native.CM_Get_DevNode_Registry_PropertyW(devInst, property, out _, buf, ref length, 0);
            if (cr != Native.CR_SUCCESS || length < 2) return "";
            var text = Marshal.PtrToStringUni(buf, (int)(length / 2) - 1) ?? ""; // 长度含结尾的 NUL
            // REG_MULTI_SZ 取第一段
            var end = text.IndexOf('\0');
            return end >= 0 ? text[..end] : text;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static uint GetDevNodeUInt(uint devInst, uint property)
    {
        var length = 4u;
        var buf = Marshal.AllocHGlobal(4);
        try
        {
            var cr = Native.CM_Get_DevNode_Registry_PropertyW(devInst, property, out _, buf, ref length, 0);
            return cr == Native.CR_SUCCESS && length >= 4 ? (uint)Marshal.ReadInt32(buf) : 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    /// <summary>DEVPKEY_Device_BusReportedDeviceDesc：USB 总线上报的产品名（比如"Generic STORAGE DEVICE"）。</summary>
    private static string? GetBusReportedName(uint devInst)
    {
        var key = Native.DEVPKEY_Device_BusReportedDeviceDesc;
        var size = 0u;
        var cr = Native.CM_Get_DevNode_PropertyW(devInst, ref key, out _, IntPtr.Zero, ref size, 0);
        if (size < 2) return null;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            cr = Native.CM_Get_DevNode_PropertyW(devInst, ref key, out _, buf, ref size, 0);
            if (cr != Native.CR_SUCCESS || size < 2) return null;
            return Marshal.PtrToStringUni(buf, (int)(size / 2) - 1);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    // ===== IOCTL / 字符串小工具 =====

    /// <summary>发 IOCTL：成功把返回的字节拷出来；失败 false（error 是 Win32 错误码）。</summary>
    internal static bool TryIoctl(SafeFileHandle h, uint code, byte[]? input, int outSize, out byte[] data, out int error)
    {
        var buf = Marshal.AllocHGlobal(outSize);
        try
        {
            if (Native.DeviceIoControl(h, code, input, input?.Length ?? 0, buf, outSize, out var returned, IntPtr.Zero))
            {
                returned = Math.Clamp(returned, 0, outSize);
                data = new byte[returned];
                Marshal.Copy(buf, data, 0, data.Length);
                error = 0;
                return true;
            }
            error = Marshal.GetLastWin32Error();
            data = [];
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    /// <summary>描述符里的 ID 字符串：偏移处起、以 NUL 结尾的 ASCII；偏移为 0 表示没有。</summary>
    private static string ReadAsciiZ(byte[] data, int offset)
    {
        if (offset <= 0 || offset >= data.Length) return "";
        var end = offset;
        while (end < data.Length && data[end] != 0) end++;
        return Encoding.ASCII.GetString(data, offset, end - offset).Trim();
    }
}

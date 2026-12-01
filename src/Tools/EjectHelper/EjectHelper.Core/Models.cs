namespace EjectHelper.Core;

/// <summary>一个逻辑卷（有盘符的分区）。</summary>
public sealed class VolumeInfo
{
    /// <summary>盘符，如 "G:"。</summary>
    public required string DriveLetter { get; init; }

    /// <summary>卷根，如 "G:\"。</summary>
    public required string RootPath { get; init; }

    /// <summary>NT 设备名（如 \Device\HarddiskVolume9）。设备每次重新枚举都可能变，只能现查，不能缓存。</summary>
    public required string NtDevice { get; init; }

    public string VolumeLabel { get; init; } = "";
    public string FileSystem { get; init; } = "";
    public long TotalBytes { get; init; }
    public long FreeBytes { get; init; }

    /// <summary>GetDriveType == DRIVE_REMOVABLE（设备自己报告为"可移动介质"，比如 U 盘、读卡器）。</summary>
    public bool IsRemovableDriveType { get; init; }

    public string LabelOrNone => string.IsNullOrWhiteSpace(VolumeLabel) ? "（无卷标）" : VolumeLabel;
}

/// <summary>设备里的一个物理磁盘节点（多槽读卡器会有多个，没插卡的槽位没有介质）。</summary>
public sealed class DiskInfo
{
    /// <summary>磁盘设备实例 ID，如 USBSTOR\Disk&amp;Ven_… 或 SCSI\DISK&amp;VEN_…（UAS 设备走 SCSI 节点）。</summary>
    public required string DeviceId { get; init; }
    public required uint DevInst { get; init; }

    /// <summary>PhysicalDrive 编号；拿不到时为 -1。</summary>
    public required int DiskNumber { get; init; }

    /// <summary>给用户看的名字（存储描述符里的 厂商 + 产品，与"磁盘管理"里的名称一致）。</summary>
    public required string Name { get; init; }

    /// <summary>STORAGE_BUS_TYPE 原始值。</summary>
    public required uint BusType { get; init; }

    /// <summary>介质可移动（光驱、读卡器、U 盘这类；移动硬盘通常是 false）。</summary>
    public required bool RemovableMedia { get; init; }

    /// <summary>设备可热插拔（USB / 1394 等）。</summary>
    public required bool DeviceHotplug { get; init; }

    /// <summary>字节；没有介质的槽位为 0。</summary>
    public required long Size { get; init; }

    public string Vendor { get; init; } = "";
    public string Product { get; init; } = "";
    public string Serial { get; init; } = "";
}

/// <summary>
/// 一个可弹出的存储设备——以"可弹出的那个设备节点"为单位（任务栏"安全删除硬件"列表里的一行），
/// 一个设备可以包含多个磁盘节点（多槽读卡器）和多个卷（多分区）。
/// </summary>
public sealed class StorageDevice
{
    /// <summary>可弹出的设备实例 ID（磁盘节点往上第一个带 CM_DEVCAP_REMOVABLE 的祖先）；null = 系统没把它标记为可移动。</summary>
    public required string? EjectDeviceId { get; init; }

    /// <summary>弹出目标节点的 devInst（0 = 不可弹出）。</summary>
    public required uint EjectDevInst { get; init; }

    /// <summary>弹出目标的名字（设备管理器里的名称，如"USB Attached SCSI (UAS) Mass Storage Device"）。</summary>
    public required string EjectTargetName { get; init; }

    /// <summary>USB 总线上报的产品名（DEVPKEY_Device_BusReportedDeviceDesc），可能为空。</summary>
    public required string BusReportedName { get; init; }

    /// <summary>设备树链（磁盘 → 父 → …），诊断用。</summary>
    public required string DeviceChain { get; init; }

    public required IReadOnlyList<DiskInfo> Disks { get; init; }
    public List<VolumeInfo> Volumes { get; } = [];

    public bool IsEjectable => EjectDevInst != 0;

    /// <summary>主显示名：优先取有介质的磁盘名，其次弹出目标名。</summary>
    public string Name
    {
        get
        {
            var withMedia = Disks.FirstOrDefault(d => d.Size > 0) ?? Disks.FirstOrDefault();
            if (withMedia is { Name.Length: > 0 }) return withMedia.Name;
            return EjectTargetName.Length > 0 ? EjectTargetName : (BusReportedName.Length > 0 ? BusReportedName : "（未知设备）");
        }
    }

    public string DriveLettersText => Volumes.Count == 0 ? "（无盘符）" : string.Join("  ", Volumes.Select(v => v.DriveLetter));

    public long Size => Disks.Sum(d => d.Size);

    /// <summary>设备类型（给用户看的）：按资源管理器的叫法分"可移动磁盘"（U 盘 / 读卡器）和"外置硬盘"，前面带总线。</summary>
    public string Reason
    {
        get
        {
            var disk = Disks.FirstOrDefault(d => d.Size > 0) ?? Disks.FirstOrDefault();
            if (disk is null) return "";
            var bus = BusTypeToText(disk.BusType);
            return disk.RemovableMedia ? $"{bus} 可移动磁盘" : $"{bus} 外置硬盘";
        }
    }

    public IReadOnlyList<int> DiskNumbers => Disks.Select(d => d.DiskNumber).Where(n => n >= 0).ToArray();

    public static string BusTypeToText(uint bus) => bus switch
    {
        4 => "1394",
        7 => "USB",
        12 => "SD",
        13 => "MMC",
        14 or 15 => "虚拟",
        16 => "存储空间",
        17 => "NVMe",
        11 => "SATA",
        1 => "SCSI",
        10 => "SAS",
        9 => "iSCSI",
        _ => $"总线 {bus}",
    };

    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / 1024.0 / 1024 / 1024 / 1024:F2} TB",
        >= 1L << 30 => $"{bytes / 1024.0 / 1024 / 1024:F1} GB",
        >= 1L << 20 => $"{bytes / 1024.0 / 1024:F1} MB",
        > 0 => $"{bytes / 1024.0:F0} KB",
        _ => "",
    };
}

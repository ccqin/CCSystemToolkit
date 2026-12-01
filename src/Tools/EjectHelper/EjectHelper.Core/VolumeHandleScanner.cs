using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace EjectHelper.Core;

/// <summary>句柄扫描的匹配目标：一个卷（或整个物理磁盘）的 NT 设备名。</summary>
public sealed record VolumeTarget(string NtName, string Root, string Kind)
{
    /// <summary>名字是卷本身，或者卷上的文件 / 目录（按 \ 分边界，避免 HarddiskVolume1 误配 HarddiskVolume10）。</summary>
    public bool Matches(string name) =>
        name.Equals(NtName, StringComparison.OrdinalIgnoreCase)
        || (name.Length > NtName.Length && name[NtName.Length] == '\\'
            && name.StartsWith(NtName, StringComparison.OrdinalIgnoreCase));

    /// <summary>NT 路径换成给人看的：卷上的文件给 DOS 路径，卷本身给盘符根；磁盘句柄没有 DOS 名，原样给。</summary>
    public string ToDisplayName(string name)
    {
        if (Root.Length == 0) return name;
        return name.Length == NtName.Length ? Root : Root.TrimEnd('\\') + name[NtName.Length..];
    }
}

/// <summary>一个落在目标设备上的句柄。</summary>
public sealed class HandleHit
{
    public required int Pid { get; init; }
    public required nint Handle { get; init; }
    public required uint Access { get; init; }

    /// <summary>NT 路径（\Device\HarddiskVolume9\dir\file）。</summary>
    public required string NtName { get; init; }

    /// <summary>给人看的路径：G:\dir\file。</summary>
    public required string DisplayName { get; init; }

    /// <summary>文件 / 目录 / 卷（整个分区）/ 磁盘（原始设备）。</summary>
    public required string Kind { get; init; }

    public string HandleText => $"0x{(long)Handle:x}";
}

/// <summary>持有目标设备句柄的进程。</summary>
public sealed class LockingProcess
{
    public required int Pid { get; init; }
    public required string ProcessName { get; init; }
    public string Path { get; init; } = "";
    public string Description { get; init; } = "";
    public string Company { get; init; } = "";

    /// <summary>应用程序 / 资源管理器 / 服务 / 系统进程 / COM 代理主机 / 本程序。</summary>
    public required string Kind { get; init; }

    /// <summary>服务显示名（Kind 为"服务"时）。</summary>
    public string ServiceName { get; init; } = "";

    public required List<HandleHit> Handles { get; init; }

    /// <summary>"目录 ×6、卷 ×2"这样的汇总。</summary>
    public string HandlesSummary =>
        string.Join("、", Handles.GroupBy(h => h.Kind).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} ×{g.Count()}"));

    /// <summary>前几个路径，给列表行用。</summary>
    public string PathsPreview
    {
        get
        {
            var names = Handles.Select(h => h.DisplayName).Distinct().OrderBy(n => n.Length).Take(3);
            var text = string.Join("；", names);
            return Handles.Select(h => h.DisplayName).Distinct().Count() > 3 ? text + " …" : text;
        }
    }
}

/// <summary>一次句柄扫描的结果。</summary>
public sealed class HandleScanResult
{
    public required List<LockingProcess> Processes { get; init; }
    public required int FileHandlesScanned { get; init; }
    public required int UninspectableProcessCount { get; init; }
    public required List<string> UninspectableSample { get; init; }
    public required int StuckHandles { get; init; }
    public required bool IsElevated { get; init; }
    public required TimeSpan Elapsed { get; init; }

    /// <summary>没法扫描时的说明（比如拿不到设备的 NT 设备名）。</summary>
    public string? Note { get; init; }

    public int TotalHandles => Processes.Sum(p => p.Handles.Count);

    public string SummaryText
    {
        get
        {
            if (Note is { } note) return note;
            var sb = new StringBuilder();
            sb.Append($"扫描 {FileHandlesScanned:N0} 个文件句柄，用时 {Elapsed.TotalSeconds:F1} 秒：");
            sb.Append(TotalHandles == 0
                ? "没有进程打开这个设备上的文件"
                : $"{Processes.Count} 个进程、{TotalHandles} 个句柄");
            if (UninspectableProcessCount > 0)
            {
                sb.Append($"；{UninspectableProcessCount} 个进程因权限无法检查");
                if (!IsElevated) sb.Append("（以管理员身份重启可查全）");
            }
            if (StuckHandles > 0) sb.Append($"；{StuckHandles} 个句柄的查询卡住，已跳过");
            return sb.ToString() + "。";
        }
    }
}

/// <summary>
/// 查"谁在占用这个设备"：枚举系统句柄表（NtQuerySystemInformation/SystemExtendedHandleInformation），
/// 把每个文件型句柄复制进本进程、问出 NT 路径（NtQueryObject），按卷的 NT 设备名前缀匹配。
/// 这是 Process Explorer / handle.exe 的做法，也是唯一能查"整个卷"的办法——
/// Restart Manager 只接受文件路径，注册卷根会直接返回错误 5。
///
/// 两个硬约束（本机实测）：
/// ① 名字查询可能永久挂住（实测腾讯元宝进程里的一个句柄，NtQueryInformationFile 同样挂），
///    所以扫描在工作线程里跑，看门狗发现 2 秒没推进就放弃这个线程、从下一个句柄继续；
/// ② 非管理员打不开服务 / SYSTEM / 提权进程（实测 207 个），这些进程查不了，结果里要如实说明。
/// </summary>
public static class VolumeHandleScanner
{
    private const int StallMilliseconds = 2000;
    private const int MaxStuck = 50;

    private readonly record struct Entry(int Pid, nint Handle, uint Access, ushort TypeIndex);
    private sealed record RawHit(int Pid, nint Handle, uint Access, string NtName, VolumeTarget Target, string Kind);
    private sealed record Current(int Pid, nint Handle, uint Access);

    private sealed class ScanState
    {
        public VolumeTarget[] Targets = [];
        public Entry[] Candidates = [];
        public int Next;
        public int Gen;
        public long LastProgress = Environment.TickCount64;
        public volatile bool Done;
        public volatile bool Cancelled;
        public volatile Current Current = new(0, 0, 0);
        public readonly ConcurrentQueue<RawHit> Hits = new();
        public readonly ConcurrentQueue<Current> Stuck = new();
        public readonly ConcurrentDictionary<int, byte> Uninspectable = new();
    }

    /// <summary>现查设备的 NT 设备名：每次重新枚举都可能变（实测同一个读卡器前后两次差了 3 号），不能缓存。</summary>
    public static List<VolumeTarget> BuildTargets(StorageDevice device)
    {
        var targets = new List<VolumeTarget>();
        var sb = new StringBuilder(1024);
        foreach (var v in device.Volumes)
        {
            sb.Clear();
            if (Native.QueryDosDeviceW(v.DriveLetter, sb, sb.Capacity) > 0 && sb.Length > 0)
                targets.Add(new VolumeTarget(sb.ToString(), v.RootPath, "卷"));
        }
        foreach (var diskNumber in device.DiskNumbers)
        {
            sb.Clear();
            if (Native.QueryDosDeviceW("PhysicalDrive" + diskNumber, sb, sb.Capacity) > 0 && sb.Length > 0)
                targets.Add(new VolumeTarget(sb.ToString(), "", "磁盘"));
        }
        return targets;
    }

    public static HandleScanResult Scan(StorageDevice device, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var targets = BuildTargets(device);
        var elevated = Privilege.IsElevated();
        Privilege.TryEnableDebugPrivilege();

        if (targets.Count == 0)
        {
            return new HandleScanResult
            {
                Processes = [], FileHandlesScanned = 0, UninspectableProcessCount = 0, UninspectableSample = [],
                StuckHandles = 0, IsElevated = elevated, Elapsed = sw.Elapsed,
                Note = "拿不到这个设备的 NT 设备名（没有带盘符的卷），无法按名字匹配句柄。",
            };
        }

        // 文件类型索引每次开机固定：开一个自己的文件，到句柄表里找它，拿它的 ObjectTypeIndex
        var probePath = Path.GetTempFileName();
        var probe = File.OpenHandle(probePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        List<Entry> entries;
        int fileIndex;
        try
        {
            entries = GetHandleTable();
            fileIndex = -1;
            foreach (var e in entries)
                if (e.Pid == Environment.ProcessId && e.Handle == probe.DangerousGetHandle()) fileIndex = e.TypeIndex;
        }
        finally
        {
            probe.Dispose();
            File.Delete(probePath);
        }
        if (fileIndex < 0) throw new InvalidOperationException("识别不出文件句柄的类型索引。");

        var state = new ScanState
        {
            Targets = targets.ToArray(),
            Candidates = entries.Where(e => e.TypeIndex == fileIndex).ToArray(),
        };

        StartWorker(state, 0);
        while (!state.Done)
        {
            ct.ThrowIfCancellationRequested();
            Thread.Sleep(50);
            if (Environment.TickCount64 - Volatile.Read(ref state.LastProgress) < StallMilliseconds) continue;
            // 这么久没推进 = 某个句柄的名字查询挂住了：记下它、放弃这个线程，从下一个句柄接着扫
            state.Stuck.Enqueue(state.Current);
            var gen = Interlocked.Increment(ref state.Gen);
            if (state.Stuck.Count >= MaxStuck) break;
            StartWorker(state, gen);
        }
        state.Cancelled = true;

        var hits = state.Hits.ToArray();
        var processes = hits.GroupBy(h => h.Pid)
            .Select(g => BuildProcess(g.Key, g.ToArray()))
            .OrderByDescending(p => p.Handles.Count)
            .ThenBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var uninspectable = state.Uninspectable.Keys.ToArray();

        return new HandleScanResult
        {
            Processes = processes,
            FileHandlesScanned = state.Candidates.Length,
            UninspectableProcessCount = uninspectable.Length,
            UninspectableSample = uninspectable.Select(DescribeProcessName)
                .Where(n => n.Length > 0)
                .GroupBy(n => n)
                .OrderByDescending(g => g.Count())
                .Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key)
                .Take(12)
                .ToList(),
            StuckHandles = state.Stuck.Count,
            IsElevated = elevated,
            Elapsed = sw.Elapsed,
        };
    }

    private static void StartWorker(ScanState state, int gen)
    {
        new Thread(() => Worker(state, gen)) { IsBackground = true, Name = "EjectHelper 句柄扫描" }.Start();
    }

    private static void Worker(ScanState state, int myGen)
    {
        var current = Native.GetCurrentProcess();
        var procs = new Dictionary<int, IntPtr>();
        try
        {
            // 代号变了（本线程被看门狗放弃）就退出，不再往下扫
            while (Volatile.Read(ref state.Gen) == myGen)
            {
                if (state.Cancelled) return;
                var i = Interlocked.Increment(ref state.Next) - 1;
                if (i >= state.Candidates.Length)
                {
                    state.Done = true;
                    return;
                }
                var e = state.Candidates[i];
                state.Current = new Current(e.Pid, e.Handle, e.Access);
                Volatile.Write(ref state.LastProgress, Environment.TickCount64);

                var hp = GetProcessHandle(procs, e.Pid);
                if (hp == IntPtr.Zero)
                {
                    state.Uninspectable[e.Pid] = 0;
                    continue;
                }
                if (!Native.DuplicateHandle(hp, e.Handle, current, out var dup, 0, false, Native.DUPLICATE_SAME_ACCESS))
                    continue;
                try
                {
                    // 只查磁盘型句柄：管道 / 字符设备 / 控制台不碰（它们最容易挂），而且也跟存储设备无关
                    if (Native.GetFileType(dup) != Native.FILE_TYPE_DISK) continue;
                    var name = QueryName(dup); // 可能永久挂住，挂住后看门狗放弃本线程
                    if (name is null) continue;
                    foreach (var t in state.Targets)
                    {
                        if (!t.Matches(name)) continue;
                        state.Hits.Enqueue(new RawHit(e.Pid, e.Handle, e.Access, name, t, Classify(dup, t, name)));
                        break;
                    }
                }
                finally
                {
                    Native.CloseHandle(dup);
                }
            }
        }
        finally
        {
            foreach (var p in procs.Values)
                if (p != IntPtr.Zero) Native.CloseHandle(p);
        }
    }

    private static IntPtr GetProcessHandle(Dictionary<int, IntPtr> cache, int pid)
    {
        if (cache.TryGetValue(pid, out var hp)) return hp;
        hp = Native.OpenProcess(Native.PROCESS_DUP_HANDLE, false, pid);
        cache[pid] = hp;
        return hp;
    }

    /// <summary>NtQueryObject(ObjectNameInformation) → UNICODE_STRING。失败给 null。</summary>
    internal static string? QueryName(IntPtr handle)
    {
        var buf = Marshal.AllocHGlobal(8192);
        try
        {
            var status = Native.NtQueryObject(handle, Native.ObjectNameInformation, buf, 8192, out _);
            if (status != 0) return null;
            var length = (ushort)Marshal.ReadInt16(buf);
            if (length == 0) return "";
            var sp = Marshal.ReadIntPtr(buf, IntPtr.Size);
            return Marshal.PtrToStringUni(sp, length / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    /// <summary>卷本身 / 磁盘原始设备按名字就能分；文件和目录要问 FileStandardInformation.Directory。</summary>
    private static string Classify(IntPtr dup, VolumeTarget target, string name)
    {
        if (target.Kind == "磁盘") return "磁盘（原始设备）";
        if (name.Length == target.NtName.Length) return "卷（整个分区）";
        var buf = Marshal.AllocHGlobal(24);
        try
        {
            // FILE_STANDARD_INFORMATION：Directory 在偏移 21
            var status = Native.NtQueryInformationFile(dup, out _, buf, 24, Native.FileStandardInformation);
            if (status != 0) return "文件";
            return Marshal.ReadByte(buf, 21) != 0 ? "目录" : "文件";
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static LockingProcess BuildProcess(int pid, RawHit[] hits)
    {
        var (name, path, description, company) = DescribeProcess(pid);
        var service = ServiceMap.GetServiceName(pid);
        var kind =
            pid == Environment.ProcessId ? "本程序" :
            service is not null ? "服务" :
            name.Equals("explorer", StringComparison.OrdinalIgnoreCase) ? "资源管理器" :
            name.Equals("dllhost", StringComparison.OrdinalIgnoreCase) ? "COM 代理主机" :
            name is "SearchIndexer" or "SearchProtocolHost" or "SearchFilterHost" ? "Windows 搜索" :
            SessionOf(pid) == 0 ? "系统进程" :
            "应用程序";

        return new LockingProcess
        {
            Pid = pid,
            ProcessName = name,
            Path = path,
            Description = description,
            Company = company,
            Kind = kind,
            ServiceName = service ?? "",
            Handles = hits.Select(h => new HandleHit
                {
                    Pid = h.Pid,
                    Handle = h.Handle,
                    Access = h.Access,
                    NtName = h.NtName,
                    DisplayName = h.Target.ToDisplayName(h.NtName),
                    Kind = h.Kind,
                })
                .OrderBy(h => h.Kind, StringComparer.Ordinal)
                .ThenBy(h => h.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
        };
    }

    private static int SessionOf(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.SessionId;
        }
        catch
        {
            return -1;
        }
    }

    private static string DescribeProcessName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch
        {
            return "";
        }
    }

    private static (string Name, string Path, string Description, string Company) DescribeProcess(int pid)
    {
        var name = DescribeProcessName(pid);
        if (name.Length == 0) name = "?";
        var path = QueryImagePath(pid);
        if (path.Length == 0)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                path = p.MainModule?.FileName ?? "";
            }
            catch
            {
                // 打不开就算了
            }
        }
        var description = "";
        var company = "";
        if (path.Length > 0)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                description = info.FileDescription ?? "";
                company = info.CompanyName ?? "";
            }
            catch
            {
                // 读不到版本信息不影响使用
            }
        }
        return (name, path, description, company);
    }

    /// <summary>进程映像路径：PROCESS_QUERY_LIMITED_INFORMATION 对大多数进程都能拿到（包括提权的）。</summary>
    internal static string QueryImagePath(int pid)
    {
        var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return Native.QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : "";
        }
        finally
        {
            Native.CloseHandle(h);
        }
    }

    /// <summary>整张系统句柄表。</summary>
    private static List<Entry> GetHandleTable()
    {
        var len = 1 << 20;
        var buf = IntPtr.Zero;
        try
        {
            while (true)
            {
                buf = Marshal.AllocHGlobal(len);
                var status = Native.NtQuerySystemInformation(Native.SystemExtendedHandleInformation, buf, len, out var returned);
                if (status == 0) break;
                Marshal.FreeHGlobal(buf);
                buf = IntPtr.Zero;
                if (status != Native.STATUS_INFO_LENGTH_MISMATCH)
                    throw new InvalidOperationException($"NtQuerySystemInformation 失败：0x{status:X8}");
                len = Math.Max(returned, len * 2);
            }

            // SYSTEM_HANDLE_INFORMATION_EX：NumberOfHandles、Reserved，后面跟条目数组；
            // 条目 x64 是 40 字节：Object、UniqueProcessId、HandleValue、GrantedAccess、CreatorBackTraceIndex、ObjectTypeIndex…
            var pointer = IntPtr.Size;
            var entrySize = pointer == 8 ? 40 : 28;
            var count = (long)Marshal.ReadIntPtr(buf);
            var entries = new List<Entry>((int)Math.Min(count, int.MaxValue));
            for (long i = 0; i < count; i++)
            {
                var p = new IntPtr(buf.ToInt64() + 2 * pointer + i * entrySize);
                entries.Add(new Entry(
                    (int)Marshal.ReadIntPtr(p, pointer).ToInt64(),
                    Marshal.ReadIntPtr(p, 2 * pointer),
                    (uint)Marshal.ReadInt32(p, 3 * pointer),
                    (ushort)Marshal.ReadInt16(p, 3 * pointer + 6)));
            }
            return entries;
        }
        finally
        {
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
        }
    }
}

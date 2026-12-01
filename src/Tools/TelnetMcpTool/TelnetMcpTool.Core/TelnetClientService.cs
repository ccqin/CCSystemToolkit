using System.Net.Sockets;
using System.Text;

namespace TelnetMcpTool.Core;

/// <summary>
/// telnet 客户端：TCP 连接 + RFC 854 协商命令（IAC）过滤 + 行缓冲 + 未读文本缓冲。
/// 协商策略：对服务器的 WILL/DO 一律回 WONT/DONT（保守兼容），IAC 序列不进数据流；
/// 数据按配置编码解码，按行（\n，行尾 \r 剥离）触发 <see cref="LineReceived"/>，
/// 原始终端文本（含无换行的提示符）留在 <see cref="ReadPending"/> / <see cref="WaitUntil"/> 的未读缓冲里。
/// </summary>
public sealed class TelnetClientService : IDisposable
{
    // RFC 854 命令字节
    private const byte IAC = 255;
    private const byte DONT = 254;
    private const byte DO = 253;
    private const byte WONT = 252;
    private const byte WILL = 251;
    private const byte SB = 250;
    private const byte SE = 240;

    private TcpClient? _client;
    private NetworkStream? _stream;
    private CancellationTokenSource? _cts;

    /// <summary>每收到一行（远端 → 本机）触发（读线程上，订阅方自行调度 UI）。</summary>
    public event Action<string>? LineReceived;

    /// <summary>连接状态变化（已连接 / 已断开，读线程上）。</summary>
    public event Action<bool>? ConnectionChanged;

    private readonly object _sync = new();
    private readonly StringBuilder _unread = new();      // 未读终端文本（read/read_until 语义用）
    private readonly List<string> _lineHistory = [];      // 已完成行的历史（带行号查询用）
    private readonly List<char> _lineBuf = [];            // 行缓冲（按 \n 拆）
    private readonly ManualResetEventSlim _dataEvent = new(false);
    private Encoding _encoding = Encoding.UTF8;
    private int _historyLimit;

    private enum IacState { Normal, SawIac, SawOpt, InSub }

    private IacState _iac = IacState.Normal;
    private byte _iacCmd;
    private readonly List<byte> _clean = new();           // 一个网络读里滤出的干净字节

    public bool IsConnected { get { lock (_sync) return _client?.Connected == true; } }

    public string Host { get; private set; } = "";
    public int Port { get; private set; }

    public int LineCount { get { lock (_sync) return _lineHistory.Count; } }
    public long FirstLineNo
    {
        get { lock (_sync) return _lineHistory.Count == 0 ? 0 : _totalLines - _lineHistory.Count + 1; }
    }

    private long _totalLines;

    public long TotalLines => _totalLines;

    public Encoding Encoding
    {
        get => _encoding;
        private set => _encoding = value;
    }

    public string EncodingName => _encoding.WebName.ToUpperInvariant();

    /// <summary>连接远端（失败抛带中文原因的异常；lineHistory 0=全部缓存）。encodingName：utf-8 / gbk。</summary>
    public async Task ConnectAsync(string host, int port, string encodingName, int lineHistory, int timeoutMs)
    {
        lock (_sync)
        {
            if (_client?.Connected == true)
                throw new InvalidOperationException($"已连接 {Host}:{Port}，请先断开");
        }
        Host = host;
        Port = port;
        Encoding = ResolveEncoding(encodingName);
        _historyLimit = Math.Max(0, lineHistory);

        var client = new TcpClient();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
            cts.CancelAfter(Math.Max(1000, timeoutMs));
            await client.ConnectAsync(host, port, cts.Token);
        }
        catch (Exception ex)
        {
            client.Dispose();
            throw new InvalidOperationException($"连接 {host}:{port} 失败：{ex.Message}（主机/端口/防火墙）", ex);
        }

        lock (_sync)
        {
            _client = client;
            _stream = client.GetStream();
            _cts = new CancellationTokenSource();
            _unread.Clear();
            _lineBuf.Clear();
            _lineHistory.Clear();
            _totalLines = 0;
        }
        _ = Task.Run(() => ReadLoop(client));
        ConnectionChanged?.Invoke(true);
    }

    private static Encoding ResolveEncoding(string name)
    {
        try
        {
            var enc = string.IsNullOrWhiteSpace(name) ? Encoding.UTF8
                : Encoding.GetEncoding(name.Trim(), EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
            return enc;
        }
        catch
        {
            throw new InvalidOperationException($"不支持的编码 {name}（可用：utf-8 / gbk）");
        }
    }

    /// <summary>注册 CodePages 编码提供程序（GBK 支持，进程一次）。</summary>
    public static void EnsureGbkSupport()
    {
        try { Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance); }
        catch { }
    }

    private void ReadLoop(TcpClient client)
    {
        var buf = new byte[8192];
        try
        {
            while (client.Connected)
            {
                var n = _stream!.Read(buf, 0, buf.Length);
                if (n <= 0) break;   // 远端关闭
                var outbound = ProcessIac(buf, n);
                if (outbound.Count > 0)
                    _stream.Write(outbound.ToArray(), 0, outbound.Count);
            }
        }
        catch
        { /* 断开/取消：正常退出 */ }

        lock (_sync) _client = null;
        ConnectionChanged?.Invoke(false);
    }

    /// <summary>过滤一个网络读里的 IAC 序列，干净字节进行缓冲/未读缓冲；返回要回给服务器的协商应答。</summary>
    private List<byte> ProcessIac(byte[] buf, int n)
    {
        var outbound = new List<byte>();
        lock (_sync)
        {
            _clean.Clear();
            for (var i = 0; i < n; i++)
            {
                var b = buf[i];
                switch (_iac)
                {
                    case IacState.Normal:
                        if (b == IAC) _iac = IacState.SawIac;
                        else _clean.Add(b);
                        break;
                    case IacState.SawIac:
                        if (b == IAC) { _clean.Add(IAC); _iac = IacState.Normal; }   // IAC IAC = 字面 255
                        else if (b is WILL or WONT or DO or DONT) { _iacCmd = b; _iac = IacState.SawOpt; }
                        else if (b == SB) _iac = IacState.InSub;
                        else _iac = IacState.Normal;   // NOP/SE/GA 等单命令：忽略
                        break;
                    case IacState.SawOpt:
                        // 保守协商：WILL x → DONT x；DO x → WONT x（不启用任何服务器选项）
                        outbound.Add(IAC);
                        outbound.Add(_iacCmd == WILL ? (byte)DONT : (byte)WONT);
                        outbound.Add(b);
                        _iac = IacState.Normal;
                        break;
                    case IacState.InSub:
                        if (b == IAC) _iac = IacState.SawIac;   // 子协商里的 IAC（SE 结尾走 SawIac→Normal）
                        break;
                }
            }

            if (_clean.Count > 0)
            {
                var text = _encoding.GetString(_clean.ToArray());
                _unread.Append(text);
                SplitLines(text);
                _dataEvent.Set();
            }
        }
        return outbound;
    }

    private void SplitLines(string text)
    {
        foreach (var ch in text)
        {
            if (ch == '\n')
            {
                var line = new string(_lineBuf.ToArray()).TrimEnd('\r');
                _lineBuf.Clear();
                _lineHistory.Add(line);
                if (_historyLimit > 0 && _lineHistory.Count > _historyLimit) _lineHistory.RemoveAt(0);
                _totalLines++;
                LineReceived?.Invoke(line);
            }
            else if (ch != '\0')
            {
                _lineBuf.Add(ch);
            }
        }
    }

    /// <summary>发送文本（失败抛中文异常）；direction 区分 AI / 手动。</summary>
    public void Send(string text, TelnetDirection direction)
    {
        byte[] bytes;
        lock (_sync)
        {
            if (_stream is null || _client?.Connected != true)
                throw new InvalidOperationException("未连接 telnet 服务器（先 telnet_connect 或点「连接」）");
            bytes = _encoding.GetBytes(text);
        }
        try
        {
            _stream.Write(bytes, 0, bytes.Length);
            _stream.Flush();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("发送失败：" + ex.Message, ex);
        }
    }

    /// <summary>取走全部未读终端文本（可能为空，不等待）。</summary>
    public string ReadPending()
    {
        lock (_sync)
        {
            var text = _unread.ToString();
            _unread.Clear();
            return text;
        }
    }

    /// <summary>等待未读文本中出现 pattern（提示符交互的核心）；超时返回已收到的文本，matched=false。</summary>
    public (string Text, bool Matched) WaitUntil(string pattern, int timeoutMs, bool caseSensitive)
    {
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var deadline = Environment.TickCount64 + Math.Max(0, timeoutMs);
        var seen = new StringBuilder();
        while (true)
        {
            string chunk = null;
            lock (_sync)
            {
                if (_unread.Length > 0)
                {
                    chunk = _unread.ToString();
                    _unread.Clear();
                }
            }
            if (chunk is not null)
            {
                seen.Append(chunk);
                if (seen.ToString().IndexOf(pattern, comparison) >= 0)
                    return (seen.ToString(), true);
            }
            if (Environment.TickCount64 >= deadline)
                return (seen.ToString(), false);
            _dataEvent.Wait(15);
            _dataEvent.Reset();
        }
    }

    /// <summary>最多等 timeoutMs 收新数据（有数据后按 60ms 静默收满一段）。</summary>
    public string ReadWithTimeout(int timeoutMs)
    {
        if (timeoutMs <= 0) return ReadPending();
        var first = WaitUntil("\u0000\uFFFF_never", timeoutMs, true);   // 只借等待循环
        lock (_sync)
        {
            var text = _unread.ToString();
            _unread.Clear();
            return first.Text + text;
        }
    }

    /// <summary>按行号范围读取行历史（from/to 自动收敛到窗口内）。</summary>
    public List<(long No, string Line)> GetLines(long from, long to)
    {
        lock (_sync)
        {
            if (_lineHistory.Count == 0) return [];
            var first = _totalLines - _lineHistory.Count + 1;
            var last = _totalLines;
            if (from < first) from = first;
            if (to > last) to = last;
            var result = new List<(long, string)>();
            for (var n = from; n <= to; n++)
                result.Add((n, _lineHistory[(int)(n - first)]));
            return result;
        }
    }

    /// <summary>最近 count 行（带行号）。</summary>
    public List<(long No, string Line)> GetRecentLines(int count)
    {
        lock (_sync)
        {
            if (count > _lineHistory.Count) count = _lineHistory.Count;
            var first = _totalLines - _lineHistory.Count + 1;
            var result = new List<(long, string)>();
            for (var i = _lineHistory.Count - count; i < _lineHistory.Count; i++)
                result.Add((first + i, _lineHistory[i]));
            return result;
        }
    }

    public void Disconnect()
    {
        TcpClient? old;
        lock (_sync)
        {
            old = _client;
            _client = null;
        }
        try { _cts?.Cancel(); } catch { }
        try { old?.Close(); } catch { }
    }

    public void Dispose() => Disconnect();
}

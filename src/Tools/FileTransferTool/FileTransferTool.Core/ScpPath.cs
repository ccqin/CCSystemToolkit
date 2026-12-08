using Renci.SshNet;

namespace FileTransferTool.Core;

/// <summary>
/// 远程路径拼进服务器上执行的命令（scp / rm）之前的加引号。
/// SSH.NET 2026 起 ScpClient 不再有「静默的默认转义」：原来默认的 DoubleQuote 挡不住 $(...) 和反引号，
/// POSIX shell 会把它们展开——路径里带上这些就等于在服务器上执行命令（CVE-2026-85756）。
/// 库自带的替代品 ShellQuote 用单引号，只适合 POSIX shell；Windows 的 OpenSSH 默认 shell 是 cmd，
/// 单引号会被原样传给 scp.exe，所有连 Windows 服务器的 SCP 都会失效。
/// 这里的做法是「先校验、再套双引号」：双引号在 POSIX sh / cmd / PowerShell 里都是引号；
/// 把在这三种 shell 里「双引号内仍会被解释」的字符拒掉以后，引号里的内容对三种 shell 都是字面量，
/// 带空格、中文、&amp; | ; ( ) 的路径照常可用，只有危险的路径会被拒绝并提示改用 SFTP（不经过 shell）。
/// 经过这里的是：下载的整条远程路径、上传与 rm 的路径；其中上传在 SSH.NET 2026 里只有「目录部分」会进命令
/// （文件名走 SCP 协议记录，不经 shell），所以带 $ % ! 等字符的文件名传得上去、却下载 / 删除不了，属预期。
/// </summary>
public static class ScpPath
{
    /// <summary>给 SSH.NET 的 ScpClient 用（单文件上传 / 下载）。</summary>
    public static readonly IRemotePathTransformation Transformation = new ScpTransformation();

    /// <summary>删除远程文件用的命令。rm 前面有 -- 分隔，所以以 - 开头的路径在这里是允许的。</summary>
    public static string RmCommand(string remotePath) => "rm -f -- " + Quote(remotePath);

    /// <summary>
    /// 校验后加双引号。路径里不能有：双引号（会提前结束引号）；$ 和反引号（POSIX sh、PowerShell 在双引号内照样展开）；
    /// %（cmd 在双引号内照样展开 %变量%）；!（csh 的历史替换连引号都挡不住）；控制字符；
    /// 以及「后面跟着 " $ ` \ 或换行的反斜杠、或者结尾的反斜杠」（POSIX sh 在双引号内会把它当成转义）。
    /// </summary>
    public static string Quote(string path)
    {
        for (var i = 0; i < path.Length; i++)
        {
            var c = path[i];
            var reason = c switch
            {
                '"' => "双引号",
                '$' => "$",
                '`' => "反引号",
                '%' => "%",
                '!' => "!",
                _ when c < 0x20 || c == 0x7F => "控制字符",
                _ => "",
            };
            if (reason.Length == 0 && c == '\\' && (i + 1 >= path.Length || "\"$`\\\r\n".Contains(path[i + 1])))
                reason = "会转义后面字符的反斜杠";
            if (reason.Length > 0)
            {
                throw new InvalidOperationException(
                    $"远程路径里有 shell 会解释的字符（{reason}），直接传给服务器可能在服务器上执行命令，已拒绝：{path}"
                    + "。请改用 SFTP 协议（不经过服务器上的 shell），或把文件 / 目录名里的这类字符去掉。");
            }
        }
        return "\"" + path + "\"";
    }

    private sealed class ScpTransformation : IRemotePathTransformation
    {
        public string Transform(string path)
        {
            // scp 命令里路径前面没有 -- 分隔，以 - 开头的会被服务器上的 scp 当成选项
            if (path.Length > 0 && path[0] == '-')
                throw new InvalidOperationException($"远程路径不能以「-」开头（服务器上的 scp 会把它当成选项）：{path}。请写完整路径。");
            return Quote(path);
        }
    }
}

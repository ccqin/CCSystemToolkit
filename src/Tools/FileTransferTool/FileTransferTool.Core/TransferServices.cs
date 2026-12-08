using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using FluentFTP;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace FileTransferTool.Core;

/// <summary>一次传输的结果（字节数与耗时由实际文件测得）。</summary>
public sealed record TransferResult(long Bytes, double ElapsedMs);

/// <summary>三协议传输实现：FTP（FluentFTP 同步客户端）、SFTP / SCP（SSH.NET，密码或私钥认证）。</summary>
public static class TransferServices
{
    /// <summary>执行一次上传/下载；失败抛带中文原因的异常。</summary>
    public static TransferResult Transfer(TransferSite site, TransferDirection dir, string localPath, string remotePath)
    {
        var sw = Stopwatch.StartNew();
        var bytes = site.Protocol switch
        {
            TransferProtocol.Ftp => Ftp(site, dir, localPath, remotePath),
            TransferProtocol.Sftp => Sftp(site, dir, localPath, remotePath),
            TransferProtocol.Scp => Scp(site, dir, localPath, remotePath),
            _ => throw new InvalidOperationException($"未知协议：{site.Protocol}"),
        };
        sw.Stop();
        return new TransferResult(bytes, sw.Elapsed.TotalMilliseconds);
    }

    /// <summary>列远程目录（SCP 协议本身不支持列目录）。</summary>
    public static List<(string Name, long Size, bool IsDir)> ListRemote(TransferSite site, string path)
    {
        return site.Protocol switch
        {
            TransferProtocol.Ftp => FtpList(site, path),
            TransferProtocol.Sftp => SftpList(site, path),
            _ => throw new InvalidOperationException("SCP 协议不支持列目录（改用 FTP/SFTP，或直接 transfer_file）"),
        };
    }

    /// <summary>删除远程文件（FTP DeleteFile / SFTP Delete / SCP 走 SSH rm -f；目录不支持）。</summary>
    public static void DeleteRemoteFile(TransferSite site, string remotePath)
    {
        switch (site.Protocol)
        {
            case TransferProtocol.Ftp:
            {
                using var client = new FtpClient(site.Host)
                {
                    Port = site.EffectivePort,
                    Credentials = new System.Net.NetworkCredential(site.Username, site.Password),
                    Config = new FtpConfig { ConnectTimeout = 15000, EncryptionMode = FtpEncryptionMode.None },
                };
                client.Connect();
                try
                {
                    if (!client.FileExists(remotePath))
                        throw new InvalidOperationException($"远程文件不存在：{remotePath}");
                    client.DeleteFile(remotePath);
                }
                finally
                {
                    try { client.Disconnect(); } catch { }
                }
                break;
            }
            case TransferProtocol.Sftp:
            {
                using var sftp = new SftpClient(SshConnection(site));
                sftp.Connect();
                try
                {
                    if (!sftp.Exists(remotePath) || sftp.GetAttributes(remotePath).IsDirectory)
                        throw new InvalidOperationException($"远程文件不存在（或是个目录）：{remotePath}");
                    sftp.DeleteFile(remotePath);
                }
                finally
                {
                    try { sftp.Disconnect(); } catch { }
                }
                break;
            }
            default:
            {
                using var ssh = new SshClient(SshConnection(site));
                ssh.Connect();
                try
                {
                    // 远程路径来自调用方，拼进 shell 命令前必须按规则加引号；命令由 ScpPath 统一生成（它已经带引号，别再包一层）
                    var result = ssh.RunCommand(ScpPath.RmCommand(remotePath));
                    if (result.Error.Length > 0)
                        throw new InvalidOperationException("rm 失败：" + result.Error.Trim());
                }
                finally
                {
                    try { ssh.Disconnect(); } catch { }
                }
                break;
            }
        }
    }

    /// <summary>测试站点连通性与认证（FTP 登录 / SFTP·SCP SSH 认证；失败抛带原因的异常）。</summary>
    public static void TestConnection(TransferSite site)
    {
        switch (site.Protocol)
        {
            case TransferProtocol.Ftp:
            {
                using var client = new FtpClient(site.Host)
                {
                    Port = site.EffectivePort,
                    Credentials = new System.Net.NetworkCredential(site.Username, site.Password),
                    Config = new FtpConfig { ConnectTimeout = 8000, EncryptionMode = FtpEncryptionMode.None },
                };
                client.Connect();
                if (!client.IsConnected) throw new InvalidOperationException("FTP 服务器连接失败（主机/端口/防火墙）");
                break;
            }
            case TransferProtocol.Sftp:
            {
                using var sftp = new SftpClient(SshConnection(site));
                sftp.Connect();
                if (!sftp.IsConnected) throw new InvalidOperationException("SFTP 服务器连接失败（主机/端口/认证）");
                break;
            }
            default:
            {
                using var scp = new ScpClient(SshConnection(site), ScpPath.Transformation);
                scp.Connect();
                if (!scp.IsConnected) throw new InvalidOperationException("SCP 服务器连接失败（主机/端口/认证）");
                break;
            }
        }
    }

    // ===== 连接创建 =====

    private static ConnectionInfo SshConnection(TransferSite site)
    {
        if (string.IsNullOrWhiteSpace(site.Host))
            throw new InvalidOperationException("站点未配置主机地址（Host）");
        AuthenticationMethod auth;
        if (!string.IsNullOrWhiteSpace(site.KeyPath))
        {
            if (!File.Exists(site.KeyPath))
                throw new InvalidOperationException($"私钥文件不存在：{site.KeyPath}");
            auth = new PrivateKeyAuthenticationMethod(site.Username, new PrivateKeyFile(site.KeyPath));
        }
        else
        {
            auth = new PasswordAuthenticationMethod(site.Username, site.Password);
        }
        return new ConnectionInfo(site.Host, site.EffectivePort, site.Username, auth)
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
    }

    // ===== FTP =====

    private static long Ftp(TransferSite site, TransferDirection dir, string localPath, string remotePath)
    {
        using var client = new FtpClient(site.Host)
        {
            Port = site.EffectivePort,
            Credentials = new System.Net.NetworkCredential(site.Username, site.Password),
            Config = new FtpConfig { ConnectTimeout = 15000, EncryptionMode = FtpEncryptionMode.None },
        };
        client.Connect();
        if (!client.IsConnected) throw new InvalidOperationException("FTP 服务器连接失败");
        try
        {
            if (dir == TransferDirection.Upload)
            {
                var size = new FileInfo(localPath).Length;
                var status = client.UploadFile(localPath, remotePath, FtpRemoteExists.Overwrite, createRemoteDir: true);
                if (status == FtpStatus.Failed) throw new InvalidOperationException("FTP 上传失败（检查路径与权限）");
                return size;
            }
            var ok = client.DownloadFile(localPath, remotePath, FtpLocalExists.Overwrite);
            if (ok == FtpStatus.Failed) throw new InvalidOperationException("FTP 下载失败（远程文件不存在或无权限）");
            return new FileInfo(localPath).Length;
        }
        finally
        {
            try { client.Disconnect(); } catch { }
        }
    }

    private static List<(string, long, bool)> FtpList(TransferSite site, string path)
    {
        using var client = new FtpClient(site.Host)
        {
            Port = site.EffectivePort,
            Credentials = new System.Net.NetworkCredential(site.Username, site.Password),
            Config = new FtpConfig { ConnectTimeout = 15000, EncryptionMode = FtpEncryptionMode.None },
        };
        client.Connect();
        try
        {
            return client.GetListing(path)
                .Select(i => (i.Name, i.Size, i.Type == FtpObjectType.Directory))
                .ToList();
        }
        finally
        {
            try { client.Disconnect(); } catch { }
        }
    }

    // ===== SFTP =====

    private static long Sftp(TransferSite site, TransferDirection dir, string localPath, string remotePath)
    {
        using var sftp = new SftpClient(SshConnection(site));
        sftp.Connect();
        if (!sftp.IsConnected) throw new InvalidOperationException("SFTP 服务器连接失败");
        try
        {
            if (dir == TransferDirection.Upload)
            {
                var size = new FileInfo(localPath).Length;
                // 确保远程目录存在（逐级创建，已存在忽略）
                CreateSftpDir(sftp, Path.GetDirectoryName(remotePath.Replace('/', '\\'))?.Replace('\\', '/') ?? "");
                using var fs = File.OpenRead(localPath);
                sftp.UploadFile(fs, remotePath, true);
                return size;
            }
            using var outFs = File.Create(localPath);
            sftp.DownloadFile(remotePath, outFs);
            outFs.Close();
            return new FileInfo(localPath).Length;
        }
        finally
        {
            try { sftp.Disconnect(); } catch { }
        }
    }

    private static void CreateSftpDir(SftpClient sftp, string dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath) || dirPath == "/") return;
        var parts = dirPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var cur = "";
        foreach (var part in parts)
        {
            cur += "/" + part;
            try
            {
                if (!sftp.Exists(cur)) sftp.CreateDirectory(cur);
            }
            catch
            { /* 并发/权限竞态：已存在则忽略 */ }
        }
    }

    private static List<(string, long, bool)> SftpList(TransferSite site, string path)
    {
        using var sftp = new SftpClient(SshConnection(site));
        sftp.Connect();
        try
        {
            return sftp.ListDirectory(string.IsNullOrWhiteSpace(path) ? "." : path)
                .Where(f => f.Name is not "." and not "..")
                .Select(f => (f.Name, f.Length, f.IsDirectory))
                .ToList();
        }
        finally
        {
            try { sftp.Disconnect(); } catch { }
        }
    }

    // ===== SCP =====

    private static long Scp(TransferSite site, TransferDirection dir, string localPath, string remotePath)
    {
        if (string.IsNullOrWhiteSpace(remotePath))
            throw new InvalidOperationException("远程路径不能为空");
        using var scp = new ScpClient(SshConnection(site), ScpPath.Transformation);
        scp.Connect();
        if (!scp.IsConnected) throw new InvalidOperationException("SCP 服务器连接失败");
        try
        {
            if (dir == TransferDirection.Upload)
            {
                var info = new FileInfo(localPath);
                ScpUpload(scp, info, ScpUploadPath(remotePath, info.Name));
                return info.Length;
            }
            // 下载：localPath 为目标文件路径（父目录须存在）
            var local = localPath.EndsWith('/') || localPath.EndsWith('\\')
                ? Path.Combine(localPath, Path.GetFileName(remotePath))
                : localPath;
            using var fs = File.Create(local);
            scp.Download(remotePath, fs);
            fs.Close();
            return new FileInfo(local).Length;
        }
        finally
        {
            try { scp.Disconnect(); } catch { }
        }
    }

    /// <summary>
    /// SCP 上传用的远程路径：完整文件路径，或以 / 结尾的目录（传进该目录、沿用本地文件名）。
    /// SSH.NET 2026 起由客户端把路径按 / 拆成「目录 + 文件名」，以 / 结尾时库直接抛异常，所以这里补上本地文件名；
    /// 盘符开头的 Windows 路径换成 / 分隔——库只认 /，整条反斜杠路径会被当成一个文件名、落不到指定目录里。
    /// </summary>
    private static string ScpUploadPath(string remotePath, string localFileName)
    {
        var path = remotePath;
        if (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
            path = path.Replace('\\', '/');
        return path.EndsWith('/') ? path + localFileName : path;
    }

    /// <summary>
    /// 执行一次 SCP 上传。SSH.NET 2026 起上传命令默认带 -d（让服务器先确认目标确实是目录），带来两个要兜住的情况：
    /// ① 有的 scp 实现（库文档点名 Cisco）不认 -d，命令根本没跑起来就退出了 → 去掉 -d 再试一次；
    /// ② 路径的最后一段现在一律被当成文件名，传的如果是已存在的目录，服务器会报错 → 按「目录 + 本地文件名」再试一次。
    /// </summary>
    private static void ScpUpload(ScpClient scp, FileInfo info, string remotePath)
    {
        try
        {
            scp.Upload(info, remotePath);
        }
        catch (ScpException first) when (scp.UseDirectoryFlag)
        {
            // 带 -d 时，这第二次只要目标不是目录就会立刻被服务器拒绝、不收数据：所以它只会多花一个往返，不会把文件写到别处
            try
            {
                scp.Upload(info, remotePath + "/" + info.Name);
            }
            catch (Exception second) when (second is ScpException or InvalidOperationException)
            {
                ExceptionDispatchInfo.Capture(first).Throw();
            }
        }
        catch (SshException first) when (scp.UseDirectoryFlag && first is not SshConnectionException)
        {
            scp.UseDirectoryFlag = false;
            try
            {
                scp.Upload(info, remotePath);
            }
            catch (SshException second)
            {
                throw new InvalidOperationException($"SCP 上传失败：{second.Message}（带 -d 的第一次：{first.Message}）", second);
            }
        }
    }
}

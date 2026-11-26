using System.IO.Compression;

namespace GitMirror.Core;

/// <summary>
/// 把本机缓存里某个提交的文件导出成能直接打开的文件夹。
/// 缓存是裸仓库（只有 git 对象），所以想在本机翻文件要靠这里；只读缓存，不联网，不改 GitLab。
/// </summary>
public static class TreeExport
{
    /// <summary>
    /// git archive 打成 zip 再解压到 <paramref name="targetDir"/>：不动缓存仓库的 HEAD 和索引。
    /// 目标文件夹里原有的内容先清掉，保证和这次导出一致。Git LFS 文件导出的是指针。
    /// </summary>
    public static async Task ExportAsync(string cacheDir, string oid, string targetDir, GitRunContext ctx, CancellationToken ct)
    {
        if (!Directory.Exists(cacheDir))
            throw new InvalidOperationException("本地还没有这个项目的缓存：先点一次「更新日志」或「预览差异」");
        var parent = Path.GetDirectoryName(targetDir)
                     ?? throw new InvalidOperationException("导出目录不合法");
        Directory.CreateDirectory(parent);
        var zip = Path.Combine(parent, Path.GetFileName(targetDir) + ".zip");
        try
        {
            ctx.Report("导出上游文件");
            var result = await GitCommandLine.RunAsync(cacheDir, ["archive", "--format=zip", $"--output={zip}", oid], ctx, ct).ConfigureAwait(false);
            if (!result.Ok)
                throw new GitOperationException(GitCommandLine.DescribeFailure("git archive", result));
            if (Directory.Exists(targetDir)) GitMirrorSiteStore.DeleteTree(targetDir);
            ZipFile.ExtractToDirectory(zip, targetDir, overwriteFiles: true);
        }
        finally
        {
            try { File.Delete(zip); } catch { }
        }
    }
}

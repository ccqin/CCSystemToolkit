namespace Toolkit.Shell.Storage;

/// <summary>
/// 整文件替换写：先把内容写到同目录的临时文件（.tmp），再整体替换目标文件。
/// 直接覆盖目标文件时，写到一半被打断（崩溃 / 断电 / 被强行结束）会留下半截文件，下次启动就读不回来。
/// 本机的配置文件（站点、令牌、卡片背景）都走这里；写失败照常抛出，由调用方决定怎么提示。
/// </summary>
public static class AtomicFile
{
    public static void WriteAllText(string path, string contents)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, contents);
        File.Move(temp, path, overwrite: true);
    }
}

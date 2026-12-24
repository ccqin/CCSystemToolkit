# 乱七八糟工具箱：Microsoft Store 打包

在已安装 .NET SDK 和 Windows SDK 的 Windows 电脑上，从仓库根目录运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\docs\tools\build-msix.ps1
```

默认版本来自 `src/Toolkit.App/Package.appxmanifest`。发布更新时可追加 `-Version 1.0.1.0`，版本应递增，第四段保留为 0。

将 `artifacts\SystemToolkit_<版本>_x64.msix` 直接上传到 Partner Center 对应产品。脚本会解包核对身份和入口，不使用本地证书签名。此包不是供本机直接双击安装的测试包。

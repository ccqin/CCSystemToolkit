[CmdletBinding()]
param([string]$Version = '')

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$app = Join-Path $root 'src\Toolkit.App'
$artifacts = Join-Path $root 'artifacts'
[xml]$manifest = Get-Content (Join-Path $app 'Package.appxmanifest') -Raw -Encoding UTF8
$identity = $manifest.Package.Identity
if (!$Version) { $Version = $identity.Version }
if ($Version -notmatch '^\d+\.\d+\.\d+\.0$') { throw '商店版本号必须为四段，末段为 0' }
$identity.Version = $Version
$makeappx = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makeappx.exe" |
    Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
if (!$makeappx) { throw '请安装 Windows SDK' }

# 中间文件使用独立目录，校验通过后才替换同版本的包。
$work = Join-Path $artifacts ([guid]::NewGuid().ToString())
$layout = Join-Path $work 'layout'
$check = Join-Path $work 'check'
$package = Join-Path $work 'upload.msix'
$target = Join-Path $artifacts "SystemToolkit_${Version}_x64.msix"
New-Item $work -ItemType Directory -Force | Out-Null
try {
    & dotnet publish (Join-Path $app 'Toolkit.App.csproj') -c Release -r win-x64 --self-contained true -p:Version=$Version -p:FileVersion=$Version -o $layout
    if ($LASTEXITCODE) { throw 'dotnet publish 失败' }
    Get-ChildItem $layout -Recurse -Filter '*.pdb' | Remove-Item
    $manifest.Save((Join-Path $layout 'AppxManifest.xml'))
    $assets = New-Item (Join-Path $layout 'Assets') -ItemType Directory -Force
    foreach ($name in 'store-logo.png','icon44.png','icon150.png') {
        Copy-Item (Join-Path $app "Assets\$name") $assets.FullName
    }
    & $makeappx pack /d $layout /p $package
    if ($LASTEXITCODE) { throw 'MSIX 打包失败' }
    & $makeappx unpack /p $package /d $check | Out-Null
    if ($LASTEXITCODE) { throw 'MSIX 解包失败' }
    [xml]$packed = Get-Content (Join-Path $check 'AppxManifest.xml') -Raw -Encoding UTF8
    foreach ($key in 'Name','Publisher','Version','ProcessorArchitecture') {
        if ($packed.Package.Identity.$key -cne $identity.$key) { throw "包身份不匹配: $key" }
    }
    if (!(Test-Path (Join-Path $check 'Toolkit.App.exe'))) { throw '缺少主程序' }
    Move-Item $package $target -Force
    Write-Host "商店上传包：$target"
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}

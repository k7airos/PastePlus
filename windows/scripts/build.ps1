# 发布一份可直接运行的 PastePlus（不打安装包）。
#   .\scripts\build.ps1                  # x64 正式版（不含任何调试工具）
#   .\scripts\build.ps1 -Arch arm64      # ARM64 正式版
#   .\scripts\build.ps1 -DebugTools      # x64 自调试版 + pasteplus-debug-cli.exe
param(
    [ValidateSet('x64', 'arm64')] [string] $Arch = 'x64',
    [switch] $DebugTools
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$suffix = if ($DebugTools) { "win-$Arch-debug-tools" } else { "win-$Arch" }
$output = Join-Path $root "publish\$suffix"

dotnet test (Join-Path $root 'tests\PastePlus.Tests')
if ($LASTEXITCODE -ne 0) { throw '单元测试失败' }

$platform = if ($Arch -eq 'arm64') { 'ARM64' } else { 'x64' }
$publishArgs = @('publish', (Join-Path $root 'src\PastePlus.App'), '-c', 'Release', '-r', "win-$Arch", "-p:Platform=$platform", '-o', $output)
if ($DebugTools) {
    $publishArgs += '-p:PastePlusDebugTools=true'
} else {
    # 显式关闭，防止宿主环境残留 PASTEPLUSDEBUGTOOLS=true 环境变量注入正式包。
    $publishArgs += '-p:PastePlusDebugTools=false'
}
dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw '发布失败' }

# 二进制门禁：同时扫描 UTF-8/ASCII 与 UTF-16LE（.NET 字符串字面量存储格式），覆盖 PastePlus.exe 及所有 PastePlus*.dll。
$markers = @(
    'DebugControlServer', 'DebugControlRouter', 'DebugUiTreeInspector', 'DebugUiInteractor',
    'DebugLaunchOptions', 'DebugInputInjector', 'ControlPlaneProtocol', 'DebugToolsSession',
    'PASTEPLUS_CONTROL_PLANE', 'PastePlus_DebugControl_'
)
$targets = @()
$exePath = Join-Path $output 'PastePlus.exe'
if (Test-Path $exePath) { $targets += Get-Item $exePath }
$targets += Get-ChildItem $output -Filter 'PastePlus*.dll' -File -ErrorAction SilentlyContinue
$hits = New-Object System.Collections.Generic.HashSet[string]
foreach ($file in $targets) {
    $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
    $ascii = [System.Text.Encoding]::ASCII.GetString($bytes)
    $utf16 = [System.Text.Encoding]::Unicode.GetString($bytes)
    foreach ($marker in $markers) {
        if ($ascii.Contains($marker) -or $utf16.Contains($marker)) { [void]$hits.Add($marker) }
    }
}
if (-not $DebugTools -and $hits.Count -gt 0) {
    throw "正式版产物意外包含调试标识（$($hits -join ', ')），中止打包。"
}
if ($DebugTools -and $hits.Count -eq 0) {
    throw '调试版产物缺少自调试标识，请检查 PastePlusDebugTools 编译参数。'
}

if ($DebugTools) {
    # 对所有项目统一传 PastePlusDebugTools：只传给一部分时，PastePlus.Sync 会同时编译两份、写同一个文件而失败（CS2012）。
    dotnet publish (Join-Path $root 'tools\PastePlus.DebugCli') -c Release -r "win-$Arch" -p:PastePlusDebugTools=true --self-contained true -p:PublishSingleFile=true -o $output
    if ($LASTEXITCODE -ne 0) { throw 'pasteplus-debug-cli 发布失败' }
    Write-Host "已发布自调试版到 $output（含 PastePlus.exe 与 pasteplus-debug-cli.exe）。"
} else {
    Write-Host "已发布到 $output，运行其中的 PastePlus.exe 即可。"
}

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
}
dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw '发布失败' }

# 二进制门禁：正式版绝不允许包含自调试通道标识；调试版必须包含。
$exePath = Join-Path $output 'PastePlus.exe'
$bytes = [System.IO.File]::ReadAllBytes($exePath)
$ascii = [System.Text.Encoding]::ASCII.GetString($bytes)
$markers = @('DebugControlServer', 'DebugControlRouter', 'DebugUiTreeInspector', 'DebugUiInteractor', 'PASTEPLUS_CONTROL_PLANE')
$hits = @($markers | Where-Object { $ascii.Contains($_) })
if (-not $DebugTools -and $hits.Count -gt 0) {
    throw "正式版 PastePlus.exe 意外包含调试标识（$($hits -join ', ')），中止打包。"
}
if ($DebugTools -and $hits.Count -eq 0) {
    throw '调试版 PastePlus.exe 缺少自调试标识，请检查 PastePlusDebugTools 编译参数。'
}

if ($DebugTools) {
    dotnet publish (Join-Path $root 'tools\PastePlus.DebugCli') -c Release -r "win-$Arch" --self-contained true -p:PublishSingleFile=true -o $output
    if ($LASTEXITCODE -ne 0) { throw 'pasteplus-debug-cli 发布失败' }
    Write-Host "已发布自调试版到 $output（含 PastePlus.exe 与 pasteplus-debug-cli.exe）。"
} else {
    Write-Host "已发布到 $output，运行其中的 PastePlus.exe 即可。"
}

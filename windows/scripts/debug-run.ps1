# 编译调试版并用单独的数据目录启动，可以和正在使用的 PastePlus 同时运行，互不影响。
#   .\scripts\debug-run.ps1              # 编译、启动
#   .\scripts\debug-run.ps1 -NoBuild     # 直接启动上次编译的
#   .\scripts\debug-run.ps1 -Stop        # 退出
# 启动后用打印出来的命令查看界面、截图；不注册全局快捷键，不监听剪贴板，不检查更新，也没有托盘图标。
param(
    [string] $Data,
    [switch] $NoBuild,
    [switch] $Stop
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Data) { $Data = Join-Path $root 'publish\debug-data' }
$app = Join-Path $root 'src\PastePlus.App\bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64\PastePlus.exe'
$cli = Join-Path $root 'tools\PastePlus.DebugCli\bin\Debug\net10.0\pasteplus-debug-cli.dll'

# 只结束这个目录编译出来的进程，不碰安装的正式版。
$running = @(Get-Process PastePlus -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $app })
if ($running) { $running | Stop-Process -Force; $running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue }
if ($Stop) { return }

if (-not $NoBuild) {
    dotnet build (Join-Path $root 'src\PastePlus.App') -c Debug -r win-x64 -p:Platform=x64 -p:PastePlusDebugTools=true -v q --nologo
    if ($LASTEXITCODE -ne 0) { throw '编译失败' }
    # 对所有项目统一传 PastePlusDebugTools：只传给一部分时，PastePlus.Sync 会同时编译两份、写同一个文件而失败（CS2012）。
    dotnet build (Join-Path $root 'tools\PastePlus.DebugCli') -c Debug -p:PastePlusDebugTools=true -v q --nologo
    if ($LASTEXITCODE -ne 0) { throw '调试命令行编译失败' }
}

function Start-DebugApp { Start-Process $app -PassThru -ArgumentList '--control-plane', '--data-dir', "`"$Data`"", '--no-hotkeys', '--no-clipboard-monitor', '--no-updates', '--no-tray' }
$process = Start-DebugApp
$deadline = (Get-Date).AddSeconds(20)
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 500
    # 上一个进程刚结束时单实例锁可能还没释放，新进程会直接退出，再开一次。
    if ($process.HasExited) { $process = Start-DebugApp; continue }
    dotnet $cli --data-dir $Data status *> $null
    if ($LASTEXITCODE -eq 0) {
        Write-Host '调试版已启动。例如截一张设置页：'
        Write-Host "  dotnet `"$cli`" --data-dir `"$Data`" show settings --section sync"
        Write-Host "  dotnet `"$cli`" --data-dir `"$Data`" capture settings.png --window settings"
        return
    }
}
throw "调试版没有在 20 秒内响应，日志在 $Data\Logs"

#Requires -Version 7
# 给刚打好的完整包生成小包（增量更新）和小包索引，并用客户端的更新代码实际更新一遍核对。CI 和 release.ps1 都用它。
#
#   ./scripts/make-deltas.ps1 -Releases releases/win -Channel win -Version 0.25.0
#
# 起点是最近几个已发布的版本，每个小包都从起点直接升到新版本；更旧的版本下载完整包。
# 小包只写进 releases.<通道>.deltas.json，不写进 releases.<通道>.json，原因见 src/PastePlus.Updates/DeltaIndex.cs。
# 需要 gh（已登录或设了 GH_TOKEN）和 vpk。
param(
    [Parameter(Mandatory)] [string] $Releases,
    [Parameter(Mandatory)] [string] $Channel,
    [Parameter(Mandatory)] [string] $Version,
    [string] $Repository = 'k7airos/PastePlus',
    [int] $Count = 5
)
$ErrorActionPreference = 'Stop'
$watch = [Diagnostics.Stopwatch]::StartNew()
$root = Split-Path $PSScriptRoot -Parent
$Releases = (Resolve-Path $Releases).Path
# 正式通道的包名不带通道，测试通道的带：PastePlus-0.25.0-beta.1-win-beta-full.nupkg。
$suffix = $Channel -eq 'win' ? '' : "-$Channel"
$full = Join-Path $Releases "PastePlus-$Version$suffix-full.nupkg"
if (-not (Test-Path $full)) { throw "没有完整包 $full" }
$work = Join-Path ([IO.Path]::GetTempPath()) "pasteplus-deltas-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $work | Out-Null
try {
    # 1. 起点：比新版本旧的最近几个正式版，加上最后一个正式版之后的测试版。
    $tags = gh release list --repo $Repository --limit 100 --exclude-drafts --json tagName --jq '.[].tagName'
    if ($LASTEXITCODE -ne 0) { throw '读取已发布的版本失败' }
    $older = @($tags | Where-Object { $_ -match '^windows-v\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$' } | ForEach-Object { [semver]$_.Substring(9) } |
        Where-Object { $_ -lt [semver]$Version } | Sort-Object -Descending)
    $stable = @($older | Where-Object { -not $_.PreReleaseLabel } | Select-Object -First $Count)
    $beta = @($older | Where-Object { $_.PreReleaseLabel -and (-not $stable -or $_ -gt $stable[0]) } | Select-Object -First $Count)
    $bases = @(@($beta) + @($stable) | ForEach-Object { "$_" })
    if ($bases.Count -eq 0) { Write-Host '没有更旧的版本，不生成小包'; return }
    Write-Host "从 $($bases -join '、') 升级到 $Version"

    # 2. 下载旧完整包，生成小包。
    $bases | ForEach-Object -ThrottleLimit 3 -Parallel {
        $ErrorActionPreference = 'Stop'
        gh release download "windows-v$_" --repo $using:Repository --pattern '*-full.nupkg' --dir (Join-Path $using:work $_)
        if ($LASTEXITCODE -ne 0) { throw "下载 $_ 的完整包失败" }
        $old = (Get-ChildItem (Join-Path $using:work $_) -Filter '*-full.nupkg').FullName
        $delta = Join-Path $using:Releases "PastePlus-$using:Version-from-$_-delta.nupkg"
        $log = vpk delta generate --mode BestSize --base $old --new $using:full --output $delta 2>&1
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path $delta)) { throw "生成 $_ 的小包失败：$($log -join "`n")" }
    }

    # 3. 索引，再用客户端的代码和要发布的 Update.exe 更新一遍。
    dotnet build (Join-Path $root 'tools/PastePlus.FeedSigner') -c Release -o (Join-Path $work 'signer') -v q
    if ($LASTEXITCODE -ne 0) { throw '编译索引工具失败' }
    $signer = Join-Path $work 'signer/PastePlus.FeedSigner.dll'
    $deltas = @($bases | ForEach-Object { "$_=$(Join-Path $Releases "PastePlus-$Version-from-$_-delta.nupkg")" })
    dotnet $signer deltas $full $Version (Join-Path $Releases "releases.$Channel.deltas.json") @deltas
    if ($LASTEXITCODE -ne 0) { throw '生成小包索引失败' }

    $portable = Join-Path $work 'portable'
    Expand-Archive (Join-Path $Releases "PastePlus-$Channel-Portable.zip") $portable
    $updater = Join-Path $portable 'Update.exe'
    if (-not (Test-Path $updater)) { throw '便携包里没有 Update.exe' }
    $packages = @($bases | ForEach-Object { "$_=$((Get-ChildItem (Join-Path $work $_) -Filter '*-full.nupkg').FullName)" })
    dotnet $signer check-deltas $Releases $Channel $updater @packages
    if ($LASTEXITCODE -ne 0) { throw '小包更新核对失败' }
    Write-Host "小包已生成并核对，用时 $([int]$watch.Elapsed.TotalSeconds) 秒（完整包 $([math]::Round((Get-Item $full).Length / 1MB, 1)) MB）"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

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

    # 2. 并行下载全部旧完整包（纯网络 I/O，与后续 CPU 密集的 vpk delta 解耦，避免后排版本干等前排压缩）。
    $downloadWatch = [Diagnostics.Stopwatch]::StartNew()
    $downloadThrottle = [Math]::Max(1, [Math]::Min($bases.Count, 6))
    $downloadResults = @($bases | ForEach-Object -ThrottleLimit $downloadThrottle -Parallel {
        $ErrorActionPreference = 'Stop'
        $base = $_
        $baseDir = Join-Path $using:work "bases/$base"
        try {
            New-Item -ItemType Directory -Force $baseDir | Out-Null
            $log = gh release download "windows-v$base" --repo $using:Repository --pattern '*-full.nupkg' --dir $baseDir 2>&1
            if ($LASTEXITCODE -ne 0) {
                return [pscustomobject]@{ Base = $base; Package = $null; Error = "下载 $base 的完整包失败（退出码 $LASTEXITCODE）：$($log -join "`n")" }
            }
            $pkg = Get-ChildItem $baseDir -Filter '*-full.nupkg' -File | Select-Object -First 1
            if (-not $pkg) {
                return [pscustomobject]@{ Base = $base; Package = $null; Error = "下载 $base 后未找到 *-full.nupkg" }
            }
            return [pscustomobject]@{ Base = $base; Package = $pkg.FullName; Error = $null }
        } catch {
            return [pscustomobject]@{ Base = $base; Package = $null; Error = "下载 $base 异常：$($_.Exception.Message)" }
        }
    })
    $downloadErrors = @($downloadResults | Where-Object { $_.Error } | ForEach-Object { $_.Error })
    if ($downloadErrors.Count -gt 0) {
        throw ($downloadErrors -join "`n")
    }
    $basePackages = @{}
    foreach ($item in $downloadResults) { $basePackages[$item.Base] = $item.Package }
    foreach ($base in $bases) {
        if (-not $basePackages.ContainsKey($base) -or -not (Test-Path $basePackages[$base])) {
            throw "缺少已下载的 $base 完整包"
        }
    }
    $downloadSeconds = [math]::Round($downloadWatch.Elapsed.TotalSeconds, 1)

    # 3. 并行生成小包：每个起点使用独立临时目录写入，全部成功后按确定顺序移入发布目录，绝不静默吞错。
    $generateWatch = [Diagnostics.Stopwatch]::StartNew()
    $generateThrottle = [Math]::Max(1, [Math]::Min($bases.Count, [Math]::Max(4, [Environment]::ProcessorCount)))
    $generateJobs = @($bases | ForEach-Object { [pscustomobject]@{ Base = $_; OldPackage = $basePackages[$_] } })
    $generateResults = @($generateJobs | ForEach-Object -ThrottleLimit $generateThrottle -Parallel {
        $ErrorActionPreference = 'Stop'
        $base = $_.Base
        $old = $_.OldPackage
        $deltaDir = Join-Path $using:work "deltas/$base"
        $stagedDelta = Join-Path $deltaDir "PastePlus-$using:Version-from-$base-delta.nupkg"
        try {
            New-Item -ItemType Directory -Force $deltaDir | Out-Null
            $log = vpk delta generate --mode BestSize --base $old --new $using:full --output $stagedDelta 2>&1
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path $stagedDelta)) {
                return [pscustomobject]@{ Base = $base; StagedDelta = $null; Error = "生成 $base 的小包失败（退出码 $LASTEXITCODE）：$($log -join "`n")" }
            }
            return [pscustomobject]@{ Base = $base; StagedDelta = $stagedDelta; Error = $null }
        } catch {
            return [pscustomobject]@{ Base = $base; StagedDelta = $null; Error = "生成 $base 的小包异常：$($_.Exception.Message)" }
        }
    })
    $generateErrors = @($generateResults | Where-Object { $_.Error } | ForEach-Object { $_.Error })
    if ($generateErrors.Count -gt 0) {
        throw ($generateErrors -join "`n")
    }
    $stagedByBase = @{}
    foreach ($item in $generateResults) { $stagedByBase[$item.Base] = $item.StagedDelta }
    $deltas = @()
    foreach ($base in $bases) {
        if (-not $stagedByBase.ContainsKey($base) -or -not (Test-Path $stagedByBase[$base])) {
            throw "缺少已生成的 $base 小包"
        }
        $targetDelta = Join-Path $Releases "PastePlus-$Version-from-$base-delta.nupkg"
        Move-Item -LiteralPath $stagedByBase[$base] -Destination $targetDelta -Force
        $deltas += "$base=$targetDelta"
    }
    $generateSeconds = [math]::Round($generateWatch.Elapsed.TotalSeconds, 1)

    # 4. 按确定顺序写索引，再用客户端更新代码和要发布的 Update.exe 并行实际更新一遍核对。
    $verifyWatch = [Diagnostics.Stopwatch]::StartNew()
    dotnet build (Join-Path $root 'tools/PastePlus.FeedSigner') -c Release -o (Join-Path $work 'signer') -v q
    if ($LASTEXITCODE -ne 0) { throw '编译索引工具失败' }
    $signer = Join-Path $work 'signer/PastePlus.FeedSigner.dll'
    dotnet $signer deltas $full $Version (Join-Path $Releases "releases.$Channel.deltas.json") @deltas
    if ($LASTEXITCODE -ne 0) { throw '生成小包索引失败' }

    # 只从便携包抽取 Update.exe，避免整包解压上百 MB 产物。
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $portableZip = Join-Path $Releases "PastePlus-$Channel-Portable.zip"
    $updater = Join-Path $work 'Update.exe'
    $zip = [System.IO.Compression.ZipFile]::OpenRead($portableZip)
    try {
        $entry = $zip.Entries | Where-Object { $_.FullName -ieq 'Update.exe' } | Select-Object -First 1
        if (-not $entry) { throw '便携包里没有 Update.exe' }
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $updater, $true)
    } finally {
        $zip.Dispose()
    }

    $packages = @($bases | ForEach-Object { "$_=$($basePackages[$_])" })
    dotnet $signer check-deltas $Releases $Channel $updater @packages
    if ($LASTEXITCODE -ne 0) { throw '小包更新核对失败' }
    $verifySeconds = [math]::Round($verifyWatch.Elapsed.TotalSeconds, 1)
    Write-Host "小包已生成并核对，用时 $([int]$watch.Elapsed.TotalSeconds) 秒（下载 ${downloadSeconds}s / 生成 ${generateSeconds}s / 索引核对 ${verifySeconds}s，完整包 $([math]::Round((Get-Item $full).Length / 1MB, 1)) MB）"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

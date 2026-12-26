# Windows Debug Control Plane 全面板走查 + 高频并发竞态压测脚本（对齐 macOS 端测试）。
# 需传入通过 `./scripts/build.ps1 -Arch x64 -DebugTools` 生成的 PastePlus.exe 与 pasteplus-debug-cli.exe。
param(
    [Parameter(Mandatory)] [string] $Exe,
    [Parameter(Mandatory)] [string] $Cli,
    [Parameter(Mandatory)] [string] $Out
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/crash-dumps.ps1"

$Exe = (Resolve-Path $Exe).Path
$Cli = (Resolve-Path $Cli).Path
New-Item -ItemType Directory -Force $Out | Out-Null

$dataDir = Join-Path $env:RUNNER_TEMP ('pp-debug-stress-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
if (Test-Path $dataDir) { Remove-Item $dataDir -Recurse -Force }
New-Item -ItemType Directory -Force $dataDir | Out-Null

Enable-CrashDumps

$env:PASTEPLUS_DISABLE_UPDATES = '1'
$env:PASTEPLUS_WATCHDOG = '1'
$startedAt = Get-Date

function Invoke-Rpc {
    param(
        [Parameter(Mandatory)] [string] $Method,
        [hashtable] $Params = $null,
        [int] $TimeoutMs = 20000,
        [switch] $AllowError
    )
    $cliArgs = @('--data-dir', $dataDir, '--timeout', "$TimeoutMs", 'rpc', $Method)
    if ($null -ne $Params) {
        $json = $Params | ConvertTo-Json -Depth 8 -Compress
        $cliArgs += $json
    }
    $raw = & $Cli @cliArgs 2>&1
    $code = $LASTEXITCODE
    $text = ($raw | Out-String).Trim()
    if (-not $text) {
        if ($AllowError) { return @{ error = @{ message = "Empty output (exit $code)" } } }
        throw "RPC $Method returned empty output (exit $code)"
    }
    $lines = $text -split "`r?`n"
    $lastLine = $lines[-1]
    $parsed = $null
    try { $parsed = $lastLine | ConvertFrom-Json -Depth 100 } catch {
        if ($AllowError) { return @{ error = @{ message = "JSON parse error (exit $code): $($_.Exception.Message)" } } }
        throw "RPC $Method JSON parse error (exit $code): $($_.Exception.Message)"
    }
    if ($null -ne $parsed.error) {
        if ($AllowError) { return $parsed }
        throw "RPC $Method failed [$($parsed.error.code)]: $($parsed.error.message)"
    }
    return $parsed.result
}

function Assert-Alive {
    param([System.Diagnostics.Process] $Proc, [string] $Stage)
    $Proc.Refresh()
    if ($Proc.HasExited) {
        throw "PastePlus.exe exited prematurely during [$Stage] with ExitCode=$($Proc.ExitCode)"
    }
}

function Get-WorkingSetMb {
    param([int] $ProcessId)
    try {
        $p = Get-Process -Id $ProcessId -ErrorAction Stop
        return [Math]::Round($p.WorkingSet64 / 1MB, 1)
    } catch {
        return -1.0
    }
}

function Walk-Nodes {
    param($Roots)
    $list = New-Object System.Collections.Generic.List[object]
    function Recurse($n) {
        if ($null -eq $n) { return }
        $list.Add($n)
        if ($null -ne $n.children) {
            foreach ($ch in $n.children) { Recurse $ch }
        }
    }
    if ($null -ne $Roots) {
        foreach ($r in $Roots) { Recurse $r }
    }
    return $list.ToArray()
}

function Show-AppCrashEvents {
    Write-Host '==== 系统事件日志（崩溃 / 无响应） ===='
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $startedAt } -ErrorAction SilentlyContinue |
        Where-Object { $_.ProviderName -in 'Application Error', 'Application Hang', 'Windows Error Reporting', '.NET Runtime' } |
        ForEach-Object { "---- $($_.ProviderName) #$($_.Id) $($_.TimeCreated)"; $_.Message } |
        Out-Host
}

# 使用原生数组并显式带 $script: 作用域，避免 PowerShell 7 对 @($genericList) 序列化抛 Argument types do not match。
[object[]]$script:rssTimeline = @()
[string[]]$script:passed = @()
[string[]]$script:failures = @()
$script:metrics = [ordered]@{}

$stdoutLog = Join-Path $Out 'stdout.log'
$stderrLog = Join-Path $Out 'stderr.log'
$proc = Start-Process -FilePath $Exe `
    -ArgumentList @('--data-dir', $dataDir, '--control-plane', '--demo-seed=showcase', '--no-hotkeys', '--no-clipboard-monitor', '--no-updates') `
    -PassThru -RedirectStandardOutput $stdoutLog -RedirectStandardError $stderrLog

try {
    # 等待控制通道与演示数据就绪
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    $ready = $false
    $st0 = $null
    while ([DateTime]::UtcNow -lt $deadline) {
        Assert-Alive $proc 'startup'
        $probe = Invoke-Rpc -Method 'state.dump' -TimeoutMs 5000 -AllowError
        if ($null -ne $probe -and $null -eq $probe.error -and $probe.counts.records -gt 0) {
            $st0 = $probe
            $ready = $true
            break
        }
        Start-Sleep -Milliseconds 350
    }
    if (-not $ready) { throw 'Timed out waiting for Windows PastePlus debug control plane & demo seed.' }
    if (-not $st0.isolated) { throw "Expected isolated=true, got $($st0.isolated)" }

    $pidNum = $proc.Id
    function Mark-Rss([string] $Stage) {
        $mb = [double](Get-WorkingSetMb $pidNum)
        $script:rssTimeline += [ordered]@{ stage = $Stage; ws_mb = $mb }
        Write-Host ("[RSS] {0,-38} : {1,6:N1} MB" -f $Stage, $mb)
        return $mb
    }

    $script:metrics['pid'] = [int]$pidNum
    $script:metrics['baseline_ws_mb'] = [double](Mark-Rss '00_startup')
    $script:metrics['seed_counts'] = [ordered]@{
        records = [int]$st0.counts.records
        groups  = [int]$st0.counts.groups
        todos   = [int]$st0.counts.todos
        qrCodes = [int]$st0.counts.qrCodes
        pins    = [int]$st0.counts.pins
    }
    $script:passed += 'startup_and_demo_seed'
    Write-Host "[OK] Startup: pid=$pidNum, records=$($st0.counts.records), groups=$($st0.counts.groups), todos=$($st0.counts.todos), qrCodes=$($st0.counts.qrCodes)"

    # Phase 1a: History 面板（Cards + Clothesline）、全标签筛选、搜索、ui.tree、live ui.click
    foreach ($style in @('Cards', 'Clothesline')) {
        $null = Invoke-Rpc 'settings.patch' @{ historyPanelStyle = $style }
        $null = Invoke-Rpc 'panel.show' @{ panel = 'history' }
        Start-Sleep -Milliseconds 300
        $tree = Invoke-Rpc 'ui.tree' @{ window = 'history'; interactiveOnly = $true; compact = $true; maxNodes = 300 }
        if ($tree.nodeCount -le 0) { throw "Empty ui.tree for history ($style)" }
        foreach ($tab in @('all', 'favorites', 'text', 'link', 'image', 'all')) {
            $null = Invoke-Rpc 'panel.show' @{ panel = 'history'; tab = $tab }
        }
        Assert-Alive $proc "history-$style"
    }
    $null = Invoke-Rpc 'settings.patch' @{ historyPanelStyle = 'Cards' }
    foreach ($q in @('PastePlus', 'http', '测试', '')) {
        $sr = Invoke-Rpc 'clipboard.search' @{ query = $q; limit = 20 }
        if ($null -eq $sr.items) { throw "clipboard.search missing items for '$q'" }
    }
    $null = Invoke-Rpc 'panel.show' @{ panel = 'history' }
    Start-Sleep -Milliseconds 250
    $htree = Invoke-Rpc 'ui.tree' @{ window = 'history'; interactiveOnly = $true; compact = $false; maxNodes = 300 }
    $hNodes = Walk-Nodes $htree.roots
    $clicked = 0
    foreach ($n in ($hNodes | Where-Object { $_.ref -and $_.actions -and ($_.actions -contains 'click') } | Select-Object -First 6)) {
        $label = ("" + $n.name + " " + $n.text).ToLowerInvariant()
        if ($label -match 'close|关闭|quit|clear|清空') { continue }
        $res = Invoke-Rpc 'ui.click' @{ ref = $n.ref; mode = 'invoke' } -AllowError
        if ($res.ok) { $clicked++ }
    }
    $script:metrics['history_invoke_clicks'] = [int]$clicked
    $null = Invoke-Rpc 'panel.hide' @{ panel = 'history' }
    $script:passed += 'history_cards_clothesline_search_and_clicks'
    Write-Host "[OK] History (Cards + Clothesline), tabs, search, live invoke clicks=$clicked"

    # Phase 1b: Tray 窗口
    $null = Invoke-Rpc 'panel.show' @{ panel = 'tray' }
    Start-Sleep -Milliseconds 250
    foreach ($tab in @('all', 'favorites', 'text', 'link', 'image')) {
        $null = Invoke-Rpc 'panel.show' @{ panel = 'tray'; tab = $tab }
    }
    $trayTree = Invoke-Rpc 'ui.tree' @{ window = 'tray'; compact = $true; maxNodes = 300 }
    if ($trayTree.nodeCount -le 0) { throw 'Empty tray ui.tree' }
    $null = Invoke-Rpc 'panel.hide' @{ panel = 'tray' }
    $script:passed += 'tray_tabs_and_tree'
    Write-Host "[OK] Tray window (nodes=$($trayTree.nodeCount))"

    # Phase 1c: Settings 全部 10 个分区 + 备份与恢复 + 自定义快捷键核验
    $sections = @('general', 'theme', 'hotkeys', 'panels', 'storage', 'sync', 'screenshot', 'recording', 'agents', 'support')
    $secNodes = [ordered]@{}
    foreach ($sec in $sections) {
        $null = Invoke-Rpc 'panel.show' @{ panel = 'settings'; section = $sec }
        Start-Sleep -Milliseconds 220
        $tr = Invoke-Rpc 'ui.tree' @{ window = 'settings'; compact = $true; maxNodes = 400 }
        $secNodes[$sec] = [int]$tr.nodeCount
        if ($tr.nodeCount -le 0) { throw "Empty settings tree for section=$sec" }
        Assert-Alive $proc "settings-$sec"
    }
    $null = Invoke-Rpc 'panel.show' @{ panel = 'settings'; section = 'storage' }
    Start-Sleep -Milliseconds 250
    $storageTree = Invoke-Rpc 'ui.tree' @{ window = 'settings'; compact = $false; maxNodes = 800 }
    $storageTexts = @(Walk-Nodes $storageTree.roots | ForEach-Object { @($_.name, $_.text, $_.value) } | Where-Object { $_ -and "$_".Trim().Length -gt 0 } | ForEach-Object { "$_" })
    [string[]]$backupHits = @($storageTexts | Where-Object { $_ -match '备份|Backup|恢复|Restore' } | Select-Object -Unique -First 8)
    $script:metrics['settings_backup_texts'] = $backupHits
    if ($backupHits.Count -eq 0) { throw 'Backup & Restore UI not found in Settings > Storage!' }

    $null = Invoke-Rpc 'panel.show' @{ panel = 'settings'; section = 'quick-actions' }
    Start-Sleep -Milliseconds 250
    $qaTree = Invoke-Rpc 'ui.tree' @{ window = 'settings'; compact = $false; maxNodes = 800 }
    $qaTexts = @(Walk-Nodes $qaTree.roots | ForEach-Object { @($_.name, $_.text, $_.value) } | Where-Object { $_ -and "$_".Trim().Length -gt 0 } | ForEach-Object { "$_" })
    [string[]]$csHits = @($qaTexts | Where-Object { $_ -match '自定义快捷键|Custom Shortcut' } | Select-Object -Unique -First 6)
    $script:metrics['settings_custom_shortcuts_texts'] = $csHits
    if ($csHits.Count -eq 0) { throw 'Custom Shortcuts UI not found in Settings > Shortcuts!' }

    $null = Invoke-Rpc 'panel.hide' @{ panel = 'settings' }
    $script:metrics['settings_section_nodes'] = $secNodes
    $script:passed += 'settings_all_10_sections_backup_and_custom_shortcuts'
    Write-Host "[OK] Settings all 10 sections verified (backup hits=$($backupHits.Count), custom shortcuts hits=$($csHits.Count))"

    # Phase 1d: 待办与二维码（单例 UtilitiesWindow）+ todo.create + todo.list
    $null = Invoke-Rpc 'panel.show' @{ panel = 'todo' }
    Start-Sleep -Milliseconds 250
    $created = Invoke-Rpc 'todo.create' @{ title = 'Win Debug Stress Todo'; detail = 'CI test' }
    if (-not $created.id) { throw 'todo.create did not return id' }
    $tList = Invoke-Rpc 'todo.list'
    $null = Invoke-Rpc 'panel.show' @{ panel = 'qr' }
    Start-Sleep -Milliseconds 250
    $uTree = Invoke-Rpc 'ui.tree' @{ window = 'utilities-0'; compact = $true; maxNodes = 300 }
    if ($uTree.nodeCount -le 0) { throw 'Empty utilities-0 ui.tree' }
    $null = Invoke-Rpc 'panel.hide' @{ panel = 'utilities' }
    $script:passed += 'utilities_todo_and_qr_singleton'
    Write-Host "[OK] UtilitiesWindow (todo + qr) verified (todos=$($tList.count), nodes=$($uTree.nodeCount))"

    # Phase 1e: 拼图窗口
    $null = Invoke-Rpc 'panel.show' @{ panel = 'collage' }
    Start-Sleep -Milliseconds 300
    $cTree = Invoke-Rpc 'ui.tree' @{ window = 'collage'; compact = $true; maxNodes = 300 }
    if ($cTree.nodeCount -le 0) { throw 'Empty collage ui.tree' }
    $null = Invoke-Rpc 'panel.hide' @{ panel = 'collage' }
    $script:passed += 'collage_window'
    Write-Host "[OK] Collage window (nodes=$($cTree.nodeCount))"

    $null = Mark-Rss '01_after_functional_walkthrough'

    # Phase 2A: Stress A — 40 次多面板快速开合切换
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $panels = @('history', 'tray', 'settings', 'todo', 'qr', 'collage')
    for ($i = 0; $i -lt 40; $i++) {
        $pName = $panels[$i % $panels.Count]
        $null = Invoke-Rpc 'panel.show' @{ panel = $pName }
        if ($i % 3 -eq 0) { $null = Invoke-Rpc 'panel.hide' @{ panel = $pName } }
        elseif ($i % 7 -eq 0) { $null = Invoke-Rpc 'panel.hide' @{ panel = 'all' } }
        Assert-Alive $proc "stress-a-panel-$i"
    }
    $null = Invoke-Rpc 'panel.hide' @{ panel = 'all' }
    $sw.Stop()
    $script:metrics['stress_a_panel_thrash_s'] = [double][Math]::Round($sw.Elapsed.TotalSeconds, 2)
    $script:passed += 'stress_a_panel_thrash_40x'
    Write-Host "[OK] Stress A: 40x rapid panel show/hide thrash in $($script:metrics['stress_a_panel_thrash_s'])s"
    $null = Mark-Rss '02_after_stress_a_panels'

    # Phase 2B: Stress B — 4 面板同开下 27 次主题 × 配色 × 语言 × 形态 × 不透明度连切
    $sw = [Diagnostics.Stopwatch]::StartNew()
    foreach ($pName in @('history', 'settings', 'todo', 'collage')) {
        $null = Invoke-Rpc 'panel.show' @{ panel = $pName }
    }
    Start-Sleep -Milliseconds 250
    $combos = @(
        @('standard', 'ink', 'zh-Hans', 'Cards', 0.95),
        @('standard', 'paper', 'en', 'Clothesline', 0.92),
        @('standard', 'sakura', 'zh-Hans', 'Cards', 0.88),
        @('glass', 'glassDark', 'en', 'Clothesline', 0.72),
        @('glass', 'glassLight', 'zh-Hans', 'Cards', 0.78),
        @('cyberpunk', 'cyberNight', 'en', 'Clothesline', 0.96),
        @('pixel', 'pixelNight', 'zh-Hans', 'Cards', 1.0),
        @('brutalism', 'brutalDark', 'en', 'Clothesline', 1.0),
        @('brutalism', 'brutalLight', 'zh-Hans', 'Cards', 1.0)
    )
    for ($r = 0; $r -lt 3; $r++) {
        foreach ($c in $combos) {
            $null = Invoke-Rpc 'settings.patch' @{
                themeStyle = $c[0]
                themePalette = $c[1]
                language = $c[2]
                historyPanelStyle = $c[3]
                surfaceOpacity = $c[4]
            }
            Assert-Alive $proc "stress-b-theme-$r-$($c[1])"
        }
    }
    $null = Invoke-Rpc 'settings.patch' @{ themeStyle = 'standard'; themePalette = 'ink'; language = 'zh-Hans'; historyPanelStyle = 'Cards' }
    $null = Invoke-Rpc 'panel.hide' @{ panel = 'all' }
    $sw.Stop()
    $script:metrics['stress_b_theme_lang_thrash_s'] = [double][Math]::Round($sw.Elapsed.TotalSeconds, 2)
    $script:passed += 'stress_b_theme_lang_style_27x_4panels_open'
    Write-Host "[OK] Stress B: 27x rapid theme/lang/style thrash with 4 panels open in $($script:metrics['stress_b_theme_lang_thrash_s'])s"
    $null = Mark-Rss '03_after_stress_b_themes'

    # Phase 2C: Stress C — 40 次 Cards <-> Clothesline <-> Cursor 高频形态切换与工作集采样
    $null = Invoke-Rpc 'panel.show' @{ panel = 'history' }
    $ws0 = Mark-Rss '04_before_style_40x'
    $styles = @('Cards', 'Clothesline', 'Cursor', 'Cards', 'Clothesline')
    for ($i = 0; $i -lt 20; $i++) {
        $s = $styles[$i % $styles.Count]
        $null = Invoke-Rpc 'settings.patch' @{ historyPanelStyle = $s }
        if ($s -ne 'Cursor') { $null = Invoke-Rpc 'panel.show' @{ panel = 'history' } }
        Assert-Alive $proc "stress-c-style-$i"
    }
    $null = Invoke-Rpc 'settings.patch' @{ historyPanelStyle = 'Cards' }
    $null = Invoke-Rpc 'panel.hide' @{ panel = 'history' }
    Start-Sleep -Milliseconds 500
    $ws20 = Mark-Rss '05_after_style_20x'
    for ($i = 20; $i -lt 40; $i++) {
        $s = $styles[$i % $styles.Count]
        $null = Invoke-Rpc 'settings.patch' @{ historyPanelStyle = $s }
        if ($s -ne 'Cursor') { $null = Invoke-Rpc 'panel.show' @{ panel = 'history' } }
        Assert-Alive $proc "stress-c-style-$i"
    }
    $null = Invoke-Rpc 'settings.patch' @{ historyPanelStyle = 'Cards' }
    $null = Invoke-Rpc 'panel.hide' @{ panel = 'history' }
    Start-Sleep -Milliseconds 500
    $ws40 = Mark-Rss '06_after_style_40x'
    $script:metrics['style_switch_0_to_20_mb'] = [double][Math]::Round($ws20 - $ws0, 1)
    $script:metrics['style_switch_20_to_40_mb'] = [double][Math]::Round($ws40 - $ws20, 1)
    $script:passed += 'stress_c_style_switch_40x'
    Write-Host "[OK] Stress C: 40x Cards/Clothesline/Cursor switch (0->20=$($script:metrics['style_switch_0_to_20_mb']) MB, 20->40=$($script:metrics['style_switch_20_to_40_mb']) MB)"

    # Phase 2D: Stress D — 8 并发 worker 80 次命名管道 RPC 风暴
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $null = Invoke-Rpc 'panel.show' @{ panel = 'history' }
    $null = Invoke-Rpc 'panel.show' @{ panel = 'settings'; section = 'storage' }
    $jobs = @()
    for ($w = 0; $w -lt 8; $w++) {
        $jobs += Start-ThreadJob -ArgumentList $w, $Cli, $dataDir -ScriptBlock {
            param($wid, $cliPath, $dir)
            $errs = @()
            for ($k = 0; $k -lt 10; $k++) {
                $op = ($wid + $k) % 6
                $argsList = switch ($op) {
                    0 { @('--data-dir', $dir, '--timeout', '20000', 'rpc', 'state.dump') }
                    1 { @('--data-dir', $dir, '--timeout', '20000', 'rpc', 'ui.windows') }
                    2 { @('--data-dir', $dir, '--timeout', '20000', 'rpc', 'ui.tree', '{"window":"history","compact":true,"maxNodes":120}') }
                    3 { @('--data-dir', $dir, '--timeout', '20000', 'rpc', 'clipboard.search', "{`"query`":`"t$($k % 5)`",`"limit`":10}") }
                    4 { @('--data-dir', $dir, '--timeout', '20000', 'rpc', 'todo.create', "{`"title`":`"WinRace $wid-$k`"}") }
                    5 { @('--data-dir', $dir, '--timeout', '20000', 'rpc', 'todo.list') }
                }
                $out = & $cliPath @argsList 2>&1
                if ($LASTEXITCODE -ne 0) {
                    $errs += "worker $wid op $op iter $k exit=$LASTEXITCODE out=$($out | Out-String)"
                }
            }
            return $errs
        }
    }
    $stormErrs = @()
    foreach ($j in $jobs) {
        $res = Receive-Job -Job $j -Wait
        if ($res) { $stormErrs += $res }
        Remove-Job -Job $j -Force
    }
    Assert-Alive $proc 'stress-d-concurrent'
    $null = Invoke-Rpc 'panel.hide' @{ panel = 'all' }
    $sw.Stop()
    $script:metrics['stress_d_concurrent_80_rpcs_s'] = [double][Math]::Round($sw.Elapsed.TotalSeconds, 2)
    $script:metrics['stress_d_errors'] = [int]$stormErrs.Count
    if ($stormErrs.Count -gt 0) {
        $script:failures += "Stress D had $($stormErrs.Count) errors: $($stormErrs[0])"
        Write-Host "[FAIL] Stress D: $($stormErrs.Count) errors"
    } else {
        $script:passed += 'stress_d_8thread_80_concurrent_rpcs'
        Write-Host "[OK] Stress D: 8-worker 80 concurrent RPC storm, 0 errors in $($script:metrics['stress_d_concurrent_80_rpcs_s'])s"
    }

    # Phase 2E: Stress E — 3 次写入并发 seed.reset
    $sw = [Diagnostics.Stopwatch]::StartNew()
    for ($i = 0; $i -lt 3; $i++) {
        for ($j = 0; $j -lt 5; $j++) {
            $null = Invoke-Rpc 'todo.create' @{ title = "PreReset $i-$j" }
        }
        $null = Invoke-Rpc 'panel.show' @{ panel = 'history' }
        $rr = Invoke-Rpc 'seed.reset' @{ profile = 'showcase' } -TimeoutMs 30000
        if (-not $rr.ok -or $rr.records -le 0) { throw "seed.reset $i failed" }
        Assert-Alive $proc "stress-e-seed-reset-$i"
    }
    $null = Invoke-Rpc 'panel.hide' @{ panel = 'all' }
    $sw.Stop()
    $script:metrics['stress_e_seed_reset_3x_s'] = [double][Math]::Round($sw.Elapsed.TotalSeconds, 2)
    $script:passed += 'stress_e_seed_reset_3x_under_load'
    Write-Host "[OK] Stress E: 3x write + seed.reset under open panel in $($script:metrics['stress_e_seed_reset_3x_s'])s"

    # Phase 3: 压测后健康核验、日志与看门狗审计、干净退出
    Start-Sleep -Milliseconds 500
    Assert-Alive $proc 'post-stress'
    $script:metrics['post_stress_ws_mb'] = [double](Mark-Rss '07_post_stress')
    $diag = Invoke-Rpc 'diag.tail' @{ lines = 300 }
    [string[]]$logLines = @($diag.lines | ForEach-Object { "$_" })
    [string[]]$errLines = @($logLines | Where-Object { $_ -match '\[ERROR\]|Unhandled|FATAL' })
    [string[]]$stallLines = @($logLines | Where-Object { $_ -match '\[WARN\].*(卡顿|Watchdog|watchdog|UI 线程)' })
    $script:metrics['diag_tail_lines'] = [int]$logLines.Count
    $script:metrics['diag_error_lines'] = $errLines
    $script:metrics['diag_stall_lines'] = $stallLines
    if ($errLines.Count -gt 0) {
        $script:failures += "Diagnostic log contained $($errLines.Count) ERROR lines: $($errLines[0])"
    }
    if ($stallLines.Count -gt 0) {
        Write-Host "[WARN] Watchdog lines detected: $($stallLines -join ' | ')"
    }

    $null = Invoke-Rpc 'app.quit'
    if (-not $proc.WaitForExit(15000)) {
        $proc.Kill()
        throw 'PastePlus.exe hung on app.quit (>15s)'
    }
    $script:metrics['exit_code'] = [int]$proc.ExitCode
    if ($proc.ExitCode -ne 0) {
        $script:failures += "Non-zero ExitCode on app.quit: $($proc.ExitCode)"
    } else {
        $script:passed += 'clean_quit_exit_0'
        Write-Host "[OK] Clean quit: ExitCode=0, WorkingSet $($script:metrics['baseline_ws_mb']) -> $($script:metrics['post_stress_ws_mb']) MB"
    }
}
catch {
    $script:failures += "$($_.Exception.GetType().Name): $($_.Exception.Message)"
    Write-Host "[FAIL] $($_.Exception.Message)"
    if ($_.ScriptStackTrace) { Write-Host $_.ScriptStackTrace }
}
finally {
    if ($null -ne $proc -and -not $proc.HasExited) {
        try { $proc.Kill() } catch {}
    }
    $dumps = @(Get-ChildItem $script:dumpFolder -Filter '*.dmp' -ErrorAction SilentlyContinue)
    if ($dumps.Count -gt 0) {
        $script:failures += "WER crash dump detected ($($dumps.Count) file(s))"
        Show-CrashDumps $Out
    }
    if ($script:failures.Count -gt 0) {
        Show-AppCrashEvents
    }
    Get-ChildItem (Join-Path $dataDir 'Logs') -Filter 'pasteplus-*.log' -ErrorAction SilentlyContinue |
        Copy-Item -Destination $Out -Force
}

$summary = [PSCustomObject]@{
    passed       = $script:passed
    failures     = $script:failures
    metrics      = $script:metrics
    rss_timeline = $script:rssTimeline
}
$summaryJson = ConvertTo-Json -InputObject $summary -Depth 10
Set-Content (Join-Path $Out 'debug-stress-summary.json') $summaryJson -Encoding UTF8
Write-Host "`n=== WINDOWS DEBUG STRESS SUMMARY ==="
Write-Host $summaryJson

if ($script:failures.Count -gt 0) {
    throw "Windows debug stress failed with $($script:failures.Count) failure(s)."
}

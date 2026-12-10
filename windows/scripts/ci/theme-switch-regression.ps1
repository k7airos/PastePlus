# 仅用于 CI 的临时数据目录：在卡片栏与晾衣架形态下反复切换全部 5 套主题形态、形态内配色（含跟随系统与 3 套新配色）与全主题 50–100% 通用不透明度，
# 检查进程存活、界面响应且日志没有 [ERROR]。
param(
    [Parameter(Mandatory)] [string] $Exe,
    [Parameter(Mandatory)] [string] $Data
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ThemeInput {
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int x, int y, uint data, UIntPtr extra);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);
    public static void Chord(params byte[] keys) {
        foreach (var key in keys) keybd_event(key, 0, 0, UIntPtr.Zero);
        Array.Reverse(keys);
        foreach (var key in keys) keybd_event(key, 0, 2, UIntPtr.Zero);
    }
    public static void Click(int x, int y) {
        SetCursorPos(x, y); System.Threading.Thread.Sleep(80);
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        mouse_event(4, 0, 0, 0, UIntPtr.Zero);
    }
    public static void Wheel(int x, int y, int delta) {
        SetCursorPos(x, y); System.Threading.Thread.Sleep(60);
        mouse_event(0x0800, 0, 0, unchecked((uint)delta), UIntPtr.Zero);
    }
}
'@

$started = Get-Date
$script:app = $null
$script:win = $null
$script:step = '启动'
$UIA = [System.Windows.Automation.AutomationElement]

function Show-Diagnostics {
    Write-Host '==== 系统事件日志（崩溃 / 无响应） ===='
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $started } -ErrorAction SilentlyContinue |
        Where-Object { $_.ProviderName -in 'Application Error', 'Application Hang', 'Windows Error Reporting', '.NET Runtime' } |
        ForEach-Object { "---- $($_.ProviderName) #$($_.Id) $($_.TimeCreated)"; $_.Message } |
        Out-Host
    Write-Host '==== 应用日志 ===='
    Get-ChildItem (Join-Path $Data 'Logs') -Filter 'pasteplus-*.log' -ErrorAction SilentlyContinue | Get-Content -Raw | Out-Host
}

function Assert-Alive {
    $script:app.Refresh()
    if ($script:app.HasExited) {
        Show-Diagnostics
        throw "「$($script:step)」后 PastePlus 退出，退出代码 $($script:app.ExitCode)"
    }
    if (-not $script:app.Responding) {
        Start-Sleep -Seconds 5
        $script:app.Refresh()
        if (-not $script:app.HasExited -and -not $script:app.Responding) {
            Show-Diagnostics
            throw "「$($script:step)」后 PastePlus 界面线程无响应"
        }
        Assert-Alive
    }
}

function Step([string] $name, [scriptblock] $action) {
    $script:step = $name
    Write-Host "▸ $name"
    & $action
    Assert-Alive
}

function Configure-PanelStyle([string] $style) {
    if (-not (Get-Process PastePlus -ErrorAction SilentlyContinue)) {
        Start-Process $Exe
        Start-Sleep -Seconds 6
    }
    Get-Process PastePlus -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 2
    python -I -c @"
import json, sqlite3, sys, time
db = sqlite3.connect(sys.argv[1])
db.execute('CREATE TABLE IF NOT EXISTS settings (id INTEGER PRIMARY KEY CHECK (id = 1), payload BLOB NOT NULL, updated_at REAL NOT NULL)')
row = db.execute('SELECT payload FROM settings WHERE id = 1').fetchone()
data = json.loads(row[0]) if row else {}
data['historyPanelStyle'] = sys.argv[2]
data['autoHidePanels'] = False
db.execute('INSERT OR REPLACE INTO settings(id, payload, updated_at) VALUES(1, ?, ?)', (json.dumps(data).encode(), time.time()))
db.commit()
"@ (Join-Path $Data 'database.sqlite3') $style
    if ($LASTEXITCODE -ne 0) { throw "无法设置历史面板形态 $style" }
    $script:app = Start-Process $Exe -PassThru
    Start-Sleep -Seconds 5
    Assert-Alive
}

function Find-SettingsWindow([int] $timeoutMs = 6000) {
    $deadline = (Get-Date).AddMilliseconds($timeoutMs)
    $byProcess = New-Object System.Windows.Automation.PropertyCondition($UIA::ProcessIdProperty, $script:app.Id)
    do {
        $windows = $UIA::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $byProcess)
        foreach ($window in $windows) {
            if ($window.Current.Name -match '^PastePlus (设置|Settings)$') { return $window }
        }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    return $null
}

function Find-InWindow(
    $window,
    [string] $pattern,
    [int] $timeoutMs = 3000,
    [int] $minWidth = 20,
    [switch] $DetailOnly,
    [System.Windows.Automation.ControlType] $ControlType = $null
) {
    $deadline = (Get-Date).AddMilliseconds($timeoutMs)
    $screen = [System.Windows.Forms.SystemInformation]::VirtualScreen
    do {
        $winRect = $window.Current.BoundingRectangle
        $minDetailX = if (-not [double]::IsNaN($winRect.Width) -and $winRect.Width -gt 240) {
            $winRect.X + [Math]::Max(190.0, $winRect.Width * 0.28)
        } else {
            [double]::NegativeInfinity
        }
        foreach ($element in $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
            try {
                if ($null -ne $ControlType -and $element.Current.ControlType -ne $ControlType) { continue }
                if ($element.Current.Name -match $pattern) {
                    if ($element.Current.IsOffscreen) { continue }
                    $rect = $element.Current.BoundingRectangle
                    if ([double]::IsNaN($rect.Width) -or $rect.Width -lt $minWidth -or $rect.Height -le 0) { continue }
                    $cx = $rect.X + $rect.Width / 2
                    $cy = $rect.Y + $rect.Height / 2
                    if ($cx -lt $screen.Left -or $cx -gt $screen.Right -or $cy -lt $screen.Top -or $cy -gt $screen.Bottom) { continue }
                    if ($DetailOnly -and $cx -le $minDetailX) { continue }
                    if (-not [double]::IsNaN($winRect.Width) -and $winRect.Height -gt 80) {
                        if ($cy -lt $winRect.Y + 35 -or $cy -gt $winRect.Y + $winRect.Height - 10) { continue }
                    }
                    return $element
                }
            } catch { }
        }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $deadline)
    return $null
}

function Click-Element($element) {
    $rect = $element.Current.BoundingRectangle
    $x = [int]($rect.X + $rect.Width / 2)
    $y = [int]($rect.Y + $rect.Height / 2)
    [ThemeInput]::Click($x, $y)
}

function Open-ThemeSettings {
    Start-Process $Exe -ArgumentList '--settings', 'theme'
    Start-Sleep -Seconds 2
    Assert-Alive
    $win = Find-SettingsWindow
    if ($null -eq $win) {
        Show-Diagnostics
        throw '未找到 PastePlus 设置窗口'
    }
    # 把设置窗口挪到屏幕上半区（Y=10..450），避免被底部置顶的 HistoryWindow（Y=475..720）遮挡点击。
    $hwnd = [IntPtr]$win.Current.NativeWindowHandle
    if ($hwnd -ne [IntPtr]::Zero) {
        [void][ThemeInput]::MoveWindow($hwnd, 172, 10, 680, 440, $true)
        Start-Sleep -Milliseconds 300
    }
    $script:win = $win
    return $win
}

function Dump-WindowTree($window) {
    if ($null -eq $window) { return }
    Write-Host "窗口「$($window.Current.Name)」$($window.Current.BoundingRectangle)"
    $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
        Select-Object -First 80 | ForEach-Object {
            try { Write-Host "  $($_.Current.ControlType.ProgrammaticName) 「$($_.Current.Name)」 offscreen=$($_.Current.IsOffscreen) $($_.Current.BoundingRectangle)" } catch { }
        }
}

function Scroll-Detail($window, [int] $delta) {
    $rect = $window.Current.BoundingRectangle
    $x = [int]($rect.X + $rect.Width * 0.65)
    $y = [int]($rect.Y + $rect.Height * 0.55)
    [ThemeInput]::Wheel($x, $y, $delta)
    Start-Sleep -Milliseconds 250
}

function Click-Theme($window, [string] $pattern, [string] $label) {
    if ($null -eq $window) { $window = Find-SettingsWindow; $script:win = $window }
    $el = Find-InWindow $window $pattern -TimeoutMs 1800 -MinWidth 20 -DetailOnly
    if ($null -eq $el) {
        Scroll-Detail $window -480
        $el = Find-InWindow $window $pattern -TimeoutMs 1800 -MinWidth 20 -DetailOnly
    }
    if ($null -eq $el) {
        Scroll-Detail $window 960
        $el = Find-InWindow $window $pattern -TimeoutMs 1800 -MinWidth 20 -DetailOnly
    }
    if ($null -eq $el) {
        Dump-WindowTree $window
        throw "未找到主题卡片：$label ($pattern)"
    }
    Click-Element $el
    Start-Sleep -Milliseconds 450
    Assert-Alive
}

$styles = @(
    @{ Label = 'Liquid Glass'; Pattern = '^流光玻璃$|^Liquid Glass$' },
    @{ Label = 'Cyberpunk'; Pattern = '^赛博朋克$|^Cyberpunk$' },
    @{ Label = 'Pixel Pack'; Pattern = '^像素背包$|^Pixel Pack$' },
    @{ Label = 'Brutalism'; Pattern = '^粗野主义$|^Brutalism$' },
    @{ Label = 'Standard'; Pattern = '^默认现代$|^Standard$' }
)

function Adjust-And-Reset-Opacity($window, [string] $styleLabel) {
    $slider = Find-InWindow $window '^不透明度$|^Opacity$' -TimeoutMs 1200 -MinWidth 40 -DetailOnly -ControlType ([System.Windows.Automation.ControlType]::Slider)
    if ($null -eq $slider) {
        Scroll-Detail $window -360
        $slider = Find-InWindow $window '^不透明度$|^Opacity$' -TimeoutMs 1800 -MinWidth 40 -DetailOnly -ControlType ([System.Windows.Automation.ControlType]::Slider)
    }
    if ($null -eq $slider) {
        Scroll-Detail $window -360
        $slider = Find-InWindow $window '^不透明度$|^Opacity$' -TimeoutMs 2000 -MinWidth 40 -DetailOnly -ControlType ([System.Windows.Automation.ControlType]::Slider)
    }
    if ($null -eq $slider) { Dump-WindowTree $window; throw "$styleLabel 未显示不透明度滑块" }
    $rect = $slider.Current.BoundingRectangle
    # 点击 30% 位置（约 65% 不透明度）触发半透明毛玻璃与防抖落盘，再恢复默认。
    [ThemeInput]::Click([int]($rect.X + $rect.Width * 0.30), [int]($rect.Y + $rect.Height / 2))
    Start-Sleep -Milliseconds 500
    Assert-Alive
    $reset = Find-InWindow $window '^恢复默认$|^Reset to Default$' -TimeoutMs 2000 -MinWidth 20 -DetailOnly
    if ($null -eq $reset) { Dump-WindowTree $window; throw "$styleLabel 未找到恢复默认按钮" }
    Click-Element $reset
    Start-Sleep -Milliseconds 450
    Assert-Alive
}

try {
    Configure-PanelStyle 'cards'
    $script:win = $null
    Step 'cards：打开外观设置页' { [void](Open-ThemeSettings) }

    for ($round = 1; $round -le 2; $round++) {
        foreach ($style in $styles) {
            Step "cards 第 $round 轮切换主题形态：$($style.Label)" {
                Click-Theme $script:win $style.Pattern $style.Label
            }
        }
    }

    Step 'cards：默认现代切换全部形态内配色（含绯樱和纸与跟随系统）' {
        Click-Theme $script:win '^默认现代$|^Standard$' 'Standard'
        Click-Theme $script:win '^晨雾微光$|^Morning Paper$' 'Morning Paper'
        Click-Theme $script:win '^绯樱和纸$|^Sakura Paper$' 'Sakura Paper'
        Click-Theme $script:win '^跟随系统$|^System$' 'System (Standard)'
        Click-Theme $script:win '^暗夜墨色$|^Midnight Ink$' 'Midnight Ink'
        Adjust-And-Reset-Opacity $script:win 'Standard'
    }

    Step 'cards：流光玻璃切换曜石流光/冰蓝流光/跟随系统并调节不透明度' {
        Scroll-Detail $script:win 720
        Click-Theme $script:win '^流光玻璃$|^Liquid Glass$' 'Liquid Glass'
        Click-Theme $script:win '^曜石流光$|^Obsidian Glass$' 'Obsidian Glass'
        Click-Theme $script:win '^跟随系统$|^System$' 'System (Glass)'
        Click-Theme $script:win '^冰蓝流光$|^Frosted Ice$' 'Frosted Ice'
        Adjust-And-Reset-Opacity $script:win 'Liquid Glass'
    }

    Step 'cards：粗野主义切换报刊白纸/暗黑工业/跟随系统并调节不透明度' {
        Scroll-Detail $script:win 720
        Click-Theme $script:win '^粗野主义$|^Brutalism$' 'Brutalism'
        Click-Theme $script:win '^报刊白纸$|^Newsprint$' 'Newsprint'
        Click-Theme $script:win '^跟随系统$|^System$' 'System (Brutalism)'
        Click-Theme $script:win '^暗黑工业$|^Carbon Signal$' 'Carbon Signal'
        Adjust-And-Reset-Opacity $script:win 'Brutalism'
    }

    Configure-PanelStyle 'clothesline'
    Step 'clothesline：打开外观设置页' { [void](Open-ThemeSettings) }
    foreach ($labelPattern in @(
        @('Liquid Glass', '^流光玻璃$|^Liquid Glass$'),
        @('Obsidian Glass', '^曜石流光$|^Obsidian Glass$'),
        @('Pixel Pack', '^像素背包$|^Pixel Pack$'),
        @('Brutalism', '^粗野主义$|^Brutalism$'),
        @('Newsprint', '^报刊白纸$|^Newsprint$'),
        @('Standard', '^默认现代$|^Standard$'),
        @('Sakura Paper', '^绯樱和纸$|^Sakura Paper$'),
        @('Midnight Ink', '^暗夜墨色$|^Midnight Ink$')
    )) {
        Step "clothesline 切换主题/配色：$($labelPattern[0])" {
            Click-Theme $script:win $labelPattern[1] $labelPattern[0]
        }
    }

    $logs = Get-ChildItem (Join-Path $Data 'Logs') -Filter 'pasteplus-*.log' | Get-Content -Raw
    if ($logs -match '\[ERROR\]') { Show-Diagnostics; throw '主题切换回归期间出现错误' }
    Write-Host '主题切换回归通过：全部 5 套形态、形态内配色（含跟随系统与 3 套新配色）、通用不透明度与晾衣架切换后进程正常且无错误日志'
}
finally {
    if ($null -ne $script:app -and -not $script:app.HasExited) { Stop-Process -Id $script:app.Id -Force }
    Start-Sleep -Milliseconds 500
    $dbPath = Join-Path $Data 'database.sqlite3'
    if (Test-Path $dbPath) {
        python -I -c @"
import json, sqlite3, sys, time
db = sqlite3.connect(sys.argv[1])
row = db.execute('SELECT payload FROM settings WHERE id = 1').fetchone()
if row:
    data = json.loads(row[0])
    data['historyPanelStyle'] = 'cards'
    data['autoHidePanels'] = True
    data['theme'] = 'system'
    data['themeStyle'] = 'standard'
    data['themePalettes'] = {'standard': 'system'}
    data.pop('themeStyleSurfaceOpacity', None)
    data.pop('themeStyleSurfaceSolidity', None)
    data.pop('themeSurfaceSolidity', None)
    data['lastHistoryTab'] = 'all'
    db.execute('INSERT OR REPLACE INTO settings(id, payload, updated_at) VALUES(1, ?, ?)', (json.dumps(data).encode(), time.time()))
    db.commit()
"@ $dbPath
    }
}

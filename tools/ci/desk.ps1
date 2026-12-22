param($targets, $res)
# 桌面小工具：平常在一般視窗下面、按 Win+D 時看得到、檔案總管重開後還在（新舊版一起比）
function Out([string]$text) { Add-Content -Path (Join-Path $res 'desk.txt') -Value $text -Encoding utf8; Write-Host $text }
function State([string]$when) {
    $w = Find-Window $a.P.Id 'IslandBar 桌面小工具'; $s = Find-Window $a.P.Id 'IslandBar 工作列'
    $wt = if ($w -eq [IntPtr]::Zero) { '不見了' } else { "看得到=$([W]::Visible($w)) 最上層=$([W]::TopMost($w)) 位置=$([W]::Rect($w)) 被蓋住：$([W]::CoveredBy($w))" }
    $st = if ($s -eq [IntPtr]::Zero) { '不見了' } else { "看得到=$([W]::Visible($s)) 位置=$([W]::Rect($s)) 被蓋住：$([W]::CoveredBy($s))" }
    Out "  [$when]`n    小工具：$wt`n    工作列條：$st"
}
$form = 'Add-Type -AssemblyName System.Windows.Forms; $f = [Windows.Forms.Form]::new(); $f.Text = "一般視窗"; $f.StartPosition = "Manual"; $f.Left = 560; $f.Top = 60; $f.Width = 420; $f.Height = 420; [Windows.Forms.Application]::Run($f)'
$n = 0
foreach ($t in $targets) {
    $n++
    Out "== $($t[0])"
    Stop-App
    New-Settings @{}
    $a = Start-App $t[1] $true
    Start-Sleep -Seconds 14
    $f = Start-Process pwsh -ArgumentList '-NoProfile', '-WindowStyle', 'Hidden', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($form))) -PassThru
    Start-Sleep -Seconds 6
    State '開著一般視窗'
    Save-Screen (Join-Path $res "desk$n-1-window.png")
    [W]::Chord(0x5B, 0x44)     # Win+D
    Start-Sleep -Milliseconds 2500
    State 'Win+D 顯示桌面'
    Save-Screen (Join-Path $res "desk$n-2-desktop.png")
    [W]::Chord(0x5B, 0x44)
    Start-Sleep -Milliseconds 2500
    State '再按一次 Win+D'
    Save-Screen (Join-Path $res "desk$n-3-back.png")
    # 檔案總管重開（當掉、更新後常見）
    $ex = [W]::PidOf([W]::FindWindowW('Shell_TrayWnd', $null))
    Stop-Process -Id $ex -Force
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt 12 -and [W]::FindWindowW('Shell_TrayWnd', $null) -eq [IntPtr]::Zero) { Start-Sleep -Milliseconds 300 }
    if ([W]::FindWindowW('Shell_TrayWnd', $null) -eq [IntPtr]::Zero) { Start-Process explorer.exe }
    Start-Sleep -Seconds 14
    State '檔案總管重開後'
    Save-Screen (Join-Path $res "desk$n-4-explorer.png")
    Stop-Process $f -Force -ErrorAction SilentlyContinue
    Get-Content (Join-Path $env:APPDATA 'IslandBar\log.txt') -Encoding utf8 | Select-String 'Watchdog|UI 工作|DesktopPin|FATAL|ERROR|TaskbarStrip|Explorer|檔案總管' | Select-Object -Last 14 | ForEach-Object { Out ('    log: ' + $_.Line) }
}
Stop-App

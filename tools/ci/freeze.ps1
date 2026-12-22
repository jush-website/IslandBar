param($targets, $res)
# 檔案總管卡住 24 秒時，IslandBar 會不會跟著卡住？（在測試機上把 explorer 暫停）
function Out([string]$text) { Add-Content -Path (Join-Path $res 'freeze.txt') -Value $text -Encoding utf8; Write-Host $text }
$ex = Get-Process explorer -ErrorAction SilentlyContinue | Where-Object { [W]::PidOf([W]::FindWindowW('Shell_TrayWnd', $null)) -eq $_.Id } | Select-Object -First 1
if (-not $ex) { Out '找不到檔案總管（工作列）'; return }
Out "explorer pid=$($ex.Id)"
$cases = @(
    @('小工具開、工作列條開', @{}, $true),
    @('小工具關、工作列條開', @{ WidgetEnabled = $false }, $true),
    @('小工具開、工作列條關', @{ IslandPlacement = 'top' }, $false),
    @('小工具關、工作列條關', @{ IslandPlacement = 'top'; WidgetEnabled = $false }, $false)
)
foreach ($t in $targets) {
    Out "== $($t[0])"
    foreach ($c in $cases) {
        Stop-App
        New-Settings $c[1]
        $a = Start-App $t[1] $c[2]
        Start-Sleep -Seconds 22
        $h = Get-MainHwnd $a.P.Id
        $before = [W]::Ping($h, 5000)
        $line = @(); $max = 0; $noReply = 0
        [W]::Suspend($ex.Id)
        try {
            $end = (Get-Date).AddSeconds(24)
            while ((Get-Date) -lt $end) {
                $v = [W]::Ping($h, 3000)
                if ($v -lt 0) { $noReply++; $line += 'X' } else { if ($v -gt $max) { $max = $v }; $line += $v }
                Start-Sleep -Milliseconds 500
            }
        }
        finally { [W]::Resume($ex.Id) }
        Start-Sleep -Seconds 4
        $after = [W]::Ping($h, 10000)
        Out ("[{0}] 平常 {1} ms；檔案總管停住時：{2} 次超過 3 秒沒回應，其餘最長 {3} ms；恢復後 {4} ms" -f $c[0], $before, $noReply, $max, $after)
        Out ("    " + ($line -join ' '))
        Get-Content (Join-Path $env:APPDATA 'IslandBar\log.txt') -Encoding utf8 | Select-String 'Watchdog|UI 工作|DesktopPin|FATAL|TaskbarStrip: x' | Select-Object -Last 8 | ForEach-Object { Out ("    log: " + $_.Line) }
    }
}
Stop-App

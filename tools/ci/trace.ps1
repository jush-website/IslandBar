param($targets, $res)
# 用 dotnet-trace 看閒置時畫面執行緒到底在做什麼
function Out([string]$text) { Add-Content -Path (Join-Path $res 'trace.txt') -Value $text -Encoding utf8; Write-Host $text }
dotnet tool install -g dotnet-trace 2>&1 | Out-Null
dotnet tool install -g dotnet-counters 2>&1 | Out-Null
$env:PATH += ";$env:USERPROFILE\.dotnet\tools"
Out ("dotnet-trace " + ((dotnet-trace --version) -join ' '))
$k = 0
foreach ($t in $targets) {
    $k++
    Stop-App
    New-Settings @{}
    $a = Start-App $t[1] $true
    Start-Sleep -Seconds 60
    $csv = Join-Path $env:RUNNER_TEMP "c$k.csv"
    dotnet-counters collect -p $a.P.Id --counters System.Runtime --format csv -o $csv --duration 00:00:40 2>&1 | Out-Null
    if (Test-Path $csv) {
        $rows = Import-Csv $csv
        Out "== $($t[0])：執行階段計數（40 秒）"
        $rows | Group-Object 'Counter Name' | ForEach-Object {
            $v = $_.Group | ForEach-Object { [double]$_.'Mean/Increment' }
            $m = $v | Measure-Object -Average -Maximum -Sum
            Out ('  {0}: 平均 {1:0.##}、最大 {2:0.##}、合計 {3:0.##}' -f $_.Name, $m.Average, $m.Maximum, $m.Sum)
        }
    }
    $nt = Join-Path $env:RUNNER_TEMP "t$k.nettrace"
    dotnet-trace collect -p $a.P.Id --providers 'Microsoft-DotNETCore-SampleProfiler:0:4,Microsoft-Windows-DotNETRuntime:0x14C14FCCBD:4' --duration 00:00:45 -o $nt 2>&1 | Select-Object -Last 3 | ForEach-Object { Out "  $_" }
    if (Test-Path $nt) {
        dotnet-trace convert $nt --format Speedscope -o (Join-Path $env:RUNNER_TEMP "t$k") 2>&1 | Out-Null
        $ss = Get-ChildItem $env:RUNNER_TEMP -Filter "t$k*speedscope.json" | Select-Object -First 1
        if ($ss) { python (Join-Path $PSScriptRoot 'speedscope.py') $ss.FullName 2>&1 | ForEach-Object { Out $_ } } else { Out '  轉檔失敗' }
    }
}
Stop-App

param($targets, $res)
function Out([string]$text) { Add-Content -Path (Join-Path $res 'perf.txt') -Value $text -Encoding utf8; Write-Host $text }
$cases = @(
    @('使用者的設定（工作列條＋桌面小工具）', @{}, $true),
    @('只有上方動態島', @{ IslandPlacement = 'top'; Position = 'TopCenter'; AlongEdge = $null; WidgetEnabled = $false }, $false)
)
foreach ($c in $cases) {
    Out "== $($c[0])"
    foreach ($t in $targets) {
        New-Settings $c[1]
        # 啟動時間：第一次（單檔要先解壓）＋之後三次
        $times = @()
        for ($i = 0; $i -lt 4; $i++) {
            Stop-App
            $a = Start-App $t[1] $c[2]
            $times += ('{0}/{1}' -f $a.First, $a.Strip)
            Start-Sleep -Milliseconds 1500
        }
        Out ("[{0}] 啟動 ms（視窗/工作列條）：{1}" -f $t[0], ($times -join '  '))
        Start-Sleep -Seconds 50    # 等一開始的偵測、下載資料都做完
        $h = Get-MainHwnd $a.P.Id
        Out ("[{0}] {1}" -f $t[0], (Get-Mem $a.P))
        Out ("[{0}] 閒置 60 秒：{1}" -f $t[0], (Measure-Idle $a.P 60))
        Out ("[{0}] 畫面停頓：{1}" -f $t[0], [W]::Hitches($h, 20))
        Out ("[{0}] 之後 {1}" -f $t[0], (Get-Mem $a.P))
    }
}
Stop-App

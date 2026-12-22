param($common, $res)
# 比較打包方式：檔案大小、啟動時間、記憶體
function Out([string]$text) { Add-Content -Path (Join-Path $res 'pack.txt') -Value $text -Encoding utf8; Write-Host $text }
$one = '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true'
$variants = @(
    @('免安裝版：單檔＋壓縮', ($one + '-p:EnableCompressionInSingleFile=true')),
    @('一般檔案', @('-p:PublishSingleFile=false')),
    @('單檔、不壓縮、原生元件放旁邊', @('-p:PublishSingleFile=true', '-p:EnableCompressionInSingleFile=false', '-p:IncludeNativeLibrariesForSelfExtract=false')),
    @('單檔、不壓縮、原生元件自己解壓', ($one + '-p:EnableCompressionInSingleFile=false'))
)
$i = 0
foreach ($v in $variants) {
    $i++
    $dir = Join-Path $env:RUNNER_TEMP "pack$i"
    & dotnet @common @($v[1]) -o $dir 2>&1 | Out-File "pack$i.log" -Encoding utf8
    $exe = Join-Path $dir 'IslandBar.exe'
    if (-not (Test-Path $exe)) { Out "[$($v[0])] 編譯失敗"; Out ((Select-String "pack$i.log" -Pattern 'error' | Select-Object -First 5 | ForEach-Object Line) -join "`n"); continue }
    $size = (Get-ChildItem $dir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
    $n = (Get-ChildItem $dir -Recurse -File).Count
    if ($n -lt 20) { Out ('    ' + ((Get-ChildItem $dir -Recurse -File | ForEach-Object { '{0} {1:0.0}' -f $_.Name, ($_.Length / 1MB) }) -join '、')) }
    $zip = Join-Path $env:RUNNER_TEMP "pack$i.zip"
    Compress-Archive -Path "$dir\*" -DestinationPath $zip -Force -CompressionLevel Optimal
    New-Settings @{}
    $times = @()
    for ($k = 0; $k -lt 4; $k++) { Stop-App; $a = Start-App $exe $true; $times += ('{0}/{1}' -f $a.First, $a.Strip); Start-Sleep -Milliseconds 1500 }
    Start-Sleep -Seconds 40
    Out ("[{0}] {1} 個檔、{2:0} MB（壓成 zip {3:0} MB）；啟動 ms {4}；{5}" -f $v[0], $n, $size, ((Get-Item $zip).Length / 1MB), ($times -join '  '), (Get-Mem $a.P))
    Out ("    閒置：" + (Measure-Idle $a.P 30))
    # hook／狀態列：每次都要重新開一個程式，量一次要多久
    Stop-App
    $h = @()
    for ($k = 0; $k -lt 4; $k++) {
        $psi = [Diagnostics.ProcessStartInfo]::new($exe, '--statusline'); $psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true
        $sw = [Diagnostics.Stopwatch]::StartNew(); $q = [Diagnostics.Process]::Start($psi)
        $q.StandardInput.Write('{"model":{"display_name":"Opus"}}'); $q.StandardInput.Close(); $null = $q.StandardOutput.ReadToEnd(); $q.WaitForExit(20000) | Out-Null
        $h += $sw.ElapsedMilliseconds
    }
    Out ("    狀態列指令（ms）：" + ($h -join '  '))
    if ($i -eq 1 -or $i -eq 3) {
        # 包成單一 exe 時，原生元件的找法不一樣：每一種轉換都跑一次（一般檔案由 [health] 測）
        $hd = Join-Path $res "pack$i-health"; New-Item -ItemType Directory -Force $hd | Out-Null
        $p = Start-Process -FilePath $exe -ArgumentList '--health-test', $hd -PassThru
        if (-not $p.WaitForExit(900000)) { Stop-Process $p -Force; Out '    轉換測試逾時' }
        Out ('    ' + ((Get-Content (Join-Path $hd 'health.txt') -Encoding utf8 -ErrorAction SilentlyContinue | Select-String '^轉換：' | ForEach-Object Line) -join ' '))
    }
}
Stop-App

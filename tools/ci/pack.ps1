param($common, $res)
# 比較打包方式：檔案大小、啟動時間、記憶體
function Out([string]$text) { Add-Content -Path (Join-Path $res 'pack.txt') -Value $text -Encoding utf8; Write-Host $text }
$one = '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true'
$variants = @(
    @('免安裝版：單檔＋壓縮', ($one + '-p:EnableCompressionInSingleFile=true')),
    @('安裝版：一般檔案', @('-p:PublishSingleFile=false')),
    @('安裝版＋GC 不另開執行緒', @('-p:PublishSingleFile=false', '-p:ConcurrentGarbageCollection=false')),
    @('安裝版＋關掉 PGO', @('-p:PublishSingleFile=false', '-p:TieredPGO=false')),
    @('安裝版＋兩個都用', @('-p:PublishSingleFile=false', '-p:ConcurrentGarbageCollection=false', '-p:TieredPGO=false'))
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
}
Stop-App

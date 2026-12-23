$ErrorActionPreference = 'Continue'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$env:PYTHONUTF8 = '1'
. (Join-Path $PSScriptRoot 'lib.ps1')
New-Item -ItemType Directory -Force results | Out-Null
$res = (Resolve-Path results).Path
$msg = "$env:MSG"
function Short([string]$l) { $l.Trim() -replace '\s*\[[^\]]*csproj[^\]]*\]\s*$', '' -replace '^.*?src\\IslandBar\\', '' }
function Want([string]$t) { $msg -match [regex]::Escape("[$t]") }
function Out([string]$file, [string]$text) { Add-Content -Path (Join-Path $res $file) -Value $text -Encoding utf8; Write-Host $text }

# ---------------- 改善前的版本（正式發布的那一版） ----------------
$base = 'v1.16.65'
$baseExe = Join-Path $env:RUNNER_TEMP 'base\IslandBar.exe'
if ((Want 'perf') -or (Want 'freeze') -or (Want 'trace') -or (Want 'desk') -or (Want 'baseshots')) {
    New-Item -ItemType Directory -Force (Split-Path $baseExe) | Out-Null
    gh release download $base --repo $env:GITHUB_REPOSITORY --pattern 'IslandBar-portable.exe' --output $baseExe --clobber
    Out 'info.txt' ("base $base {0:0.0} MB" -f ((Get-Item $baseExe).Length / 1MB))
}

# ---------------- 編譯現在的版本（跟安裝版一樣：一個不壓縮的 exe＋原生元件放旁邊） ----------------
$newExe = Join-Path $PWD 'publish\IslandBar.exe'
$common = @('publish', 'src/IslandBar/IslandBar.csproj', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:DebugType=none')
$setup = '-p:PublishSingleFile=true', '-p:EnableCompressionInSingleFile=false'    # 跟 build.yml 的安裝版一樣
& dotnet @common @setup -o publish 2>&1 | Out-File build.log -Encoding utf8
$ok = Test-Path $newExe
$errs = Select-String -Path build.log -Pattern ': error |error NU|error MSB' | ForEach-Object { Short $_.Line } | Sort-Object -Unique | Select-Object -First 60
$warns = Select-String -Path build.log -Pattern ': warning (CS|NU|MSB|MC)' | ForEach-Object { Short $_.Line } | Sort-Object -Unique | Select-Object -First 60
Out 'build.txt' ("編譯：" + $(if ($ok) { '成功 {0:0} MB、{1} 個檔' -f ((Get-ChildItem publish -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), (Get-ChildItem publish -Recurse -File).Count } else { '失敗' }))
if ($errs) { Out 'build.txt' ($errs -join "`n") }
if ($warns) { Out 'build.txt' ("警告：`n" + ($warns -join "`n")) }

if (Test-Path tests/IslandBar.Tests/IslandBar.Tests.csproj) {
    tzutil /s 'Taipei Standard Time'    # 跟使用者同一個時區測（行事曆的時間換算才測得到）
    if (Want 'update') { $env:ISLANDBAR_NET_TEST = '1' }    # 發布後：真的去 GitHub 下載最新的安裝檔、驗證
    & dotnet test tests/IslandBar.Tests/IslandBar.Tests.csproj -c Release --nologo -v q 2>&1 | Out-File test.log -Encoding utf8
    $env:ISLANDBAR_NET_TEST = $null
    Out 'tests.txt' ((Get-Content test.log | Select-Object -Last 60) -join "`n")
}
if (Want 'deps') {
    foreach ($m in '--vulnerable', '--deprecated', '--outdated') { Out 'deps.txt' ("== $m`n" + ((& dotnet list src/IslandBar/IslandBar.csproj package $m --include-transitive 2>&1) -join "`n")) }
}
if (Want 'linux') {
    # Linux 版共用 Log.cs、PairService.cs：這裡只確認編得過
    & dotnet publish src/IslandBar.Linux/IslandBar.Linux.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=none -o publish-linux 2>&1 | Out-File linux.log -Encoding utf8
    Out 'build.txt' ("Linux 版：" + $(if (Test-Path publish-linux/islandbar) { '成功' } else { "失敗`n" + ((Select-String -Path linux.log -Pattern ': error ' | ForEach-Object { Short $_.Line } | Sort-Object -Unique | Select-Object -First 20) -join "`n") }))
}
if (-not $ok) { return }

$targets = @()
if (Test-Path $baseExe) { $targets += , @("改善前 $base", $baseExe) }
$targets += , @('現在', $newExe)

if (Want 'perf') { & (Join-Path $PSScriptRoot 'perf.ps1') $targets $res }
if (Want 'freeze') { & (Join-Path $PSScriptRoot 'freeze.ps1') $targets $res }
if (Want 'desk') { & (Join-Path $PSScriptRoot 'desk.ps1') $targets $res }
if (Want 'trace') { & (Join-Path $PSScriptRoot 'trace.ps1') $targets $res }
if (Want 'msi') { & (Join-Path $PSScriptRoot 'msi.ps1') $common $setup $res }
if (Want 'pack') { & (Join-Path $PSScriptRoot 'pack.ps1') $common $setup $res }
if (Want 'baseshots') {
    # 改善前的畫面，用來跟現在的逐張比對
    New-Settings @{}
    New-Item -ItemType Directory -Force "$res\base" | Out-Null
    $p = Start-Process -FilePath $baseExe -ArgumentList '--shot', "$res\base" -PassThru
    if (-not $p.WaitForExit(400000)) { Stop-Process $p -Force }
}
if (Want 'shots') {
    New-Settings @{ WeatherAuto = $false }    # 不要跳出 Windows 的「允許定位」視窗：它會蓋住整個畫面、擋住滑鼠
    $p = Start-Process -FilePath $newExe -ArgumentList '--shot', $res -PassThru
    if (-not $p.WaitForExit(600000)) { Stop-Process $p -Force; 'timeout' | Out-File (Join-Path $res 'timeout.txt') }
}
if (Want 'health') {
    Remove-Item $global:DataDir -Recurse -Force -ErrorAction SilentlyContinue
    $p = Start-Process -FilePath $newExe -ArgumentList '--health-test', $res -PassThru
    if (-not $p.WaitForExit(1500000)) { Stop-Process $p -Force; 'timeout' | Out-File (Join-Path $res 'health-timeout.txt') }
}
Copy-Item (Join-Path $global:DataDir 'log.txt') (Join-Path $res 'last-log.txt') -ErrorAction SilentlyContinue

param($common, $res)
# 安裝檔：從正式版（單一壓縮 exe）升級到新版 → 再升一次 → 移除。跟 IslandBar 自己更新時用同一種方式執行。
# 升級時 IslandBar 正在執行，好幾個 Claude Code 也一直在呼叫 --statusline（兩次升級都是）：
# 檔案被占用時也要裝得完，換到一半的時候也不能跳出錯誤視窗。
function Out([string]$text) { Add-Content -Path (Join-Path $res 'msi.txt') -Value $text -Encoding utf8; Write-Host $text }
$dir = Join-Path $env:LOCALAPPDATA 'Programs\IslandBar'
$t = $env:RUNNER_TEMP
gh release download v1.16.65 --repo $env:GITHUB_REPOSITORY --pattern '*.msi' --dir $t --clobber
$old = Join-Path $t 'IslandBar-Setup-1.16.65.msi'

function Build([string]$name, [string[]]$extra, [string]$v) {
    & dotnet @common @extra "-p:Version=$v" -o "$t\$name\files$v" 2>&1 | Out-File "msi-publish-$name-$v.log" -Encoding utf8
    # --no-incremental：只換版本號時增量編譯會以為沒變，直接拿上一個安裝檔來用
    & dotnet build installer/IslandBar.Installer.wixproj --no-incremental -c Release "-p:ProductVersion=$v" "-p:PublishDir=$t\$name\files$v\" -o "$t\$name\msi$v" 2>&1 | Out-File "msi-$name-$v.log" -Encoding utf8
    $m = Get-ChildItem "$t\$name\msi$v" -Filter *.msi -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $m) { Out "做安裝檔失敗 $name $v"; Out ((Select-String "msi-$name-$v.log" -Pattern 'error' | Select-Object -First 12 | ForEach-Object { $_.Line.Trim() }) -join "`n"); return $null }
    $f = "$t\$name\IslandBar-Setup-$v.msi"
    Copy-Item $m.FullName $f
    $f
}
$script:shot = 0
function Dialogs {
    # 有沒有跳出視窗：IslandBar（--statusline 那種不該有視窗）和安裝程式
    foreach ($p in @(Get-Process IslandBar, msiexec -ErrorAction SilentlyContinue)) {
        foreach ($h in [W]::Of([uint32]$p.Id, $true)) { if ([W]::Class($h) -eq '#32770') { "$($p.ProcessName) $($p.Id)「$([W]::Title($h))」" } }
    }
}
function Msi([string]$verb, [string]$file, [string]$log) {
    $sw = [Diagnostics.Stopwatch]::StartNew(); $seen = @{}
    $p = Start-Process msiexec.exe -ArgumentList "$verb `"$file`" /passive /norestart /l*v `"$t\$log`"" -PassThru
    while (-not $p.WaitForExit(500)) {
        foreach ($d in @(Dialogs)) { if ($d -match '^IslandBar' -and -not $seen[$d]) { $seen[$d] = 1; Save-Screen (Join-Path $res "msi-dialog$($script:shot).png"); $script:shot++ } }
        if ($sw.Elapsed.TotalSeconds -gt 100) { Save-Screen (Join-Path $res "msi-stuck$($script:shot).png"); $script:shot++; Out ("  逾時（$log）：" + ((@(Dialogs)) -join '、')); Out ((Get-Content "$t\$log" -Tail 6) -join "`n"); Stop-Process $p -Force; return }
    }
    $done = Select-String -Path "$t\$log" -Pattern 'Installation success or error status|Removal success or error status|Configuration success' | Select-Object -Last 1 | ForEach-Object { ($_.Line -replace '^.*?(Product)', '$1' -replace 'Product Language.*?(Installation|Reconfiguration|Removal)', '$1').Trim() }
    '  結束代碼 {0}，花 {1:0.0} 秒｜{2}{3}' -f $p.ExitCode, $sw.Elapsed.TotalSeconds, $done, $(if ($seen.Count) { "｜跳出視窗：" + ($seen.Keys -join '、') })
}
function Main { Get-CimInstance Win32_Process -Filter "Name='IslandBar.exe'" | Where-Object { $_.CommandLine -notmatch '--statusline' } | Select-Object -First 1 | ForEach-Object { Get-Process -Id $_.ProcessId } }
function State([string]$when) {
    $ps = @(Get-CimInstance Win32_Process -Filter "Name='IslandBar.exe'")
    $files = @(Get-ChildItem $dir -Recurse -File -ErrorAction SilentlyContinue)
    $arp = @('HKCU:\Software', 'HKLM:\Software', 'HKLM:\Software\WOW6432Node' | ForEach-Object { Get-ChildItem "$_\Microsoft\Windows\CurrentVersion\Uninstall" -ErrorAction SilentlyContinue } |
        ForEach-Object { if ($_.GetValue('DisplayName') -eq 'IslandBar') { $_.GetValue('DisplayVersion') } })
    $run = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).IslandBar
    $lnk = Test-Path (Join-Path ([Environment]::GetFolderPath('Programs')) 'IslandBar.lnk')
    $exeV = if (Test-Path "$dir\IslandBar.exe") { (Get-Item "$dir\IslandBar.exe").VersionInfo.ProductVersion.Split('+')[0] } else { '沒有' }
    Out ("[$when] exe $exeV；動態島執行中 {0} 個、狀態列指令 {1} 個；安裝資料夾 {2} 個檔 {3:0} MB；新增移除程式：{4}；開機啟動：{5}；捷徑：{6}" -f @($ps | Where-Object CommandLine -notmatch '--statusline').Count, @($ps | Where-Object CommandLine -match '--statusline').Count, $files.Count, (($files | Measure-Object Length -Sum).Sum / 1MB), ($arp -join '、'), [bool]$run, $lnk)
    $l = Get-Content (Join-Path $global:DataDir 'log.txt') -Encoding utf8 -ErrorAction SilentlyContinue | Select-String 'started \(installed|FATAL|清掉舊版' | Select-Object -Last 2 | ForEach-Object Line
    Out ('    log: ' + ($l -join ' | '))
    $d = @(Dialogs); if ($d) { Out ('    還開著的視窗：' + ($d -join '、')) }
}
# 模擬一個 Claude Code：一直呼叫狀態列指令；5 秒還沒結束就算卡住（通常是跳出錯誤視窗在等人按）
$caller = {
    param($exe, $until)
    $n = 0; $empty = 0; $stuck = 0; $missing = 0
    while ([DateTime]::UtcNow -lt $until) {
        $n++
        try {
            $psi = [Diagnostics.ProcessStartInfo]::new($exe, '--statusline'); $psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.CreateNoWindow = $true
            $p = [Diagnostics.Process]::Start($psi)
            try { $p.StandardInput.Write('{"model":{"display_name":"Opus"}}'); $p.StandardInput.Close() } catch { }
            $r = $p.StandardOutput.ReadToEndAsync()
            if (-not $p.WaitForExit(5000)) { $stuck++ } elseif (-not $r.Result) { $empty++ }
        } catch { $missing++ }
        Start-Sleep -Milliseconds 40
    }
    "呼叫 $n 次：沒有輸出 $empty、exe 暫時不在 $missing、卡住 $stuck"
}

$layouts = @(
    @('一般檔案', @('-p:PublishSingleFile=false')),
    @('單一 exe 不壓縮＋原生元件放旁邊', @('-p:PublishSingleFile=true', '-p:EnableCompressionInSingleFile=false', '-p:IncludeNativeLibrariesForSelfExtract=false'))
)
$k = 0
foreach ($lay in $layouts) {
    $k++
    $n1 = Build "l$k" $lay[1] '1.16.66'; $n2 = Build "l$k" $lay[1] '1.16.67'
    if (-not $n1 -or -not $n2) { continue }
    Out ("== {0}：安裝檔 {1:0.0} MB（1.16.65 是 {2:0.0} MB）" -f $lay[0], ((Get-Item $n1).Length / 1MB), ((Get-Item $old).Length / 1MB))
    Stop-App
    New-Settings @{}
    Out (Msi '/i' $old "old$k.log"); Start-Sleep -Seconds 12; State '裝 1.16.65'
    $until = [DateTime]::UtcNow.AddSeconds(75)
    $busy = 1..4 | ForEach-Object { Start-Job $caller -ArgumentList (Join-Path $dir 'IslandBar.exe'), $until }
    Start-Sleep -Seconds 6
    Out (Msi '/i' $n1 "up1-$k.log"); Start-Sleep -Seconds 14; State '升級 1.16.66'
    Out (Msi '/i' $n2 "up2-$k.log"); Start-Sleep -Seconds 14; State '再升級 1.16.67'
    Wait-Job $busy -Timeout 90 | Out-Null
    foreach ($b in $busy) { Out ('    ' + ((Receive-Job $b) -join ' ')) }
    Remove-Job $busy -Force -ErrorAction SilentlyContinue
    $bad = @(Get-ChildItem $dir -Recurse -File -Filter 'IslandBar*' | Where-Object { $_.VersionInfo.ProductVersion -and $_.VersionInfo.ProductVersion -notlike '1.16.67*' } | ForEach-Object Name)
    Out ('    沒換到新版的檔案：' + $(if ($bad) { $bad -join '、' } else { '沒有' }) + '；多出來的暫存檔 ' + @(Get-ChildItem $dir -Recurse -File | Where-Object { $_.Extension -in '.rbf', '.tmp', '.old' }).Count)
    Start-Sleep -Seconds 12
    $m = Main
    if ($m) { $h = Find-Window $m.Id 'IslandBar 工作列'; Out ('    ' + (Get-Mem $m) + '；工作列條看得到：' + ($h -ne [IntPtr]::Zero -and [W]::Visible($h))) } else { Out '    動態島沒有在執行' }
    Out (Msi '/x' $n2 "remove$k.log"); Start-Sleep -Seconds 4; State '移除'
    Out ("    安裝資料夾還在：" + (Test-Path $dir) + '；設定還在（故意留著）：' + (Test-Path (Join-Path $global:DataDir 'settings.json')))
    foreach ($f in "up1-$k.log", "up2-$k.log", "remove$k.log") {
        $bad = Select-String -Path "$t\$f" -Pattern 'Return value 3|requires a reboot|will be replaced on|being held in use|Error \d{4}' | Select-Object -First 6 | ForEach-Object { $_.Line.Trim() }
        if ($bad) { Out ("    $f：" + ($bad -join "`n      ")) }
    }
    Get-Process IslandBar -ErrorAction SilentlyContinue | Stop-Process -Force
}

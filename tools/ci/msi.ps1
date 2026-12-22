param($common, $res)
# 安裝檔：從正式版（單一 exe）升級到新版（一般檔案）→ 再升一次 → 移除。跟 IslandBar 自己更新時用同一種方式執行
function Out([string]$text) { Add-Content -Path (Join-Path $res 'msi.txt') -Value $text -Encoding utf8; Write-Host $text }
$dir = Join-Path $env:LOCALAPPDATA 'Programs\IslandBar'
$t = $env:RUNNER_TEMP
gh release download v1.16.65 --repo $env:GITHUB_REPOSITORY --pattern '*.msi' --dir $t --clobber
$old = Join-Path $t 'IslandBar-Setup-1.16.65.msi'

foreach ($v in '1.16.66', '1.16.67') {
    & dotnet @common '-p:PublishSingleFile=false' "-p:Version=$v" -o "$t\files$v" 2>&1 | Out-File "msi-publish-$v.log" -Encoding utf8
    # --no-incremental：只換版本號時增量編譯會以為沒變，直接拿上一個安裝檔來用
    & dotnet build installer/IslandBar.Installer.wixproj --no-incremental -c Release "-p:ProductVersion=$v" "-p:PublishDir=$t\files$v\" -o "$t\msi$v" 2>&1 | Out-File "msi-$v.log" -Encoding utf8
    $m = Get-ChildItem "$t\msi$v" -Filter *.msi -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $m) { Out "做安裝檔失敗 $v"; Out ((Select-String "msi-$v.log" -Pattern 'error' | Select-Object -First 12 | ForEach-Object { $_.Line.Trim() }) -join "`n"); return }
    Copy-Item $m.FullName "$t\IslandBar-Setup-$v.msi"
}
Out ("安裝檔大小：1.16.65 {0:0.0} MB → 新版 {1:0.0} MB" -f ((Get-Item $old).Length / 1MB), ((Get-Item "$t\IslandBar-Setup-1.16.66.msi").Length / 1MB))

function Msi([string]$verb, [string]$file, [string]$log) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process msiexec.exe -ArgumentList "$verb `"$file`" /passive /norestart /l*v `"$t\$log`"" -PassThru
    if (-not $p.WaitForExit(240000)) { Out "  逾時（$log）"; return }
    $done = Select-String -Path "$t\$log" -Pattern 'Installation success or error status|Removal success or error status|Configuration success' | Select-Object -Last 1 | ForEach-Object { ($_.Line -replace '^.*?(Product)', '$1').Trim() }
    '  結束代碼 {0}，花 {1:0.0} 秒｜{2}' -f $p.ExitCode, $sw.Elapsed.TotalSeconds, $done
}
function State([string]$when) {
    $ps = @(Get-Process IslandBar -ErrorAction SilentlyContinue)
    $files = @(Get-ChildItem $dir -Recurse -File -ErrorAction SilentlyContinue)
    $arp = @('HKCU:\Software', 'HKLM:\Software', 'HKLM:\Software\WOW6432Node' | ForEach-Object { Get-ChildItem "$_\Microsoft\Windows\CurrentVersion\Uninstall" -ErrorAction SilentlyContinue } |
        ForEach-Object { if ($_.GetValue('DisplayName') -eq 'IslandBar') { $_.GetValue('DisplayVersion') } })
    $run = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).IslandBar
    $lnk = Test-Path (Join-Path ([Environment]::GetFolderPath('Programs')) 'IslandBar.lnk')
    Out ("[$when] 執行中 {0} 個（{1}）；安裝資料夾 {2} 個檔 {3:0} MB；新增移除程式：{4}；開機啟動：{5}；捷徑：{6}" -f $ps.Count, (($ps | ForEach-Object { $_.Path + ' ' + $_.MainModule.FileVersionInfo.ProductVersion.Split('+')[0] }) -join '、'), $files.Count, (($files | Measure-Object Length -Sum).Sum / 1MB), ($arp -join '、'), $run, $lnk)
    $l = Get-Content (Join-Path $global:DataDir 'log.txt') -Encoding utf8 -ErrorAction SilentlyContinue | Select-String 'started \(installed|FATAL|清掉舊版|WindowsInstaller' | Select-Object -Last 2 | ForEach-Object Line
    Out ('    log: ' + ($l -join ' | '))
    foreach ($q in $ps) { try { Out ('    ' + $q.Id + ' ' + (Get-CimInstance Win32_Process -Filter "ProcessId=$($q.Id)").CommandLine) } catch { } }
}
Stop-App
New-Settings @{}
Out (Msi '/i' $old 'old.log'); Start-Sleep -Seconds 15; State '裝 1.16.65'
Out ('    ' + (Get-Mem (Get-Process IslandBar | Select-Object -First 1)))
# 升級時 IslandBar 正在執行，好幾個 Claude Code 也一直在呼叫 --statusline：檔案被占用時也要裝得完（兩次升級都開著）
$busy = 1..3 | ForEach-Object { Start-Job { param($exe) $bad = 0; $n = 0; while ($true) { $n++; try { $r = '{"model":{"display_name":"Opus"}}' | & $exe --statusline; if (-not $r) { $bad++ } } catch { $bad++ }; "$n/$bad"; Start-Sleep -Milliseconds 60 } } -ArgumentList (Join-Path $dir 'IslandBar.exe') }
Start-Sleep -Seconds 4
Out (Msi '/i' "$t\IslandBar-Setup-1.16.66.msi" 'up1.log'); Start-Sleep -Seconds 15; State '升級 1.16.66（一般檔案）'
Start-Sleep -Seconds 25
function Main { Get-CimInstance Win32_Process -Filter "Name='IslandBar.exe'" | Where-Object { $_.CommandLine -notmatch '--statusline' } | Select-Object -First 1 | ForEach-Object { Get-Process -Id $_.ProcessId } }
Out ('    ' + (Get-Mem (Main)))
Out (Msi '/i' "$t\IslandBar-Setup-1.16.67.msi" 'up2.log'); Start-Sleep -Seconds 15; State '再升級 1.16.67'
Out ('    狀態列指令（次數/沒有輸出）：' + (($busy | ForEach-Object { Receive-Job $_ | Select-Object -Last 1 }) -join '  '))
Stop-Job $busy; Remove-Job $busy -Force
$old67 = @(Get-ChildItem $dir -Recurse -File -Filter 'IslandBar*.dll' | Where-Object { $_.VersionInfo.ProductVersion -notlike '1.16.67*' } | ForEach-Object Name)
Out ('    沒換到新版的檔案：' + $(if ($old67) { $old67 -join '、' } else { '沒有' }) + '；多出來的暫存檔：' + @(Get-ChildItem $dir -Recurse -File | Where-Object { $_.Extension -in '.rbf', '.tmp', '.old' }).Count)
$h = Find-Window (Main).Id 'IslandBar 工作列'
Out ("    工作列條看得到：" + ($h -ne [IntPtr]::Zero -and [W]::Visible($h)))
Out (Msi '/x' "$t\IslandBar-Setup-1.16.67.msi" 'remove.log'); Start-Sleep -Seconds 4; State '移除'
Out ("    安裝資料夾還在：" + (Test-Path $dir) + '；設定還在（故意留著）：' + (Test-Path (Join-Path $global:DataDir 'settings.json')))
foreach ($f in 'up1.log', 'up2.log', 'remove.log') {
    $bad = Select-String -Path "$t\$f" -Pattern 'Return value 3|requires a reboot|will be replaced on|being held in use|Error \d{4}' | Select-Object -First 6 | ForEach-Object { $_.Line.Trim() }
    if ($bad) { Out ("    $f：" + ($bad -join "`n      ")) }
}

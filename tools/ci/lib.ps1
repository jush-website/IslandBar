# 給 work.ps1 用的共用函式：從外面量 IslandBar（任何版本都能量，才能比較改善前後）
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
public static class W
{
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, IntPtr l, uint f, uint t, out IntPtr r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string c, string n);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr h);
    [DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr h);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }

    public static List<IntPtr> Of(uint pid, bool visibleOnly)
    {
        var list = new List<IntPtr>();
        EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && (!visibleOnly || IsWindowVisible(h))) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
    public static string Title(IntPtr h) { var s = new StringBuilder(200); GetWindowTextW(h, s, 200); return s.ToString(); }
    public static string Class(IntPtr h) { var s = new StringBuilder(200); GetClassNameW(h, s, 200); return s.ToString(); }
    public static string Rect(IntPtr h) { RECT r; return GetWindowRect(h, out r) ? r.L + "," + r.T + " " + (r.R - r.L) + "x" + (r.B - r.T) : "?"; }
    public static uint PidOf(IntPtr h) { uint p; GetWindowThreadProcessId(h, out p); return p; }
    /// 送一個空訊息，回傳幾毫秒有回應；-1＝超過時間沒回應
    public static long Ping(IntPtr h, uint ms) { var sw = Stopwatch.StartNew(); IntPtr r; return SendMessageTimeoutW(h, 0, IntPtr.Zero, IntPtr.Zero, 0, ms, out r) != IntPtr.Zero ? sw.ElapsedMilliseconds : -1; }
    /// 每 40 毫秒問一次，連續 seconds 秒：回傳「最長停頓、超過 50 毫秒的次數、超過 200 毫秒的次數」
    public static string Hitches(IntPtr h, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds); long max = 0; int over50 = 0, over200 = 0, n = 0;
        while (DateTime.UtcNow < end)
        {
            long v = Ping(h, 60000); if (v < 0) v = 60000;
            n++; if (v > max) max = v; if (v > 50) over50++; if (v > 200) over200++;
            Thread.Sleep(40);
        }
        return "max=" + max + "ms >50ms:" + over50 + " >200ms:" + over200 + " (" + n + " pings)";
    }
    public static void Suspend(int pid) { using (var p = Process.GetProcessById(pid)) NtSuspendProcess(p.Handle); }
    public static void Resume(int pid) { using (var p = Process.GetProcessById(pid)) NtResumeProcess(p.Handle); }
    public static void Chord(byte a, byte b) { keybd_event(a, 0, 0, UIntPtr.Zero); Thread.Sleep(40); keybd_event(b, 0, 0, UIntPtr.Zero); Thread.Sleep(40); keybd_event(b, 0, 2, UIntPtr.Zero); Thread.Sleep(40); keybd_event(a, 0, 2, UIntPtr.Zero); }
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int n);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr h, int i);
    public static bool Visible(IntPtr h) { int c; return IsWindowVisible(h) && !IsIconic(h) && !(DwmGetWindowAttribute(h, 14, out c, 4) == 0 && c != 0); }
    public static bool TopMost(IntPtr h) { return (GetWindowLong(h, -20) & 8) != 0; }
    /// 疊在 h 上面、而且真的蓋到它的別的程式視窗（由上到下）
    public static string CoveredBy(IntPtr h)
    {
        RECT me; if (!GetWindowRect(h, out me)) return "?";
        uint pid = PidOf(h); var list = new List<string>(); bool below = false;
        EnumWindows((w, l) =>
        {
            if (w == h) { below = true; return false; }
            RECT r; if (!Visible(w) || PidOf(w) == pid || !GetWindowRect(w, out r)) return true;
            if (r.L >= me.R || r.R <= me.L || r.T >= me.B || r.B <= me.T) return true;
            list.Add(Class(w) + (Title(w).Length > 0 ? "「" + Title(w) + "」" : "")); return true;
        }, IntPtr.Zero);
        return !below ? "（找不到視窗）" : list.Count == 0 ? "沒有" : string.Join("、", list);
    }
    /// 由上到下列出看得到的視窗（看疊放順序）
    public static string ZOrder(int max)
    {
        var sb = new StringBuilder(); int n = 0;
        EnumWindows((h, l) =>
        {
            if (!IsWindowVisible(h)) return true;
            RECT r; GetWindowRect(h, out r); if (r.R - r.L < 20 || r.B - r.T < 10) return true;
            sb.AppendLine("  " + Class(h) + " | " + Title(h) + " | " + Rect(h)); return ++n < max;
        }, IntPtr.Zero);
        return sb.ToString();
    }
}
'@

$global:DataDir = Join-Path $env:APPDATA 'IslandBar'

# 跟使用者的設定相近（不含任何個人資料）：工作列條＋一個桌面小工具＋PAIR 監控
function New-Settings([hashtable]$over) {
    $s = [ordered]@{
        AutoUpdate = $false; Position = 'Left'; AlongEdge = 0.88; Scale = 0.9; IslandPlacement = 'taskbar'; CompactThickness = 24; CompactExtraLength = 0
        TaskbarItems = @('timer', 'media', 'next', 'cpu', 'net', 'battery', 'energy', 'quota', 'weather', 'chat', 'calendar', 'clip', 'quick', 'settings'); TaskbarNavAdded = $true
        HubTheme = 'paper'; HubBackground = 'dawn'; IslandTextColor = '#142A3F'; IslandTextContrast = 2; IslandFontWeight = 1; HomeTabAdded = $true
        RgbNotify = $true; RgbApps = @('LINE'); PairMonitor = $true; AutoTrimMemory = $true
        WidgetEnabled = $true; WidgetSectionsVersion = 2
        Widgets = @(@{ Id = 'w1'; Left = 600; Top = 40; Scale = 1; Sections = @('clock', 'weather', 'events', 'boost'); Opacity = 0.7; Width = 324; Height = 489; Style = 'dark' })
    }
    foreach ($k in $over.Keys) { $s[$k] = $over[$k] }
    Remove-Item $global:DataDir -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $global:DataDir | Out-Null
    [IO.File]::WriteAllText((Join-Path $global:DataDir 'settings.json'), ($s | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
}

Add-Type -AssemblyName System.Drawing, System.Windows.Forms
function Save-Screen([string]$path) {
    $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = [Drawing.Bitmap]::new($b.Width, $b.Height)
    try { $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($b.Location, [Drawing.Point]::Empty, $b.Size); $g.Dispose(); $bmp.Save($path) } catch { } finally { $bmp.Dispose() }
}
function Find-Window([int]$procId, [string]$title) {
    foreach ($h in [W]::Of([uint32]$procId, $false)) { if ([W]::Title($h) -eq $title) { return $h } }
    [IntPtr]::Zero
}

function Stop-App { Get-Process IslandBar -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 800 }

# 開程式，回傳 process 與「第一個視窗、工作列條出現」花的毫秒
function Start-App([string]$exe, [bool]$wantStrip) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $exe -PassThru
    $first = 0; $strip = 0
    while ($sw.Elapsed.TotalSeconds -lt 90) {
        foreach ($h in [W]::Of([uint32]$p.Id, $true)) {
            if (-not $first) { $first = $sw.ElapsedMilliseconds }
            if (-not $strip -and [W]::Title($h) -eq 'IslandBar 工作列') { $strip = $sw.ElapsedMilliseconds }
        }
        if ($first -and ($strip -or -not $wantStrip)) { break }
        if ($p.HasExited) { break }
        Start-Sleep -Milliseconds 15
    }
    [pscustomobject]@{ P = $p; First = $first; Strip = $strip }
}

function Get-MainHwnd([int]$procId) {
    foreach ($h in [W]::Of([uint32]$procId, $true)) { if ([W]::Title($h) -eq 'IslandBar') { return $h } }
    $l = [W]::Of([uint32]$procId, $true); if ($l.Count) { return $l[0] }; return [IntPtr]::Zero
}

function Get-Mem([Diagnostics.Process]$p) {
    $p.Refresh()
    $pw = 0
    try { $pw = (Get-CimInstance Win32_PerfRawData_PerfProc_Process -Filter "IDProcess=$($p.Id)").WorkingSetPrivate / 1MB } catch { }
    '私有 {0:0} MB、實體 {1:0} MB（專用 {2:0} MB）、控制代碼 {3}、執行緒 {4}' -f ($p.PrivateMemorySize64 / 1MB), ($p.WorkingSet64 / 1MB), $pw, $p.HandleCount, $p.Threads.Count
}

# 安靜放著 seconds 秒，量 CPU 時間（佔一個核心的百分比）
function Measure-Idle([Diagnostics.Process]$p, [int]$seconds) {
    $p.Refresh(); $c0 = $p.TotalProcessorTime.TotalMilliseconds; $t = [Diagnostics.Stopwatch]::StartNew()
    $cs0 = 0; $cs1 = 0
    $q = "SELECT IDProcess, ContextSwitchesPersec FROM Win32_PerfRawData_PerfProc_Thread WHERE IDProcess=$($p.Id)"
    try { $cs0 = (Get-CimInstance -Query $q | Measure-Object ContextSwitchesPersec -Sum).Sum } catch { }
    Start-Sleep -Seconds $seconds
    try { $cs1 = (Get-CimInstance -Query $q | Measure-Object ContextSwitchesPersec -Sum).Sum } catch { }
    $p.Refresh(); $c1 = $p.TotalProcessorTime.TotalMilliseconds
    $sec = $t.Elapsed.TotalSeconds
    'CPU {0:0.00}%（每秒 {1:0.0} ms）、每秒切換 {2:0} 次' -f (($c1 - $c0) / 10 / $sec), (($c1 - $c0) / $sec), (($cs1 - $cs0) / $sec)
}

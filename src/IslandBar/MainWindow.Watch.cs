using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;

namespace IslandBar
{
    /// <summary>
    /// 看守：前景是不是全螢幕、有沒有視窗放到最大、動態島和工作列那一條有沒有被蓋住、桌面小工具的位置。
    /// 全部在背景執行緒做（每秒一次；前景視窗一換就馬上看），有變才通知畫面。
    /// 以前是每秒在畫面執行緒上做，其中只要有一步在等檔案總管或別的程式，整個動態島就跟著卡住。
    /// </summary>
    public partial class MainWindow
    {
        private Timer _watch;
        private int _watchBusy;
        private volatile bool _watchAgain, _watchStop;
        /// <summary>動態島現在看得到、要維持在最上層（畫面執行緒設定，看守讀）</summary>
        private volatile bool _wantTop;
        private volatile bool _fsPosted;
        private DateTime _fsFreeSince;   // 從什麼時候開始已經不是全螢幕
        private bool _maxSeen;
        private IntPtr _fgHook;
        private WinEventDelegate _fgHookProc;   // 要留著，不然會被 GC 回收

        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003, WINEVENT_SKIPOWNPROCESS = 0x0002;

        private void StartWatch()
        {
            _watch = new Timer(_ => WatchOnce(), null, 300, Timeout.Infinite);
            try
            {
                _fgHookProc = (hook, ev, hwnd, idObject, idChild, thread, time) => WatchSoon();
                _fgHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _fgHookProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            }
            catch (Exception ex) { Log.Error("Watch.Hook", ex); }
        }

        private void StopWatch()
        {
            _watchStop = true;
            try { if (_fgHook != IntPtr.Zero) UnhookWinEvent(_fgHook); } catch { }
            _fgHook = IntPtr.Zero;
            try { _watch?.Dispose(); } catch { }
            _watch = null;
        }

        /// <summary>前景換了、或剛改了設定：不等下一秒，馬上看一次</summary>
        internal void WatchSoon(int ms = 80)
        {
            _watchAgain = true;
            try { _watch?.Change(ms, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }

        private void WatchOnce()
        {
            if (_watchStop) return;
            if (Interlocked.Exchange(ref _watchBusy, 1) == 1) { _watchAgain = true; return; }   // 一次只跑一個
            _watchAgain = false;
            try { using (Perf.Track("看守", ui: false)) WatchCore(); }
            catch (Exception ex) { Log.Error("Watch", ex); }
            finally
            {
                Interlocked.Exchange(ref _watchBusy, 0);
                if (!_watchStop) try { _watch?.Change(_watchAgain ? 80 : 1000, Timeout.Infinite); } catch (ObjectDisposedException) { }
            }
        }

        private void WatchCore()
        {
            TrackForeground();   // 剪貼簿「點一下貼上」要知道貼到哪個程式

            // 1. 全螢幕：要藏起來馬上藏；要再出現得連續快 1 秒都不是全螢幕，跳出一下通知、輸入法不會讓它閃出來。
            //    看不出來（開始功能表、Alt+Tab、通知中心這類系統畫面）就維持原狀
            bool cur = _fullscreenHidden, want = cur;
            string why = "";
            if (_forceFullscreen) want = true;
            else if (!_settings.HideOnFullscreen) want = false;
            else
            {
                var r = CheckFullscreen(out why);
                if (r == true) { want = true; _fsFreeSince = default; }
                else if (r == false && !cur) _fsFreeSince = default;
                else if (r == false)
                {
                    var now = DateTime.UtcNow;
                    if (_fsFreeSince == default) _fsFreeSince = now;
                    if ((now - _fsFreeSince).TotalMilliseconds >= 900) want = false;
                }
            }
            if (want != cur && !_fsPosted)
            {
                _fsPosted = true;
                _fsFreeSince = default;
                Log.Write(want ? "Fullscreen: 隱藏（" + why + "）" : "Fullscreen: 顯示（" + why + "）");
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _fsPosted = false;
                    if (_forceFullscreen && !want) return;
                    _fullscreenHidden = want;
                    UpdateVisibility();
                }));
            }

            // 2. 前景視窗放到最大（同一個螢幕）：動態島變淡或收到邊緣
            bool max = _settings.MaximizedBehavior is "fade" or "hide" && ForegroundMaximizedOnMyMonitor();
            if (max != _maxSeen)
            {
                _maxSeen = max;
                Dispatcher.BeginInvoke(new Action(() => OnMaximizedChanged(max)));
            }

            // 3. 被別的視窗蓋住才重新放到最上層
            if (_wantTop) ZOrder.KeepOnTop(_hwnd);
            _strip?.WatchFromBackground();
            DesktopPin.Watch();
        }

        private void OnMaximizedChanged(bool max)
        {
            _maxActive = max;
            if (_settings.MaximizedBehavior != "hide") return;
            if (max && _mode == IslandMode.Compact && !_wasInside) ScheduleAutoHide();
            else if (!max && _hiddenToEdge && !_settings.AutoHide) SetEdgeHidden(false, animate: true);
        }

        /// <summary>收合的動態島現在看不到（隱藏、全螢幕、收進邊緣、工作列模式、已經展開）：一直重複的動畫先停掉</summary>
        private bool AnimationsPaused => _userHidden || _fullscreenHidden || _hiddenToEdge || TaskbarOnly || _mode != IslandMode.Compact;
        private bool _lastPaused;

        /// <summary>看得到／看不到切換時，重新套用等化器與額度點點的動畫</summary>
        private void RefreshLoopAnimations()
        {
            bool paused = AnimationsPaused;
            if (paused == _lastPaused) return;
            _lastPaused = paused;
            SetEqualizer(_eqWanted);
            UpdateDots();
        }

        private void UpdateVisibility()
        {
            RefreshLoopAnimations();
            _strip?.RefreshNow();
            UpdateTaskbarIslandVisibility();   // 隱藏、全螢幕、工作列模式收合時藏起來（旁邊的笑臉、對話小窗也一起）
        }

        private readonly HashSet<string> _fsLogged = new HashSet<string>();

        /// <summary>系統自己的畫面（開始功能表、搜尋、Alt+Tab、工作檢視、通知中心、鎖定畫面…）：有些會蓋滿整個螢幕，但不是全螢幕程式</summary>
        private static readonly HashSet<string> ShellOverlayClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "TaskSwitcherWnd", "ForegroundStaging",
            "LockScreenBackstopFrame", "Shell_LightDismissOverlay", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
            "Shell_InputSwitchTopLevelWindow", "SnipOverlayRootWindow", "Microsoft.UI.Content.PopupWindowSiteBridge", "#32768", "tooltips_class32",
            "Shell_SystemDialog"
        };

        /// <summary>
        /// 前景的程式是不是在「動態島所在的那個螢幕」上全螢幕：每個螢幕分開判斷，
        /// 副螢幕上的動態島不會因為主螢幕在玩遊戲、看全螢幕影片就跟著藏起來（反過來也一樣）。
        /// 傳回 null＝看不出來（系統畫面、讀不到），維持原狀。
        /// 只看視窗有沒有蓋滿整個螢幕（不再用 Windows 的「全螢幕狀態」：別的螢幕在玩遊戲時它也會說是）。
        /// </summary>
        private bool? CheckFullscreen(out string why)
        {
            // 全部用實體像素來比（IslandBar 是「系統 DPI」程式：螢幕縮放不一樣、或遠端桌面換了解析度時，
            // 視窗位置會被 Windows 換算過，跟螢幕範圍、DWM 外框對不起來）
            IntPtr oldCtx = IntPtr.Zero;
            try { oldCtx = NativeMethods.SetThreadDpiAwarenessContext((IntPtr)(-4) /* PER_MONITOR_AWARE_V2 */); } catch { }
            try { return CheckFullscreenCore(out why); }
            finally { if (oldCtx != IntPtr.Zero) try { NativeMethods.SetThreadDpiAwarenessContext(oldCtx); } catch { } }
        }

        private bool? CheckFullscreenCore(out string why)
        {
            why = "";
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) { why = "沒有前景視窗"; return null; }
                if (fg == _hwnd) return UnderneathCheck("動態島在前景", out why);

                string cls = NativeMethods.GetClassName(fg) ?? "";
                why = cls;
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return false;
                // 系統畫面（開始功能表、Alt+Tab、系統對話框…）、IslandBar 自己的視窗：
                // 看底下（動態島那個螢幕最上面的程式）是不是全螢幕，狀態不會因為按一下 Win 鍵就跳
                if (ShellOverlayClasses.Contains(cls)) return UnderneathCheck(cls, out why);
                NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
                if (pid == (uint)Environment.ProcessId) return UnderneathCheck("IslandBar 的視窗", out why);
                string proc = FsProcessName(pid);
                why = cls + " / " + proc;
                // Windows 截圖的時候會蓋滿整個螢幕，但不是全螢幕程式：看底下的程式
                if (IsSnipTool(proc)) return UnderneathCheck(why, out why);

                // 先看前景視窗在哪個螢幕：不是動態島的螢幕就不用藏
                IntPtr mon = NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST);
                if (mon != IslandMonitorHandle())
                {
                    // 前景在別的螢幕（例如全螢幕看影片時去點另一個螢幕）：
                    // 不能就當作「不是全螢幕」，要看動態島那個螢幕最上面的視窗是不是還蓋滿整個螢幕
                    var top = TopAppWindowOn(IslandMonitorHandle(), out string topWhy);
                    if (top == IntPtr.Zero) { why += "（在別的螢幕；這個螢幕沒有視窗）"; return false; }
                    bool c = CoversMonitor(top, IslandMonitorHandle(), out string cw);
                    why += $"（在別的螢幕；這個螢幕最上面是 {topWhy}{cw}）";
                    return c;
                }

                // 簡報模式（Windows 的「展示模式」）
                if (NativeMethods.SHQueryUserNotificationState(out int quns) == 0 && quns == 4) { why += "（簡報模式）"; return true; }

                if (NativeMethods.IsIconic(fg) || !NativeMethods.IsWindowVisible(fg)) return false;

                // 看「看得到的」視窗範圍（DWM 的外框，不含 Windows 10/11 視窗四周看不見的 8 像素拉動邊框）：
                // 最大化的一般視窗＝工作區（工作列自動隱藏時也會留 1~2 像素），不會蓋滿；
                // 瀏覽器全螢幕影片、遊戲（就算底下還是「最大化」狀態）會剛好蓋滿整個螢幕
                if (!NativeMethods.GetWindowRect(fg, out var wr)) return null;
                if (NativeMethods.DwmGetWindowAttribute(fg, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out NativeMethods.RECT vis, System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.RECT>()) == 0
                    && vis.Right > vis.Left && vis.Bottom > vis.Top)
                    wr = vis;
                var mi = new NativeMethods.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
                if (!NativeMethods.GetMonitorInfo(mon, ref mi)) return null;

                bool covers = wr.Left <= mi.rcMonitor.Left && wr.Top <= mi.rcMonitor.Top &&
                              wr.Right >= mi.rcMonitor.Right && wr.Bottom >= mi.rcMonitor.Bottom;
                why += $"（{wr.Right - wr.Left}×{wr.Bottom - wr.Top}，螢幕 {mi.rcMonitor.Right - mi.rcMonitor.Left}×{mi.rcMonitor.Bottom - mi.rcMonitor.Top}{(NativeMethods.IsZoomed(fg) ? "，最大化" : "")}）";
                // 大小幾乎蓋滿卻差一點點的：寫進紀錄，之後好查（每個視窗只寫一次）
                if (!covers && (wr.Right - wr.Left) >= (mi.rcMonitor.Right - mi.rcMonitor.Left) * 0.95 && (wr.Bottom - wr.Top) >= (mi.rcMonitor.Bottom - mi.rcMonitor.Top) * 0.9)
                {
                    if (_fsLogged.Count > 300) _fsLogged.Clear();
                    if (_fsLogged.Add(why)) Log.Write("Fullscreen: 不算全螢幕 " + why + $" 視窗 {wr.Left},{wr.Top}-{wr.Right},{wr.Bottom} 螢幕 {mi.rcMonitor.Left},{mi.rcMonitor.Top}-{mi.rcMonitor.Right},{mi.rcMonitor.Bottom}");
                }
                return covers;
            }
            catch (Exception ex)
            {
                why = ex.Message;
                return null;
            }
        }

        /// <summary>前景是系統畫面或自己的視窗時：看動態島那個螢幕最上面的程式視窗；找不到就維持原狀（null）</summary>
        private static bool IsSnipTool(string proc) =>
            proc != null && (proc.Equals("SnippingTool", StringComparison.OrdinalIgnoreCase) || proc.Equals("ScreenClippingHost", StringComparison.OrdinalIgnoreCase));

        private bool? UnderneathCheck(string fgDesc, out string why)
        {
            var mon = IslandMonitorHandle();
            var top = TopAppWindowOn(mon, out string topWhy);
            if (top == IntPtr.Zero) { why = fgDesc + "（底下沒有程式視窗）"; return null; }
            bool c = CoversMonitor(top, mon, out string cw);
            why = $"{fgDesc}（底下是 {topWhy}{cw}）";
            return c;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

        /// <summary>
        /// 照疊放順序（最上面的先）找出某個螢幕上「最上面的一般程式視窗」：
        /// 跳過看不到的、被隱藏（cloaked）的、縮小的、小工具視窗、系統畫面、工作列、IslandBar 自己的視窗。
        /// </summary>
        private IntPtr TopAppWindowOn(IntPtr mon, out string desc)
        {
            desc = "";
            int guard = 0;
            for (IntPtr h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero && guard++ < 600; h = GetWindow(h, 2 /* GW_HWNDNEXT */))
            {
                if (!NativeMethods.IsWindowVisible(h) || NativeMethods.IsIconic(h)) continue;
                if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) continue;
                long ex = NativeMethods.GetWindowLong(h, NativeMethods.GWL_EXSTYLE);
                if ((ex & NativeMethods.WS_EX_TOOLWINDOW) != 0) continue;
                NativeMethods.GetWindowThreadProcessId(h, out uint pid);
                if (pid == (uint)Environment.ProcessId) continue;
                string cls = NativeMethods.GetClassName(h) ?? "";
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" || ShellOverlayClasses.Contains(cls)) continue;
                if (!NativeMethods.GetWindowRect(h, out var r) || r.Right - r.Left < 50 || r.Bottom - r.Top < 50) continue;
                if (NativeMethods.MonitorFromWindow(h, NativeMethods.MONITOR_DEFAULTTONEAREST) != mon) continue;
                string proc = FsProcessName(pid);
                if (IsSnipTool(proc)) continue;
                desc = cls + " / " + proc;
                return h;
            }
            return IntPtr.Zero;
        }

        /// <summary>視窗看得到的範圍有沒有蓋滿整個螢幕</summary>
        private static bool CoversMonitor(IntPtr h, IntPtr mon, out string desc)
        {
            desc = "";
            if (!NativeMethods.GetWindowRect(h, out var wr)) return false;
            if (NativeMethods.DwmGetWindowAttribute(h, 9, out NativeMethods.RECT vis, System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.RECT>()) == 0
                && vis.Right > vis.Left && vis.Bottom > vis.Top)
                wr = vis;
            var mi = new NativeMethods.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (!NativeMethods.GetMonitorInfo(mon, ref mi)) return false;
            desc = $"，{wr.Right - wr.Left}×{wr.Bottom - wr.Top}";
            return wr.Left <= mi.rcMonitor.Left && wr.Top <= mi.rcMonitor.Top && wr.Right >= mi.rcMonitor.Right && wr.Bottom >= mi.rcMonitor.Bottom;
        }

        private static readonly Dictionary<uint, string> _fsProcNames = new Dictionary<uint, string>();
        private static string FsProcessName(uint pid)
        {
            lock (_fsProcNames)
            {
                if (_fsProcNames.TryGetValue(pid, out var n)) return n;
                try { n = FastProcessName(pid); } catch { n = ""; }
                if (string.IsNullOrEmpty(n)) n = "?";
                if (_fsProcNames.Count > 200) _fsProcNames.Clear();
                _fsProcNames[pid] = n;
                return n;
            }
        }

        public bool DebugFullscreenHidden => _fullscreenHidden;
        /// <summary>測試用</summary>
        public string DebugFullscreenCheck() { var r = CheckFullscreen(out string why); return (r?.ToString() ?? "null") + " " + why; }

        private IntPtr _islandMon;
        private DateTime _islandMonAt;

        /// <summary>動態島現在在哪個螢幕（用視窗本身判斷，跟 DPI 無關；幾秒重算一次，拖到別的螢幕也跟得上）</summary>
        private IntPtr IslandMonitorHandle()
        {
            if (_islandMon != IntPtr.Zero && (DateTime.UtcNow - _islandMonAt).TotalSeconds < 2) return _islandMon;
            IntPtr h = _hwnd != IntPtr.Zero ? NativeMethods.MonitorFromWindow(_hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST) : IntPtr.Zero;
            if (h == IntPtr.Zero) h = Services.Monitors.Find(_settings.IslandMonitor)?.Handle ?? IntPtr.Zero;
            _islandMon = h;
            _islandMonAt = DateTime.UtcNow;
            return h;
        }
    }
}

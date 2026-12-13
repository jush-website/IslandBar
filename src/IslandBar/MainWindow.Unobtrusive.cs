using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace IslandBar
{
    /// <summary>
    /// 「不擋路」：
    /// 1. 展開要「停住一下」：游標快速劃過（例如往上點瀏覽器分頁）不會展開；停多久可以調。
    /// 2. 展開方式：滑過停一下／點一下／只用快捷鍵。
    /// 3. 收合時點擊穿透：點下去直接點到動態島底下的東西；按住 Ctrl、停一下或拖檔案過來才變回可以點。
    /// 4. 前景視窗放到最大時：動態島變淡或收到邊緣。
    /// 5. 點動態島以外的地方就收起；快捷鍵暫時隱藏、展開／收起。
    /// 全部用一個 50ms 的輕量計時器讀游標位置（視窗穿透時收不到滑鼠事件）。
    /// </summary>
    public partial class MainWindow
    {
        private const long WS_EX_TRANSPARENT = 0x20;
        private const int HotkeyHideId = 0xB006, HotkeyExpandId = 0xB007;
        private string _hideHotkeyOn, _expandHotkeyOn;
        public string HideHotkeyStatus { get; private set; } = "";
        public string ExpandHotkeyStatus { get; private set; } = "";
        private const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_CONTROL = 0x11;
        private static bool KeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        private readonly DispatcherTimer _intentTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(50) };
        private bool _clickThroughOn;
        private double _dwellMs;
        private Point _lastCursor;
        private DateTime _lastCursorAt = DateTime.UtcNow;
        private bool _wasInside;
        private bool _maxActive;           // 前景有放到最大的視窗（同一個螢幕）
        private int _maxCheckCounter;
        private bool _maxFaded;
        private bool _mouseWasDown;
        private DateTime _expandedAt;
        private bool _pressInside;

        private string ExpandTrigger => _settings.ExpandTrigger is "click" or "hotkey" ? _settings.ExpandTrigger : "hover";
        private bool MaxHideActive => _maxActive && _settings.MaximizedBehavior == "hide";

        private void StartIntentTimer()
        {
            _intentTimer.Tick -= IntentTick;
            _intentTimer.Tick += IntentTick;
            _intentTimer.Start();
        }

        /// <summary>游標在不在動態島（或旁邊的對話鈕、電量泡泡）上；視窗穿透時也算得出來</summary>
        private bool CursorOverIsland(out Point screen, out bool overFab)
        {
            NativeMethods.GetCursorPos(out var p);
            screen = new Point(p.X, p.Y);
            overFab = false;
            if (!IsVisible || _hwnd == IntPtr.Zero) return false;
            try
            {
                if (Island.Visibility != Visibility.Visible) return false;   // 藏起來（工作列模式、隱藏）時不算
                if (Inside(Island, screen, 2)) return true;
                // 旁邊的對話表情鈕、電量泡泡：小小的按鈕，不穿透、不用停，一移上去就能按
                if (FabBar.Visibility == Visibility.Visible && Inside(FabBar, screen, 3)) { overFab = true; return false; }
            }
            catch { }
            return false;
        }

        private static bool Inside(FrameworkElement el, Point screen, double pad)
        {
            if (el.ActualWidth <= 0 || PresentationSource.FromVisual(el) == null) return false;
            var pt = el.PointFromScreen(screen);
            return pt.X >= -pad && pt.Y >= -pad && pt.X <= el.ActualWidth + pad && pt.Y <= el.ActualHeight + pad;
        }

        private void IntentTick(object sender, EventArgs e)
        {
            try { IntentTickCore(); }
            catch (Exception ex) { Log.Error("IntentTick", ex); }
        }

        private void IntentTickCore()
        {
            var now = DateTime.UtcNow;
            double dt = Math.Max(1, (now - _lastCursorAt).TotalMilliseconds);
            bool inside = CursorOverIsland(out var screen, out bool overFab);
            double speed = (screen - _lastCursor).Length / dt;   // 實體像素／毫秒
            _lastCursor = screen;
            _lastCursorAt = now;
            bool lDown = KeyDown(VK_LBUTTON);
            bool hidden = _userHidden || _fullscreenHidden;

            // ---- 前景視窗放到最大（每 0.5 秒看一次）----
            if (++_maxCheckCounter >= 10)
            {
                _maxCheckCounter = 0;
                bool max = _settings.MaximizedBehavior is "fade" or "hide" && ForegroundMaximizedOnMyMonitor();
                if (max != _maxActive)
                {
                    _maxActive = max;
                    if (_settings.MaximizedBehavior == "hide")
                    {
                        if (max && _mode == IslandMode.Compact && !inside) ScheduleAutoHide();
                        else if (!max && _hiddenToEdge && !_settings.AutoHide) SetEdgeHidden(false, animate: true);
                    }
                }
            }
            UpdateMaximizedFade(inside || overFab);

            // ---- 收合時：停一下才展開（快速劃過不算）----
            if (inside && _mode == IslandMode.Compact && !_dragging && !hidden)
            {
                // 速度門檻：每毫秒 0.9 個實體像素（約每秒 900px）以下才算「停住／放慢」
                bool slow = !_settings.ExpandNeedsPause || speed < 0.9;
                _dwellMs = slow ? _dwellMs + dt : 0;
            }
            else _dwellMs = 0;

            // ---- 點擊穿透 ----
            // 按下去的那一刻游標在不在動態島上：在上面＝那是穿透過去的點擊，不要因此變成可以點
            if (lDown && !_mouseWasDown) _pressInside = inside;
            bool allowThrough = _settings.ClickThrough && _mode == IslandMode.Compact && !_dragging && !_hiddenToEdge && !hidden;
            bool interactive;
            if (!allowThrough || overFab) interactive = true;
            else if (!inside) interactive = false;
            else if (!_clickThroughOn) interactive = true;   // 已經變成可以點了，離開前都維持
            else interactive = KeyDown(VK_CONTROL)                                     // 按住 Ctrl
                             || _dwellMs >= Math.Min(_settings.ExpandDelayMs, 300)     // 停一下
                             || (lDown && !_pressInside);                              // 從外面拖東西進來（拖檔案到動態島）
            SetClickThrough(!interactive);

            // ---- 滑過停一下＝展開 ----
            if (ExpandTrigger == "hover" && inside && _mode == IslandMode.Compact && !_dragging && !hidden && !lDown
                && _dwellMs >= Math.Clamp(_settings.ExpandDelayMs, 80, 2000))
            {
                _dwellMs = 0;
                SetMode(IslandMode.Expanded);
                _expandedAt = now;
            }

            // ---- 展開時點旁邊＝收起 ----
            if (_settings.CollapseOnOutsideClick && _mode == IslandMode.Expanded && !_reminderDialogOpen
                && (now - _expandedAt).TotalMilliseconds > 250)
            {
                bool down = lDown || KeyDown(VK_RBUTTON);
                if (down && !_mouseWasDown && !inside && !overFab && !OwnPopupOpen()) { _collapseDelay.Stop(); SetMode(IslandMode.Compact); }
            }

            _mouseWasDown = lDown || KeyDown(VK_RBUTTON);
            _wasInside = inside;
        }

        /// <summary>動態島自己開的小視窗（新增提醒、對話小窗…）正在前景時，不要因為點那裡就收起</summary>
        private bool OwnPopupOpen()
        {
            try
            {
                var fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero || fg == _hwnd) return false;
                foreach (Window w in Application.Current.Windows)
                {
                    if (w == this || !w.IsVisible) continue;
                    if (HandleOf(w) == fg && (w.Owner == this || w is ChatDock)) return true;
                }
            }
            catch { }
            return false;
        }

        private void SetClickThrough(bool on)
        {
            if (on == _clickThroughOn || _hwnd == IntPtr.Zero) return;
            _clickThroughOn = on;
            long ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
            ex = on ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex);
        }

        /// <summary>前景是不是一個放到最大的普通視窗，而且跟動態島在同一個螢幕</summary>
        private bool ForegroundMaximizedOnMyMonitor()
        {
            try
            {
                var fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero || fg == _hwnd || !NativeMethods.IsZoomed(fg)) return false;
                string cls = NativeMethods.GetClassName(fg);
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
                foreach (Window w in Application.Current.Windows) if (HandleOf(w) == fg) return false;   // 自己的視窗（主視窗放到最大不算）
                return NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST) == IslandMonitorHandle();
            }
            catch { return false; }
        }

        /// <summary>有視窗放到最大時變淡（滑鼠移上去、有通知、展開時恢復）</summary>
        private void UpdateMaximizedFade(bool inside)
        {
            bool fade = _maxActive && _settings.MaximizedBehavior == "fade" && _mode == IslandMode.Compact && !inside && !_dragging;
            if (fade == _maxFaded) return;
            _maxFaded = fade;
            var a = new DoubleAnimation(fade ? 0.28 : 1.0, TimeSpan.FromMilliseconds(fade ? 450 : 160));
            RootGrid.BeginAnimation(OpacityProperty, a);
        }

        /// <summary>點收合的動態島＝展開（點的是按鈕、進度條就照原本的動作）</summary>
        private bool TryClickExpand(object source)
        {
            if (_mode != IslandMode.Compact || IsInteractive(source)) return false;
            if (ExpandTrigger == "hotkey") return false;
            if (ExpandTrigger == "hover" && !_settings.ClickToExpandToo) return false;
            _dwellMs = 0;
            SetMode(IslandMode.Expanded);
            _expandedAt = DateTime.UtcNow;
            return true;
        }

        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

        /// <summary>自動測試用：真的移動游標，看快速劃過、停住、點旁邊、穿透是不是照預期</summary>
        public async Task<string> DebugUnobtrusiveTest()
        {
            var sb = new StringBuilder();
            SetMode(IslandMode.Compact);
            await Task.Delay(800);
            var c = Island.PointToScreen(new Point(Island.ActualWidth / 2, Island.ActualHeight / 2));
            int cx = (int)c.X, cy = (int)c.Y;
            SetCursorPos(cx, cy + 500);
            await Task.Delay(400);
            sb.AppendLine($"away: mode={_mode} clickThrough={_clickThroughOn} (expect Compact, True)");
            for (int x = cx - 300; x <= cx + 300; x += 70) { SetCursorPos(x, cy); await Task.Delay(12); }
            SetCursorPos(cx + 400, cy + 500);
            await Task.Delay(700);
            sb.AppendLine($"after quick swipe: mode={_mode} (expect Compact)");
            SetCursorPos(cx, cy);
            await Task.Delay(1000);
            sb.AppendLine($"after parking 1s: mode={_mode} clickThrough={_clickThroughOn} (expect Expanded, False)");
            SetCursorPos(cx, cy + 500);
            await Task.Delay(60);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); await Task.Delay(30); mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(200);
            sb.AppendLine($"outside click: mode={_mode} (expect Compact)");
            await Task.Delay(400);
            sb.AppendLine($"away again: clickThrough={_clickThroughOn} (expect True)");
            if (FabBar.Visibility == Visibility.Visible && ChatFab.ActualWidth > 0)
            {
                var f = ChatFab.PointToScreen(new Point(ChatFab.ActualWidth / 2, ChatFab.ActualHeight / 2));
                SetCursorPos((int)f.X, (int)f.Y);
                await Task.Delay(150);
                sb.AppendLine($"on chat button 0.15s: clickThrough={_clickThroughOn} (expect False)");
                await Task.Delay(1000);
                sb.AppendLine($"on chat button 1.15s: mode={_mode} (expect Compact)");
                SetCursorPos(cx, cy + 500);
            }
            else sb.AppendLine("chat button not visible, skipped");
            return sb.ToString();
        }

        /// <summary>快捷鍵：展開／收起</summary>
        public void ToggleExpandedByHotkey()
        {
            if (_userHidden) { _userHidden = false; UpdateVisibility(); }
            if (_hiddenToEdge) SetEdgeHidden(false, animate: true);
            if (_mode == IslandMode.Expanded) SetMode(IslandMode.Compact);
            else { SetMode(IslandMode.Expanded); _expandedAt = DateTime.UtcNow; }
        }
    }
}

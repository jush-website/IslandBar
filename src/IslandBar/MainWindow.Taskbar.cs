using System;
using System.Windows;
using IslandBar.Services;

namespace IslandBar
{
    /// <summary>
    /// 顯示位置：螢幕上方（原本的動態島）／工作列裡／兩個都要。
    /// 「工作列裡」時，上方的動態島平常不顯示，只在展開（點工作列上的項目、快捷鍵）或有通知時出現。
    /// </summary>
    public partial class MainWindow
    {
        private TaskbarStrip _strip;

        /// <summary>只放在工作列（上方的動態島收合時不顯示）</summary>
        public bool TaskbarOnly => _settings?.IslandPlacement == "taskbar";
        private bool TaskbarWanted => _settings?.IslandPlacement is "taskbar" or "both";

        public MediaInfo CurrentMedia => _currentMedia;
        public string TimerText => _timerRunning ? Countdown(_timerEnd - DateTime.Now) : null;
        public void MediaPlayPause() => _ = _media.TogglePlayPauseAsync();
        public void MediaNext() => _ = _media.NextAsync();
        public void MediaPrev() => _ = _media.PreviousAsync();
        public TaskbarStrip TaskbarStripWindow => _strip;
        internal double DebugPanelHalf => (245 + QuotaSideWidth) * Math.Clamp(_settings.Scale, MinScale, MaxScale);

        /// <summary>依設定開關工作列上的那一條</summary>
        private void ApplyTaskbarStrip()
        {
            try
            {
                if (TaskbarWanted)
                {
                    // 第一次用到新版：把動態島上排分頁的捷徑（日曆、剪貼簿、快速設定、設定）加到工作列清單後面
                    if (!_settings.TaskbarNavAdded)
                    {
                        var l = new System.Collections.Generic.List<string>(_settings.TaskbarItems ?? new System.Collections.Generic.List<string>());
                        foreach (var id in new[] { "calendar", "clip", "quick", "settings" }) if (!l.Contains(id)) l.Add(id);
                        _settings.TaskbarItems = l;
                        _settings.TaskbarNavAdded = true;
                        try { _settings.Save(); } catch { }
                    }
                    if (_strip == null)
                    {
                        _strip = new TaskbarStrip(this);
                        WatchSoon();
                        _strip.Closed += (s, e) => { if (ReferenceEquals(s, _strip)) _strip = null; };
                        _strip.Show();
                    }
                    else _strip.Refresh();
                }
                else if (_strip != null)
                {
                    var s = _strip;
                    _strip = null;
                    s.Close();
                }
            }
            catch (Exception ex) { Log.Error("TaskbarStrip.Apply", ex); }
            // 切換模式時額度欄要重算（工作列模式不放左邊的額度欄）
            if (IsLoaded) { _stripSignature = null; try { UpdateQuotaStrip(); } catch (Exception ex) { Log.Error("TaskbarStrip.Quota", ex); } }
            UpdateTaskbarIslandVisibility();
        }

        /// <summary>工作列模式時，收合狀態的動態島（和旁邊的笑臉、電量）藏起來</summary>
        private bool IslandParkedInTaskbar => TaskbarOnly && _mode == IslandMode.Compact;

        private void UpdateTaskbarIslandVisibility()
        {
            if (Island == null) return;
            var want = (_userHidden || _fullscreenHidden || IslandParkedInTaskbar) ? Visibility.Hidden : Visibility.Visible;
            if (Island.Visibility != want) Island.Visibility = want;
            PaceTimers();
            RefreshLoopAnimations();
            UpdateChatFab();
        }

        /// <summary>從工作列展開時要對齊的位置（螢幕實體像素的 X）；沒有就用工作列那一條的左邊</summary>
        private int? _taskbarAnchorPx;

        /// <summary>
        /// 工作列模式的位置：動態島的底部貼著工作列上緣（留一點空隙），往上長；
        /// 左右對齊點的那個項目，超出螢幕就往內推。
        /// </summary>
        private void PositionAboveTaskbar()
        {
            double dev = DeviceScale();
            var work = SystemParameters.WorkArea;   // 主螢幕扣掉工作列的範圍（工作列在下面時 Bottom＝工作列上緣）
            var full = new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            const double gap = 8;
            double anchorX;
            if (_taskbarAnchorPx is int ax) anchorX = ax / dev;
            else if (_strip != null && _strip.IsVisible && NativeMethods.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(_strip).Handle, out var sr)) anchorX = sr.Left / dev;
            else anchorX = work.Left + 12;

            // 展開面板實際多寬（含左邊額度欄、縮放）
            double sc = Math.Clamp(_settings.Scale, MinScale, MaxScale);
            double panelW = (480 + (_quotaSideOn ? QuotaSideWidth : 0)) * sc;
            double winW = Width, winH = Height;
            // 視窗比面板寬：面板靠左，視窗左邊＝面板左邊
            double left = Math.Clamp(anchorX - 8, work.Left + gap, Math.Max(work.Left + gap, work.Right - panelW - gap));
            bool taskbarAtBottom = work.Bottom < full.Bottom - 1;
            Left = left;
            Top = (taskbarAtBottom ? work.Bottom - gap : full.Bottom - gap) - winH;
            Island.HorizontalAlignment = HorizontalAlignment.Left;
            Island.VerticalAlignment = VerticalAlignment.Bottom;
            Island.Margin = new Thickness(0);
            Island.BorderThickness = new Thickness(0);
        }

        // ---- 拖檔案到工作列那一條：在工作列上方打開轉換輪盤 ----
        private bool _wheelReachedIsland;
        private System.Windows.Threading.DispatcherTimer _taskbarDragTimer;

        /// <summary>
        /// 檔案拖到工作列上：在那一條上方打開輪盤，繼續往上拖到想要的格子放開；
        /// 直接在工作列上放開也可以，輪盤會留著讓你用點的選。
        /// </summary>
        public void OpenWheelFromTaskbar(string[] files, bool clickMode)
        {
            if (files == null || files.Length == 0 || _converting) return;
            if (_userHidden) { _userHidden = false; UpdateVisibility(); }
            _taskbarAnchorPx = null;
            if (TaskbarOnly) PositionWindow();
            if (_mode == IslandMode.Wheel && _wheelClickMode == clickMode) return;
            if (_mode == IslandMode.Wheel) CloseWheel();
            _wheelReachedIsland = false;
            OpenWheel(files, clickMode);
        }

        /// <summary>拖曳離開工作列那一條：一陣子沒拖進輪盤就收掉（往上移到輪盤要一點時間，所以比平常久）</summary>
        public void TaskbarDragLeft()
        {
            if (_mode != IslandMode.Wheel || _wheelClickMode) return;
            if (_taskbarDragTimer == null)
            {
                _taskbarDragTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                _taskbarDragTimer.Tick += (s, e) =>
                {
                    _taskbarDragTimer.Stop();
                    if (_mode == IslandMode.Wheel && !_wheelClickMode && !_wheelReachedIsland) CloseWheel();
                };
            }
            _taskbarDragTimer.Stop();
            _taskbarDragTimer.Start();
        }

        /// <summary>點工作列上的項目：從工作列往上展開動態島，直接到相關的分頁</summary>
        public void ExpandFromTaskbar(string tab, int? anchorPx = null)
        {
            _taskbarAnchorPx = anchorPx;
            if (TaskbarOnly) PositionWindow();
            if (_userHidden) { _userHidden = false; UpdateVisibility(); }
            if (_hiddenToEdge) SetEdgeHidden(false, animate: false);
            if (_mode == IslandMode.Expanded && string.IsNullOrEmpty(tab)) { SetMode(IslandMode.Compact); return; }
            if (string.IsNullOrEmpty(tab)) SetMode(IslandMode.Expanded);
            else DebugExpand(tab);
            _expandedAt = DateTime.UtcNow;
        }
    }
}

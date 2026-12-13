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
        public TaskbarStrip TaskbarStripWindow => _strip;

        /// <summary>依設定開關工作列上的那一條</summary>
        private void ApplyTaskbarStrip()
        {
            try
            {
                if (TaskbarWanted)
                {
                    if (_strip == null)
                    {
                        _strip = new TaskbarStrip(this);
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
            UpdateTaskbarIslandVisibility();
        }

        /// <summary>工作列模式時，收合狀態的動態島（和旁邊的笑臉、電量）藏起來</summary>
        private bool IslandParkedInTaskbar => TaskbarOnly && _mode == IslandMode.Compact;

        private void UpdateTaskbarIslandVisibility()
        {
            if (Island == null) return;
            var want = (_userHidden || _fullscreenHidden || IslandParkedInTaskbar) ? Visibility.Hidden : Visibility.Visible;
            if (Island.Visibility != want) Island.Visibility = want;
            UpdateChatFab();
        }

        /// <summary>點工作列上的項目：從上方展開動態島，直接到相關的分頁</summary>
        public void ExpandFromTaskbar(string tab)
        {
            if (_userHidden) { _userHidden = false; UpdateVisibility(); }
            if (_hiddenToEdge) SetEdgeHidden(false, animate: false);
            if (_mode == IslandMode.Expanded && string.IsNullOrEmpty(tab)) { SetMode(IslandMode.Compact); return; }
            if (string.IsNullOrEmpty(tab)) SetMode(IslandMode.Expanded);
            else DebugExpand(tab);
            _expandedAt = DateTime.UtcNow;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace IslandBar
{
    /// <summary>
    /// 展開時的分頁：可以在設定裡選要哪些、排順序；沒在放音樂時音樂分頁自動排到最後。
    /// 「系統」分頁裡面再分「資源」（方塊）和「AI 額度」（清單，只有需要時才出現）。
    /// </summary>
    public partial class MainWindow
    {
        public static readonly (string id, string name)[] TabChoices =
        {
            ("home", "首頁小工具"), ("media", "音樂"), ("calendar", "行程與提醒"), ("weather", "天氣"), ("system", "系統與 AI 額度"), ("clip", "剪貼簿"), ("quick", "快速設定")
        };
        public static readonly string[] DefaultTabs = { "home", "media", "calendar", "weather", "system", "clip", "quick" };

        private RadioButton TabFor(string id) => id switch
        {
            "home" => TabHome, "media" => TabMedia, "calendar" => TabCalendar, "weather" => TabWeather, "system" => TabStats, "clip" => TabClip, "quick" => TabQuick, _ => null
        };

        /// <summary>依設定排分頁按鈕（暫存架有東西才出現，固定在快速設定前面）</summary>
        private void ApplyTabOrder()
        {
            if (TabBar == null) return;
            var order = (_settings.IslandTabs ?? new List<string>()).Where(id => TabFor(id) != null).Distinct().ToList();
            if (order.Count == 0) order = DefaultTabs.ToList();
            // 沒在放音樂：音樂排最後
            if (_currentMedia == null && order.Remove("media") && order.Count > 0) order.Add("media");
            if (_currentMedia == null && order.Count == 1 && order[0] == "media") { }   // 只剩音樂就算了
            var all = TabChoices.Select(t => t.id).ToList();
            int sep = TabBar.Children.IndexOf(TabSeparator);
            var radios = all.Select(TabFor).Concat(new[] { TabShelf }).ToList();
            foreach (var r in radios) TabBar.Children.Remove(r);
            int at = 0;
            foreach (var id in order) TabBar.Children.Insert(at++, TabFor(id));
            TabBar.Children.Insert(at++, TabShelf);   // 暫存架（有東西才顯示）
            foreach (var id in all.Except(order)) { var r = TabFor(id); r.Visibility = Visibility.Collapsed; TabBar.Children.Insert(at++, r); }
            foreach (var id in order) TabFor(id).Visibility = Visibility.Visible;
            // 選著的分頁被藏起來了：換成第一個
            var cur = all.Select(TabFor).FirstOrDefault(r => r.IsChecked == true);
            if ((cur == null || cur.Visibility != Visibility.Visible) && TabShelf.IsChecked != true) TabFor(order[0]).IsChecked = true;
        }

        /// <summary>展開時：選著音樂但沒有在放，就改到第一個別的分頁（不要每次都看到空白的音樂頁）</summary>
        private void PickTabOnExpand()
        {
            if (TabQuick.IsChecked == true) OnQuickTabShown();
            if (TabMedia.IsChecked != true || _currentMedia != null) return;
            var first = TabBar.Children.OfType<RadioButton>().FirstOrDefault(r => r != TabMedia && r != TabShelf && r.Visibility == Visibility.Visible);
            if (first != null) first.IsChecked = true;
        }

        private bool IsQuotaViewShown => TabStats.IsChecked == true && (SysViewQuota.IsChecked == true || SysViewPair.IsChecked == true);

        /// <summary>額度頁現在放的是 PAIR（另一個是 AI 額度）</summary>
        private bool _quotaPageShowsPair;

        private void SysView_Checked(object sender, RoutedEventArgs e) => UpdateSysView();

        private bool IsEnergyViewShown => TabStats.IsChecked == true && SysViewEnergy.IsChecked == true && _settings.ShowEnergy;

        /// <summary>系統分頁：資源／AI 額度（有 PAIR、或 AI 額度沒放在左欄時）／耗電（設定裡可以關），有第二個畫面才出現小切換</summary>
        private void UpdateSysView()
        {
            if (SysSwitch == null || PageStats == null) return;
            var hidden = new HashSet<string>(_settings.HiddenItems ?? new List<string>());
            bool quotaItems = !_quotaSideOn && _allItems.Any(i => i.Group != "sys" && !hidden.Contains(i.Label));
            bool pair = _settings.PairMonitor;
            bool hasEnergy = _settings.ShowEnergy;
            // AI 額度和 PAIR 分開兩個小分頁（以前合在一起，PAIR 機器一多 AI 額度就被擠到下面看不到）
            SysViewQuota.Content = "AI 額度";
            SysViewQuota.Visibility = quotaItems ? Visibility.Visible : Visibility.Collapsed;
            SysViewPair.Visibility = pair ? Visibility.Visible : Visibility.Collapsed;
            SysViewEnergy.Visibility = hasEnergy ? Visibility.Visible : Visibility.Collapsed;
            SysSwitch.Visibility = quotaItems || pair || hasEnergy ? Visibility.Visible : Visibility.Collapsed;
            if ((!quotaItems && SysViewQuota.IsChecked == true) || (!pair && SysViewPair.IsChecked == true) || (!hasEnergy && SysViewEnergy.IsChecked == true)) SysViewRes.IsChecked = true;
            bool quotaView = quotaItems && SysViewQuota.IsChecked == true;
            bool pairView = pair && SysViewPair.IsChecked == true;
            bool quota = quotaView || pairView;
            _quotaPageShowsPair = pairView;
            bool energy = hasEnergy && SysViewEnergy.IsChecked == true;
            PageStats.Visibility = quota || energy ? Visibility.Collapsed : Visibility.Visible;
            PageQuota.Visibility = quota ? Visibility.Visible : Visibility.Collapsed;
            PageEnergy.Visibility = energy ? Visibility.Visible : Visibility.Collapsed;
            if (quota) BuildQuotaList();
            else if (energy) UpdateEnergyUi(true);
            else if (TabStats.IsChecked == true) UpdateStatsUi();
        }
    }
}

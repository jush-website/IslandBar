using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using IslandBar.Services;
using IslandBar.Services.Voice;

namespace IslandBar
{
    /// <summary>
    /// 首頁小工具格：展開後的第一頁，4×2 格，自己挑要放哪些小工具、每個多大（1×1／2×1／2×2）。
    /// 分「日常」「工作」兩組，按上面的切換；按鉛筆進入編輯：新增、移除、換大小、左右移動。
    /// </summary>
    public partial class MainWindow
    {
        public const int HomeCols = 4, HomeRows = 2;
        private const double HomeGap = 8;
        /// <summary>首頁比一般分頁高一點（2 排小工具才放得下按鈕）</summary>
        private const double HomePageExtra = 44;

        /// <summary>可以放的小工具：id、名稱、圖示、說明、可以用的大小（第一個是預設）</summary>
        public static readonly (string id, string name, string glyph, string desc, string sizes)[] HomeCatalog =
        {
            ("clock", "時鐘", "\uE917", "大字時間和日期", "1x1,2x1"),
            ("media", "正在播放", "\uE8D6", "封面、歌名、進度、上下首", "2x1,2x2"),
            ("weather", "天氣", "\uE9CA", "現在溫度；大一點會有逐時或一週預報", "1x1,2x1,2x2"),
            ("next", "接下來", "\uE787", "今天接下來的行程、提醒、規劃", "2x1,2x2"),
            ("system", "CPU／記憶體", "\uE950", "電腦現在忙不忙", "1x1,2x1"),
            ("net", "網速", "\uE968", "上傳、下載速度", "1x1"),
            ("battery", "裝置電量", "\uE83F", "滑鼠、耳機、手機的電量", "1x1,2x1"),
            ("quota", "AI 額度", "\uE9D9", "用最多的幾個 AI 額度", "2x1,2x2"),
            ("focus", "專注計時", "\uE916", "番茄鐘：專注 25 分＋休息 5 分", "1x1,2x1"),
            ("water", "喝水", "\uE9CE", "今天喝了多少，一按 +250ml", "1x1"),
            ("tools", "工具", "\uE90F", "截圖工具列、取色器、終端機複製、識字", "2x1"),
            ("clip", "剪貼簿", "\uE77F", "最近複製的內容，點一下再複製", "2x1"),
            ("energy", "耗電", "\uE945", "電腦現在用幾瓦、今天幾度", "1x1"),
        };

        public static readonly (string id, string name)[] HomeProfiles = { ("daily", "日常"), ("work", "工作") };

        public static List<HomeWidget> DefaultHomeLayout(string profile) => profile == "work"
            ? new List<HomeWidget>
            {
                new HomeWidget("next", 2, 1), new HomeWidget("quota", 2, 1),
                new HomeWidget("system", 1, 1), new HomeWidget("net", 1, 1), new HomeWidget("tools", 2, 1),
            }
            : new List<HomeWidget>
            {
                new HomeWidget("clock", 1, 1), new HomeWidget("weather", 1, 1), new HomeWidget("media", 2, 1),
                new HomeWidget("next", 2, 1), new HomeWidget("focus", 1, 1), new HomeWidget("water", 1, 1),
            };

        private bool _homeEditing;
        private bool _homeGallery;
        private readonly List<Action> _homeUpdaters = new List<Action>();
        private string _homeSig;

        private string HomeProfileId => HomeProfiles.Any(p => p.id == _settings.HomeProfile) ? _settings.HomeProfile : "daily";

        private List<HomeWidget> HomeLayout
        {
            get
            {
                _settings.HomeLayouts ??= new Dictionary<string, List<HomeWidget>>();
                if (!_settings.HomeLayouts.TryGetValue(HomeProfileId, out var l) || l == null)
                    _settings.HomeLayouts[HomeProfileId] = l = DefaultHomeLayout(HomeProfileId);
                l.RemoveAll(w => w == null || HomeCatalog.All(c => c.id != w.Type));
                return l;
            }
        }

        /// <summary>第一次用到有首頁的版本：把首頁放到分頁最前面</summary>
        private void MigrateHomeTab()
        {
            if (_settings.HomeTabAdded) return;
            var tabs = new List<string>(_settings.IslandTabs ?? new List<string>());
            if (!tabs.Contains("home")) tabs.Insert(0, "home");
            _settings.IslandTabs = tabs;
            _settings.HomeTabAdded = true;
            try { _settings.Save(); } catch { }
        }

        private void SaveHome()
        {
            try { _settings.Save(); } catch (Exception ex) { Log.Error("Home.Save", ex); }
        }

        // ================================================================
        //  畫整頁
        // ================================================================

        private void BuildHome()
        {
            if (PageHome == null) return;
            _homeUpdaters.Clear();
            PageHome.Children.Clear();
            PageHome.RowDefinitions.Clear();
            PageHome.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
            PageHome.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // 上排：日常／工作 ＋ 編輯
            var bar = new Grid();
            var profiles = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var p in HomeProfiles)
            {
                var rb = new RadioButton { Content = p.name, GroupName = "HomeProfile", IsChecked = p.id == HomeProfileId, Style = (Style)FindResource("SubTab") };
                string id = p.id;
                rb.Checked += (s, e) => { if (_settings.HomeProfile == id) return; _settings.HomeProfile = id; SaveHome(); _homeGallery = false; BuildHome(); };
                profiles.Children.Add(rb);
            }
            bar.Children.Add(profiles);

            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var placed = PlaceHome(HomeLayout, out int usedCells, out var overflow);
            if (_homeEditing)
            {
                var used = Txt($"已用 {usedCells}/{HomeCols * HomeRows} 格" + (overflow.Count > 0 ? $"・{overflow.Count} 個放不下" : ""), 10.5, "Tertiary");
                used.VerticalAlignment = VerticalAlignment.Center;
                used.Margin = new Thickness(0, 0, 8, 0);
                right.Children.Add(used);
                right.Children.Add(BarButton("\uE710", _homeGallery ? "收起" : "新增", () => { _homeGallery = !_homeGallery; BuildHome(); }));
                right.Children.Add(BarButton("\uE777", "還原", () => { _settings.HomeLayouts[HomeProfileId] = DefaultHomeLayout(HomeProfileId); SaveHome(); BuildHome(); }, "這一組改回預設的樣子"));
                right.Children.Add(BarButton("\uE73E", "完成", () => { _homeEditing = false; _homeGallery = false; BuildHome(); }, null, true));
            }
            else
            {
                right.Children.Add(BarButton("\uE70F", "編輯", () => { _homeEditing = true; BuildHome(); }, "新增、移除、調整小工具的大小和順序"));
            }
            bar.Children.Add(right);
            PageHome.Children.Add(bar);

            // 格子
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            Grid.SetRow(grid, 1);
            for (int c = 0; c < HomeCols; c++)
            {
                if (c > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(HomeGap) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            for (int r = 0; r < HomeRows; r++)
            {
                if (r > 0) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HomeGap) });
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            }
            PageHome.Children.Add(grid);

            if (_homeEditing)
            {
                // 空格子畫成虛線框，看得出還有多少位置
                var taken = new bool[HomeRows, HomeCols];
                foreach (var pw in placed) for (int r = pw.row; r < pw.row + pw.w.H; r++) for (int c = pw.col; c < pw.col + pw.w.W; c++) taken[r, c] = true;
                for (int r = 0; r < HomeRows; r++)
                    for (int c = 0; c < HomeCols; c++)
                    {
                        if (taken[r, c]) continue;
                        var empty = new Rectangle { RadiusX = 12, RadiusY = 12, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 } };
                        empty.SetResourceReference(Shape.StrokeProperty, "Ink38");
                        empty.Cursor = Cursors.Hand;
                        empty.Fill = Brushes.Transparent;
                        empty.ToolTip = "新增小工具";
                        empty.MouseLeftButtonUp += (s, e) => { e.Handled = true; _homeGallery = true; BuildHome(); };
                        Place(grid, empty, r, c, 1, 1);
                    }
            }

            int index = 0;
            foreach (var pw in placed)
            {
                var tile = MakeHomeTile(pw.w, index++);
                Place(grid, tile, pw.row, pw.col, pw.w.W, pw.w.H);
            }

            if (placed.Count == 0 && !_homeEditing)
            {
                var hint = Txt("首頁是空的，按右上角「編輯」加小工具", 12, "Secondary");
                hint.HorizontalAlignment = HorizontalAlignment.Center;
                hint.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumnSpan(hint, grid.ColumnDefinitions.Count);
                Grid.SetRowSpan(hint, grid.RowDefinitions.Count);
                grid.Children.Add(hint);
            }

            if (_homeEditing && _homeGallery) PageHome.Children.Add(MakeGallery());
            _homeSig = HomeSignature();
            HomeTick();
        }

        private static void Place(Grid g, UIElement el, int row, int col, int w, int h)
        {
            Grid.SetRow(el, row * 2);
            Grid.SetColumn(el, col * 2);
            Grid.SetColumnSpan(el, w * 2 - 1);
            Grid.SetRowSpan(el, h * 2 - 1);
            g.Children.Add(el);
        }

        /// <summary>照順序塞進格子（由左到右、由上到下找第一個放得下的位置）</summary>
        public static List<(HomeWidget w, int row, int col)> PlaceHome(List<HomeWidget> list, out int usedCells, out List<HomeWidget> overflow)
        {
            var taken = new bool[HomeRows, HomeCols];
            var result = new List<(HomeWidget, int, int)>();
            overflow = new List<HomeWidget>();
            usedCells = 0;
            foreach (var w in list)
            {
                w.W = Math.Clamp(w.W, 1, HomeCols);
                w.H = Math.Clamp(w.H, 1, HomeRows);
                bool done = false;
                for (int r = 0; r <= HomeRows - w.H && !done; r++)
                    for (int c = 0; c <= HomeCols - w.W && !done; c++)
                    {
                        bool free = true;
                        for (int rr = r; rr < r + w.H && free; rr++)
                            for (int cc = c; cc < c + w.W && free; cc++)
                                if (taken[rr, cc]) free = false;
                        if (!free) continue;
                        for (int rr = r; rr < r + w.H; rr++) for (int cc = c; cc < c + w.W; cc++) taken[rr, cc] = true;
                        result.Add((w, r, c));
                        usedCells += w.W * w.H;
                        done = true;
                    }
                if (!done) overflow.Add(w);
            }
            return result;
        }

        private FrameworkElement BarButton(string glyph, string text, Action click, string tip = null, bool accent = false)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var g = new TextBlock { Text = glyph, FontFamily = DarkUi.Icons, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
            var t = new TextBlock { Text = text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(g);
            sp.Children.Add(t);
            var b = new Button { Content = sp, Height = 22, Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(4, 0, 0, 0), ToolTip = tip };
            if (accent) { b.Style = (Style)FindResource("AccentButton"); b.Height = 22; }
            else { b.Style = (Style)FindResource("IconButton"); b.SetResourceReference(BackgroundProperty, "Ink14"); }
            b.Click += (s, e) => click();
            return b;
        }

        private TextBlock Txt(string text, double size, string brushKey = null, FontWeight? weight = null)
        {
            var t = new TextBlock { Text = text, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis };
            if (weight.HasValue) t.FontWeight = weight.Value;
            if (brushKey != null) t.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            return t;
        }

        private TextBlock Glyph(string glyph, double size, string brushKey = "Secondary")
        {
            var t = new TextBlock { Text = glyph, FontFamily = DarkUi.Icons, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
            if (brushKey != null) t.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            return t;
        }

        // ================================================================
        //  每一格
        // ================================================================

        private FrameworkElement MakeHomeTile(HomeWidget w, int index)
        {
            var host = new Grid();
            var card = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(10, 8, 10, 8), ClipToBounds = true };
            card.SetResourceReference(Border.BackgroundProperty, "TileBg");
            FrameworkElement content;
            Action update;
            try { (content, update) = BuildWidget(w); }
            catch (Exception ex) { Log.Error("Home.Widget " + w.Type, ex); content = Txt("無法顯示", 11, "Tertiary"); update = null; }
            card.Child = content;
            host.Children.Add(card);
            if (update != null) _homeUpdaters.Add(update);

            if (_homeEditing)
            {
                // 編輯時不顯示內容：中間放圖示＋名稱＋大小，下面一排按鈕
                card.Child = null;
                card.SetResourceReference(Border.BackgroundProperty, "Ink14");
                card.BorderThickness = new Thickness(1);
                card.SetResourceReference(Border.BorderBrushProperty, "Ink26");
                var cat = HomeCatalog.First(c => c.id == w.Type);
                var center = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 22) };
                var cg = Glyph(cat.glyph, 15, "Accent");
                cg.HorizontalAlignment = HorizontalAlignment.Center;
                center.Children.Add(cg);
                var name = Txt(cat.name, 11, "InkFF", FontWeights.SemiBold);
                name.HorizontalAlignment = HorizontalAlignment.Center;
                name.Margin = new Thickness(0, 3, 0, 0);
                center.Children.Add(name);
                var size = Txt($"{w.W}×{w.H}", 9.5, "Tertiary");
                size.HorizontalAlignment = HorizontalAlignment.Center;
                center.Children.Add(size);
                host.Children.Add(center);
                var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) };
                var list = HomeLayout;
                var sizes = cat.sizes.Split(',');
                if (index > 0) tools.Children.Add(MiniButton("\uE76B", "往前移", () => { int i = list.IndexOf(w); if (i > 0) { list.RemoveAt(i); list.Insert(i - 1, w); SaveHome(); BuildHome(); } }));
                if (index < list.Count - 1) tools.Children.Add(MiniButton("\uE76C", "往後移", () => { int i = list.IndexOf(w); if (i >= 0 && i < list.Count - 1) { list.RemoveAt(i); list.Insert(i + 1, w); SaveHome(); BuildHome(); } }));
                if (sizes.Length > 1)
                    tools.Children.Add(MiniButton("\uE740", "換大小（" + string.Join("／", sizes.Select(x => x.Replace("x", "×"))) + "）", () =>
                    {
                        int at = Array.IndexOf(sizes, $"{w.W}x{w.H}");
                        var next = sizes[(at + 1) % sizes.Length].Split('x');
                        w.W = int.Parse(next[0]); w.H = int.Parse(next[1]);
                        SaveHome(); BuildHome();
                    }));
                tools.Children.Add(MiniButton("\uE711", "移除", () => { list.Remove(w); SaveHome(); BuildHome(); }));
                host.Children.Add(tools);
            }
            return host;
        }

        private FrameworkElement MiniButton(string glyph, string tip, Action click)
        {
            var b = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Margin = new Thickness(2, 0, 0, 0), Cursor = Cursors.Hand, ToolTip = tip };
            b.SetResourceReference(Border.BackgroundProperty, "Ink26");
            var g = Glyph(glyph, 9, "InkFF");
            g.HorizontalAlignment = HorizontalAlignment.Center;
            b.Child = g;
            b.MouseEnter += (s, e) => b.SetResourceReference(Border.BackgroundProperty, "Ink40");
            b.MouseLeave += (s, e) => b.SetResourceReference(Border.BackgroundProperty, "Ink26");
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; click(); };
            return b;
        }

        /// <summary>新增小工具的清單（蓋在格子上面）</summary>
        private FrameworkElement MakeGallery()
        {
            var panel = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(4), Margin = new Thickness(0, 6, 0, 0) };
            panel.SetResourceReference(Border.BackgroundProperty, "InkInverse");
            var inner = new Border { CornerRadius = new CornerRadius(10) };
            inner.SetResourceReference(Border.BackgroundProperty, "Ink14");
            Grid.SetRow(panel, 1);
            var wrap = new WrapPanel { Margin = new Thickness(2) };
            var list = HomeLayout;
            PlaceHome(list, out int used, out _);
            int free = HomeCols * HomeRows - used;
            foreach (var c in HomeCatalog)
            {
                var size = c.sizes.Split(',')[0].Split('x');
                int need = int.Parse(size[0]) * int.Parse(size[1]);
                bool have = list.Any(x => x.Type == c.id);
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(Glyph(c.glyph, 12, "Accent"));
                var t = Txt(c.name, 10.5, "InkFF");
                t.Margin = new Thickness(5, 0, 0, 0);
                t.VerticalAlignment = VerticalAlignment.Center;
                sp.Children.Add(t);
                if (have) { var m = Txt(" ✓", 10, "Tertiary"); m.VerticalAlignment = VerticalAlignment.Center; sp.Children.Add(m); }
                var b = new Border { Child = sp, Padding = new Thickness(7, 5, 6, 5), Margin = new Thickness(2), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand, Width = 100 };
                b.SetResourceReference(Border.BackgroundProperty, "Ink14");
                b.ToolTip = c.desc + $"\n大小：{string.Join("／", c.sizes.Split(',').Select(s => s.Replace("x", "×")))}" + (need > free ? "\n（現在空位不夠，加進去會放不下；先移除或縮小別的）" : "");
                if (need > free) b.Opacity = 0.5;
                b.MouseEnter += (s, e) => b.SetResourceReference(Border.BackgroundProperty, "Ink26");
                b.MouseLeave += (s, e) => b.SetResourceReference(Border.BackgroundProperty, "Ink14");
                string id = c.id;
                b.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    list.Add(new HomeWidget(id, int.Parse(size[0]), int.Parse(size[1])));
                    SaveHome();
                    _homeGallery = false;
                    BuildHome();
                };
                wrap.Children.Add(b);
            }
            inner.Child = new ScrollViewer { Content = wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
            panel.Child = inner;
            return panel;
        }

        private string HomeSignature() => HomeProfileId + _homeEditing + _homeGallery + string.Join(",", HomeLayout.Select(w => $"{w.Type}{w.W}{w.H}"));

        /// <summary>每秒：首頁看得到時更新每一格的數字</summary>
        private void HomeTick()
        {
            if (PageHome == null || PageHome.Visibility != Visibility.Visible) return;
            foreach (var u in _homeUpdaters.ToList())
            {
                try { u(); } catch (Exception ex) { Log.Error("Home.Update", ex); }
            }
        }

        private void OnHomeTabShown()
        {
            if (_homeSig != HomeSignature() || PageHome.Children.Count == 0) BuildHome();
            else HomeTick();
        }

        // ================================================================
        //  小工具內容
        // ================================================================

        private (FrameworkElement, Action) BuildWidget(HomeWidget w)
        {
            bool wide = w.W >= 2, tall = w.H >= 2;
            switch (w.Type)
            {
                case "clock": return ClockWidget(wide);
                case "media": return MediaWidget(tall);
                case "weather": return WeatherWidget(wide, tall);
                case "next": return NextWidget(tall);
                case "system": return SystemWidget(wide);
                case "net": return NetWidget();
                case "battery": return BatteryWidget(wide);
                case "quota": return QuotaWidget(tall);
                case "focus": return FocusWidget(wide);
                case "water": return WaterWidget();
                case "tools": return ToolsWidget();
                case "clip": return ClipWidget();
                case "energy": return EnergyWidget();
            }
            return (Txt(w.Type, 11), null);
        }

        private StackPanel Header(string glyph, string title)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Glyph(glyph, 11));
            var t = Txt(title, 10.5, "Secondary", FontWeights.SemiBold);
            t.Margin = new Thickness(5, 0, 0, 0);
            t.VerticalAlignment = VerticalAlignment.Center;
            sp.Children.Add(t);
            return sp;
        }

        private static readonly CultureInfo HomeZh = new CultureInfo("zh-TW");
        private static readonly FontFamily WxSymbol = new FontFamily("Segoe UI Symbol");

        private (FrameworkElement, Action) ClockWidget(bool wide)
        {
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var time = Txt("", wide ? 34 : 26, "InkFF", FontWeights.SemiBold);
            var date = Txt("", 11, "Secondary");
            var extra = Txt("", 10.5, "Tertiary");
            sp.Children.Add(time);
            sp.Children.Add(date);
            if (wide) sp.Children.Add(extra);
            return (sp, () =>
            {
                var now = DateTime.Now;
                time.Text = _settings.Use24Hour ? now.ToString("HH:mm") : now.ToString("h:mm", HomeZh);
                date.Text = now.ToString(wide ? "M月d日 dddd" : "M/d ddd", HomeZh);
                if (wide)
                {
                    int week = HomeZh.Calendar.GetWeekOfYear(now, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
                    extra.Text = $"第 {week} 週・今年過了 {now.DayOfYear * 100.0 / (DateTime.IsLeapYear(now.Year) ? 366 : 365):0}%";
                }
            });
        }

        private (FrameworkElement, Action) MediaWidget(bool tall)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            double artSize = tall ? 86 : 54;
            var art = new Border { Width = artSize, Height = artSize, CornerRadius = new CornerRadius(10), VerticalAlignment = tall ? VerticalAlignment.Top : VerticalAlignment.Center, ClipToBounds = true };
            art.SetResourceReference(Border.BackgroundProperty, "Ink1F");
            var artGlyph = Glyph("\uE8D6", tall ? 26 : 18, "Tertiary");
            artGlyph.HorizontalAlignment = HorizontalAlignment.Center;
            art.Child = artGlyph;
            grid.Children.Add(art);

            var info = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(info, 1);
            var title = Txt("—", tall ? 14 : 12.5, "InkFF", FontWeights.SemiBold);
            var artist = Txt("", 10.5, "Secondary");
            var lyric = Txt("", 11, "Accent", FontWeights.SemiBold);
            lyric.Visibility = Visibility.Collapsed;
            var track = new Grid { Height = 3, Margin = new Thickness(0, 6, 0, 0) };
            var trackBg = new Border { CornerRadius = new CornerRadius(1.5) };
            trackBg.SetResourceReference(Border.BackgroundProperty, "TrackBg");
            var fill = new Border { CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, RenderTransformOrigin = new Point(0, 0.5) };
            fill.SetResourceReference(Border.BackgroundProperty, "InkFF");
            var scale = new ScaleTransform(0, 1);
            fill.RenderTransform = scale;
            track.Children.Add(trackBg);
            track.Children.Add(fill);
            track.SizeChanged += (s, e) => fill.Width = track.ActualWidth;
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-6, 2, 0, 0) };
            TextBlock playGlyph = null;
            Button Ctl(string g, string tip, Action a, double size = 13)
            {
                var tb = Glyph(g, size, "InkFF");
                if (g == "\uE768") playGlyph = tb;
                var b = new Button { Content = tb, Width = 28, Height = 26, Style = (Style)FindResource("IconButton"), ToolTip = tip };
                b.Click += (s, e) => a();
                return b;
            }
            controls.Children.Add(Ctl("\uE892", "上一首", () => _ = _media.PreviousAsync()));
            controls.Children.Add(Ctl("\uE768", "播放／暫停", () => _ = _media.TogglePlayPauseAsync(), 14));
            controls.Children.Add(Ctl("\uE893", "下一首", () => _ = _media.NextAsync()));
            info.Children.Add(title);
            info.Children.Add(artist);
            if (tall) info.Children.Add(lyric);
            info.Children.Add(track);
            info.Children.Add(controls);
            grid.Children.Add(info);
            object lastArt = null;
            grid.Cursor = Cursors.Hand;
            grid.MouseLeftButtonUp += (s, e) => { if (e.OriginalSource is FrameworkElement fe && FindParent<Button>(fe) == null) TabMedia.IsChecked = true; };

            return (grid, () =>
            {
                var m = _currentMedia;
                if (m == null)
                {
                    title.Text = "沒有在播放";
                    artist.Text = "打開 Spotify、YouTube 播音樂";
                    scale.ScaleX = 0;
                    controls.Visibility = Visibility.Collapsed;
                    if (lastArt != null) { art.Child = artGlyph; lastArt = null; }
                    lyric.Visibility = Visibility.Collapsed;
                    return;
                }
                controls.Visibility = Visibility.Visible;
                title.Text = m.Title;
                artist.Text = m.Artist;
                if (playGlyph != null) playGlyph.Text = m.IsPlaying ? "\uE769" : "\uE768";
                if (!ReferenceEquals(lastArt, m.Art))
                {
                    lastArt = m.Art;
                    art.Child = m.Art != null ? new Image { Source = m.Art, Stretch = Stretch.UniformToFill } : (UIElement)artGlyph;
                }
                scale.ScaleX = m.Duration.TotalSeconds > 1 ? Math.Clamp(m.LivePosition.TotalSeconds / m.Duration.TotalSeconds, 0, 1) : 0;
                string line = CurrentLyricLine;
                lyric.Text = line ?? "";
                lyric.Visibility = tall && line != null ? Visibility.Visible : Visibility.Collapsed;
            });
        }

        private static T FindParent<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && d is not T) d = VisualTreeHelper.GetParent(d);
            return d as T;
        }

        private (FrameworkElement, Action) WeatherWidget(bool wide, bool tall)
        {
            var root = new Grid { Cursor = Cursors.Hand };
            root.MouseLeftButtonUp += (s, e) => TabWeather.IsChecked = true;
            var top = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            var icon = new TextBlock { FontSize = wide ? 30 : 24, VerticalAlignment = VerticalAlignment.Center };
            var col = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var temp = Txt("--°", wide ? 24 : 20, "InkFF", FontWeights.SemiBold);
            var desc = Txt("", 10.5, "Secondary");
            col.Children.Add(temp);
            top.Children.Add(icon);
            top.Children.Add(col);
            var stack = new StackPanel();
            stack.Children.Add(top);
            stack.Children.Add(desc);
            var hours = new UniformGrid { Rows = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            var days = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            if (tall) stack.Children.Add(days);
            if (wide && !tall)
            {
                // 2×1：左邊現在、右邊接下來 4 小時
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                stack.VerticalAlignment = VerticalAlignment.Center;
                g.Children.Add(stack);
                Grid.SetColumn(hours, 1);
                g.Children.Add(hours);
                root.Children.Add(g);
            }
            else root.Children.Add(stack);
            string lastSig = null;
            return (root, () =>
            {
                var f = _forecast;
                if (f == null) { temp.Text = "--°"; desc.Text = string.IsNullOrEmpty(CityName) ? "還沒設定城市" : "讀取中…"; return; }
                icon.Text = WeatherService.Glyph(f.Code, f.IsDay);
                icon.FontFamily = WxSymbol;
                icon.Foreground = ClearBrush(WeatherService.GlyphColor(f.Code, f.IsDay), IconContrast);
                temp.Text = $"{f.Temp:0}°";
                var today = f.Days.FirstOrDefault();
                desc.Text = $"{CityName} {WeatherService.Describe(f.Code)}" + (today != null && (wide || tall) ? $"・{today.Min:0}°–{today.Max:0}°" : "");
                string sig = f.LocalNow.ToString("yyyyMMddHH") + f.Code + f.Temp;
                if (sig == lastSig) return;
                lastSig = sig;
                hours.Children.Clear();
                foreach (var h in f.Hours.Where(h => h.Time > f.LocalNow).Take(4))
                {
                    var c = new StackPanel();
                    var ht = Txt(h.Time.ToString("HH"), 9.5, "Tertiary"); ht.HorizontalAlignment = HorizontalAlignment.Center;
                    var hi = new TextBlock { Text = WeatherService.Glyph(h.Code, h.IsDay), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, FontFamily = WxSymbol, Foreground = ClearBrush(WeatherService.GlyphColor(h.Code, h.IsDay), IconContrast) };
                    var hv = Txt($"{h.Temp:0}°", 10, "InkFF"); hv.HorizontalAlignment = HorizontalAlignment.Center;
                    c.Children.Add(ht); c.Children.Add(hi); c.Children.Add(hv);
                    hours.Children.Add(c);
                }
                days.Children.Clear();
                foreach (var d in f.Days.Take(5))
                {
                    var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var dn = Txt(d.Date.Date == DateTime.Today ? "今天" : d.Date.ToString("ddd", HomeZh), 10.5, "Secondary");
                    var di = new TextBlock { Text = WeatherService.Glyph(d.Code, true), FontSize = 11, FontFamily = WxSymbol, Foreground = ClearBrush(WeatherService.GlyphColor(d.Code, true), IconContrast) };
                    Grid.SetColumn(di, 1);
                    var dv = Txt($"{d.Min:0}° / {d.Max:0}°", 10.5, "InkFF");
                    dv.HorizontalAlignment = HorizontalAlignment.Right;
                    Grid.SetColumn(dv, 2);
                    g.Children.Add(dn); g.Children.Add(di); g.Children.Add(dv);
                    days.Children.Add(g);
                }
            });
        }

        private List<(DateTime t, string name, string glyph)> UpcomingItems(int max)
        {
            var now = DateTime.Now;
            var c = new List<(DateTime, string, string)>();
            foreach (var e in _calendar.Events)
                if (!e.AllDay && e.End > now && e.Start.Date <= now.Date.AddDays(1)) c.Add((e.Start, e.Summary, "\uE787"));
            foreach (var r in Assistant?.Reminders ?? new List<Reminder>())
                if (r.Due > now && r.Due.Date <= now.Date.AddDays(1)) c.Add((r.Due, r.IsTimer ? "計時" : r.Text, "\uE823"));
            foreach (var b in PlannerStore.Instance.BlocksOn(now)) if (b.Start > now) c.Add((b.Start, b.Title, "\uE8F1"));
            return c.OrderBy(x => x.Item1).Take(max).ToList();
        }

        private (FrameworkElement, Action) NextWidget(bool tall)
        {
            var sp = new StackPanel();
            sp.Children.Add(Header("\uE787", "接下來"));
            var list = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
            sp.Children.Add(list);
            var root = new Grid { Cursor = Cursors.Hand };
            root.Children.Add(sp);
            root.MouseLeftButtonUp += (s, e) => TabCalendar.IsChecked = true;
            string last = null;
            return (root, () =>
            {
                var items = UpcomingItems(tall ? 6 : 2);
                string sig = string.Join("|", items.Select(i => i.t.ToString("MMddHHmm") + i.name)) + DateTime.Now.ToString("HHmm");
                if (sig == last) return;
                last = sig;
                list.Children.Clear();
                if (items.Count == 0) { list.Children.Add(Txt("今天接下來沒有行程", 11, "Tertiary")); return; }
                var now = DateTime.Now;
                foreach (var i in items)
                {
                    var row = new Grid { Margin = new Thickness(0, 1, 0, 2) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var left = i.t - now;
                    string when = i.t <= now ? "進行中" : left.TotalMinutes < 60 ? $"{Math.Ceiling(left.TotalMinutes):0} 分後" : (i.t.Date == now.Date ? "" : "明天 ") + i.t.ToString("HH:mm");
                    var wt = Txt(when, 11, left.TotalMinutes < 30 ? "Accent" : "Secondary", FontWeights.SemiBold);
                    var nt = Txt(i.name, 11.5, "InkFF");
                    Grid.SetColumn(nt, 1);
                    row.Children.Add(wt);
                    row.Children.Add(nt);
                    list.Children.Add(row);
                }
            });
        }

        private FrameworkElement Bar(out ScaleTransform scale, out Border fill, double height = 4)
        {
            var g = new Grid { Height = height };
            var bg = new Border { CornerRadius = new CornerRadius(height / 2) };
            bg.SetResourceReference(Border.BackgroundProperty, "TrackBg");
            var f = new Border { CornerRadius = new CornerRadius(height / 2), HorizontalAlignment = HorizontalAlignment.Left, RenderTransformOrigin = new Point(0, 0.5) };
            f.SetResourceReference(Border.BackgroundProperty, "Accent");
            var sc = new ScaleTransform(0, 1);
            f.RenderTransform = sc;
            g.Children.Add(bg);
            g.Children.Add(f);
            g.SizeChanged += (s, e) => f.Width = g.ActualWidth;
            scale = sc;
            fill = f;
            return g;
        }

        private (FrameworkElement, Action) SystemWidget(bool wide)
        {
            var sp = new StackPanel { Cursor = Cursors.Hand };
            sp.MouseLeftButtonUp += (s, e) => { TabStats.IsChecked = true; SysViewRes.IsChecked = true; };
            sp.Children.Add(Header("\uE950", wide ? "CPU／記憶體／磁碟" : "CPU"));
            var big = Txt("--%", wide ? 18 : 22, "InkFF", FontWeights.SemiBold);
            big.Margin = new Thickness(0, 2, 0, 2);
            sp.Children.Add(big);
            var rows = new List<(TextBlock label, ScaleTransform sc)>();
            foreach (var name in wide ? new[] { "CPU", "記憶體", "磁碟" } : new[] { "記憶體" })
            {
                var g = new Grid { Margin = new Thickness(0, 2, 0, 0) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(wide ? 74 : 0, wide ? GridUnitType.Pixel : GridUnitType.Auto) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var l = Txt(name, 10, "Secondary");
                l.Margin = new Thickness(0, 0, 6, 0);
                var bar = Bar(out var sc, out _);
                bar.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(bar, 1);
                g.Children.Add(l);
                g.Children.Add(bar);
                sp.Children.Add(g);
                rows.Add((l, sc));
            }
            if (wide) big.Visibility = Visibility.Collapsed;
            return (sp, () =>
            {
                var st = _stats;
                if (st == null) return;
                big.Text = $"{st.CpuPercent:0}%";
                if (wide)
                {
                    rows[0].label.Text = $"CPU {st.CpuPercent:0}%"; rows[0].sc.ScaleX = st.CpuPercent / 100;
                    rows[1].label.Text = $"記憶體 {st.RamPercent:0}%"; rows[1].sc.ScaleX = st.RamPercent / 100;
                    rows[2].label.Text = $"磁碟 {st.DiskPercent:0}%"; rows[2].sc.ScaleX = st.DiskPercent / 100;
                }
                else { rows[0].label.Text = $"記憶體 {st.RamPercent:0}%"; rows[0].sc.ScaleX = st.RamPercent / 100; }
            });
        }

        private static string HomeSpeed(double bps)
        {
            if (bps >= 1024 * 1024) return $"{bps / 1024 / 1024:0.0} MB/s";
            if (bps >= 1024) return $"{bps / 1024:0} KB/s";
            return $"{bps:0} B/s";
        }

        private (FrameworkElement, Action) NetWidget()
        {
            var sp = new StackPanel();
            sp.Children.Add(Header("\uE968", "網速"));
            var up = Txt("↑ --", 13, "InkFF", FontWeights.SemiBold);
            var down = Txt("↓ --", 13, "InkFF", FontWeights.SemiBold);
            up.Margin = new Thickness(0, 6, 0, 2);
            sp.Children.Add(up);
            sp.Children.Add(down);
            return (sp, () =>
            {
                var st = _stats;
                if (st == null) return;
                up.Text = "↑ " + HomeSpeed(st.UpBytesPerSec);
                down.Text = "↓ " + HomeSpeed(st.DownBytesPerSec);
            });
        }

        private (FrameworkElement, Action) BatteryWidget(bool wide)
        {
            var sp = new StackPanel();
            sp.Children.Add(Header("\uE83F", "裝置電量"));
            var list = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            sp.Children.Add(list);
            string last = null;
            return (sp, () =>
            {
                var bats = DeviceBatteries?.Where(d => d.Percent >= 0).OrderBy(d => d.Percent).Take(wide ? 3 : 1).ToList() ?? new List<DeviceBattery>();
                string sig = string.Join("|", bats.Select(b => b.Name + b.Percent + b.Charging));
                if (sig == last) return;
                last = sig;
                list.Children.Clear();
                if (bats.Count == 0) { list.Children.Add(Txt("沒有偵測到裝置", 11, "Tertiary")); return; }
                foreach (var b in bats)
                {
                    if (!wide)
                    {
                        var big = Txt($"{b.Percent}%", 22, "InkFF", FontWeights.SemiBold);
                        list.Children.Add(big);
                        list.Children.Add(Txt(b.Name + (b.Charging ? "（充電中）" : ""), 10.5, "Secondary"));
                        continue;
                    }
                    var g = new Grid { Margin = new Thickness(0, 1, 0, 3) };
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
                    var n = Txt(b.Name, 10.5, "InkFF");
                    var bar = Bar(out var sc, out var fill);
                    sc.ScaleX = b.Percent / 100.0;
                    fill.Background = new SolidColorBrush(DeviceBatteryColor(b));
                    bar.VerticalAlignment = VerticalAlignment.Center;
                    bar.Margin = new Thickness(6, 0, 6, 0);
                    Grid.SetColumn(bar, 1);
                    var p = Txt($"{b.Percent}%", 10.5, "Secondary");
                    p.HorizontalAlignment = HorizontalAlignment.Right;
                    Grid.SetColumn(p, 2);
                    g.Children.Add(n); g.Children.Add(bar); g.Children.Add(p);
                    list.Children.Add(g);
                }
            });
        }

        private (FrameworkElement, Action) QuotaWidget(bool tall)
        {
            var sp = new StackPanel { Cursor = Cursors.Hand };
            sp.MouseLeftButtonUp += (s, e) => DebugExpand("quota");
            sp.Children.Add(Header("\uE9D9", "AI 額度"));
            var list = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            sp.Children.Add(list);
            string last = null;
            return (sp, () =>
            {
                var items = QuotaItems.Where(i => i.Percent.HasValue).OrderByDescending(i => i.Percent).Take(tall ? 6 : 2).ToList();
                string sig = string.Join("|", items.Select(i => i.Label + (int)i.Percent + i.ResetIn));
                if (sig == last) return;
                last = sig;
                list.Children.Clear();
                if (items.Count == 0) { list.Children.Add(Txt("還沒有額度資料", 11, "Tertiary")); return; }
                foreach (var q in items)
                {
                    var g = new Grid { Margin = new Thickness(0, 1, 0, 3) };
                    g.RowDefinitions.Add(new RowDefinition());
                    g.RowDefinitions.Add(new RowDefinition());
                    var n = Txt(q.Label, 10.5, "InkFF");
                    var p = Txt($"{q.Percent:0}%" + (string.IsNullOrEmpty(q.ResetIn) ? "" : $"・{q.ResetIn}後"), 10, "Secondary");
                    p.HorizontalAlignment = HorizontalAlignment.Right;
                    var bar = Bar(out var sc, out var fill, 3);
                    sc.ScaleX = Math.Clamp(q.Percent.Value / 100, 0, 1);
                    if (q.Percent >= 90) fill.Background = new SolidColorBrush(Color.FromRgb(0xE0, 0x6C, 0x1F));
                    bar.Margin = new Thickness(0, 2, 0, 0);
                    Grid.SetRow(bar, 1);
                    g.Children.Add(n); g.Children.Add(p); g.Children.Add(bar);
                    list.Children.Add(g);
                }
            });
        }

        private (FrameworkElement, Action) FocusWidget(bool wide)
        {
            var sp = new StackPanel();
            sp.Children.Add(Header("\uE916", "專注"));
            var big = Txt("25:00", wide ? 22 : 20, "InkFF", FontWeights.SemiBold);
            big.Margin = new Thickness(0, 2, 0, 3);
            // 一格一格的進度（5 分鐘一格）
            var segs = new UniformGrid { Rows = 1, Height = 5, Margin = new Thickness(0, 0, 0, 5) };
            var segBorders = new List<Border>();
            for (int i = 0; i < 5; i++)
            {
                var b = new Border { CornerRadius = new CornerRadius(2.5), Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0) };
                b.SetResourceReference(Border.BackgroundProperty, "TrackBg");
                segs.Children.Add(b);
                segBorders.Add(b);
            }
            var btn = new Button { Height = 22, Style = (Style)FindResource("AccentButton"), HorizontalAlignment = wide ? HorizontalAlignment.Left : HorizontalAlignment.Stretch, Padding = new Thickness(12, 0, 12, 0), MinWidth = 70 };
            var btnText = new TextBlock { FontSize = 10.5 };
            btn.Content = btnText;
            btn.Click += (s, e) => { ToggleFocus(); HomeTick(); };
            sp.Children.Add(big);
            sp.Children.Add(segs);
            sp.Children.Add(btn);
            string lastState = null;
            return (sp, () =>
            {
                bool running = _focusPhase != FocusPhase.None;
                var total = running && _timerSet > TimeSpan.Zero ? _timerSet : TimeSpan.FromMinutes(25);
                var remain = running ? _timerRemaining : total;
                big.Text = (running && _focusPhase == FocusPhase.Break ? "休息 " : "") + Countdown(remain);
                btnText.Text = running ? "停止" : "開始專注";
                double done = total.TotalSeconds > 0 ? 1 - remain.TotalSeconds / total.TotalSeconds : 0;
                int n = segBorders.Count;
                string state = $"{(int)(done * n * 10)}{running}";
                if (state == lastState) return;
                lastState = state;
                for (int i = 0; i < n; i++)
                {
                    double part = Math.Clamp(done * n - i, 0, 1);
                    if (part >= 0.999) segBorders[i].SetResourceReference(Border.BackgroundProperty, "Accent");
                    else if (part > 0) { segBorders[i].SetResourceReference(Border.BackgroundProperty, "Accent"); segBorders[i].Opacity = 0.35 + part * 0.5; continue; }
                    else segBorders[i].SetResourceReference(Border.BackgroundProperty, "TrackBg");
                    segBorders[i].Opacity = 1;
                }
            });
        }

        private int WaterToday
        {
            get => _settings.WaterDate == DateTime.Today.ToString("yyyy-MM-dd") ? _settings.WaterMl : 0;
            set { _settings.WaterDate = DateTime.Today.ToString("yyyy-MM-dd"); _settings.WaterMl = Math.Max(0, value); SaveHome(); }
        }

        private (FrameworkElement, Action) WaterWidget()
        {
            var sp = new StackPanel();
            var head = Header("\uE9CE", "喝水");
            sp.Children.Add(head);
            var amount = Txt("0 ml", 16, "InkFF", FontWeights.SemiBold);
            amount.Margin = new Thickness(0, 3, 0, 3);
            var bar = Bar(out var sc, out var fill, 5);
            fill.Background = new SolidColorBrush(Color.FromRgb(0x3A, 0xA8, 0xF0));
            var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            int step = Math.Clamp(_settings.WaterStepMl, 50, 1000);
            var add = new Button { Height = 22, Style = (Style)FindResource("AccentButton"), Content = new TextBlock { Text = $"+{step}", FontSize = 10.5 }, ToolTip = $"喝了 {step} ml" };
            add.Click += (s, e) => { WaterToday += step; HomeTick(); };
            var undo = new Button { Width = 24, Height = 22, Style = (Style)FindResource("IconButton"), Content = Glyph("\uE7A7", 10, "Secondary"), ToolTip = "按錯了，減回去", Margin = new Thickness(4, 0, 0, 0) };
            undo.Click += (s, e) => { WaterToday -= step; HomeTick(); };
            Grid.SetColumn(undo, 1);
            row.Children.Add(add);
            row.Children.Add(undo);
            sp.Children.Add(amount);
            sp.Children.Add(bar);
            sp.Children.Add(row);
            return (sp, () =>
            {
                int goal = Math.Max(250, _settings.WaterGoalMl);
                int ml = WaterToday;
                amount.Text = $"{ml} / {goal} ml";
                sc.ScaleX = Math.Clamp(ml / (double)goal, 0, 1);
            });
        }

        private (FrameworkElement, Action) ToolsWidget()
        {
            var g = new UniformGrid { Rows = 1, Columns = 4 };
            void Add(string glyph, string name, string tip, Action a)
            {
                var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var gl = Glyph(glyph, 16, "Accent");
                gl.HorizontalAlignment = HorizontalAlignment.Center;
                var t = Txt(name, 10, "Secondary");
                t.HorizontalAlignment = HorizontalAlignment.Center;
                t.Margin = new Thickness(0, 5, 0, 0);
                sp.Children.Add(gl);
                sp.Children.Add(t);
                var b = new Button { Content = sp, Style = (Style)FindResource("IconButton"), ToolTip = tip, Margin = new Thickness(1) };
                b.Click += (s, e) => { SetMode(IslandMode.Compact); a(); };
                g.Children.Add(b);
            }
            Add("\uE924", "截圖", "框選一塊畫面，再選要搜尋、翻譯、複製文字或存檔" + HotkeyHint(_settings.SnipHotkey), () => StartSnip());
            Add("\uEF3C", "取色", "用滴管點螢幕上任何地方，複製色碼" + HotkeyHint(_settings.ColorPickHotkey), () => StartColorPicker());
            Add("\uE756", "終端機", "點一段就複製整段，拖曳就複製框到的文字；看得懂 Claude Code 的對話" + HotkeyHint(_settings.TerminalCopyHotkey), () => StartTerminalCopy());
            Add("\uE8D2", "識字", "框選畫面上的文字直接複製" + HotkeyHint(_settings.OcrHotkey), () => StartScreenOcr());
            return (g, null);
        }

        private static string HotkeyHint(string hk) => string.IsNullOrEmpty(hk) ? "" : $"（{HotkeyText.Pretty(hk)}）";

        private (FrameworkElement, Action) ClipWidget()
        {
            var sp = new StackPanel();
            sp.Children.Add(Header("\uE77F", "剪貼簿"));
            var list = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            sp.Children.Add(list);
            string last = null;
            return (sp, () =>
            {
                var items = _clips.Take(2).ToList();
                string sig = string.Join("|", items.Select(c => c.Time.Ticks));
                if (sig == last) return;
                last = sig;
                list.Children.Clear();
                if (items.Count == 0) { list.Children.Add(Txt("還沒有複製過東西", 11, "Tertiary")); return; }
                foreach (var c in items)
                {
                    var b = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 0, 3), Cursor = Cursors.Hand, ToolTip = "點一下再複製" };
                    b.SetResourceReference(Border.BackgroundProperty, "Ink14");
                    b.Child = c.Png != null ? Txt($"圖片 {c.W}×{c.H}", 10.5, "InkFF") : Txt(c.Text.Replace("\r", "").Replace("\n", " ⏎ ").Trim(), 10.5, "InkFF");
                    var entry = c;
                    b.MouseLeftButtonUp += (s, e) => { e.Handled = true; _ = UseClipAsync(entry, false); };
                    list.Children.Add(b);
                }
            });
        }

        private (FrameworkElement, Action) EnergyWidget()
        {
            var sp = new StackPanel { Cursor = Cursors.Hand };
            sp.MouseLeftButtonUp += (s, e) => DebugExpand("energy");
            sp.Children.Add(Header("\uE945", "耗電"));
            var big = Txt("-- W", 20, "InkFF", FontWeights.SemiBold);
            big.Margin = new Thickness(0, 3, 0, 2);
            var today = Txt("", 10.5, "Secondary");
            sp.Children.Add(big);
            sp.Children.Add(today);
            return (sp, () =>
            {
                var en = Energy;
                if (en == null || !en.HasSample) { big.Text = "-- W"; today.Text = "量測中"; return; }
                big.Text = $"{en.TotalW:0} W";
                today.Text = $"今天 {en.KwhOn(DateTime.Today):0.00} 度";
            });
        }
    }

    /// <summary>首頁上的一個小工具（種類＋佔幾格）</summary>
    public sealed class HomeWidget
    {
        public string Type { get; set; } = "";
        public int W { get; set; } = 1;
        public int H { get; set; } = 1;
        public HomeWidget() { }
        public HomeWidget(string type, int w, int h) { Type = type; W = w; H = h; }
    }
}

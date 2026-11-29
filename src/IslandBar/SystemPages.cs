using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using IslandBar.Services;
using IslandBar.Services.Voice;

namespace IslandBar
{
    /// <summary>淺色毛玻璃的樣式：半透明白卡片疊在（模糊的）背景圖上</summary>
    public static class Glass
    {
        public static readonly Brush CardBg = F(0xD1, 0xFF, 0xFF, 0xFF);
        public static readonly Brush CardBorder = F(0x99, 0xFF, 0xFF, 0xFF);
        public static readonly Brush SoftBg = F(0x14, 0x00, 0x00, 0x00);
        public static readonly Brush HoverBg = F(0x1F, 0x00, 0x00, 0x00);
        public static readonly Brush Text = F(0xFF, 0x1D, 0x1D, 0x1F);
        public static readonly Brush Sub = F(0xFF, 0x6E, 0x6E, 0x73);
        public static readonly Brush Faint = F(0xFF, 0xA1, 0xA1, 0xA6);
        public static readonly Brush AccentText = F(0xFF, 0x0E, 0x8F, 0x80);
        public static readonly Brush AccentFill = F(0xFF, 0x2F, 0xBF, 0xAC);
        public static readonly Brush Track = F(0x1A, 0x00, 0x00, 0x00);
        public static readonly Brush Warn = F(0xFF, 0xD9, 0x7A, 0x1A);

        public static readonly Dictionary<string, (Brush fill, Brush text)> BlockColors = new Dictionary<string, (Brush, Brush)>
        {
            ["green"] = (F(0xCC, 0xC9, 0xEF, 0xD9), F(0xFF, 0x1E, 0x6B, 0x45)),
            ["blue"] = (F(0xCC, 0xCD, 0xE3, 0xFA), F(0xFF, 0x1F, 0x5B, 0x9C)),
            ["orange"] = (F(0xCC, 0xFC, 0xE1, 0xC8), F(0xFF, 0x9A, 0x4F, 0x12)),
            ["pink"] = (F(0xCC, 0xF9, 0xD6, 0xE4), F(0xFF, 0x9C, 0x2F, 0x5E)),
            ["purple"] = (F(0xCC, 0xE3, 0xDB, 0xFA), F(0xFF, 0x5A, 0x3E, 0xA8)),
            ["gray"] = (F(0xB3, 0xE5, 0xE5, 0xEA), F(0xFF, 0x4A, 0x4A, 0x50)),
        };

        public static SolidColorBrush F(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }

        public static Border Card(UIElement child, double pad = 16) => new Border
        {
            Background = CardBg, BorderBrush = CardBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18),
            Padding = new Thickness(pad), Margin = new Thickness(7), Child = child
        };

        public static TextBlock Title(string t, double size = 13) => new TextBlock { Text = t, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = Text };
        public static TextBlock Label(string t, double size = 12, Brush fg = null) => new TextBlock { Text = t, FontSize = size, Foreground = fg ?? Sub, TextWrapping = TextWrapping.Wrap };
        public static TextBlock Glyph(string g, double size, Brush fg = null) => new TextBlock { Text = g, FontFamily = DarkUi.Icons, FontSize = size, Foreground = fg ?? Sub, VerticalAlignment = VerticalAlignment.Center };

        /// <summary>小小的圓角按鈕（文字或圖示）</summary>
        public static Border Button(string text, Action click, bool primary = false, string tip = null, bool glyph = false)
        {
            var tb = new TextBlock { Text = text, FontSize = glyph ? 11 : 12, Foreground = primary ? Brushes.White : Text, FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            if (glyph) tb.FontFamily = DarkUi.Icons;
            var b = new Border { Child = tb, Background = primary ? AccentFill : SoftBg, CornerRadius = new CornerRadius(10), Padding = new Thickness(glyph ? 7 : 12, 5, glyph ? 7 : 12, 6), Cursor = Cursors.Hand, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center };
            b.MouseEnter += (s, e) => b.Opacity = 0.85;
            b.MouseLeave += (s, e) => b.Opacity = 1;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; click(); };
            return b;
        }

        /// <summary>進度條</summary>
        public static FrameworkElement Bar(double frac, Brush fill = null, double height = 6)
        {
            var g = new Grid { Height = height, Margin = new Thickness(0, 6, 0, 0) };
            g.Children.Add(new Border { Background = Track, CornerRadius = new CornerRadius(height / 2) });
            var fg = new Border { Background = fill ?? AccentFill, CornerRadius = new CornerRadius(height / 2), HorizontalAlignment = HorizontalAlignment.Left };
            g.SizeChanged += (s, e) => fg.Width = Math.Max(frac > 0 ? height : 0, e.NewSize.Width * Math.Clamp(frac, 0, 1));
            g.Children.Add(fg);
            return g;
        }

        /// <summary>打勾的圓圈</summary>
        public static Border Check(bool on, Action toggle, double size = 20, bool enabled = true)
        {
            var b = new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 2),
                Background = on ? AccentFill : Brushes.Transparent, BorderBrush = on ? AccentFill : Faint, BorderThickness = new Thickness(on ? 0 : 1.5),
                Cursor = enabled ? Cursors.Hand : Cursors.Arrow, Opacity = enabled ? 1 : 0.35, VerticalAlignment = VerticalAlignment.Center,
                Child = on ? new TextBlock { Text = "", FontFamily = DarkUi.Icons, FontSize = size * 0.5, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null
            };
            if (enabled) b.MouseLeftButtonUp += (s, e) => { e.Handled = true; toggle(); };
            return b;
        }

        public static TextBox Input(string placeholder, double width = double.NaN)
        {
            var t = new TextBox
            {
                Background = F(0x99, 0xFF, 0xFF, 0xFF), Foreground = Text, BorderBrush = F(0x33, 0x00, 0x00, 0x00), BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 4, 8, 4), FontSize = 12.5, CaretBrush = Text, VerticalContentAlignment = VerticalAlignment.Center, Width = width
            };
            var hint = new VisualBrush(new TextBlock { Text = placeholder, Foreground = Faint, FontSize = 12.5, Margin = new Thickness(10, 0, 0, 0) }) { AlignmentX = AlignmentX.Left, Stretch = Stretch.None };
            void Paint() => t.Background = string.IsNullOrEmpty(t.Text) ? (Brush)hint : F(0x99, 0xFF, 0xFF, 0xFF);
            t.TextChanged += (s, e) => Paint();
            t.Loaded += (s, e) => Paint();
            return t;
        }

        /// <summary>背景：Windows 桌布（縮小再放大＝柔和的模糊），讀不到就用漸層</summary>
        public static UIElement Background()
        {
            var g = new Grid { ClipToBounds = true };
            var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0xF6, 0xE7, 0xD8), 0));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0xDD, 0xE8, 0xEE), 0.55));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(0xB9, 0xCC, 0xC4), 1));
            g.Background = grad;
            try
            {
                string path = PlannerStore.WallpaperPath();
                if (path != null)
                {
                    var bi = new BitmapImage();
                    using (var fs = File.OpenRead(path))
                    {
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.DecodePixelWidth = 260;     // 很小 → 放大後自然變模糊，不用特效
                        bi.StreamSource = fs;
                        bi.EndInit();
                    }
                    bi.Freeze();
                    var img = new Image { Source = bi, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    g.Children.Add(img);
                }
            }
            catch (Exception ex) { Log.Write("Hub: 讀桌布失敗 " + ex.Message); }
            // 蓋一層淡淡的白，字比較好讀
            g.Children.Add(new Border { Background = F(0x59, 0xFF, 0xFF, 0xFF) });
            return g;
        }
    }

    // ====================================================================
    //  首頁
    // ====================================================================

    /// <summary>首頁總覽：問候、時間、天氣、今天的行程與提醒、目標、習慣、AI 額度、電腦狀態、專注</summary>
    public sealed class HomePage : Grid
    {
        private readonly MainWindow _w;
        private readonly AssistantService _a;
        private readonly Action<string> _go;
        private readonly DispatcherTimer _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly StackPanel _body = new StackPanel { Margin = new Thickness(18, 14, 18, 18) };
        private TextBlock _clock, _focusText;
        private DateTime _built;
        private static readonly CultureInfo ZhTw = new CultureInfo("zh-TW");

        public HomePage(MainWindow w, AssistantService a, Action<string> go)
        {
            _w = w; _a = a; _go = go;
            TextElement.SetForeground(this, Glass.Text);
            Children.Add(new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Build();
            _tick.Tick += (s, e) =>
            {
                if (_clock != null) _clock.Text = DateTime.Now.ToString("HH:mm");
                if (_focusText != null) _focusText.Text = _w?.FocusStatus ?? "25 分鐘專注、5 分鐘休息";
                if ((DateTime.Now - _built).TotalSeconds >= 30) Build();
            };
            Loaded += (s, e) => { _tick.Start(); PlannerStore.Changed += Rebuild; if (_a != null) _a.RemindersChanged += Rebuild; };
            Unloaded += (s, e) => { _tick.Stop(); PlannerStore.Changed -= Rebuild; if (_a != null) _a.RemindersChanged -= Rebuild; };
        }

        private void Rebuild() => Dispatcher.BeginInvoke(new Action(Build));

        private static Grid Row(params (UIElement el, double star)[] cols)
        {
            var g = new Grid();
            for (int i = 0; i < cols.Length; i++)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(cols[i].star, GridUnitType.Star) });
                Grid.SetColumn(cols[i].el, i);
                g.Children.Add(cols[i].el);
            }
            return g;
        }

        private void Build()
        {
            _built = DateTime.Now;
            _body.Children.Clear();
            var now = DateTime.Now;
            var store = PlannerStore.Instance;

            // ---- 問候＋時間 ----
            string hello = now.Hour < 5 ? "夜深了" : now.Hour < 11 ? "早安" : now.Hour < 14 ? "午安" : now.Hour < 18 ? "下午好" : "晚安";
            var greet = new StackPanel();
            greet.Children.Add(new TextBlock { Text = hello, FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Glass.Text });
            greet.Children.Add(Glass.Label(now.ToString("M 月 d 日 dddd", ZhTw), 12.5));
            double prog = store.Progress(now);
            int left = store.Goals.Count(g => store.DoneOn(g, now) < g.Target);
            greet.Children.Add(Glass.Label(store.Goals.Count == 0 ? "還沒有設定今天的目標" : left == 0 ? "今天的目標都完成了 🎉" : $"今天還有 {left} 個目標，完成 {prog * 100:0}%", 12.5, Glass.AccentText));
            var clockSp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            _clock = new TextBlock { Text = now.ToString("HH:mm"), FontSize = 34, FontWeight = FontWeights.Light, Foreground = Glass.Text, HorizontalAlignment = HorizontalAlignment.Right };
            clockSp.Children.Add(_clock);
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(greet);
            Grid.SetColumn(clockSp, 1);
            top.Children.Add(clockSp);

            // ---- 天氣 ----
            var wx = new StackPanel();
            var f = _w?.CurrentForecast;
            wx.Children.Add(Glass.Title("天氣"));
            if (f != null)
            {
                var r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
                r.Children.Add(new TextBlock { Text = WeatherService.Glyph(f.Code, f.IsDay), FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 26, Foreground = Glass.Warn, VerticalAlignment = VerticalAlignment.Center });
                r.Children.Add(new TextBlock { Text = $" {f.Temp:0}°", FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = Glass.Text, VerticalAlignment = VerticalAlignment.Center });
                wx.Children.Add(r);
                var today = f.Days.FirstOrDefault();
                wx.Children.Add(Glass.Label($"{_w.CityName} · {WeatherService.Describe(f.Code)}" + (today != null ? $" · {today.Min:0}°~{today.Max:0}°" : "") + (today?.Precip is int p ? $" · 降雨 {p}%" : "")));
            }
            else wx.Children.Add(Glass.Label("讀取中…"));
            _body.Children.Add(Row((Glass.Card(top), 2), (Glass.Card(wx), 1)));

            // ---- 今天（行程＋提醒） ----
            var day = new StackPanel();
            var dayHead = new DockPanel();
            var more = Glass.Button("規劃 ›", () => _go("planner"));
            DockPanel.SetDock(more, Dock.Right);
            dayHead.Children.Add(more);
            dayHead.Children.Add(Glass.Title("今天"));
            day.Children.Add(dayHead);
            var items = new List<(DateTime t, string text, Brush dot)>();
            foreach (var e in (_w?.CalendarEvents ?? Array.Empty<CalEvent>()).Where(e => e.AllDay ? e.Start.Date <= now.Date && e.End.Date > now.Date : e.Start.Date == now.Date && e.End > now))
                items.Add((e.AllDay ? now.Date : e.Start, (e.AllDay ? "全天　" : e.Start.ToString("HH:mm") + "　") + e.Summary, Glass.BlockColors["blue"].text));
            foreach (var b in store.BlocksOn(now).Where(b => b.End > now))
                items.Add((b.Start, b.Start.ToString("HH:mm") + "　" + b.Title, Glass.BlockColors.TryGetValue(b.Color, out var c) ? c.text : Glass.AccentText));
            foreach (var r in (_a?.Reminders ?? new List<Reminder>()).Where(r => r.Due.Date == now.Date))
                items.Add((r.Due, r.Due.ToString("HH:mm") + "　" + (r.IsTimer ? "計時" : r.Text) + "（提醒）", Glass.Warn));
            if (items.Count == 0) day.Children.Add(Glass.Label("今天接下來沒有行程。到「規劃」排一下？", 12.5));
            foreach (var it in items.OrderBy(x => x.t).Take(6))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
                row.Children.Add(new Border { Width = 3, Height = 14, CornerRadius = new CornerRadius(1.5), Background = it.dot, Margin = new Thickness(0, 0, 8, 0) });
                row.Children.Add(new TextBlock { Text = it.text, FontSize = 12.5, Foreground = Glass.Text, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300 });
                day.Children.Add(row);
            }

            // ---- 今天的目標 ----
            var goals = new StackPanel();
            var gHead = new DockPanel();
            var gMore = Glass.Button("全部 ›", () => _go("goals"));
            DockPanel.SetDock(gMore, Dock.Right);
            gHead.Children.Add(gMore);
            gHead.Children.Add(Glass.Title("今天的目標"));
            goals.Children.Add(gHead);
            if (store.Goals.Count == 0)
            {
                goals.Children.Add(Glass.Label("每天想做到的事，例如「閱讀 20 頁」「運動」。", 12.5));
                var ex = Glass.Button("用範例開始", () => store.AddExamples(), primary: true);
                ex.HorizontalAlignment = HorizontalAlignment.Left;
                ex.Margin = new Thickness(0, 8, 0, 0);
                goals.Children.Add(ex);
            }
            else
            {
                goals.Children.Add(Glass.Bar(prog));
                foreach (var g in store.Goals.Take(5))
                {
                    int done = store.DoneOn(g, now);
                    var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
                    var gg = g;
                    var chk = Glass.Check(done >= g.Target, () => store.SetDone(gg, now, store.DoneOn(gg, now) >= gg.Target ? 0 : (gg.Target == 1 ? 1 : store.DoneOn(gg, now) + 1)), 18);
                    chk.Margin = new Thickness(0, 0, 8, 0);
                    DockPanel.SetDock(chk, Dock.Left);
                    row.Children.Add(chk);
                    if (g.Target > 1)
                    {
                        var cnt = Glass.Label($"{done}/{g.Target}", 11.5);
                        DockPanel.SetDock(cnt, Dock.Right);
                        row.Children.Add(cnt);
                    }
                    row.Children.Add(new TextBlock { Text = g.Text, FontSize = 12.5, Foreground = done >= g.Target ? Glass.Faint : Glass.Text, TextDecorations = done >= g.Target ? TextDecorations.Strikethrough : null, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                    goals.Children.Add(row);
                }
            }
            _body.Children.Add(Row((Glass.Card(day), 1), (Glass.Card(goals), 1)));

            // ---- 習慣（今天） ----
            var hab = new StackPanel();
            var hHead = new DockPanel();
            var hMore = Glass.Button("一週 ›", () => _go("goals"));
            DockPanel.SetDock(hMore, Dock.Right);
            hHead.Children.Add(hMore);
            hHead.Children.Add(Glass.Title("習慣"));
            hab.Children.Add(hHead);
            if (store.Habits.Count == 0) hab.Children.Add(Glass.Label("想養成的習慣（運動、早起、喝水…），每天打個勾。", 12.5));
            var hw = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var h in store.Habits)
            {
                bool on = store.HabitDone(h, now);
                var hh = h;
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 5, 10, 6), Margin = new Thickness(0, 6, 6, 0), Cursor = Cursors.Hand,
                    Background = on ? Glass.AccentFill : Glass.SoftBg,
                    Child = new TextBlock { Text = (on ? "✓ " : "") + h.Name + (store.Streak(h, now) >= 2 ? $"  {store.Streak(h, now)} 天" : ""), FontSize = 12, Foreground = on ? Brushes.White : Glass.Text }
                };
                chip.MouseLeftButtonUp += (s, e) => store.ToggleHabit(hh, DateTime.Now);
                hw.Children.Add(chip);
            }
            hab.Children.Add(hw);

            // ---- 專注 ----
            var focus = new StackPanel();
            focus.Children.Add(Glass.Title("專注"));
            _focusText = new TextBlock { Text = _w?.FocusStatus ?? "25 分鐘專注、5 分鐘休息", FontSize = 13, Foreground = Glass.Text, Margin = new Thickness(0, 6, 0, 0) };
            focus.Children.Add(_focusText);
            var fb = Glass.Button(_w?.FocusRunning == true ? "停止" : "開始專注", () => { _w?.ToggleFocus(); Build(); }, primary: _w?.FocusRunning != true);
            fb.HorizontalAlignment = HorizontalAlignment.Left;
            fb.Margin = new Thickness(0, 8, 0, 0);
            focus.Children.Add(fb);
            focus.Children.Add(Glass.Label("專注時動態島的通知會暫停。", 11.5));
            _body.Children.Add(Row((Glass.Card(hab), 2), (Glass.Card(focus), 1)));

            // ---- AI 額度、電腦 ----
            var ai = new StackPanel();
            ai.Children.Add(Glass.Title("AI 額度"));
            var quota = _w?.QuotaItems?.Where(q => q.Percent.HasValue).Take(4).ToList() ?? new List<QuotaItem>();
            if (quota.Count == 0) ai.Children.Add(Glass.Label("還沒有額度資料", 12.5));
            foreach (var q in quota)
            {
                var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
                var pct = Glass.Label($"{q.Percent:0}%", 11.5, q.Percent >= 90 ? Glass.Warn : Glass.Sub);
                DockPanel.SetDock(pct, Dock.Right);
                row.Children.Add(pct);
                row.Children.Add(new TextBlock { Text = q.Label, FontSize = 12, Foreground = Glass.Text, TextTrimming = TextTrimming.CharacterEllipsis });
                ai.Children.Add(row);
                ai.Children.Add(Glass.Bar((q.Percent ?? 0) / 100.0, q.Percent >= 90 ? Glass.Warn : Glass.AccentFill, 4));
            }
            var pc = new StackPanel();
            pc.Children.Add(Glass.Title("電腦"));
            var st = _w?.Stats;
            if (st != null)
            {
                pc.Children.Add(Glass.Label($"CPU {st.CpuPercent:0}%　記憶體 {st.RamPercent:0}%", 12.5, Glass.Text));
                pc.Children.Add(Glass.Bar(st.CpuPercent / 100.0, null, 4));
                pc.Children.Add(Glass.Bar(st.RamPercent / 100.0, Glass.BlockColors["blue"].text, 4));
            }
            var en = _w?.Energy;
            if (en != null && en.HasSample)
            {
                double price = EnergyService.PricePerKwh(_w.Settings, now);
                double month = en.MonthKwh(now.Year, now.Month);
                pc.Children.Add(Glass.Label($"現在約 {en.TotalW:0} W · 今天 {en.KwhOn(now.Date):0.00} 度 · 本月 {month:0.0} 度（約 NT${month * price:0}）", 12, Glass.Sub));
            }
            _body.Children.Add(Row((Glass.Card(ai), 1), (Glass.Card(pc), 1)));
        }
    }

    // ====================================================================
    //  目標與習慣
    // ====================================================================

    public sealed class GoalsPage : Grid
    {
        private readonly StackPanel _body = new StackPanel { Margin = new Thickness(18, 14, 18, 18) };
        private static readonly string[] WeekNames = { "一", "二", "三", "四", "五", "六", "日" };

        public GoalsPage()
        {
            TextElement.SetForeground(this, Glass.Text);
            Children.Add(new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Build();
            Loaded += (s, e) => PlannerStore.Changed += Rebuild;
            Unloaded += (s, e) => PlannerStore.Changed -= Rebuild;
        }

        private void Rebuild() => Dispatcher.BeginInvoke(new Action(Build));

        private void Build()
        {
            _body.Children.Clear();
            var store = PlannerStore.Instance;
            var today = DateTime.Today;
            var head = new StackPanel { Margin = new Thickness(8, 0, 8, 4) };
            head.Children.Add(new TextBlock { Text = "目標與習慣", FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Glass.Text });
            head.Children.Add(Glass.Label("每日目標每天重新開始；習慣看一整週有沒有做到。資料只存在這台電腦。", 12.5));
            _body.Children.Add(head);
            if (store.Goals.Count == 0 && store.Habits.Count == 0)
            {
                var ex = Glass.Button("用範例開始（之後都可以改、刪）", () => store.AddExamples(), primary: true);
                ex.HorizontalAlignment = HorizontalAlignment.Left;
                ex.Margin = new Thickness(8, 8, 0, 4);
                _body.Children.Add(ex);
            }

            // ---- 每日目標 ----
            var g = new StackPanel();
            var gh = new DockPanel();
            double prog = store.Progress(today);
            var pct = Glass.Label(store.Goals.Count > 0 ? $"完成 {prog * 100:0}%" : "", 12, Glass.AccentText);
            DockPanel.SetDock(pct, Dock.Right);
            gh.Children.Add(pct);
            gh.Children.Add(Glass.Title("每日目標", 14));
            g.Children.Add(gh);
            if (store.Goals.Count > 0) g.Children.Add(Glass.Bar(prog));
            foreach (var goal in store.Goals.ToList())
            {
                int done = store.DoneOn(goal, today);
                var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0), Background = Brushes.Transparent };
                var gg = goal;
                var chk = Glass.Check(done >= goal.Target, () => store.SetDone(gg, today, store.DoneOn(gg, today) >= gg.Target ? 0 : gg.Target));
                chk.Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(chk, Dock.Left);
                row.Children.Add(chk);
                var del = Glass.Button("", () => store.RemoveGoal(gg), tip: "刪掉這個目標", glyph: true);
                del.Visibility = Visibility.Hidden;
                del.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(del, Dock.Right);
                row.Children.Add(del);
                row.MouseEnter += (s, e) => del.Visibility = Visibility.Visible;
                row.MouseLeave += (s, e) => del.Visibility = Visibility.Hidden;
                if (goal.Target > 1)
                {
                    var step = new StackPanel { Orientation = Orientation.Horizontal };
                    step.Children.Add(Glass.Button("−", () => store.SetDone(gg, today, store.DoneOn(gg, today) - 1)));
                    step.Children.Add(new TextBlock { Text = $"{done} / {goal.Target}", FontSize = 12, Foreground = Glass.Sub, Width = 58, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                    step.Children.Add(Glass.Button("＋", () => store.SetDone(gg, today, store.DoneOn(gg, today) + 1)));
                    DockPanel.SetDock(step, Dock.Right);
                    row.Children.Add(step);
                }
                row.Children.Add(new TextBlock { Text = goal.Text, FontSize = 13.5, Foreground = done >= goal.Target ? Glass.Faint : Glass.Text, TextDecorations = done >= goal.Target ? TextDecorations.Strikethrough : null, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                g.Children.Add(row);
            }
            var add = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            var name = Glass.Input("新增目標，例如「閱讀 20 頁」");
            var target = Glass.Input("次數", 64);
            target.Margin = new Thickness(8, 0, 8, 0);
            void AddGoal()
            {
                string t = name.Text.Trim();
                if (t.Length == 0) return;
                int n = int.TryParse(target.Text.Trim(), out int v) ? v : GuessTarget(t);
                store.AddGoal(t, n);
            }
            var addBtn = Glass.Button("新增", AddGoal, primary: true);
            DockPanel.SetDock(addBtn, Dock.Right);
            DockPanel.SetDock(target, Dock.Right);
            add.Children.Add(addBtn);
            add.Children.Add(target);
            add.Children.Add(name);
            name.KeyDown += (s, e) => { if (e.Key == Key.Enter) AddGoal(); };
            target.KeyDown += (s, e) => { if (e.Key == Key.Enter) AddGoal(); };
            g.Children.Add(add);
            g.Children.Add(Glass.Label("「次數」空白：名字裡有數字就用那個數字（「閱讀 20 頁」→ 20），不然就是做一次。", 11.5));
            _body.Children.Add(Glass.Card(g, 18));

            // ---- 習慣（這一週） ----
            var h = new StackPanel();
            h.Children.Add(Glass.Title("習慣（這一週）", 14));
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            var grid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 7; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < 7; i++)
            {
                var d = monday.AddDays(i);
                var hd = new TextBlock { Text = WeekNames[i], FontSize = 11.5, Foreground = d == today ? Glass.AccentText : Glass.Sub, FontWeight = d == today ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center };
                Grid.SetColumn(hd, i + 1);
                grid.Children.Add(hd);
            }
            int r = 1;
            foreach (var habit in store.Habits.ToList())
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
                var hn = new TextBlock { Text = habit.Name, FontSize = 13, Foreground = Glass.Text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetRow(hn, r);
                grid.Children.Add(hn);
                var hb = habit;
                for (int i = 0; i < 7; i++)
                {
                    var d = monday.AddDays(i);
                    var c = Glass.Check(store.HabitDone(habit, d), () => store.ToggleHabit(hb, d), 20, enabled: d <= today);
                    c.HorizontalAlignment = HorizontalAlignment.Center;
                    Grid.SetRow(c, r); Grid.SetColumn(c, i + 1);
                    grid.Children.Add(c);
                }
                int streak = store.Streak(habit, today);
                var sk = Glass.Label(streak > 0 ? $"連續 {streak} 天" : "", 11.5, Glass.AccentText);
                sk.VerticalAlignment = VerticalAlignment.Center;
                sk.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetRow(sk, r); Grid.SetColumn(sk, 8);
                grid.Children.Add(sk);
                var del = Glass.Button("", () => store.RemoveHabit(hb), tip: "刪掉這個習慣", glyph: true);
                del.HorizontalAlignment = HorizontalAlignment.Right;
                del.Opacity = 0.5;
                Grid.SetRow(del, r); Grid.SetColumn(del, 9);
                grid.Children.Add(del);
                r++;
            }
            h.Children.Add(grid);
            if (store.Habits.Count == 0) h.Children.Add(Glass.Label("還沒有習慣。", 12.5));
            var addH = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var hname = Glass.Input("新增習慣，例如「早睡早起」");
            var addHBtn = Glass.Button("新增", () => store.AddHabit(hname.Text), primary: true);
            addHBtn.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(addHBtn, Dock.Right);
            addH.Children.Add(addHBtn);
            addH.Children.Add(hname);
            hname.KeyDown += (s, e) => { if (e.Key == Key.Enter) store.AddHabit(hname.Text); };
            h.Children.Add(addH);
            _body.Children.Add(Glass.Card(h, 18));
        }

        /// <summary>「閱讀 20 頁」→ 20；「喝水 8 杯」→ 8；沒有數字＝1</summary>
        public static int GuessTarget(string text)
        {
            var m = System.Text.RegularExpressions.Regex.Match(text ?? "", @"(\d{1,3})\s*(頁|杯|次|分鐘|公里|個|組|下|題|篇|章)?");
            return m.Success && int.TryParse(m.Groups[1].Value, out int n) && n > 1 ? Math.Min(n, 999) : 1;
        }
    }

    // ====================================================================
    //  規劃（日／週）
    // ====================================================================

    public sealed class PlannerPage : Grid
    {
        private readonly MainWindow _w;
        private readonly AssistantService _a;
        private bool _week;
        private DateTime _day = DateTime.Today;
        private readonly Grid _view = new Grid();
        private TextBlock _rangeText;
        private const int StartHour = 6, EndHour = 24;

        public PlannerPage(MainWindow w, AssistantService a)
        {
            _w = w; _a = a;
            TextElement.SetForeground(this, Glass.Text);
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Children.Add(BuildHeader());
            var card = Glass.Card(_view, 10);
            card.Margin = new Thickness(18, 4, 18, 18);
            Grid.SetRow(card, 1);
            Children.Add(card);
            Build();
            Loaded += (s, e) => PlannerStore.Changed += Rebuild;
            Unloaded += (s, e) => PlannerStore.Changed -= Rebuild;
        }

        private void Rebuild() => Dispatcher.BeginInvoke(new Action(Build));

        private UIElement BuildHeader()
        {
            var head = new DockPanel { Margin = new Thickness(26, 16, 26, 8) };
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            Border dayB = null, weekB = null;
            void Seg() { dayB.Background = _week ? Glass.SoftBg : Glass.AccentFill; ((TextBlock)dayB.Child).Foreground = _week ? Glass.Text : Brushes.White; weekB.Background = _week ? Glass.AccentFill : Glass.SoftBg; ((TextBlock)weekB.Child).Foreground = _week ? Brushes.White : Glass.Text; }
            dayB = Glass.Button("日", () => { _week = false; Seg(); Build(); });
            weekB = Glass.Button("週", () => { _week = true; Seg(); Build(); });
            weekB.Margin = new Thickness(4, 0, 12, 0);
            right.Children.Add(dayB);
            right.Children.Add(weekB);
            right.Children.Add(Glass.Button("", () => { _day = _day.AddDays(_week ? -7 : -1); Build(); }, tip: "前一個", glyph: true));
            var todayB = Glass.Button("今天", () => { _day = DateTime.Today; Build(); });
            todayB.Margin = new Thickness(4, 0, 4, 0);
            right.Children.Add(todayB);
            right.Children.Add(Glass.Button("", () => { _day = _day.AddDays(_week ? 7 : 1); Build(); }, tip: "下一個", glyph: true));
            var add = Glass.Button("＋ 新增", () => Edit(null, _day.Date.AddHours(Math.Clamp(DateTime.Now.Hour + 1, StartHour, EndHour - 1))), primary: true);
            add.Margin = new Thickness(12, 0, 0, 0);
            right.Children.Add(add);
            Seg();
            DockPanel.SetDock(right, Dock.Right);
            head.Children.Add(right);
            var title = new StackPanel();
            title.Children.Add(new TextBlock { Text = "規劃", FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Glass.Text });
            _rangeText = Glass.Label("", 12.5);
            title.Children.Add(_rangeText);
            head.Children.Add(title);
            return head;
        }

        private static readonly CultureInfo ZhTw = new CultureInfo("zh-TW");

        private void Build()
        {
            _view.Children.Clear();
            _view.RowDefinitions.Clear();
            _view.ColumnDefinitions.Clear();
            var days = new List<DateTime>();
            if (_week)
            {
                var monday = _day.AddDays(-(((int)_day.DayOfWeek + 6) % 7));
                for (int i = 0; i < 7; i++) days.Add(monday.AddDays(i));
                _rangeText.Text = $"{days[0]:M/d} – {days[6]:M/d}　點空白的地方新增，點方塊修改";
            }
            else
            {
                days.Add(_day.Date);
                _rangeText.Text = _day.ToString("M 月 d 日 dddd", ZhTw) + "　點空白的地方新增，點方塊修改";
            }
            double hourH = _week ? 34 : 44;

            // 上方：每天的標題
            _view.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _view.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var heads = new Grid { Margin = new Thickness(44, 0, 0, 6) };
            for (int i = 0; i < days.Count; i++)
            {
                heads.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var d = days[i];
                var t = new TextBlock { Text = _week ? d.ToString("ddd M/d", ZhTw) : d.ToString("dddd", ZhTw), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Foreground = d == DateTime.Today ? Glass.AccentText : Glass.Sub, FontWeight = d == DateTime.Today ? FontWeights.SemiBold : FontWeights.Normal };
                Grid.SetColumn(t, i);
                heads.Children.Add(t);
            }
            _view.Children.Add(heads);

            // 時間格
            var canvasGrid = new Grid { Height = (EndHour - StartHour) * hourH };
            canvasGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            for (int i = 0; i < days.Count; i++) canvasGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int h = StartHour; h < EndHour; h++)
            {
                var lbl = new TextBlock { Text = $"{h:00}:00", FontSize = 10.5, Foreground = Glass.Faint, Margin = new Thickness(0, (h - StartHour) * hourH - 7, 0, 0), VerticalAlignment = VerticalAlignment.Top };
                canvasGrid.Children.Add(lbl);
                var line = new Border { Height = 1, Background = Glass.Track, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, (h - StartHour) * hourH, 0, 0) };
                Grid.SetColumn(line, 1);
                Grid.SetColumnSpan(line, days.Count);
                canvasGrid.Children.Add(line);
            }
            var store = PlannerStore.Instance;
            for (int i = 0; i < days.Count; i++)
            {
                var d = days[i];
                var col = new Canvas { Background = Brushes.Transparent, ClipToBounds = true, Margin = new Thickness(2, 0, 2, 0) };
                Grid.SetColumn(col, i + 1);
                // 點空白：在那個半小時新增
                col.MouseLeftButtonUp += (s, e) =>
                {
                    if (e.OriginalSource != col) return;
                    double y = e.GetPosition(col).Y;
                    int mins = (int)(y / hourH * 60) / 30 * 30;
                    Edit(null, d.Date.AddHours(StartHour).AddMinutes(mins));
                };
                // 現在時間的線
                if (d == DateTime.Today && DateTime.Now.Hour >= StartHour)
                {
                    double ny = (DateTime.Now - d.Date.AddHours(StartHour)).TotalHours * hourH;
                    var nowLine = new Border { Height = 2, Background = Glass.Warn, IsHitTestVisible = false };
                    col.SizeChanged += (s, e) => nowLine.Width = e.NewSize.Width;
                    Canvas.SetTop(nowLine, ny);
                    col.Children.Add(nowLine);
                }
                var entries = new List<(DateTime s, DateTime e, string title, string color, PlanBlock block)>();
                foreach (var ev in (_w?.CalendarEvents ?? Array.Empty<CalEvent>()).Where(ev => !ev.AllDay && ev.Start.Date == d))
                    entries.Add((ev.Start, ev.End, ev.Summary, "blue", null));
                foreach (var b in store.BlocksOn(d)) entries.Add((b.Start, b.End, b.Title, b.Color, b));
                foreach (var r in (_a?.Reminders ?? new List<Reminder>()).Where(r => r.Due.Date == d))
                    entries.Add((r.Due, r.Due.AddMinutes(20), "提醒：" + (r.IsTimer ? "計時" : r.Text), "orange", null));
                // 重疊的並排
                var placed = new List<(double top, double bottom, int lane)>();
                foreach (var en in entries.OrderBy(x => x.s))
                {
                    double top = Math.Max(0, (en.s - d.AddHours(StartHour)).TotalHours * hourH);
                    double bottom = Math.Min((EndHour - StartHour) * hourH, (en.e - d.AddHours(StartHour)).TotalHours * hourH);
                    if (bottom <= 0 || top >= (EndHour - StartHour) * hourH) continue;
                    bottom = Math.Max(bottom, top + 24);
                    int lane = 0;
                    while (placed.Any(p => p.lane == lane && p.top < bottom && p.bottom > top)) lane++;
                    placed.Add((top, bottom, lane));
                    var (fill, text) = Glass.BlockColors.TryGetValue(en.color ?? "green", out var c) ? c : Glass.BlockColors["green"];
                    var sp = new StackPanel();
                    sp.Children.Add(new TextBlock { Text = en.title, FontSize = _week ? 11 : 12, FontWeight = FontWeights.SemiBold, Foreground = text, TextTrimming = TextTrimming.CharacterEllipsis });
                    if (bottom - top > 30) sp.Children.Add(new TextBlock { Text = $"{en.s:HH:mm}–{en.e:HH:mm}", FontSize = 10.5, Foreground = text, Opacity = 0.8 });
                    var box = new Border { Background = fill, CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 3, 6, 3), Child = sp, Height = bottom - top - 2, Cursor = en.block != null ? Cursors.Hand : Cursors.Arrow, ToolTip = $"{en.s:HH:mm}–{en.e:HH:mm} {en.title}" + (en.block == null ? (en.color == "blue" ? "（行事曆）" : "（提醒）") : "") };
                    var blk = en.block;
                    if (blk != null) box.MouseLeftButtonUp += (s, e) => { e.Handled = true; Edit(blk, blk.Start); };
                    Canvas.SetTop(box, top + 1);
                    int myLane = lane;
                    col.SizeChanged += (s, e) =>
                    {
                        int lanes = placed.Where(p => p.top < bottom && p.bottom > top).Max(p => p.lane) + 1;
                        double w = e.NewSize.Width / lanes;
                        box.Width = Math.Max(10, w - 2);
                        Canvas.SetLeft(box, myLane * w);
                    };
                    col.Children.Add(box);
                }
                canvasGrid.Children.Add(col);
            }
            var scroll = new ScrollViewer { Content = canvasGrid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 4, 0, 0) };
            Grid.SetRow(scroll, 1);
            _view.Children.Add(scroll);
            // 捲到現在（或早上 8 點）
            scroll.Loaded += (s, e) => scroll.ScrollToVerticalOffset(Math.Max(0, ((days.Contains(DateTime.Today) ? DateTime.Now.Hour - 1 : 8) - StartHour) * hourH));
        }

        private void Edit(PlanBlock block, DateTime start)
        {
            var dlg = new PlanDialog(block, start) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true) return;
            var store = PlannerStore.Instance;
            if (dlg.Delete) { if (block != null) store.RemoveBlock(block); return; }
            if (block == null) store.AddBlock(new PlanBlock { Title = dlg.TitleText, Start = dlg.Start, End = dlg.End, Color = dlg.ColorName });
            else { block.Title = dlg.TitleText; block.Start = dlg.Start; block.End = dlg.End; block.Color = dlg.ColorName; store.Touch(); }
            _day = dlg.Start.Date;
        }
    }

    /// <summary>新增／修改規劃的一段時間</summary>
    public sealed class PlanDialog : Window
    {
        private readonly TextBox _title, _date, _from, _to;
        private readonly TextBlock _err;
        public string TitleText { get; private set; } = "";
        public DateTime Start { get; private set; }
        public DateTime End { get; private set; }
        public string ColorName { get; private set; } = "green";
        public bool Delete { get; private set; }

        public PlanDialog(PlanBlock block, DateTime start)
        {
            Title = block == null ? "新增規劃" : "修改規劃";
            Width = 360;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = DarkUi.Text;
            Background = new SolidColorBrush(Color.FromRgb(0xF5, 0xF6, 0xF7));
            ColorName = block?.Color ?? "green";
            var end = block?.End ?? start.AddHours(1);
            var sp = new StackPanel { Margin = new Thickness(18, 14, 18, 14) };
            sp.Children.Add(Glass.Label("要做什麼", 12));
            _title = Glass.Input("例如「寫論文」「運動」");
            _title.Text = block?.Title ?? "";
            _title.Margin = new Thickness(0, 4, 0, 10);
            sp.Children.Add(_title);
            var times = new StackPanel { Orientation = Orientation.Horizontal };
            _date = Glass.Input("日期", 80); _date.Text = start.ToString("M/d");
            _from = Glass.Input("開始", 64); _from.Text = (block?.Start ?? start).ToString("HH:mm");
            _to = Glass.Input("結束", 64); _to.Text = end.ToString("HH:mm");
            times.Children.Add(_date);
            times.Children.Add(new TextBlock { Text = "  ", VerticalAlignment = VerticalAlignment.Center });
            times.Children.Add(_from);
            times.Children.Add(new TextBlock { Text = " – ", VerticalAlignment = VerticalAlignment.Center, Foreground = Glass.Sub });
            times.Children.Add(_to);
            sp.Children.Add(Glass.Label("日期（月/日）、開始、結束（時:分）", 12));
            times.Margin = new Thickness(0, 4, 0, 10);
            sp.Children.Add(times);
            sp.Children.Add(Glass.Label("顏色", 12));
            var colors = new WrapPanel { Margin = new Thickness(0, 4, 0, 6) };
            var dots = new List<(Border b, string name)>();
            foreach (var kv in Glass.BlockColors.Where(k => k.Key != "gray"))
            {
                var d = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = kv.Value.text, Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand };
                string n = kv.Key;
                dots.Add((d, n));
                d.MouseLeftButtonUp += (s, e) => { ColorName = n; foreach (var (b, nm) in dots) b.BorderThickness = new Thickness(nm == ColorName ? 3 : 0); };
                d.BorderBrush = Brushes.White;
                d.BorderThickness = new Thickness(n == ColorName ? 3 : 0);
                colors.Children.Add(d);
            }
            sp.Children.Add(colors);
            _err = Glass.Label("", 12, Glass.Warn);
            sp.Children.Add(_err);
            var btns = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            if (block != null)
            {
                var del = Glass.Button("刪除", () => { Delete = true; DialogResult = true; });
                DockPanel.SetDock(del, Dock.Left);
                btns.Children.Add(del);
            }
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            right.Children.Add(Glass.Button("取消", () => DialogResult = false));
            var ok = Glass.Button("儲存", Save, primary: true);
            ok.Margin = new Thickness(8, 0, 0, 0);
            right.Children.Add(ok);
            btns.Children.Add(right);
            sp.Children.Add(btns);
            Content = sp;
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; Save(); } else if (e.Key == Key.Escape) DialogResult = false; };
            Loaded += (s, e) => { _title.Focus(); _title.SelectAll(); };
        }

        private void Save()
        {
            string t = _title.Text.Trim();
            if (t.Length == 0) { _err.Text = "寫一下要做什麼"; return; }
            var dm = System.Text.RegularExpressions.Regex.Match(_date.Text.Trim(), @"^(\d{1,2})\s*[/月\-]\s*(\d{1,2})");
            if (!dm.Success) { _err.Text = "日期寫成「11/30」"; return; }
            DateTime day;
            try { day = new DateTime(DateTime.Today.Year, int.Parse(dm.Groups[1].Value), int.Parse(dm.Groups[2].Value)); } catch { _err.Text = "沒有這一天"; return; }
            if (!TimeSpan.TryParse(_from.Text.Trim().Replace("：", ":"), out var a) || !TimeSpan.TryParse(_to.Text.Trim().Replace("：", ":"), out var b)) { _err.Text = "時間寫成「14:30」"; return; }
            if (b <= a) b = a + TimeSpan.FromMinutes(30);
            TitleText = t; Start = day + a; End = day + b;
            DialogResult = true;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using IslandBar.Services;

namespace IslandBar
{
    /// <summary>
    /// 桌面小工具：釘在桌面（在桌布之上、所有視窗之下），顯示時鐘、天氣、行程、AI 額度。
    /// 拖曳移動；右鍵選單可以選要顯示的區塊、透明度、鎖定位置。
    /// </summary>
    public sealed class DesktopWidget : Window
    {
        private readonly MainWindow _main;
        private readonly AppSettings _settings;
        private readonly WidgetConfig _cfg;
        private readonly Border _card = new Border();
        private readonly ScrollViewer _scroll = new ScrollViewer();
        private readonly ScaleTransform _scale = new ScaleTransform(1, 1);
        private const double BaseWidth = 300;
        public const double MinScale = 0.6, MaxScale = 2.0;
        private readonly StackPanel _stack = new StackPanel();
        private readonly DispatcherTimer _clockTimer = new DispatcherTimer();   // 對準每一分鐘的開頭，一分鐘只醒來一次
        private TextBlock _time, _date;
        private string _tickMinute = "";

        private static readonly CultureInfo ZhTw = new CultureInfo("zh-TW");
        private static readonly FontFamily SymbolFont = new FontFamily("Segoe UI Symbol");
        private static readonly Brush SecondaryDark = Frozen(Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF));
        private static readonly Brush TertiaryDark = Frozen(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF));
        private static readonly Brush TrackDark = Frozen(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        /// <summary>跟著主視窗風格而且是淺色：字要用深色</summary>
        private bool LightInk => _cfg.Style == "theme" && !UiTheme.IsDark;
        private Brush Ink => LightInk ? DarkUi.Fg : Brushes.White;
        private Brush Secondary => LightInk ? DarkUi.Dim : SecondaryDark;
        private Brush Tertiary => LightInk ? DarkUi.Faint : TertiaryDark;
        private Brush Track => LightInk ? Frozen(Color.FromArgb(0x24, 0, 0, 0)) : TrackDark;
        /// <summary>有顏色的字、圖示：淺色風格的底上不夠清楚就調深（圖示 2.2、字 4.5）</summary>
        private Brush Clear(string hex, double ratio = UiTheme.TextContrast) =>
            !LightInk ? Hex(hex) : Frozen(UiTheme.Readable((Color)ColorConverter.ConvertFromString(hex), ratio, UiTheme.Over(UiTheme.Current.Panel, UiTheme.Current.Bg)));
        private Brush AccentInk => _cfg.Style == "theme" ? DarkUi.AccentText : Hex("#34D3C0");

        /// <summary>開啟 Windy 雷達（交給 App 處理）</summary>
        public event Action OpenRadarRequested;
        /// <summary>使用者要移除這個小工具</summary>
        public event Action<DesktopWidget> RemoveRequested;
        /// <summary>使用者要再新增一個小工具</summary>
        public event Action AddRequested;
        /// <summary>使用者要把每個區塊拆成各自一個小工具</summary>
        public event Action<DesktopWidget> SplitRequested;
        /// <summary>按區塊右上角的齒輪：要開的設定頁、要捲到的標題</summary>
        public event Action<string, string> SettingsRequested;

        public WidgetConfig Config => _cfg;

        public static readonly (string id, string name)[] Sections =
        {
            ("clock", "時鐘"), ("bigclock", "大時鐘"), ("worldclock", "世界時鐘"), ("month", "月曆"), ("weather", "天氣（含一週預報）"), ("perf", "電腦效能"), ("events", "行程"), ("quota", "AI 額度"), ("pair", "NVIDIA PAIR"), ("boost", "一鍵加速")
        };

        public DesktopWidget(MainWindow main, AppSettings settings, WidgetConfig cfg)
        {
            _main = main;
            _settings = settings;
            _cfg = cfg;
            _cfg.Sections ??= new List<string>();
            Title = "IslandBar 桌面小工具";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            _cfg.Scale = Math.Clamp(_cfg.Scale <= 0 ? 1 : _cfg.Scale, MinScale, MaxScale);
            Foreground = Brushes.White;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft JhengHei UI");
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            _card.CornerRadius = new CornerRadius(20);
            _card.Padding = new Thickness(18, 14, 18, 16);
            // 自訂高度比內容矮時可以用滾輪捲動（不顯示捲軸）
            _scroll.Content = _stack;
            _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _scroll.Focusable = false;
            _card.Child = _scroll;
            _card.HorizontalAlignment = HorizontalAlignment.Left;
            _card.VerticalAlignment = VerticalAlignment.Top;
            _card.LayoutTransform = _scale;
            _scale.ScaleX = _scale.ScaleY = _cfg.Scale;

            // 拖曳把手：右下角＝寬高一起、右邊＝寬、下邊＝高；雙擊右下角恢復自動大小
            var grip = new Border
            {
                Width = 18, Height = 18, Background = Brushes.Transparent, Cursor = Cursors.SizeNWSE,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                ToolTip = "拖曳調整寬高（右邊、下邊也可以拉）\n雙擊恢復自動大小 · Ctrl + 滾輪調整文字大小", Tag = "both"
            };
            var rightEdge = new Border { Width = 6, Background = Brushes.Transparent, Cursor = Cursors.SizeWE, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 18), Tag = "w" };
            var bottomEdge = new Border { Height = 6, Background = Brushes.Transparent, Cursor = Cursors.SizeNS, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 18, 0), Tag = "h" };
            var gripMark = new Path
            {
                Data = Geometry.Parse("M 14,4 L 4,14 M 14,9 L 9,14"), Stroke = Tertiary, StrokeThickness = 1.5,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 4, 4),
                IsHitTestVisible = false
            };
            grip.Child = gripMark;
            foreach (var g in new[] { grip, rightEdge, bottomEdge })
            {
                g.MouseLeftButtonDown += OnResizeStart;
                g.MouseMove += OnResizeMove;
                g.MouseLeftButtonUp += OnResizeEnd;
            }
            var root = new Grid();
            root.Children.Add(_card);
            root.Children.Add(rightEdge);
            root.Children.Add(bottomEdge);
            root.Children.Add(grip);
            Content = root;
            ApplyOpacity();
            ApplySize();
            PreviewMouseWheel += (s, e) =>
            {
                if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
                SetScale(_cfg.Scale + (e.Delta > 0 ? 0.05 : -0.05));
                _settings.Save();
                e.Handled = true;
            };

            var area = SystemParameters.WorkArea;
            Left = _cfg.Left ?? area.Right - Width - 24;
            Top = _cfg.Top ?? area.Top + 24;

            SourceInitialized += (s, e) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
                if (HwndSource.FromHwnd(hwnd) is HwndSource src && src.CompositionTarget != null)
                    src.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
                ApplyCrisp();
                DpiChanged += (s2, e2) => Dispatcher.BeginInvoke(new Action(ApplyCrisp), DispatcherPriority.Background);
                DesktopPin.Pin(this);
            };
            Loaded += (s, e) => KeepOnScreen();

            _perfTimer.Tick += (s, e) => UpdatePerf();
            _clockTimer.Tick += (s, e) =>
            {
                string m = DateTime.Now.ToString("yyyyMMddHHmm");
                if (m != _tickMinute) { _tickMinute = m; Rebuild(); } // 每分鐘：時鐘、「幾分鐘後」一起更新
                else ArmClock();
            };
            _main.DataChanged += OnDataChanged;
            UiTheme.Changed += OnThemeChanged;
            Closed += (s, e) => { _main.DataChanged -= OnDataChanged; UiTheme.Changed -= OnThemeChanged; _clockTimer.Stop(); _perfTimer.Stop(); };

            MouseLeftButtonDown += OnDragStart;
            MouseMove += OnDragMove;
            MouseLeftButtonUp += OnDragEnd;
            ContextMenuOpening += (s, e) => ContextMenu = BuildMenu();
            ContextMenu = BuildMenu();

            Rebuild();
        }

        private bool _rebuildQueued;

        /// <summary>有新資料：只有這個小工具用得到的才重畫（以前 PAIR 每 10 秒更新一次，沒放 PAIR 的小工具也整個重做）</summary>
        private void OnDataChanged(string what)
        {
            bool mine = what switch
            {
                "pair" => Has("pair"),
                "quota" => Has("quota"),
                "weather" => Has("weather"),
                "calendar" => Has("events") || Has("month"),
                "boost" => Has("boost"),
                _ => false
            };
            if (!mine || _rebuildQueued) return;
            _rebuildQueued = true;
            Dispatcher.BeginInvoke(new Action(() => { _rebuildQueued = false; Rebuild(); }), DispatcherPriority.Background);
        }

        private bool Has(string id) => _cfg.Sections.Contains(id);

        /// <summary>文字與內容大小（不改變自訂的寬高）</summary>
        public void SetScale(double scale)
        {
            _cfg.Scale = Math.Clamp(Math.Round(scale, 3), MinScale, MaxScale);
            _scale.ScaleX = _scale.ScaleY = _cfg.Scale;
            ApplyCrisp();
            ApplySize();
        }

        /// <summary>
        /// 縮放時讓文字在實際畫出來的像素大小上排版（DPI ＝ 螢幕 DPI × 縮放），縮小、放大都不會糊。
        /// 視窗位置與拖曳換算還是用螢幕本身的 DPI（DeviceScale）。
        /// </summary>
        private void ApplyCrisp()
        {
            try
            {
                bool scaled = Math.Abs(_cfg.Scale - 1) >= 0.001;
                double dev = DeviceScale();
                double want = MainWindow.CrispScaling && scaled ? dev * _cfg.Scale : dev;
                if (PresentationSource.FromVisual(this) != null && Math.Abs(VisualTreeHelper.GetDpi(this).DpiScaleX - want) > 0.0001)
                    VisualTreeHelper.SetRootDpi(this, new DpiScale(want, want));
                TextOptions.SetTextFormattingMode(this, !scaled || MainWindow.CrispScaling ? TextFormattingMode.Display : TextFormattingMode.Ideal);
            }
            catch (Exception ex) { Log.Error("Widget.ApplyCrisp", ex); }
        }

        private double DeviceScale()
        {
            try { return (PresentationSource.FromVisual(this) as HwndSource)?.CompositionTarget?.TransformToDevice.M11 ?? 1; }
            catch { return 1; }
        }

        public const double MinW = 160, MaxW = 1600, MinH = 60, MaxH = 1600;

        /// <summary>套用寬高：沒有自訂寬度就跟著內容大小；沒有自訂高度就自動符合內容</summary>
        public void ApplySize()
        {
            double w = Math.Clamp(_cfg.Width ?? BaseWidth * _cfg.Scale, MinW, MaxW);
            Width = w;
            _card.Width = w / _cfg.Scale;
            if (_cfg.Height is double h)
            {
                h = Math.Clamp(h, MinH, MaxH);
                SizeToContent = SizeToContent.Manual;
                Height = h;
                _card.Height = h / _cfg.Scale;
            }
            else
            {
                _card.Height = double.NaN;
                SizeToContent = SizeToContent.Height;
            }
        }

        /// <summary>恢復自動大小（寬度依內容大小、高度符合內容）</summary>
        public void ResetSize()
        {
            _cfg.Width = null;
            _cfg.Height = null;
            ApplySize();
            _settings.Save();
        }

        public void ApplyOpacity()
        {
            double a = Math.Clamp(_cfg.Opacity, 0.0, 1.0);
            // 至少留 1/255：完全透明的地方滑鼠會穿透，就拖不動也按不到右鍵
            byte alpha = (byte)Math.Max(1, Math.Round(a * 255));
            switch (_cfg.Style)
            {
                case "glass":
                    // 毛玻璃：淺色半透明＋上亮下暗的光澤和細白框，看得到桌布
                    var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.4, 1) };
                    g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Max(1, alpha * 0.42), 0xFF, 0xFF, 0xFF), 0));
                    g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Max(1, alpha * 0.22), 0xFF, 0xFF, 0xFF), 1));
                    _card.Background = g;
                    _card.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
                    _card.BorderThickness = new Thickness(1);
                    break;
                case "theme":
                    var c = DarkUi.Panel.Color;
                    _card.Background = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
                    _card.BorderBrush = new SolidColorBrush(Color.FromArgb(alpha, DarkUi.PanelBorder.Color.R, DarkUi.PanelBorder.Color.G, DarkUi.PanelBorder.Color.B));
                    _card.BorderThickness = new Thickness(1);
                    break;
                default:
                    _card.Background = new SolidColorBrush(Color.FromArgb(alpha, 0x0D, 0x0D, 0x0F));
                    _card.BorderThickness = new Thickness(0);
                    break;
            }
            Foreground = Ink;
            if (_cfg.Style == "glass") _card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 0, Opacity = 0.25, Color = Colors.Black };
            else _card.Effect = null;
        }

        private void OnThemeChanged() => Dispatcher.BeginInvoke(new Action(() => { if (_cfg.Style == "theme") { ApplyOpacity(); Rebuild(); } }));

        // ================================================================
        //  內容
        // ================================================================

        public void Rebuild()
        {
            using var perf = Perf.Track("桌面小工具");
            _stack.Children.Clear();
            bool first = true;
            void Gap() { if (!first) _stack.Children.Add(new Border { Height = 1, Background = Track, Margin = new Thickness(0, 12, 0, 12) }); first = false; }

            _perfRows.Clear();
            _boostRam = null;
            _boostBar = null;
            _time = null;
            _bigClock = false;
            // 依設定的順序排列
            foreach (var id in _cfg.Sections.Distinct().ToList())
            {
                switch (id)
                {
                    case "clock": Gap(); Section("appearance", "行為", BuildClock); break;
                    case "bigclock": Gap(); Section("appearance", "行為", BuildBigClock); break;
                    case "worldclock": Gap(); Section(null, null, BuildWorldClock); break;
                    case "month": Gap(); Section("weather", "行程", BuildMonth); break;
                    case "weather": Gap(); Section("weather", "天氣地區", BuildWeather); break;
                    case "perf": Gap(); Section("system", "GPU 與 PAIR", BuildPerf); break;
                    case "events": Gap(); Section("weather", "行程", BuildEvents); break;
                    case "quota": if (_main.QuotaItems.Count > 0) { Gap(); Section("aitools", null, BuildQuota); } break;
                    case "pair": Gap(); Section("system", "NVIDIA PAIR", BuildPair); break;
                    case "boost": Gap(); Section("system", "一鍵加速", BuildBoost); break;
                }
            }
            if (first)
                _stack.Children.Add(new TextBlock { Text = "右鍵 →「小工具設定」選擇要顯示的內容", Foreground = Secondary, FontSize = 13, TextWrapping = TextWrapping.Wrap });

            UpdateClock();
            ArmClock();
            if (_perfRows.Count > 0 || _boostRam != null) { UpdatePerf(); _perfTimer.Start(); } else _perfTimer.Stop();
        }

        private void ArmClock()
        {
            var now = DateTime.Now;
            _clockTimer.Stop();
            _clockTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(60_000 - now.Second * 1000 - now.Millisecond + 40, 100, 60_040));
            _clockTimer.Start();
        }

        /// <summary>
        /// 建一個區塊，右上角放一個齒輪（滑鼠移到區塊上才出現），按了跳到那一項設定。
        /// </summary>
        private void Section(string page, string anchor, Action build)
        {
            int start = _stack.Children.Count;
            build();
            var items = _stack.Children.Cast<UIElement>().Skip(start).ToList();
            foreach (var it in items) _stack.Children.Remove(it);
            var inner = new StackPanel();
            foreach (var it in items) inner.Children.Add(it);
            var host = new Grid { Background = Brushes.Transparent };
            host.Children.Add(inner);
            var glyph = new TextBlock
            {
                Text = "\uE713", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12, Foreground = Secondary,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            var gear = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Cursor = Cursors.Hand,
                Child = glyph, Opacity = 0, ToolTip = "這一項的設定"
            };
            gear.MouseEnter += (s, e) => glyph.Foreground = Brushes.White;
            gear.MouseLeave += (s, e) => glyph.Foreground = Secondary;
            gear.MouseLeftButtonDown += (s, e) => e.Handled = true;   // 不要開始拖曳小工具
            gear.MouseLeftButtonUp += (s, e) => { e.Handled = true; SettingsRequested?.Invoke(page, anchor); };
            host.MouseEnter += (s, e) => gear.Opacity = 1;
            host.MouseLeave += (s, e) => gear.Opacity = 0;
            if (page != null) host.Children.Add(gear);
            _stack.Children.Add(host);
        }

        private void BuildClock()
        {
            _time = new TextBlock { FontSize = 46, FontWeight = FontWeights.Light, Margin = new Thickness(0, -6, 0, 0) };
            _date = new TextBlock { FontSize = 14, Foreground = Secondary };
            _stack.Children.Add(_time);
            _stack.Children.Add(_date);
        }

        private void UpdateClock()
        {
            if (_time == null || !(Has("clock") || Has("bigclock"))) return;
            var now = DateTime.Now;
            _time.Text = _settings.Use24Hour ? now.ToString("HH:mm") : now.ToString(_bigClock ? "h:mm" : "h:mm tt", ZhTw);
            _date.Text = now.ToString("M月d日 dddd", ZhTw);
        }

        private bool _bigClock;

        /// <summary>大時鐘：像鎖定畫面那樣的大字時間</summary>
        private void BuildBigClock()
        {
            _bigClock = true;
            _date = new TextBlock { FontSize = 15, Foreground = Secondary, HorizontalAlignment = HorizontalAlignment.Center };
            _time = new TextBlock { FontSize = 92, FontWeight = FontWeights.Light, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -14, 0, -8) };
            _stack.Children.Add(_date);
            _stack.Children.Add(_time);
            var now = DateTime.Now;
            if (!_settings.Use24Hour)
                _stack.Children.Add(new TextBlock { Text = now.ToString("tt", ZhTw), FontSize = 13, Foreground = Tertiary, HorizontalAlignment = HorizontalAlignment.Center });
        }

        public static readonly (string id, string name, string tz)[] WorldCities =
        {
            ("taipei", "台北", "Taipei Standard Time"), ("tokyo", "東京", "Tokyo Standard Time"), ("seoul", "首爾", "Korea Standard Time"),
            ("shanghai", "上海", "China Standard Time"), ("hongkong", "香港", "China Standard Time"), ("singapore", "新加坡", "Singapore Standard Time"),
            ("bangkok", "曼谷", "SE Asia Standard Time"), ("sydney", "雪梨", "AUS Eastern Standard Time"), ("dubai", "杜拜", "Arabian Standard Time"),
            ("mecca", "麥加", "Arab Standard Time"), ("moscow", "莫斯科", "Russian Standard Time"), ("berlin", "柏林", "W. Europe Standard Time"),
            ("paris", "巴黎", "Romance Standard Time"), ("london", "倫敦", "GMT Standard Time"), ("newyork", "紐約", "Eastern Standard Time"),
            ("chicago", "芝加哥", "Central Standard Time"), ("sf", "舊金山", "Pacific Standard Time"), ("honolulu", "檀香山", "Hawaiian Standard Time"),
        };

        /// <summary>世界時鐘：每個城市的時間、跟這裡差幾小時、白天還是晚上</summary>
        private void BuildWorldClock()
        {
            _stack.Children.Add(new TextBlock { Text = "世界時鐘", FontSize = 12, Foreground = Secondary, Margin = new Thickness(0, 0, 0, 6) });
            var ids = (_cfg.WorldClocks ?? new List<string>()).Where(id => WorldCities.Any(c => c.id == id)).Distinct().ToList();
            if (ids.Count == 0) { _stack.Children.Add(new TextBlock { Text = "右鍵 →「世界時鐘城市」選要顯示的城市", Foreground = Tertiary, FontSize = 12, TextWrapping = TextWrapping.Wrap }); return; }
            var nowUtc = DateTime.UtcNow;
            var here = DateTime.Now;
            var grid = new UniformGrid { Columns = Math.Min(ids.Count, 4) };
            foreach (var id in ids)
            {
                var c = WorldCities.First(x => x.id == id);
                DateTime t;
                try { t = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, TimeZoneInfo.FindSystemTimeZoneById(c.tz)); }
                catch { continue; }
                double diff = Math.Round((t - here).TotalHours * 2) / 2;
                bool day = t.Hour >= 6 && t.Hour < 18;
                var col = new StackPanel { Margin = new Thickness(0, 2, 6, 2) };
                var head = new StackPanel { Orientation = Orientation.Horizontal };
                head.Children.Add(new TextBlock { Text = day ? "☀" : "☾", FontFamily = SymbolFont, FontSize = 11, Foreground = Clear(day ? "#FFC940" : "#9DB4FF", 2.2), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
                head.Children.Add(new TextBlock { Text = c.name, FontSize = 12, Foreground = Secondary, VerticalAlignment = VerticalAlignment.Center });
                col.Children.Add(head);
                col.Children.Add(new TextBlock { Text = _settings.Use24Hour ? t.ToString("HH:mm") : t.ToString("h:mm", ZhTw), FontSize = 22, FontWeight = FontWeights.SemiBold });
                string rel = diff == 0 ? "同時間" : (diff > 0 ? "+" : "") + diff.ToString("0.#") + " 小時";
                if (t.Date != here.Date) rel += t.Date > here.Date ? "・明天" : "・昨天";
                col.Children.Add(new TextBlock { Text = rel, FontSize = 10.5, Foreground = Tertiary });
                grid.Children.Add(col);
            }
            _stack.Children.Add(grid);
        }

        /// <summary>月曆：這個月，今天圈起來，有行程的日子下面一個點</summary>
        private void BuildMonth()
        {
            var today = DateTime.Today;
            var first = new DateTime(today.Year, today.Month, 1);
            _stack.Children.Add(new TextBlock { Text = today.ToString("yyyy 年 M 月", ZhTw), FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 6) });
            var grid = new UniformGrid { Columns = 7 };
            foreach (var d in new[] { "日", "一", "二", "三", "四", "五", "六" })
                grid.Children.Add(new TextBlock { Text = d, FontSize = 10.5, Foreground = Tertiary, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) });
            var busy = new HashSet<DateTime>(_main.CalendarEvents.Where(e => e.Start.Year == today.Year && e.Start.Month == today.Month).Select(e => e.Start.Date));
            int lead = (int)first.DayOfWeek;
            for (int i = 0; i < lead; i++) grid.Children.Add(new Border());
            int days = DateTime.DaysInMonth(today.Year, today.Month);
            for (int day = 1; day <= days; day++)
            {
                var date = new DateTime(today.Year, today.Month, day);
                bool isToday = date == today;
                var cell = new Grid { Height = 28 };
                if (isToday) cell.Children.Add(new Ellipse { Width = 24, Height = 24, Fill = AccentInk, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                var num = new TextBlock
                {
                    Text = day.ToString(), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = isToday ? (_cfg.Style == "theme" ? DarkUi.OnAccent : Brushes.Black) : date < today ? Tertiary : (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? Secondary : Ink)
                };
                cell.Children.Add(num);
                if (busy.Contains(date) && !isToday)
                    cell.Children.Add(new Ellipse { Width = 4, Height = 4, Fill = AccentInk, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1) });
                grid.Children.Add(cell);
            }
            _stack.Children.Add(grid);
        }

        private void BuildWeather()
        {
            var f = _main.CurrentForecast;
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            if (f == null)
            {
                _stack.Children.Add(new TextBlock { Text = "天氣載入中…", Foreground = Secondary });
                return;
            }

            var glyph = new TextBlock
            {
                Text = WeatherService.Glyph(f.Code, f.IsDay), FontFamily = SymbolFont, FontSize = 30,
                Foreground = Clear(WeatherService.GlyphColor(f.Code, f.IsDay), 2.2), VerticalAlignment = VerticalAlignment.Center
            };
            head.Children.Add(glyph);
            var mid = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(new TextBlock { Text = $"{f.Temp:0}°", FontSize = 30, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var info = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = _settings.City, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 120 });
            var today = f.Days.FirstOrDefault();
            info.Children.Add(new TextBlock { Text = WeatherService.Describe(f.Code) + (today != null ? $" {today.Min:0}°~{today.Max:0}°" : ""), FontSize = 11, Foreground = Secondary });
            mid.Children.Add(info);
            Grid.SetColumn(mid, 1);
            head.Children.Add(mid);

            var radar = new Button
            {
                Content = "雷達", FontSize = 11, Padding = new Thickness(10, 3, 10, 3), Cursor = Cursors.Hand,
                Foreground = Brushes.White, Background = Frozen(Color.FromArgb(0x40, 0x0A, 0x84, 0xFF)), BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center, Focusable = false, ToolTip = "開啟 Windy 雷達"
            };
            radar.Template = PillTemplate();
            radar.Click += (s, e) => OpenRadarRequested?.Invoke();
            Grid.SetColumn(radar, 2);
            head.Children.Add(radar);
            _stack.Children.Add(head);

            // 一週（取 5 天）
            var days = new UniformGrid { Columns = 5, Margin = new Thickness(0, 10, 0, 0) };
            foreach (var d in f.Days.Take(5))
            {
                var col = new StackPanel();
                string name = d.Date == f.LocalNow.Date ? "今天" : d.Date.ToString("ddd", ZhTw);
                col.Children.Add(new TextBlock { Text = name, FontSize = 11, Foreground = Secondary, HorizontalAlignment = HorizontalAlignment.Center });
                col.Children.Add(new TextBlock
                {
                    Text = WeatherService.Glyph(d.Code), FontFamily = SymbolFont, FontSize = 16, Foreground = Clear(WeatherService.GlyphColor(d.Code), 2.2),
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 2)
                });
                col.Children.Add(new TextBlock { Text = $"{d.Max:0}°", FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
                col.Children.Add(new TextBlock { Text = $"{d.Min:0}°", FontSize = 11, Foreground = Tertiary, HorizontalAlignment = HorizontalAlignment.Center });
                if (d.Precip is int p && p >= 20)
                    col.Children.Add(new TextBlock { Text = $"{p}%", FontSize = 10, Foreground = Clear("#5AC8FA"), HorizontalAlignment = HorizontalAlignment.Center });
                days.Children.Add(col);
            }
            _stack.Children.Add(days);
        }

        // ================================================================
        //  電腦效能（每 2 秒更新數字，不重建畫面）
        // ================================================================

        private sealed class PerfRow
        {
            public Grid Row;
            public TextBlock Label, Value;
            public ScaleTransform Bar;
        }

        private readonly DispatcherTimer _perfTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private readonly Dictionary<string, PerfRow> _perfRows = new Dictionary<string, PerfRow>();
        private TextBlock _netText;

        private void BuildPerf()
        {
            _stack.Children.Add(new TextBlock { Text = "電腦效能", FontSize = 12, Foreground = Secondary, Margin = new Thickness(0, 0, 0, 6) });
            AddPerfRow("cpu", "CPU", "#FF7A7A");
            AddPerfRow("ram", "記憶體", "#7AA2FF");
            AddPerfRow("gpu", "GPU", "#FFB454");
            AddPerfRow("power", "磁碟", "#5AD18A");
            _netText = new TextBlock { FontSize = 12, Foreground = Secondary, Margin = new Thickness(0, 4, 0, 0) };
            _stack.Children.Add(_netText);
        }

        private void AddPerfRow(string id, string label, string color)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
            var lab = new TextBlock { Text = label, FontSize = 12, Foreground = Secondary, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            row.Children.Add(lab);
            var bar = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0) };
            bar.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = Track });
            var scale = new ScaleTransform(0, 1);
            bar.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = Hex(color), RenderTransformOrigin = new Point(0, 0.5), RenderTransform = scale });
            Grid.SetColumn(bar, 1);
            row.Children.Add(bar);
            var val = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(val, 2);
            row.Children.Add(val);
            _stack.Children.Add(row);
            _perfRows[id] = new PerfRow { Row = row, Label = lab, Value = val, Bar = scale };
        }

        // ---------------- 一鍵加速 ----------------

        private TextBlock _boostRam;
        private ScaleTransform _boostBar;

        private void BuildBoost()
        {
            _stack.Children.Add(new TextBlock { Text = "一鍵加速", FontSize = 12, Foreground = Secondary, Margin = new Thickness(0, 0, 0, 6) });
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _boostRam = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            left.Children.Add(_boostRam);
            var bar = new Grid { Height = 5, Margin = new Thickness(0, 6, 12, 0) };
            bar.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = Track });
            _boostBar = new ScaleTransform(0, 1);
            bar.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = Hex("#64D2FF"), RenderTransformOrigin = new Point(0, 0.5), RenderTransform = _boostBar });
            left.Children.Add(bar);
            row.Children.Add(left);

            bool busy = _main.Boosting;
            var label = new TextBlock { Text = busy ? "加速中…" : "加速", FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock
            {
                Text = char.ConvertFromUtf32(0xEC4A), FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
            });
            content.Children.Add(label);
            var btn = new Border
            {
                Child = content, CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 7, 14, 7),
                Background = Hex(busy ? "#3364D2FF" : "#6664D2FF"), Cursor = busy ? Cursors.Wait : Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "整理記憶體、清暫存檔（不會動到個人資料）"
            };
            // 按鈕上按下去不要變成拖曳小工具
            btn.MouseLeftButtonDown += (s, e) => e.Handled = true;
            btn.MouseLeftButtonUp += async (s, e) =>
            {
                e.Handled = true;
                if (_main.Boosting) return;
                label.Text = "加速中…";
                await _main.RunBoostAsync();
            };
            btn.MouseEnter += (s, e) => { if (!_main.Boosting) btn.Background = Hex("#9964D2FF"); };
            btn.MouseLeave += (s, e) => { if (!_main.Boosting) btn.Background = Hex("#6664D2FF"); };
            Grid.SetColumn(btn, 1);
            row.Children.Add(btn);
            _stack.Children.Add(row);

            if (_main.LastBoost != null && _main.LastBoostAt is DateTime at)
            {
                var r = _main.LastBoost;
                string text = $"上次 {at:HH:mm}：記憶體 {r.RamPercentBefore:0}%→{r.RamPercentAfter:0}%" + (r.DiskFreed > 0 ? $"，清掉 {CleanupService.Size(r.DiskFreed)}" : "");
                _stack.Children.Add(new TextBlock { Text = text, FontSize = 11, Foreground = Tertiary, Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            }
        }

        private void UpdatePerf()
        {
            if (_boostRam != null)
            {
                var (pct, used, total) = CleanupService.Memory();
                _boostRam.Text = $"記憶體 {pct:0}%  {used / 1073741824.0:0.0}/{total / 1073741824.0:0} GB";
                _boostBar.ScaleX = Math.Clamp(pct / 100, 0, 1);
            }
            if (_perfRows.Count == 0) return;
            var st = _main.Stats;
            var gpu = _main.Gpu;
            void Set(string id, double? percent, string text, string label = null, string tip = null)
            {
                if (!_perfRows.TryGetValue(id, out var r)) return;
                r.Bar.ScaleX = Math.Clamp((percent ?? 0) / 100.0, 0, 1);
                r.Value.Text = text;
                if (label != null) r.Label.Text = label;
                r.Row.ToolTip = tip;
            }

            Set("cpu", st.CpuPercent, $"{st.CpuPercent:0}%");
            Set("ram", st.RamPercent, $"{st.RamPercent:0}%  {st.RamUsedGb:0.0}/{st.RamTotalGb:0} GB");

            // GPU：長條＝顯示記憶體用量，數字＝已用/總共 VRAM 與溫度；使用率放在提示框
            if (gpu.VramTotalGb.HasValue || gpu.Usage.HasValue || gpu.Temperature.HasValue)
            {
                _perfRows["gpu"].Row.Visibility = Visibility.Visible;
                string temp = gpu.Temperature.HasValue ? $"{gpu.Temperature}°C" : "";
                double? vramPct = gpu.VramTotalGb > 0 ? gpu.VramUsedGb / gpu.VramTotalGb * 100 : null;
                string vram = gpu.VramTotalGb.HasValue ? $"{gpu.VramUsedGb:0.0}/{gpu.VramTotalGb:0} GB" : "";
                string text = string.Join("  ", new[] { vram, temp }.Where(x => x.Length > 0));
                if (text.Length == 0) text = gpu.Usage.HasValue ? $"{gpu.Usage:0}%" : "—";
                var tip = new List<string>();
                if (gpu.Usage.HasValue) tip.Add($"使用率 {gpu.Usage:0}%");
                if (gpu.VramShared) tip.Add("顯示記憶體為共用記憶體");
                tip.AddRange(gpu.Processes.Take(5).Select(p => $"{p.name}  {p.usedMb / 1024:0.0} GB"));
                Set("gpu", vramPct ?? gpu.Usage, text, null, tip.Count > 0 ? string.Join("\n", tip) : null);
            }
            else _perfRows["gpu"].Row.Visibility = Visibility.Collapsed;

            if (st.HasBattery)
                Set("power", st.BatteryPercent, $"{st.BatteryPercent:0}%", st.IsCharging ? "充電中" : "電池");
            else
                Set("power", st.DiskPercent, $"{st.DiskPercent:0}%", "磁碟", string.IsNullOrEmpty(st.DiskText) ? null : st.DiskText);

            if (_netText != null)
                _netText.Text = $"網路  ↓ {SystemStats.FormatSpeed(st.DownBytesPerSec)}   ↑ {SystemStats.FormatSpeed(st.UpBytesPerSec)}";
        }

        private void BuildPair()
        {
            _stack.Children.Add(new TextBlock { Text = "NVIDIA PAIR", FontSize = 12, Foreground = Secondary, Margin = new Thickness(0, 0, 0, 6) });
            if (!_main.PairMonitorOn)
            {
                _stack.Children.Add(new TextBlock { Text = "系統匣 → 勾選「NVIDIA PAIR 監控」", FontSize = 13, Foreground = Tertiary, TextWrapping = TextWrapping.Wrap });
                return;
            }
            var s = _main.PairSnapshot;
            bool anyOnline = s.Nodes.Any(n => n.Online);
            if (!s.Running && !anyOnline)
            {
                _stack.Children.Add(new TextBlock { Text = s.UpdatedAt == default ? "偵測中…" : s.Installed ? "PAIR 沒有在執行" : "這台電腦沒有安裝 PAIR", FontSize = 13, Foreground = Tertiary });
                return;
            }

            // 每台電腦：名稱、正在跑什麼、GPU
            foreach (var n in s.Nodes.OrderByDescending(x => x.Busy).ThenByDescending(x => x.IsLocal))
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
                row.Children.Add(new Ellipse
                {
                    Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center,
                    Fill = !n.Online ? Track : n.Busy ? Hex("#FF9F0A") : Hex("#30D158")
                });
                string model = n.CurrentModel ?? (n.Busy ? n.LastModel : null);
                var name = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                name.Inlines.Add(new System.Windows.Documents.Run(n.Name + (n.IsLocal ? "（本機）" : "")));
                if (!n.Online) name.Inlines.Add(new System.Windows.Documents.Run("  離線") { Foreground = Tertiary, FontSize = 11 });
                else if (n.Busy) name.Inlines.Add(new System.Windows.Documents.Run("  ▸ " + (string.IsNullOrEmpty(model) ? "推論中" : PairService.ShortModel(model))) { Foreground = Clear("#FF9F0A"), FontSize = 12 });
                Grid.SetColumn(name, 1);
                row.Children.Add(name);
                var gpu = new TextBlock
                {
                    Text = n.Online ? (n.VramPct.HasValue ? $"VRAM {n.VramPct:0}%" : n.GpuUtil.HasValue ? $"GPU {n.GpuUtil:0}%" : "") : "", FontSize = 12, Foreground = Secondary,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(gpu, 2);
                row.Children.Add(gpu);
                row.ToolTip = $"{n.Name}（{n.Ip}）" + (n.GpuName != null ? "\n" + n.GpuName : "") +
                              (n.VramTotalGb.HasValue ? $"\nVRAM {n.VramUsedGb:0.0}/{n.VramTotalGb:0} GB" : "") +
                              (n.GpuUtil.HasValue ? $"\nGPU 使用率 {n.GpuUtil:0}%" : "") +
                              (n.LastModel != null ? $"\n最近跑的模型：{n.LastModel}" : "");
                _stack.Children.Add(row);
            }

            // 最近一個完成的工作
            var last = s.RecentJobs.FirstOrDefault();
            if (last != null)
            {
                string ago = last.CompletedAt.HasValue ? Ago(DateTime.Now - last.CompletedAt.Value) : "";
                _stack.Children.Add(new TextBlock
                {
                    Text = $"最近：{PairService.ShortModel(last.Model)} @ {last.NodeName}" + (ago.Length > 0 ? $"（{ago}）" : ""),
                    FontSize = 11, Foreground = Tertiary, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
        }

        private static string Ago(TimeSpan t) =>
            t.TotalMinutes < 1 ? "剛剛" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} 分鐘前" : t.TotalDays < 1 ? $"{(int)t.TotalHours} 小時前" : $"{(int)t.TotalDays} 天前";

        private void BuildEvents()
        {
            _stack.Children.Add(new TextBlock { Text = "行程", FontSize = 12, Foreground = Secondary, Margin = new Thickness(0, 0, 0, 6) });
            var now = DateTime.Now;
            var list = _main.CalendarEvents
                .Where(e => e.End > now && e.Start < now.Date.AddDays(7))
                .OrderBy(e => e.AllDay ? e.Start.Date : e.Start).ThenBy(e => e.AllDay ? 0 : 1)
                .Take(5).ToList();

            if (list.Count == 0)
            {
                bool configured = !string.IsNullOrEmpty(_settings.CalendarIcsUrl);
                _stack.Children.Add(new TextBlock
                {
                    Text = configured ? "這 7 天沒有行程" : "系統匣 → 行程 → 設定 iCal 網址",
                    FontSize = 13, Foreground = Tertiary, TextWrapping = TextWrapping.Wrap
                });
                return;
            }

            foreach (var e in list)
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var dot = new Ellipse
                {
                    Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center,
                    Fill = string.IsNullOrEmpty(e.Color) ? Hex("#0A84FF") : Hex(e.Color)
                };
                row.Children.Add(dot);
                bool soon = !e.AllDay && e.Start > now && (e.Start - now).TotalMinutes <= 60;
                bool ongoing = !e.AllDay && e.Start <= now;
                string when = ongoing ? "進行中" : soon ? $"{Math.Ceiling((e.Start - now).TotalMinutes)} 分後" : DayLabel(e.Start, now) + (e.AllDay ? " 全天" : " " + e.Start.ToString("HH:mm"));
                var whenTb = new TextBlock { Text = when, FontSize = 12, Foreground = soon || ongoing ? Clear("#FF9F0A") : Secondary, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(whenTb, 1);
                row.Children.Add(whenTb);
                var title = new TextBlock { Text = e.Summary, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(title, 2);
                row.Children.Add(title);
                row.ToolTip = e.AllDay ? $"{e.Start:M/d} 全天　{e.Summary}" : $"{e.Start:M/d HH:mm}–{e.End:HH:mm}　{e.Summary}";
                _stack.Children.Add(row);
            }
        }

        private static string DayLabel(DateTime t, DateTime now)
        {
            if (t.Date <= now.Date) return "今天";
            if (t.Date == now.Date.AddDays(1)) return "明天";
            return t.ToString("ddd", ZhTw);
        }

        private void BuildQuota()
        {
            _stack.Children.Add(new TextBlock { Text = "AI 額度", FontSize = 12, Foreground = Secondary, Margin = new Thickness(0, 0, 0, 6) });
            foreach (var it in _main.QuotaItems.Take(8))
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
                row.Children.Add(new TextBlock { Text = it.Label, FontSize = 12, Foreground = Secondary, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                var bar = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
                bar.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = Track });
                double p = Math.Clamp(it.Percent ?? 0, 0, 100);
                var fill = new Border
                {
                    CornerRadius = new CornerRadius(2.5), Background = new SolidColorBrush(MainWindow.QuotaColor(it.Percent)),
                    HorizontalAlignment = HorizontalAlignment.Left, RenderTransformOrigin = new Point(0, 0.5),
                    RenderTransform = new ScaleTransform(p / 100.0, 1)
                };
                fill.SetBinding(WidthProperty, new System.Windows.Data.Binding("ActualWidth") { Source = bar });
                bar.Children.Add(fill);
                Grid.SetColumn(bar, 1);
                row.Children.Add(bar);
                var val = new TextBlock { Text = it.Text, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(val, 2);
                row.Children.Add(val);
                string reset = it.ResetIn;
                var resetTb = new TextBlock
                {
                    Text = reset.Length == 0 || reset == "已重置" ? reset : "↻" + reset,
                    FontSize = 11, Foreground = Tertiary, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(resetTb, 3);
                row.Children.Add(resetTb);
                if (!string.IsNullOrEmpty(it.Tip)) row.ToolTip = it.Label + "\n" + it.Tip;
                _stack.Children.Add(row);
            }
        }

        // ================================================================
        //  右鍵選單
        // ================================================================

        private ContextMenu BuildMenu()
        {
            var menu = new ContextMenu();
            var edit = new MenuItem { Header = "小工具設定…（區塊、順序、大小）", FontWeight = FontWeights.SemiBold };
            edit.Click += (s, e) => OpenEditor();
            menu.Items.Add(edit);
            menu.Items.Add(new Separator());
            foreach (var (id, name) in Sections)
            {
                var item = new MenuItem { Header = "顯示" + name, IsCheckable = true, IsChecked = Has(id) };
                string sid = id;
                item.Click += (s, e) =>
                {
                    if (item.IsChecked) { if (!_cfg.Sections.Contains(sid)) _cfg.Sections.Add(sid); }
                    else _cfg.Sections.Remove(sid);
                    _settings.Save();
                    Rebuild();
                };
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var style = new MenuItem { Header = "外觀" };
            foreach (var (sid, sname) in new[] { ("dark", "深色"), ("glass", "毛玻璃（淺色半透明）"), ("theme", "跟著主視窗風格") })
            {
                var it = new MenuItem { Header = sname, IsCheckable = true, IsChecked = (_cfg.Style ?? "dark") == sid };
                string v = sid;
                it.Click += (s, e) => { _cfg.Style = v; _settings.Save(); ApplyOpacity(); Rebuild(); };
                style.Items.Add(it);
            }
            menu.Items.Add(style);
            if (Has("worldclock"))
            {
                var cities = new MenuItem { Header = "世界時鐘城市" };
                foreach (var c in WorldCities)
                {
                    var it = new MenuItem { Header = c.name, IsCheckable = true, IsChecked = _cfg.WorldClocks?.Contains(c.id) == true, StaysOpenOnClick = true };
                    string cid = c.id;
                    it.Click += (s, e) =>
                    {
                        _cfg.WorldClocks ??= new List<string>();
                        if (it.IsChecked) { if (!_cfg.WorldClocks.Contains(cid)) _cfg.WorldClocks.Add(cid); }
                        else _cfg.WorldClocks.Remove(cid);
                        _settings.Save();
                        Rebuild();
                    };
                    cities.Items.Add(it);
                }
                menu.Items.Add(cities);
            }
            menu.Items.Add(new Separator());
            var locked = new MenuItem { Header = "鎖定位置與大小", IsCheckable = true, IsChecked = _cfg.Locked };
            locked.Click += (s, e) => { _cfg.Locked = locked.IsChecked; _settings.Save(); };
            menu.Items.Add(locked);
            var add = new MenuItem { Header = "新增另一個小工具" };
            add.Click += (s, e) => AddRequested?.Invoke();
            menu.Items.Add(add);
            var radar = new MenuItem { Header = "開啟 Windy 雷達" };
            radar.Click += (s, e) => OpenRadarRequested?.Invoke();
            menu.Items.Add(radar);
            menu.Items.Add(new Separator());
            var close = new MenuItem { Header = "移除這個小工具" };
            close.Click += (s, e) => RemoveRequested?.Invoke(this);
            menu.Items.Add(close);
            return menu;
        }

        private WidgetEditorWindow _editor;

        public void OpenEditor()
        {
            if (_editor != null) { _editor.Activate(); return; }
            _editor = new WidgetEditorWindow(this, _cfg, () => { _settings.Save(); Rebuild(); });
            _editor.AddRequested += () => AddRequested?.Invoke();
            _editor.RemoveRequested += () => RemoveRequested?.Invoke(this);
            _editor.SplitRequested += () => SplitRequested?.Invoke(this);
            _editor.Closed += (s, e) => _editor = null;
            _editor.Show();
        }

        public void CloseEditor() => _editor?.Close();

        // ================================================================
        //  縮放
        // ================================================================

        private bool _resizing;
        private string _resizeMode = "both";
        private POINT _resizeStartCursor;
        private double _resizeStartWidth, _resizeStartHeight;

        private void OnResizeStart(object sender, MouseButtonEventArgs e)
        {
            if (_cfg.Locked) return;
            if (e.ClickCount == 2 && (string)((FrameworkElement)sender).Tag == "both")
            {
                ResetSize();
                e.Handled = true;
                return;
            }
            GetCursorPos(out _resizeStartCursor);
            _resizeMode = (string)((FrameworkElement)sender).Tag ?? "both";
            _resizeStartWidth = ActualWidth;
            _resizeStartHeight = ActualHeight;
            _resizing = true;
            ((UIElement)sender).CaptureMouse();
            e.Handled = true;
        }

        private void OnResizeMove(object sender, MouseEventArgs e)
        {
            if (!_resizing) return;
            GetCursorPos(out var p);
            double dpi = DeviceScale();
            double dx = (p.X - _resizeStartCursor.X) / dpi;
            double dy = (p.Y - _resizeStartCursor.Y) / dpi;
            if (_resizeMode != "h") _cfg.Width = Math.Clamp(Math.Round(_resizeStartWidth + dx), MinW, MaxW);
            if (_resizeMode != "w") _cfg.Height = Math.Clamp(Math.Round(_resizeStartHeight + dy), MinH, MaxH);
            ApplySize();
            e.Handled = true;
        }

        private void OnResizeEnd(object sender, MouseButtonEventArgs e)
        {
            if (!_resizing) return;
            _resizing = false;
            ((UIElement)sender).ReleaseMouseCapture();
            KeepOnScreen();
            _settings.Save();
            e.Handled = true;
        }

        // ================================================================
        //  拖曳
        // ================================================================

        private bool _dragging, _moved;
        private POINT _dragStartCursor;
        private double _dragStartLeft, _dragStartTop;

        private void OnDragStart(object sender, MouseButtonEventArgs e)
        {
            if (_resizing || _cfg.Locked || e.OriginalSource is Button || FindParent<Button>(e.OriginalSource as DependencyObject) != null) return;
            GetCursorPos(out _dragStartCursor);
            _dragStartLeft = Left;
            _dragStartTop = Top;
            _dragging = true;
            _moved = false;
            CaptureMouse();
        }

        private void OnDragMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            GetCursorPos(out var p);
            double dpi = DeviceScale();
            double dx = (p.X - _dragStartCursor.X) / dpi, dy = (p.Y - _dragStartCursor.Y) / dpi;
            if (!_moved && Math.Abs(dx) + Math.Abs(dy) < 3) return;
            _moved = true;
            Left = _dragStartLeft + dx;
            Top = _dragStartTop + dy;
        }

        private void OnDragEnd(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            if (_moved)
            {
                KeepOnScreen();
                _cfg.Left = Left;
                _cfg.Top = Top;
                _settings.Save();
            }
        }

        /// <summary>螢幕 / 工作階段變動後：重新釘在桌面、拉回螢幕內、重繪</summary>
        public void Recover()
        {
            try
            {
                DesktopPin.Pin(this);
                KeepOnScreen();
                Rebuild();
                InvalidateVisual();
            }
            catch (Exception ex) { Log.Error("Widget.Recover", ex); }
        }

        private void KeepOnScreen()
        {
            double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
            double vw = SystemParameters.VirtualScreenWidth, vh = SystemParameters.VirtualScreenHeight;
            Left = Math.Clamp(Left, vl, Math.Max(vl, vl + vw - ActualWidth));
            Top = Math.Clamp(Top, vt, Math.Max(vt, vt + vh - Math.Max(60, ActualHeight)));
        }

        // ================================================================
        //  工具
        // ================================================================

        private static T FindParent<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null)
            {
                if (d is T t) return t;
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        private static ControlTemplate PillTemplate()
        {
            var t = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            bd.AppendChild(cp);
            t.VisualTree = bd;
            return t;
        }

        private static SolidColorBrush Hex(string hex)
        {
            try { return Frozen((Color)ColorConverter.ConvertFromString(hex)); }
            catch { return Frozen(Colors.White); }
        }

        private static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    }
}

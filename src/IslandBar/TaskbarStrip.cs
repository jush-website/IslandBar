using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using IslandBar.Services;
using IslandBar.Services.Voice;
using Microsoft.Win32;

namespace IslandBar
{
    /// <summary>
    /// 工作列模式：把動態島的資訊放進 Windows 工作列的空白處（開始鈕左邊、或圖示和系統匣之間），
    /// 不再浮在畫面上方擋東西。
    /// · 位置：工作列左邊／系統匣旁／自訂（滑桿）
    /// · 寬度：自動填滿那塊空白（不蓋到工作列圖示），也可以設最長
    /// · 顯示什麼、順序都可以選；放不下的照順序從後面省略，歌名會縮短
    /// 視窗是透明的最上層小視窗，疊在工作列上面（工作列被點到會蓋過來，所以每秒把自己拉回上面）。
    /// </summary>
    public sealed class TaskbarStrip : Window
    {
        public static readonly (string id, string name, string glyph)[] AllItems =
        {
            ("timer", "計時／專注", ""),
            ("media", "正在播放", ""),
            ("next", "下一個行程", ""),
            ("quota", "AI 額度", ""),
            ("weather", "天氣", ""),
            ("cpu", "CPU／記憶體", ""),
            ("net", "網速", ""),
            ("battery", "裝置電量", ""),
            ("energy", "耗電", ""),
            ("chat", "對話按鈕", ""),
            ("home", "首頁小工具（圖示）", "\uE80F"),
            ("calendar", "日曆（圖示）", ""),
            ("music", "音樂（圖示）", ""),
            ("clip", "剪貼簿（圖示）", ""),
            ("shelf", "檔案暫存架（圖示）", ""),
            ("quick", "快速設定（圖示）", ""),
            ("settings", "設定（圖示）", ""),
        };

        private readonly MainWindow _w;
        private readonly StackPanel _row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        private readonly DispatcherTimer _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private IntPtr _hwnd;
        private readonly DragReorder _drag;   // 按住左鍵拖曳換位置
        private volatile Region _region;     // 可以放的範圍（實體像素）；背景量、畫面用
        // 以下由背景的「看守」使用（MainWindow.Watch）
        private volatile bool _measuring, _measureNow = true, _barHidden, _shown;
        private long _measureAt;             // 什麼時候要再量一次（TickCount64）
        private Brush _fg, _dim, _hover;
        private bool _lightTaskbar;

        /// <summary>工作列上可以用的那一塊（實體像素）；null＝找不到或沒有空間</summary>
        public sealed class Region
        {
            public int Left, Right, Top, Bottom;
            /// <summary>工作列所在螢幕「現在」的縮放（1.0＝100%）；遠端桌面換解析度後可能跟程式啟動時不一樣</summary>
            public double Scale = 1;
            public string Why = "";
            public int Width => Right - Left;
            public int Height => Bottom - Top;
            public static bool Same(Region a, Region b) =>
                ReferenceEquals(a, b) || a != null && b != null && a.Left == b.Left && a.Right == b.Right && a.Top == b.Top && a.Bottom == b.Bottom && a.Scale == b.Scale;
        }

        private Func<string> _debugState;
        /// <summary>測試用：現在顯示在哪、有哪些項目（要看的時候才組字串）</summary>
        public string DebugState => _debugState?.Invoke() ?? "";

        public TaskbarStrip(MainWindow w)
        {
            _w = w;
            Title = "IslandBar 工作列";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            // 幾乎透明（完全透明的地方點不到），看起來跟工作列融在一起
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            FontFamily = DarkUi.Text;
            Width = 10; Height = 10; Left = -2000; Top = -2000;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            Content = _row;
            _drag = new DragReorder(_row, horizontal: true, OnItemDropped, () => { _lastSig = ""; RefreshNow(); });
            ReadTaskbarTheme();
            SystemEvents.UserPreferenceChanged += OnUserPrefChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                // 這條很小、一直開著：用軟體畫就好，不用為了它佔著顯示卡的記憶體（遠端桌面切換時也不會畫不出來）
                if (PresentationSource.FromVisual(this) is HwndSource src && src.CompositionTarget != null)
                    src.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
                long ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
                NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
            };
            _tick.Tick += (s, e) => Tick();
            IsVisibleChanged += (s, e) => _shown = IsVisible;
            Loaded += (s, e) => { _tick.Start(); MeasureSoon(); };
            Closed += (s, e) => { _tick.Stop(); SystemEvents.UserPreferenceChanged -= OnUserPrefChanged; SystemEvents.DisplaySettingsChanged -= OnDisplayChanged; };
            MouseRightButtonUp += (s, e) => { e.Handled = true; ((App)Application.Current).OpenSettings("appearance", "工作列"); };
            // 把檔案拖到工作列這一條：在上方打開轉換輪盤（跟拖到動態島一樣）
            AllowDrop = true;
            DragEnter += (s, e) =>
            {
                var files = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
                e.Effects = files != null && files.Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
                if (files != null && files.Length > 0) _w.OpenWheelFromTaskbar(files, clickMode: false);
            };
            DragOver += (s, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            DragLeave += (s, e) => { e.Handled = true; _w.TaskbarDragLeft(); };
            Drop += (s, e) =>
            {
                e.Handled = true;
                var files = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
                // 直接放在工作列上：輪盤改成用點的選
                if (files != null && files.Length > 0) _w.OpenWheelFromTaskbar(files, clickMode: true);
            };
        }

        /// <summary>設定改了：重新讀顏色、重新量位置、重畫</summary>
        public void Refresh()
        {
            ReadTaskbarTheme();
            _lastSig = "";
            MeasureSoon();
            Tick();
        }

        /// <summary>看不看得到剛變了（全螢幕、隱藏）：馬上更新，不等下一秒</summary>
        internal void RefreshNow() { try { Rebuild(); } catch (Exception ex) { Log.Error("TaskbarStrip", ex); } }

        /// <summary>在工作列上拖曳換了順序（設定頁開著時要跟著更新）</summary>
        public static event Action OrderChanged;

        /// <summary>把第 from 個拖到第 to 個的位置放開</summary>
        private void OnItemDropped(int from, int to)
        {
            var s = _w.Settings;
            var before = (s.TaskbarItems ?? new List<string>()).ToList();
            var after = TaskbarOrder.Move(before, _cells.Select(c => c.wanted).ToList(), from, to);
            if (after.SequenceEqual(before)) return;
            // 只換位置：空間不夠時誰先顯示還是照原本的，不會因為拖了一下就有別的項目不見
            if (s.TaskbarPriority == null || s.TaskbarPriority.Count == 0) s.TaskbarPriority = before;
            s.TaskbarItems = after;
            s.Save();
            OrderChanged?.Invoke();
        }

        private void MeasureSoon()
        {
            _measureNow = true;
            _w.WatchSoon(1);
        }

        /// <summary>解析度、縮放、遠端桌面連線改變：馬上重新量（工作列位置會變），量完前先藏起來免得停在舊位置</summary>
        private void OnDisplayChanged(object sender, EventArgs e) =>
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Log.Write("TaskbarStrip: 螢幕設定改變，重新量工作列");
                _logPlacement = 3;
                _region = null;
                _lastSig = "";
                _askW = _askH = -1;
                if (IsVisible) Hide();
                MeasureSoon();
                // 工作列自己也要一點時間搬家，晚一點再量一次
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                t.Tick += (s2, e2) => { t.Stop(); MeasureSoon(); };
                t.Start();
            }));

        private void OnUserPrefChanged(object sender, UserPreferenceChangedEventArgs e) =>
            Dispatcher.BeginInvoke(new Action(() => { ReadTaskbarTheme(); _lastSig = ""; MeasureSoon(); Rebuild(); }));

        /// <summary>工作列是淺色還是深色（Windows 設定 →「選擇您的預設 Windows 模式」）</summary>
        private void ReadTaskbarTheme()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                _lightTaskbar = k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
            }
            catch { _lightTaskbar = false; }
            var s = _w.Settings;
            if (ColorPicker.TryParse(s.TaskbarTextColor, out var custom))
            {
                _fg = new SolidColorBrush(custom);
                _dim = new SolidColorBrush(Color.FromArgb(0xB0, custom.R, custom.G, custom.B));
            }
            else
            {
                _fg = new SolidColorBrush(_lightTaskbar ? Color.FromRgb(0x1B, 0x1B, 0x1F) : Colors.White);
                _dim = new SolidColorBrush(_lightTaskbar ? Color.FromArgb(0xB8, 0x1B, 0x1B, 0x1F) : Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF));
            }
            _hover = new SolidColorBrush(_lightTaskbar ? Color.FromArgb(0x16, 0, 0, 0) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            _fg.Freeze(); _dim.Freeze(); _hover.Freeze();
        }

        // ================================================================
        //  每秒：內容、位置、保持在工作列上面
        // ================================================================

        /// <summary>（畫面執行緒，每秒）只更新內容；量工作列、看有沒有被蓋住都在背景做</summary>
        private void Tick()
        {
            _quotaTick++;
            try { using (Perf.Track("工作列條")) Rebuild(); }
            catch (Exception ex) { Log.Error("TaskbarStrip", ex); }
        }

        /// <summary>
        /// （背景執行緒，每秒；前景視窗一換也會馬上來）工作列有沒有自動隱藏、有沒有變、這一條有沒有被蓋住。
        /// 工作列或開著的視窗真的有變才重新量（量一次要問遍工作列上每個按鈕），另外每分鐘保底量一次。
        /// </summary>
        internal void WatchFromBackground()
        {
            bool hidden = TaskbarHidden();
            if (hidden != _barHidden) { _barHidden = hidden; Post(); }

            long now = Environment.TickCount64;
            long print = TaskbarFingerprint();
            if (print != _lastPrint)
            {
                _lastPrint = print;
                _measureAgain = true;
                _measureAt = Math.Min(_measureAt, now + 1800);
            }
            if (_measureNow) { _measureNow = false; _measureAt = now; }
            if (now >= _measureAt && !_measuring)
            {
                // 有變動：圖示有動畫，過 2 秒再量一次確定位置
                _measureAt = now + (_measureAgain ? 2000 : 60_000);
                _measureAgain = false;
                _measuring = true;
                var s = _w.Settings;
                string slot = s.TaskbarSlot ?? "left";
                double custom = s.TaskbarCustomPos;
                Task.Run(() =>
                {
                    try
                    {
                        Region r = null;
                        using (Perf.Track("量工作列（背景）", ui: false))
                            try { r = MeasureTaskbar(slot, custom); } catch (Exception ex) { Log.Error("TaskbarStrip.Measure", ex); }
                        // 沒量到（檔案總管剛重開、工作列還沒好）：幾秒後再試，不要等到下一分鐘
                        if (r == null || !(r.Why ?? "").StartsWith("uia ") && !(r.Why ?? "").StartsWith("uia（")) _measureAt = Math.Min(_measureAt, Environment.TickCount64 + 5000);
                        bool same = Region.Same(r, _region);
                        _region = r;
                        if (!same || r != null && !_shown) Post();
                    }
                    finally { _measuring = false; }
                });
            }
            if (_shown) ZOrder.KeepOnTop(_hwnd);
        }

        private void Post() => Dispatcher.BeginInvoke(new Action(() => { try { Rebuild(); } catch (Exception ex) { Log.Error("TaskbarStrip", ex); } }));

        private long _lastPrint;
        private bool _measureAgain;

        [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr h);
        [DllImport("user32.dll", EntryPoint = "GetWindow")] private static extern IntPtr GetNextWindow(IntPtr h, uint cmd);

        /// <summary>工作列現在的樣子：工作列和系統匣的位置、有幾個會出現在工作列上的視窗。有變才需要重新量</summary>
        internal static long TaskbarFingerprint()
        {
            var hash = new HashCode();
            var tb = FindWindow("Shell_TrayWnd", null);
            hash.Add(tb);
            if (tb != IntPtr.Zero)
            {
                if (NativeMethods.GetWindowRect(tb, out var r)) { hash.Add(r.Left); hash.Add(r.Top); hash.Add(r.Right); hash.Add(r.Bottom); }
                var tray = FindWindowEx(tb, IntPtr.Zero, "TrayNotifyWnd", null);
                if (tray != IntPtr.Zero && NativeMethods.GetWindowRect(tray, out var t)) hash.Add(t.Left);
            }
            long windows = 0;
            int guard = 0;
            for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero && guard++ < 1500; h = GetNextWindow(h, 2 /* GW_HWNDNEXT */))
            {
                if (!NativeMethods.IsWindowVisible(h)) continue;
                long ex = NativeMethods.GetWindowLong(h, NativeMethods.GWL_EXSTYLE);
                bool appWindow = (ex & 0x00040000 /* WS_EX_APPWINDOW */) != 0;
                if (!appWindow && ((ex & NativeMethods.WS_EX_TOOLWINDOW) != 0 || GetNextWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero)) continue;
                windows += h.ToInt64() * 31 + 7;   // 相加：疊放順序變了不算變
            }
            hash.Add(windows);
            return hash.ToHashCode();
        }

        private string _lastSig = "";
        private int _logPlacement = 1;   // 接下來幾次放好位置時寫進記錄（換解析度後查問題用）

        private void Rebuild()
        {
            var r = _region;
            bool hide = r == null || _w.DebugFullscreenHidden || _barHidden;
            if (hide)
            {
                _drag.Cancel(r == null ? "工作列位置變了" : _barHidden ? "工作列藏起來" : "全螢幕");
                if (IsVisible) Hide();
                _debugState = () => "hidden: " + (_region == null ? "沒有空間或找不到工作列" : _w.DebugFullscreenHidden ? "全螢幕" : "工作列自動隱藏中");
                return;
            }
            if (_drag.Busy) return;   // 正在拖：放開才重排
            // 用工作列螢幕現在的縮放，不用程式啟動時的（遠端桌面換解析度／縮放後兩個會不一樣，位置就會跑掉）
            double scale = r.Scale > 0 ? r.Scale : DpiScale();
            int maxPx = r.Width;
            if (!_w.Settings.TaskbarAutoWidth) maxPx = Math.Min(maxPx, (int)(Math.Clamp(_w.Settings.TaskbarMaxWidth, 120, 1600) * scale));
            double maxDip = maxPx / scale;

            var items = BuildItems();
            // 「會影響排版的東西」變了才整條重排；只是數字變（網速、CPU、倒數、輪播）就直接改那幾個字，
            // 那些項目的寬度本來就固定成最寬的情況，改字不會動到旁邊
            string sig = LayoutSignature(items) + "|" + maxDip.ToString("0") + _lightTaskbar;
            if (sig != _lastSig)
            {
                _lastSig = sig;
                _progressScale = null;
                _progressFn = null;
                Layout(items, maxDip, r.Height / scale);
                _row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                _wantDip = Math.Min(maxDip, Math.Ceiling(_row.DesiredSize.Width) + 4);
            }
            else UpdateTexts(items);
            if (_progressScale != null && _progressFn != null) { try { _progressScale.ScaleX = _progressFn(); } catch { } }
            double wantDip = _row.Children.Count == 0 ? 0 : _wantDip;
            if (wantDip < 8) { if (IsVisible) Hide(); _debugState = () => "hidden: 沒有要顯示的東西"; return; }

            int wPx = (int)Math.Ceiling(wantDip * scale);
            int x;
            string slot = _w.Settings.TaskbarSlot ?? "left";
            if (slot == "right") x = r.Right - wPx;                          // 貼著系統匣
            else if (slot == "custom") x = r.Left;
            else x = r.Left;                                                 // 貼著工作列左邊
            // 記住「上次要求的大小」：螢幕縮放跟程式啟動時不同時，WPF 會把 Width 改成換算過的數字，拿它來比會每秒都重設
            if (_askW != wantDip) { _askW = wantDip; Width = wantDip; }
            double hDip = r.Height / scale;
            if (_askH != hDip) { _askH = hDip; Height = hDip; }
            if (!IsVisible) Show();
            if (_hwnd != IntPtr.Zero)
            {
                // 量的時候用實體像素，放的時候也要用實體像素（切到 per-monitor 模式再呼叫）。
                // 位置、大小真的不對才搬（以前每秒都重放一次；被蓋住時由背景的看守處理）
                IntPtr old = IntPtr.Zero;
                try { old = NativeMethods.SetThreadDpiAwarenessContext((IntPtr)(-4)); } catch { }
                try
                {
                    if (!NativeMethods.GetWindowRect(_hwnd, out var cur) || cur.Left != x || cur.Top != r.Top || cur.Right - cur.Left != wPx || cur.Bottom - cur.Top != r.Height)
                        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, x, r.Top, wPx, r.Height, NativeMethods.SWP_NOACTIVATE);
                }
                finally { if (old != IntPtr.Zero) try { NativeMethods.SetThreadDpiAwarenessContext(old); } catch { } }
            }
            if (_logPlacement > 0 && r.Scale > 0) { _logPlacement--; Log.Write($"TaskbarStrip: x={x} y={r.Top} w={wPx} h={r.Height} {r.Why}"); }
            _debugState = () => $"shown x={x} y={r.Top} w={wPx} h={r.Height} region={r.Left}-{r.Right} items={_row.Children.Count}/{items.Count}[{string.Join(",", items.Select(i => i.id))}] want=[{string.Join(",", _w.Settings.TaskbarItems ?? new List<string>())}] {r.Why}";
        }

        private double _wantDip, _askW = -1, _askH = -1;

        private double DpiScale()
        {
            try { return VisualTreeHelper.GetDpi(this).DpiScaleX; } catch { return 1; }
        }

        // ================================================================
        //  內容
        // ================================================================

        private sealed class Item
        {
            public string id, glyph, text, tip, tab;
            public Brush glyphColor;
            public Action click;
            public bool shrinkable;   // 放不下時可以縮短（歌名、行程名稱）
            public List<string> alts;  // 輪播的所有文字：寬度固定成最長的那個，換的時候旁邊的不會跳來跳去
            public Item fallback;      // 放不下時改用這個（「全部」放不下 → 輪播）
            public Action glyphClick;  // 點圖示做的事（歌：播放／暫停）
            public string extraGlyph;  // 後面多一個小按鈕（歌：下一首）
            public Action extraClick;
            public bool stacked;       // 上下兩行（網速、CPU：比較窄）
            public string template;    // 量寬度用的樣板：數字一直變（網速、CPU…）時寬度固定，旁邊的不會跳
            public ImageSource art;    // 歌：專輯封面
            public string line2;       // 歌：第二行（目前那句歌詞，沒有就是歌手）
            public Func<double> progress;  // 歌：播放進度 0~1（每秒更新，不用重排）
            public Action prevClick;   // 歌：上一首
            public List<DeviceBattery> batteries;   // 兩個以上的裝置：上下並排（一欄兩個）
        }

        private List<Item> BuildItems()
        {
            var list = new List<Item>();
            var s = _w.Settings;
            var wanted = s.TaskbarItems ?? new List<string>();
            foreach (var id in wanted)
            {
                var it = MakeItem(id);
                if (it == null) continue;
                it.template ??= WidthTemplate(it);
                if (it.fallback != null) it.fallback.template ??= WidthTemplate(it.fallback);
                list.Add(it);
            }
            return list;
        }

        private Item MakeItem(string id)
        {
            var now = DateTime.Now;
            Brush accent = DarkUi.AccentText;
            switch (id)
            {
                case "timer":
                {
                    string t = _w.FocusStatus ?? _w.TimerText;
                    if (string.IsNullOrEmpty(t)) return null;
                    return new Item { id = id, glyph = "", text = t, glyphColor = accent, tab = "calendar", tip = "計時／專注" };
                }
                case "media":
                {
                    var m = _w.CurrentMedia;
                    if (m == null || string.IsNullOrWhiteSpace(m.Title)) return null;
                    var st = _w.Settings;
                    string lyric = st.TaskbarMediaLyric ? _w.CurrentLyricLine : null;
                    bool twoLines = lyric != null || (st.TaskbarMediaArt && !string.IsNullOrWhiteSpace(m.Artist));
                    string t = twoLines ? m.Title : m.Title + (string.IsNullOrWhiteSpace(m.Artist) ? "" : " · " + m.Artist);
                    return new Item
                    {
                        id = id, glyph = m.IsPlaying ? "\uE769" : "\uE768", text = t, shrinkable = true, glyphColor = accent,
                        tip = $"{m.Title}\n{m.Artist}\n點圖示：播放／暫停；點歌名：打開音樂；⏮ ⏭：上一首、下一首", tab = "media",
                        glyphClick = () => _w.MediaPlayPause(), extraGlyph = "\uE893", extraClick = () => _w.MediaNext(),
                        prevClick = () => _w.MediaPrev(),
                        art = st.TaskbarMediaArt ? m.Art : null,
                        line2 = twoLines ? (lyric ?? m.Artist) : null,
                        progress = st.TaskbarMediaProgress && m.Duration.TotalSeconds > 1 ? () =>
                        {
                            var cm = _w.CurrentMedia;
                            return cm == null || cm.Duration.TotalSeconds <= 1 ? 0 : Math.Clamp(cm.LivePosition.TotalSeconds / cm.Duration.TotalSeconds, 0, 1);
                        } : null
                    };
                }
                case "next":
                {
                    var next = NextThing(now);
                    if (next == null) return null;
                    return new Item { id = id, glyph = "", text = next.Value.text, shrinkable = true, tab = "calendar", tip = next.Value.tip };
                }
                case "quota":
                    return QuotaItem(accent);
                case "weather":
                {
                    var f = _w.CurrentForecast;
                    if (f == null) return null;
                    return new Item
                    {
                        id = id, glyph = null, text = $"{WeatherService.Glyph(f.Code, f.IsDay)} {f.Temp:0}°", tab = "weather",
                        tip = $"{_w.CityName} {WeatherService.Describe(f.Code)} {f.Temp:0}°"
                    };
                }
                case "cpu":
                {
                    var st = _w.Stats;
                    if (st == null) return null;
                    if (_w.Settings.TaskbarStacked)
                        return new Item { id = id, glyph = "", text = $"CPU {st.CpuPercent:0}%\nRAM {st.RamPercent:0}%", stacked = true, template = "CPU 888%", tab = "stats", tip = $"CPU {st.CpuPercent:0}%\n記憶體 {st.RamPercent:0}%（{st.RamUsedGb:0.0}/{st.RamTotalGb:0} GB）" };
                    return new Item { id = id, glyph = "", text = $"{st.CpuPercent:0}% · {st.RamPercent:0}%", tab = "stats", tip = $"CPU {st.CpuPercent:0}%\n記憶體 {st.RamPercent:0}%（{st.RamUsedGb:0.0}/{st.RamTotalGb:0} GB）" };
                }
                case "net":
                {
                    var st = _w.Stats;
                    if (st == null) return null;
                    if (_w.Settings.TaskbarStacked)
                        return new Item { id = id, glyph = null, text = $"↑ {Speed(st.UpBytesPerSec)}\n↓ {Speed(st.DownBytesPerSec)}", stacked = true, template = "↓ 888.8M", tab = "stats", tip = $"上傳 {Speed(st.UpBytesPerSec)}/s\n下載 {Speed(st.DownBytesPerSec)}/s" };
                    return new Item { id = id, glyph = "", text = $"↓{Speed(st.DownBytesPerSec)} ↑{Speed(st.UpBytesPerSec)}", tab = "stats", tip = "網路速度" };
                }
                case "battery":
                {
                    var devs = _w.DeviceBatteries?.Where(d => d.Percent >= 0).ToList();
                    var b = devs?.OrderBy(d => d.Percent).FirstOrDefault();
                    if (b == null) return null;
                    Item Lowest() => new Item
                    {
                        id = id, glyph = "", text = $"{b.Percent}%", tip = string.Join("\n", devs.Select(d => $"{d.Name}  {d.Percent}%" + (d.Full ? "　已充飽" : d.Charging ? "　充電中" : "") + (d.Stale ? "　（剛才的電量）" : ""))),
                        glyphColor = b.Percent <= 20 ? new SolidColorBrush(Color.FromRgb(0xD6, 0x3B, 0x30)) : accent
                    };
                    var one = Lowest();
                    if (devs.Count < 2) return one;
                    // 兩個以上：全部列出來；真的放不下才只顯示電量最低的那個
                    one.batteries = devs;
                    one.fallback = Lowest();
                    return one;
                }
                case "energy":
                {
                    var en = _w.Energy;
                    if (en == null || !en.HasSample) return null;
                    return new Item { id = id, glyph = "", text = $"{en.TotalW:0} W", tab = "energy", tip = $"現在約 {en.TotalW:0} W，今天 {en.KwhOn(now.Date):0.00} 度" };
                }
                case "chat":
                    return new Item { id = id, glyph = "", text = "", tip = "對話", click = () => ((App)Application.Current).OpenAssistant() };
                // 動態島上排分頁的捷徑（只有圖示）：工作列模式也能到每一頁
                case "home": return new Item { id = id, glyph = "\uE80F", text = "", tab = "home", tip = "首頁小工具" };
                case "calendar": return new Item { id = id, glyph = "", text = "", tab = "calendar", tip = "日曆與提醒" };
                case "music": return new Item { id = id, glyph = "", text = "", tab = "media", tip = "音樂" };
                case "clip": return new Item { id = id, glyph = "", text = "", tab = "clip", tip = "剪貼簿" };
                case "shelf": return new Item { id = id, glyph = "", text = "", tab = "shelf", tip = "檔案暫存架（也可以把檔案拖到工作列這一條上轉格式）" };
                case "quick": return new Item { id = id, glyph = "", text = "", tab = "quick", tip = "快速設定（音量、亮度、一鍵加速…）" };
                case "settings": return new Item { id = id, glyph = "", text = "", tip = "IslandBar 設定", click = () => ((App)Application.Current).OpenSettings("appearance", "工作列") };
            }
            return null;
        }

        /// <summary>
        /// 寬度樣板：用最寬的情況量（數字都換成 8、位數取最多），
        /// 這樣網速從 0B 變 12.3M、CPU 從 5% 變 100% 時，整條的長度都不會變。
        /// </summary>
        private static string WidthTemplate(Item it)
        {
            if (string.IsNullOrEmpty(it.text)) return null;
            switch (it.id)
            {
                case "net": return "↓888.8M ↑888.8M";
                case "cpu": return "888% · 888%";
                case "energy": return "8888 W";
                case "battery": return "888%";
            }
            // 其他（計時、行程倒數、額度、天氣）：每一串數字至少當 2 位、換成 8
            return Digits8(it.text);
        }

        private int _quotaTick;

        /// <summary>
        /// AI 額度：輪播（每 4 秒換下一個）／全部（每家取最高的那個數字）／只顯示用最多的。
        /// 「全部」放不下時自動改成輪播。
        /// </summary>
        private Item QuotaItem(Brush accent)
        {
            var list = _w.QuotaItems?.Where(x => x.Percent.HasValue).ToList() ?? new List<QuotaItem>();
            if (list.Count == 0) return null;
            string tip = string.Join("\n", list.Take(12).Select(x => $"{x.Label}  {x.Percent:0}%" + (string.IsNullOrEmpty(x.ResetIn) ? "" : $"（{x.ResetIn}後重置）")));
            Brush Tint(double? p) => p >= 90 ? new SolidColorBrush(Color.FromRgb(0xE0, 0x6C, 0x1F)) : accent;
            string mode = _w.Settings.TaskbarQuotaMode ?? "rotate";

            Item Rotate()
            {
                int i = (_quotaTick / 4) % list.Count;
                var q = list[i];
                return new Item
                {
                    id = "quota", glyph = "\uE9D9", text = $"{ShortLabel(q.Label)} {q.Percent:0}%", tab = "quota", glyphColor = Tint(q.Percent), tip = tip, shrinkable = true,
                    alts = list.Select(x => $"{ShortLabel(x.Label)} {x.Percent:0}%").ToList()
                };
            }
            if (mode == "top")
            {
                var q = list.OrderByDescending(x => x.Percent).First();
                return new Item { id = "quota", glyph = "\uE9D9", text = $"{ShortLabel(q.Label)} {q.Percent:0}%", tab = "quota", glyphColor = Tint(q.Percent), tip = tip };
            }
            if (mode == "all")
            {
                var parts = list.GroupBy(x => string.IsNullOrEmpty(x.Group) ? x.Label : x.Group)
                                .Select(g => (name: GroupName(g.Key), p: g.Max(x => x.Percent ?? 0)))
                                .ToList();
                return new Item
                {
                    id = "quota", glyph = "\uE9D9", text = string.Join(" · ", parts.Select(x => $"{x.name} {x.p:0}%")), tab = "quota",
                    glyphColor = Tint(parts.Max(x => x.p)), tip = tip, fallback = Rotate()
                };
            }
            return Rotate();
        }

        private static string GroupName(string g) => (g ?? "").ToLowerInvariant() switch
        {
            "claude" => "Claude",
            "codex" => "Codex",
            "antigravity" => "AG",
            "gemini" => "Gemini",
            _ => ShortLabel(g)
        };

        private static string ShortLabel(string s)
        {
            s = (s ?? "").Trim();
            return s.Length > 14 ? s.Substring(0, 14) + "…" : s;
        }

        private static string Speed(double bps)
        {
            if (bps >= 1024 * 1024) return $"{bps / 1024 / 1024:0.0}M";
            if (bps >= 1024) return $"{bps / 1024:0}K";
            return $"{bps:0}B";
        }

        /// <summary>下一個行程或提醒（今天、還沒開始的）</summary>
        private (string text, string tip)? NextThing(DateTime now)
        {
            var cands = new List<(DateTime t, string name)>();
            foreach (var e in _w.CalendarEvents ?? Array.Empty<CalEvent>())
                if (!e.AllDay && e.Start > now && e.Start.Date == now.Date) cands.Add((e.Start, e.Summary));
            foreach (var r in _w.Assistant?.Reminders ?? new List<Reminder>())
                if (r.Due > now && r.Due.Date == now.Date) cands.Add((r.Due, r.IsTimer ? "計時" : r.Text));
            foreach (var b in PlannerStore.Instance.BlocksOn(now)) if (b.Start > now) cands.Add((b.Start, b.Title));
            if (cands.Count == 0) return null;
            var n = cands.OrderBy(c => c.t).First();
            var left = n.t - now;
            string when = left.TotalMinutes < 60 ? $"{Math.Ceiling(left.TotalMinutes):0} 分後" : n.t.ToString("HH:mm");
            return ($"{when} {n.name}", $"{n.t:HH:mm} {n.name}");
        }

        /// <summary>每一項的最寬（DIP，整項含圖示）；0＝不限。設定裡可以調，沒設就用預設（歌名、行程比較長，預設收窄一點）</summary>
        public static int DefaultItemWidth(string id) => id switch { "media" => 240, "next" => 160, _ => 0 };

        private double ItemCap(Item it)
        {
            var d = _w.Settings.TaskbarItemWidths;
            int v = d != null && d.TryGetValue(it.id, out int x) ? x : DefaultItemWidth(it.id);
            return v <= 0 ? double.PositiveInfinity : v;
        }

        /// <summary>
        /// 自動分配：
        /// 1. 照順序，每一項先只拿「最少需要的寬度」（數字類拿完整寬度；歌名、行程、輪播額度最少約 60px 的字），放得下的才放；
        /// 2. 剩下的空間再照順序分給可以變長的項目，每項不超過自己設定的最寬。
        /// 這樣一首很長的歌名不會把天氣、網速擠掉。
        /// </summary>
        private void Layout(List<Item> items, double maxDip, double heightDip)
        {
            _row.Children.Clear();
            _cells.Clear();
            double budget = maxDip - 4;
            var plans = new List<(Item it, double chrome, double minW, double fullW)>();
            double used = 0;
            // 誰先拿位置照優先順序，畫出來的位置照清單順序（拖曳只換位置，不會把別的擠掉）
            var order = new List<int>();
            foreach (var orig in TaskbarOrder.ByPriority(items, i => i.id, _w.Settings.TaskbarPriority))
            {
                var it = orig;
                var p = Plan(it);
                if (used + p.minW > budget && it.fallback != null) { it = it.fallback; p = Plan(it); }
                if (used + p.minW > budget) continue;   // 放不下就跳過，後面短的還有機會
                plans.Add((it, p.chrome, p.minW, p.fullW));
                order.Add(items.IndexOf(orig));
                used += p.minW;
            }
            double extra = budget - used;
            var widths = new double[plans.Count];
            for (int i = 0; i < plans.Count; i++)
            {
                var pl = plans[i];
                double w = pl.minW;
                if (pl.fullW > pl.minW && extra > 0)
                {
                    double give = Math.Min(pl.fullW - pl.minW, extra);
                    w += give;
                    extra -= give;
                }
                widths[i] = w;
            }
            foreach (int i in Enumerable.Range(0, plans.Count).OrderBy(i => order[i]))
            {
                var pl = plans[i];
                double w = widths[i];
                double? textMax = w < pl.fullW - 0.5 || pl.it.shrinkable ? Math.Max(20, w - pl.chrome) : (double?)null;
                var cell = new Cell { wanted = pl.it.id };
                _row.Children.Add(MakeElement(pl.it, textMax, out _, cell));
                _cells.Add(cell);
            }
        }

        /// <summary>畫在條上的一項：之後只改字、改顏色時直接找得到要改的那幾個元件</summary>
        private sealed class Cell
        {
            public string wanted;       // 項目 id
            public TextBlock glyph, text;
            public Border box;
            public Item item;
        }

        private readonly List<Cell> _cells = new List<Cell>();

        /// <summary>
        /// 會影響排版的東西。寬度固定的項目（有樣板的數字、輪播）只看樣板，不看現在的字；
        /// 歌名、行程這種長度會變的才看字本身。
        /// </summary>
        private static string LayoutSignature(List<Item> items)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var i in items)
            {
                sb.Append(i.id).Append(':').Append(i.glyph != null ? 1 : 0).Append(i.stacked ? 1 : 0).Append(i.progress != null ? 1 : 0).Append(string.IsNullOrEmpty(i.text) ? 0 : 1);
                if (i.alts != null && i.alts.Count > 1) foreach (var a in i.alts) sb.Append(',').Append(Digits8(a));
                else if (i.shrinkable) sb.Append(i.text);
                else sb.Append(i.template);
                sb.Append('/').Append(i.line2).Append('/').Append(i.art != null ? i.art.GetHashCode() : 0);
                if (i.batteries != null) foreach (var d in i.batteries) sb.Append('[').Append(d.Id).Append(d.Percent).Append(d.Charging ? 'c' : '-').Append(d.Full ? 'f' : '-').Append(d.Stale ? 's' : '-');
                if (i.fallback != null) { sb.Append('>'); if (i.fallback.alts != null) foreach (var a in i.fallback.alts) sb.Append(Digits8(a)); }
                sb.Append('|');
            }
            return sb.ToString();
        }

        /// <summary>數字都換成 8、至少當兩位：數字怎麼變，量出來的寬度都一樣</summary>
        private static string Digits8(string a) => System.Text.RegularExpressions.Regex.Replace(a ?? "", @"\d+", m => new string('8', Math.Max(2, m.Length)));

        /// <summary>排版沒變：只把不一樣的字、圖示、顏色換掉</summary>
        private void UpdateTexts(List<Item> items)
        {
            foreach (var c in _cells)
            {
                var it = items.FirstOrDefault(i => i.id == c.wanted);
                if (it == null) continue;
                // 放不下而改用輪播的那一項：畫的是 fallback
                if (c.item != null && it.fallback != null && c.item.alts != null && it.alts == null) it = it.fallback;
                if (c.text != null && !IsRichMedia(it) && c.text.Text != it.text) c.text.Text = it.text;
                if (c.glyph != null)
                {
                    if (it.glyph != null && c.glyph.Text != it.glyph) c.glyph.Text = it.glyph;
                    var want = it.glyphColor ?? _dim;
                    if (!SameBrush(c.glyph.Foreground, want)) c.glyph.Foreground = want;
                }
                if (c.box != null && !Equals(c.box.ToolTip, it.tip)) c.box.ToolTip = it.tip;
            }
        }

        private static bool SameBrush(Brush a, Brush b) =>
            ReferenceEquals(a, b) || a is SolidColorBrush x && b is SolidColorBrush y && x.Color == y.Color && x.Opacity == y.Opacity;

        /// <summary>一項的「外框寬（圖示＋留白）、最少寬、想要的寬（不超過設定的最寬）」</summary>
        private (double chrome, double minW, double fullW) Plan(Item it)
        {
            var el = MakeElement(it, null, out var tb);
            el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double nat = el.DesiredSize.Width;
            double textW = tb?.DesiredSize.Width ?? 0;
            double chrome = nat - textW;
            double full = it.shrinkable ? Math.Min(nat, Math.Max(chrome + 40, ItemCap(it))) : nat;
            double min = it.shrinkable ? Math.Min(full, chrome + 60) : full;
            return (chrome, min, full);
        }


        /// <summary>自動測試：現在畫出來的項目（由左到右）、第 i 個的中心在螢幕哪裡（實體像素）</summary>
        internal List<string> DebugIds => _cells.Select(c => c.wanted).ToList();
        internal string DebugDragCancel { get => _drag.LastCancel; set => _drag.LastCancel = value; }
        internal double DebugWidth(int i) => LayoutInformation.GetLayoutSlot(_cells[i].box).Width * VisualTreeHelper.GetDpi(this).DpiScaleX;
        internal Point DebugCenter(int i) => _cells[i].box.PointToScreen(new Point(_cells[i].box.ActualWidth / 2, _cells[i].box.ActualHeight / 2));

        /// <summary>自動測試：用假的項目（很長的歌名、行程、輪播額度、天氣、網速、對話鈕）排排看，回報每一項多寬</summary>
        public string DebugLayout(double maxDip)
        {
            var items = new List<Item>
            {
                new Item { id = "media", glyph = "\uE768", text = "埃及人為何要給牛肉裹上一層泥巴？· 奧路菲 OrpheusTV 很長很長的頻道名稱", shrinkable = true },
                new Item { id = "next", glyph = "\uE787", text = "08:00 瑋(早)", shrinkable = true },
                new Item { id = "quota", glyph = "\uE9D9", text = "Claude 週 65%", shrinkable = true, alts = new List<string> { "Claude 週 65%", "Claude 5小時 45%", "Codex 週 37%" } },
                new Item { id = "weather", text = "☂ 22°" },
                new Item { id = "net", text = "↑ 23K\n↓ 57K", stacked = true, template = "↓ 888.8M" },
                new Item { id = "chat", glyph = "\uE8BD", text = "" },
            };
            foreach (var it in items) it.template ??= WidthTemplate(it);
            Layout(items, maxDip, 40);
            var sb = new System.Text.StringBuilder($"max={maxDip}: ");
            double total = 0;
            foreach (FrameworkElement el in _row.Children)
            {
                el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                total += el.DesiredSize.Width;
                string text = ((el as Border)?.Child as StackPanel)?.Children.OfType<TextBlock>().LastOrDefault()?.Text ?? "";
                sb.Append($"[{(text.Length > 8 ? text.Substring(0, 8) + "…" : text)} {el.DesiredSize.Width:0}] ");
            }
            sb.Append($"total={total:0}");
            _lastSig = "";
            return sb.ToString();
        }

        private static bool IsRichMedia(Item it) => it.id == "media" && (it.art != null || it.line2 != null || it.progress != null);

        private ScaleTransform _progressScale;
        private Func<double> _progressFn;

        /// <summary>
        /// 正在播放（完整版）：[封面] [歌名／歌詞或歌手／進度條] [⏮ ⏯ ⏭]。
        /// 進度條每秒更新，不用整條重排。
        /// </summary>
        private void BuildMediaContent(Item it, StackPanel sp, double? maxWidth, out TextBlock textBlock, Cell cell)
        {
            if (it.art != null)
            {
                var art = new Border
                {
                    Width = 26, Height = 26, CornerRadius = new CornerRadius(5), ClipToBounds = true, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
                    Background = new ImageBrush(it.art) { Stretch = Stretch.UniformToFill }
                };
                sp.Children.Add(art);
            }
            var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var weight = _w.Settings.IslandFontWeight >= 1 ? FontWeights.SemiBold : FontWeights.Medium;
            var title = new TextBlock { Text = it.text, FontSize = it.line2 != null ? 11.5 : 12.5, Foreground = _fg, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = weight };
            col.Children.Add(title);
            TextBlock second = null;
            if (it.line2 != null)
            {
                second = new TextBlock { Text = it.line2, FontSize = 10, Foreground = _dim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 0) };
                col.Children.Add(second);
            }
            title.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double natural = title.DesiredSize.Width;
            if (second != null) { second.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); natural = Math.Max(natural, second.DesiredSize.Width); }
            // 給 Plan() 量寬度用：取兩行裡比較寬的那行
            textBlock = second != null && second.DesiredSize.Width > title.DesiredSize.Width ? second : title;
            if (maxWidth.HasValue) col.MaxWidth = Math.Max(20, maxWidth.Value);
            if (it.progress != null)
            {
                var track = new Grid { Height = 2, Margin = new Thickness(0, 3, 0, 0) };
                track.Children.Add(new Border { Background = _hover, CornerRadius = new CornerRadius(1) });
                var fill = new Border { Background = it.glyphColor ?? _fg, CornerRadius = new CornerRadius(1), RenderTransformOrigin = new Point(0, 0.5) };
                var sc = new ScaleTransform(it.progress(), 1);
                fill.RenderTransform = sc;
                track.Children.Add(fill);
                col.Children.Add(track);
                _progressScale = sc;
                _progressFn = it.progress;
            }
            sp.Children.Add(col);

            TextBlock Ctl(string glyph, string tip, Action click, double size)
            {
                var g = new TextBlock { Text = glyph, FontFamily = DarkUi.Icons, FontSize = size, Foreground = _dim, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, Padding = new Thickness(4, 4, 4, 4), ToolTip = tip, Cursor = Cursors.Hand };
                g.MouseEnter += (s, e) => g.Foreground = _fg;
                g.MouseLeave += (s, e) => g.Foreground = _dim;
                g.MouseLeftButtonUp += (s, e) => { e.Handled = true; click?.Invoke(); };
                return g;
            }
            var ctl = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, -4, 0), VerticalAlignment = VerticalAlignment.Center };
            ctl.Children.Add(Ctl("\uE892", "上一首", it.prevClick, 10.5));
            var play = Ctl(it.glyph, "播放／暫停", it.glyphClick, 12.5);
            if (cell != null) cell.glyph = play;
            play.Foreground = it.glyphColor ?? _fg;
            play.MouseLeave += (s, e) => play.Foreground = it.glyphColor ?? _fg;
            ctl.Children.Add(play);
            ctl.Children.Add(Ctl("\uE893", "下一首", it.extraClick, 10.5));
            sp.Children.Add(ctl);
        }

        /// <summary>
        /// 裝置電量（兩個以上）：上下並排，一欄放兩個，再多就往右加一欄；最後一欄只有一個時放中間。
        /// 每個都是 [裝置圖示] [同類型有兩個時的小標籤] [電量] [充電中的閃電]。
        /// </summary>
        private void BuildBatteryContent(List<DeviceBattery> devices, StackPanel sp)
        {
            var captions = MainWindow.BatteryCaptions(devices);
            var low = new SolidColorBrush(_lightTaskbar ? Color.FromRgb(0xC4, 0x2B, 0x1C) : Color.FromRgb(0xFF, 0x7B, 0x72));
            var weight = _w.Settings.IslandFontWeight >= 1 ? FontWeights.SemiBold : FontWeights.Medium;
            for (int c = 0; c * 2 < devices.Count; c++)
            {
                var g = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(c == 0 ? 0 : 10, 0, 0, 0) };
                for (int k = 0; k < 4; k++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
                var pair = devices.Skip(c * 2).Take(2).ToList();
                for (int r = 0; r < pair.Count; r++)
                {
                    var d = pair[r];
                    var ink = d.Percent <= 20 && !d.Charging ? low : _fg;
                    void Put(string text, int col, double size, Brush color, bool icon, Thickness margin)
                    {
                        var t = new TextBlock { Text = text, FontSize = size, Foreground = color, VerticalAlignment = VerticalAlignment.Center, Margin = margin, Opacity = d.Stale ? 0.55 : 1, FontWeight = icon ? FontWeights.Normal : weight };
                        if (icon) { t.FontFamily = DarkUi.Icons; t.HorizontalAlignment = HorizontalAlignment.Center; }
                        else if (col == 2) t.HorizontalAlignment = HorizontalAlignment.Right;   // 82% 和 100% 個位數對齊
                        Grid.SetColumn(t, col);
                        Grid.SetRow(t, r);
                        if (pair.Count == 1) Grid.SetRowSpan(t, 2);
                        g.Children.Add(t);
                    }
                    Put(MainWindow.KindGlyph(d.Kind), 0, 11, ink == low ? low : _dim, true, new Thickness(0, 0, 5, 0));
                    if (captions.TryGetValue(d.Id, out var cap) && !string.IsNullOrEmpty(cap)) Put(cap, 1, 9, _dim, false, new Thickness(0, 0, 4, 0));
                    Put($"{d.Percent}%", 2, 10.5, ink, false, new Thickness(0));
                    if (d.Charging || d.Full) Put(d.Full ? "\uE73E" : "\uE945", 3, 8, _dim, true, new Thickness(3, 0, 0, 0));
                }
                sp.Children.Add(g);
            }
        }

        private FrameworkElement MakeElement(Item it, double? maxWidth, out TextBlock textBlock, Cell cell = null)
        {
            textBlock = null;
            if (cell != null) cell.item = it;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (IsRichMedia(it)) BuildMediaContent(it, sp, maxWidth, out textBlock, cell);
            else if (it.batteries != null) BuildBatteryContent(it.batteries, sp);
            else
            {
                if (it.glyph != null)
                {
                    var g = new TextBlock { Text = it.glyph, FontFamily = DarkUi.Icons, FontSize = 13, Foreground = it.glyphColor ?? _dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, string.IsNullOrEmpty(it.text) ? 0 : 6, 0), Background = Brushes.Transparent };
                    if (it.glyphClick != null) g.MouseLeftButtonUp += (s, e) => { e.Handled = true; it.glyphClick(); };
                    sp.Children.Add(g);
                    if (cell != null) cell.glyph = g;
                }
                if (!string.IsNullOrEmpty(it.text))
                {
                    var tb = new TextBlock
                    {
                        Text = it.text, FontSize = it.stacked ? 10.5 : 12.5, Foreground = _fg, VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = _w.Settings.IslandFontWeight >= 1 ? FontWeights.Medium : FontWeights.Normal
                    };
                    if (it.stacked)
                    {
                        // 上下兩行：行距縮緊，兩行剛好塞進工作列的高度
                        tb.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                        tb.LineHeight = 13;
                        tb.TextTrimming = TextTrimming.None;
                    }
                    textBlock = tb;
                    if (cell != null) cell.text = tb;
                    if (maxWidth.HasValue) tb.MaxWidth = Math.Max(20, maxWidth.Value);
                    var samples = new List<string>();
                    if (it.alts != null && it.alts.Count > 1) samples.AddRange(it.alts.Select(Digits8));
                    if (!string.IsNullOrEmpty(it.template)) samples.Add(it.template);
                    if (samples.Count > 0)
                    {
                        // 寬度固定成最寬的情況（輪播的每一項、數字變大時）
                        double widest = 0;
                        foreach (var a in samples)
                        {
                            var probe = new TextBlock { Text = a, FontSize = tb.FontSize, FontWeight = tb.FontWeight, FontFamily = FontFamily };
                            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                            widest = Math.Max(widest, probe.DesiredSize.Width);
                        }
                        tb.Width = Math.Min(Math.Ceiling(widest) + 1, maxWidth ?? double.PositiveInfinity);
                    }
                    sp.Children.Add(tb);
                }
                if (it.extraGlyph != null)
                {
                    var x = new TextBlock { Text = it.extraGlyph, FontFamily = DarkUi.Icons, FontSize = 11, Foreground = _dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), Background = Brushes.Transparent, ToolTip = "下一首" };
                    if (it.extraClick != null) x.MouseLeftButtonUp += (s, e) => { e.Handled = true; it.extraClick(); };
                    sp.Children.Add(x);
                }
            }
            var b = new Border
            {
                Child = sp, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(1, 0, 1, 0), CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = it.tip, VerticalAlignment = VerticalAlignment.Center
            };
            if (cell != null) cell.box = b;
            b.MouseEnter += (s, e) => b.Background = _hover;
            b.MouseLeave += (s, e) => { if (!ReferenceEquals(_drag.Dragging, b)) b.Background = Brushes.Transparent; };
            b.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (it.click != null && it.tab == null) it.click();
                else
                {
                    // 對齊點的那一項（螢幕實體像素）
                    int? px = null;
                    try { px = (int)b.PointToScreen(new Point(0, 0)).X; } catch { }
                    _w.ExpandFromTaskbar(it.tab, px);
                }
            };
            return b;
        }

        // ================================================================
        //  量工作列（背景執行緒，用 UI Automation 找開始鈕、工作列圖示、系統匣）
        // ================================================================

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string name);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint dpiX, out uint dpiY);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);

        private static bool TaskbarHidden()
        {
            var tb = FindWindow("Shell_TrayWnd", null);
            if (tb == IntPtr.Zero || !NativeMethods.IsWindowVisible(tb)) return true;
            if (!NativeMethods.GetWindowRect(tb, out var r)) return true;
            var mon = NativeMethods.MonitorFromWindow(tb, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
            var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (!NativeMethods.GetMonitorInfo(mon, ref mi)) return false;
            // 自動隱藏時工作列會滑到螢幕外，只剩 1~2 px
            int visibleH = Math.Min(r.Bottom, mi.rcMonitor.Bottom) - Math.Max(r.Top, mi.rcMonitor.Top);
            return visibleH < 8;
        }

        /// <summary>算出可以放的範圍（實體像素）</summary>
        public static Region MeasureTaskbar(string slot, double customPos, bool cached = true)
        {
            IntPtr old = IntPtr.Zero;
            try { old = NativeMethods.SetThreadDpiAwarenessContext((IntPtr)(-4)); } catch { }
            try
            {
                var tb = FindWindow("Shell_TrayWnd", null);
                if (tb == IntPtr.Zero || !NativeMethods.GetWindowRect(tb, out var bar)) return null;
                int barW = bar.Right - bar.Left, barH = bar.Bottom - bar.Top;
                if (barW < barH * 2) return null;   // 直的工作列（放在左右兩側）不支援

                // 系統匣（右邊的時鐘、圖示）
                int trayLeft = bar.Right - Math.Min(360, barW / 4);
                var tray = FindWindowEx(tb, IntPtr.Zero, "TrayNotifyWnd", null);
                if (tray != IntPtr.Zero && NativeMethods.GetWindowRect(tray, out var tr) && tr.Right > tr.Left) trayLeft = tr.Left;

                // 工作列上的按鈕（開始、搜尋、釘選的程式…）與小工具（天氣）按鈕
                int iconsLeft = int.MaxValue, iconsRight = int.MinValue, widgetsRight = bar.Left;
                string how = "uia";
                try
                {
                    var root = AutomationElement.FromHandle(tb);
                    var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
                    AutomationElementCollection buttons;
                    if (cached)
                    {
                        // 位置和名稱一次帶回來、不留住每個按鈕的連線：省記憶體也快很多
                        var req = new CacheRequest { AutomationElementMode = AutomationElementMode.None, TreeScope = TreeScope.Element };
                        req.Add(AutomationElement.BoundingRectangleProperty);
                        req.Add(AutomationElement.AutomationIdProperty);
                        using (req.Activate()) buttons = root.FindAll(TreeScope.Descendants, cond);
                    }
                    else buttons = root.FindAll(TreeScope.Descendants, cond);
                    foreach (AutomationElement b in buttons)
                    {
                        System.Windows.Rect rc;
                        string aid;
                        try
                        {
                            var info = cached ? b.Cached : b.Current;
                            rc = info.BoundingRectangle; aid = info.AutomationId ?? "";
                        }
                        catch { continue; }
                        if (rc.IsEmpty || rc.Width < 4) continue;
                        if (rc.Left >= trayLeft - 2) continue;   // 系統匣裡的
                        if (aid == "WidgetsButton") { widgetsRight = Math.Max(widgetsRight, (int)rc.Right); continue; }
                        iconsLeft = Math.Min(iconsLeft, (int)rc.Left);
                        iconsRight = Math.Max(iconsRight, (int)rc.Right);
                    }
                }
                catch { how = "uia-failed"; }
                if (iconsLeft == int.MaxValue)
                {
                    // 讀不到：Windows 11 預設置中，假設圖示佔中間 40%
                    how = "guess";
                    iconsLeft = bar.Left + (int)(barW * 0.30);
                    iconsRight = bar.Right - (int)(barW * 0.30);
                }

                int pad = Math.Max(6, barH / 8);
                double scale = 1;
                try
                {
                    var mon = NativeMethods.MonitorFromWindow(tb, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
                    if (GetDpiForMonitor(mon, 0, out uint dx, out _) == 0 && dx > 0) scale = dx / 96.0;
                }
                catch { }
                var reg = new Region { Top = bar.Top, Bottom = bar.Bottom, Scale = scale };
                int leftSpaceL = widgetsRight + pad, leftSpaceR = iconsLeft - pad;
                int rightSpaceL = iconsRight + pad, rightSpaceR = trayLeft - pad;
                bool leftOk = leftSpaceR - leftSpaceL >= 80, rightOk = rightSpaceR - rightSpaceL >= 80;
                if ((slot == "right" && (rightOk || !leftOk)) || (slot == "left" && !leftOk && rightOk))
                {
                    reg.Left = rightSpaceL; reg.Right = rightSpaceR;
                    if (slot == "left") how += "（左邊沒空間，改放右邊）";
                }
                else if (slot == "right")
                {
                    reg.Left = leftSpaceL; reg.Right = leftSpaceR;
                    how += "（系統匣旁沒空間，改放左邊）";
                }
                else if (slot == "custom")
                {
                    // 自訂：滑桿決定從哪裡開始（0＝最左、1＝系統匣旁），但不會蓋到圖示
                    int x = bar.Left + (int)(barW * Math.Clamp(customPos, 0, 1));
                    if (x < iconsLeft) { reg.Left = Math.Max(leftSpaceL, x); reg.Right = leftSpaceR; }
                    else { reg.Left = Math.Max(rightSpaceL, Math.Min(x, rightSpaceR - 80)); reg.Right = rightSpaceR; }
                }
                else { reg.Left = leftSpaceL; reg.Right = leftSpaceR; }
                reg.Why = $"{how} dpi={scale * 96:0} bar={bar.Left}-{bar.Right} icons={iconsLeft}-{iconsRight} tray={trayLeft} widgets={widgetsRight}";
                return reg.Width >= 60 ? reg : null;
            }
            finally { if (old != IntPtr.Zero) try { NativeMethods.SetThreadDpiAwarenessContext(old); } catch { } }
        }
    }
}

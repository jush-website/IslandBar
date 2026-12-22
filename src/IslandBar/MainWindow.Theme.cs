using System.Windows;
using System.Windows.Media;

namespace IslandBar
{
    /// <summary>
    /// 動態島跟著主視窗風格：底色、文字（「墨水」）、強調色。
    /// XAML 裡的顏色都是 DynamicResource（Ink14、Secondary、TileBg…），這裡換掉資源就整個變；
    /// 程式裡畫的東西用 Ink()／InkC()，換風格後 ApplySettings 會重畫。
    /// </summary>
    public partial class MainWindow
    {
        private static readonly Color DefaultIslandBg = Color.FromRgb(0x0D, 0x0D, 0x0F);
        private Color _ink = Colors.White;
        private Color _islandBg = DefaultIslandBg, _islandTile = DefaultIslandBg;   // 底色、底色上面的方塊
        private Color _onAccent = Color.FromRgb(0x0B, 0x1F, 0x1C);

        private static readonly byte[] InkAlphas = { 0x14, 0x1F, 0x22, 0x24, 0x26, 0x2A, 0x38, 0x40, 0x80, 0xA6, 0xE6, 0xEB, 0xFF };

        /// <summary>文字／線條顏色（深色＝白、淺色風格＝深色），a＝透明度</summary>
        private Brush Ink(byte a = 0xFF) => Frz(InkC(a));
        private Color InkC(byte a) => Color.FromArgb(BoostAlpha(a), _ink.R, _ink.G, _ink.B);
        /// <summary>強調色底上的字</summary>
        private Brush OnAccentInk => Frz(_onAccent);

        /// <summary>
        /// 額度、天氣、倒數這些有顏色的字和圖示：原本的顏色是配深色底挑的，淺色底上黃字、淺藍字幾乎看不到。
        /// 在動態島現在的底色上不夠清楚就自動調深（或調亮），色相不變；深色底上通常不用動。
        /// </summary>
        private Color Clear(Color c, double ratio = UiTheme.TextContrast) => UiTheme.Readable(c, ratio, _islandBg, _islandTile);
        private SolidColorBrush ClearBrush(string hex, double ratio = UiTheme.TextContrast) => Frz(Clear((Color)ColorConverter.ConvertFromString(hex), ratio));
        /// <summary>額度的顏色（沒有資料＝灰）</summary>
        private Color Level(double? percent, double ratio) => percent == null ? InkC(0x66) : Clear(LevelColor(percent), ratio);
        /// <summary>圖示、小圓點不用像字那麼深，看得出來就好</summary>
        private const double IconContrast = 2.2, DotContrast = 3;

        private static SolidColorBrush Frz(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        /// <summary>動態島目前是不是淺色（給要自己挑顏色的地方用）</summary>
        public bool IslandIsLight => Lum(_islandBg) > 0.55;

        /// <summary>預設字型（中文字會落到微軟正黑體）</summary>
        public const string DefaultIslandFont = "Segoe UI Variable Text, Segoe UI, Microsoft JhengHei UI";

        private string _islandPaletteKey = "";

        private void ApplyIslandTheme()
        {
            var st = _settings;
            Color accent;
            if (st?.IslandFollowTheme == true)
            {
                var p = UiTheme.Current;
                _ink = Color.FromRgb(p.Fg.R, p.Fg.G, p.Fg.B);
                _islandBg = Color.FromRgb(p.Bg.R, p.Bg.G, p.Bg.B);
            }
            else
            {
                _ink = Colors.White;
                _islandBg = DefaultIslandBg;
            }
            // 自訂底色：文字自動選深色或白色
            bool customBg = ColorPicker.TryParse(st?.IslandBgColor, out var bg);
            if (customBg)
            {
                _islandBg = bg;
                _ink = Lum(bg) > 0.55 ? Color.FromRgb(0x1D, 0x1D, 0x1F) : Colors.White;
            }
            // 底色調得很透明時，字其實是疊在桌布上，那個顏色一定是使用者看著挑的，不要動它
            if (ColorPicker.TryParse(st?.IslandTextColor, out var tc)) _ink = st.BackgroundOpacity >= 0.7 ? UiTheme.CustomInk(tc, _islandBg) : tc;

            // 強調色：看動態島的底是深是淺選對應的版本（淺底用深一點的，字才看得清楚）
            bool lightBg = Lum(_islandBg) > 0.55;
            string accId = st?.IslandFollowTheme == true ? (st.HubAccent ?? "teal") : "teal";
            var acc = System.Array.Find(UiTheme.Accents, a => a.id == accId);
            if (acc.id == null) acc = UiTheme.Accents[0];
            accent = lightBg ? acc.light : acc.dark;
            if (lightBg && Contrast >= 1) accent = UiTheme.Mix(accent, Colors.Black, Contrast >= 2 ? 0.28 : 0.15);
            _onAccent = Lum(accent) > 0.55 ? Color.FromRgb(0x0B, 0x1F, 0x1C) : Colors.White;

            foreach (var a in InkAlphas) Resources["Ink" + a.ToString("X2")] = Ink(a);
            Resources["Secondary"] = Ink(0xA6);
            Resources["Tertiary"] = Ink(0x66);
            Resources["TileBg"] = Ink(0x14);
            Resources["TrackBg"] = Ink(0x26);
            Resources["Accent"] = Frz(accent);
            Resources["InkInverse"] = Frz(_islandBg);
            _islandTile = UiTheme.Over(InkC(0x14), _islandBg);
            Resources["TimerText"] = ClearBrush("#FFB454");   // 倒數
            Resources["EventText"] = ClearBrush("#7AB8FF");   // 下一個行程
            Resources["PairText"] = ClearBrush("#FF9F0A");    // PAIR 正在跑
            Resources["EnergyInk"] = ClearBrush("#FFD45A", DotContrast);
            Resources["OnAccentInk"] = OnAccentInk;

            // 字型、粗細
            string font = string.IsNullOrWhiteSpace(st?.IslandFont) ? DefaultIslandFont : st.IslandFont + ", Microsoft JhengHei UI, Segoe UI";
            try { FontFamily = new FontFamily(font); } catch { FontFamily = new FontFamily(DefaultIslandFont); }
            FontWeight = (st?.IslandFontWeight ?? 0) switch { 1 => FontWeights.Medium, 2 => FontWeights.SemiBold, _ => FontWeights.Normal };

            ApplyBackground();

            // 顏色變了：有快取（內容沒變就不重畫）的地方要強制重畫
            string key = $"{_ink}|{_islandBg}|{accent}|{Contrast}";
            if (key != _islandPaletteKey)
            {
                _islandPaletteKey = key;
                _stripSignature = null;
                _compactStatusSig = "";
                _mixerSig = "";
                // 程式畫的面板（日曆、接下來、檔案暫存架）只在內容變時重畫，換顏色要手動重畫一次
                if (IsLoaded)
                {
                    try { BuildCalendar(); } catch (System.Exception ex) { Log.Error("Island theme calendar", ex); }
                    try { BuildUpcoming(); } catch (System.Exception ex) { Log.Error("Island theme upcoming", ex); }
                    try { UpdateDarkModeTile(); } catch { }
                    try { BuildShelfList(); } catch (System.Exception ex) { Log.Error("Island theme shelf", ex); }
                    try { if (PageHome != null && PageHome.Children.Count > 0) BuildHome(); } catch (System.Exception ex) { Log.Error("Island theme home", ex); }
                    try { if (_forecast != null) PaintForecast(_forecast); } catch (System.Exception ex) { Log.Error("Island theme weather", ex); }
                }
            }
        }

        /// <summary>文字對比 0~2</summary>
        private int Contrast => System.Math.Clamp(_settings?.IslandTextContrast ?? 1, 0, 2);

        /// <summary>
        /// 對比調高：灰字（透明度 0x60 以上的文字色）往實色靠，底色、格線（透明度低的）只稍微加一點
        /// </summary>
        private byte BoostAlpha(byte a)
        {
            int c = Contrast;
            if (c == 0 || a == 0xFF) return a;
            if (a >= 0x60) return (byte)System.Math.Round(a + (255 - a) * (c == 1 ? 0.5 : 0.85));
            return (byte)System.Math.Min(0x5F, System.Math.Round(a * (c == 1 ? 1.15 : 1.35)));
        }

        private static double Lum(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

        /// <summary>換了主視窗風格</summary>
        private void OnUiThemeChanged()
        {
            if (_settings?.IslandFollowTheme != true) return;   // 沒跟著換，不用重畫
            try { ApplySettings(_settings); } catch (System.Exception ex) { Log.Error("Island theme", ex); }
        }
    }
}

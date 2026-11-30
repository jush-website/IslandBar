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
        private Color _islandBg = DefaultIslandBg;
        private Color _onAccent = Color.FromRgb(0x0B, 0x1F, 0x1C);

        private static readonly byte[] InkAlphas = { 0x14, 0x1F, 0x22, 0x24, 0x26, 0x2A, 0x38, 0x40, 0x80, 0xA6, 0xE6, 0xEB, 0xFF };

        /// <summary>文字／線條顏色（深色＝白、淺色風格＝深色），a＝透明度</summary>
        private Brush Ink(byte a = 0xFF) => Frz(InkC(a));
        private Color InkC(byte a) => Color.FromArgb(a, _ink.R, _ink.G, _ink.B);
        /// <summary>強調色底上的字</summary>
        private Brush OnAccentInk => Frz(_onAccent);

        private static SolidColorBrush Frz(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        /// <summary>動態島目前是不是淺色（給要自己挑顏色的地方用）</summary>
        public bool IslandIsLight => _ink.R < 0x80;

        private void ApplyIslandTheme()
        {
            Color accent = Color.FromRgb(0x34, 0xD3, 0xC0);
            if (_settings?.IslandFollowTheme == true)
            {
                var p = UiTheme.Current;
                _ink = Color.FromRgb(p.Fg.R, p.Fg.G, p.Fg.B);
                _islandBg = Color.FromRgb(p.Bg.R, p.Bg.G, p.Bg.B);
                accent = DarkUi.Accent.Color;
                _onAccent = DarkUi.OnAccent.Color;
                // 深色風格的強調字跟以前一樣用深色
                if (p.Dark && _onAccent.R > 0x80 && Lum(accent) > 0.45) _onAccent = Color.FromRgb(0x0B, 0x1F, 0x1C);
            }
            else
            {
                _ink = Colors.White;
                _islandBg = DefaultIslandBg;
                _onAccent = Color.FromRgb(0x0B, 0x1F, 0x1C);
            }
            foreach (var a in InkAlphas) Resources["Ink" + a.ToString("X2")] = Ink(a);
            Resources["Secondary"] = Ink(0xA6);
            Resources["Tertiary"] = Ink(0x66);
            Resources["TileBg"] = Ink(0x14);
            Resources["TrackBg"] = Ink(0x26);
            Resources["Accent"] = Frz(accent);
            Resources["InkInverse"] = Frz(_islandBg);
            Resources["OnAccentInk"] = OnAccentInk;
            ApplyBackground();
        }

        private static double Lum(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

        /// <summary>換了主視窗風格</summary>
        private void OnUiThemeChanged()
        {
            if (_settings?.IslandFollowTheme != true && _ink == Colors.White) return;   // 沒跟著換，不用重畫
            // 有快取（內容沒變就不重畫）的地方要強制重畫，不然會留著舊風格的顏色
            _stripSignature = null;
            _compactStatusSig = "";
            _mixerSig = "";
            try { ApplySettings(_settings); } catch (System.Exception ex) { Log.Error("Island theme", ex); }
        }
    }
}

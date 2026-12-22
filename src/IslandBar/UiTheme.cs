using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IslandBar.Services;

namespace IslandBar
{
    /// <summary>
    /// 主視窗風格：六種風格 × 八種強調色 × 背景（桌布、漸層、自選圖片）× 模糊度 × 卡片透明度。
    /// Apply 會直接改 <see cref="DarkUi"/> 的筆刷顏色，所以開著的畫面會立刻跟著變。
    /// 動態島本身不受影響。
    /// </summary>
    public static class UiTheme
    {
        public sealed class Palette
        {
            public string Id, Name, Desc;
            public bool Dark, Glass;
            public Color Bg, Page, Side, Panel, PanelBorder, Card, Card2, Hover, Fg, Dim, Faint, Track, Field, Line, Thumb, Overlay;
        }

        private static Color C(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

        public static readonly Palette[] Themes =
        {
            new Palette
            {
                Id = "glass-light", Name = "淺色毛玻璃", Desc = "白色半透明卡片，背景是模糊的圖", Dark = false, Glass = true,
                Bg = C(0xFFF2F3F5), Page = C(0x00FFFFFF), Side = C(0x8CFFFFFF), Panel = C(0xD1FFFFFF), PanelBorder = C(0x99FFFFFF),
                Card = C(0x12000000), Card2 = C(0x22000000), Hover = C(0x10000000), Fg = C(0xFF1D1D1F), Dim = C(0xFF6E6E73), Faint = C(0xFFA1A1A6),
                Track = C(0x1A000000), Field = C(0xA6FFFFFF), Line = C(0x2E000000), Thumb = C(0x40000000), Overlay = C(0x59FFFFFF)
            },
            new Palette
            {
                Id = "glass-dark", Name = "深色毛玻璃", Desc = "黑色半透明卡片，晚上看比較舒服", Dark = true, Glass = true,
                Bg = C(0xFF141518), Page = C(0x00000000), Side = C(0x99101114), Panel = C(0xB816171B), PanelBorder = C(0x1FFFFFFF),
                Card = C(0x17FFFFFF), Card2 = C(0x29FFFFFF), Hover = C(0x12FFFFFF), Fg = C(0xFFF5F5F7), Dim = C(0xFFA1A1AA), Faint = C(0xFF6B6B73),
                Track = C(0x24FFFFFF), Field = C(0x14FFFFFF), Line = C(0x33FFFFFF), Thumb = C(0x40FFFFFF), Overlay = C(0x73000000)
            },
            new Palette
            {
                Id = "dark", Name = "經典深色", Desc = "原本的全黑樣式，不用背景圖", Dark = true, Glass = false,
                Bg = C(0xFF0E0E10), Page = C(0xFF0E0E10), Side = C(0xFF151518), Panel = C(0xFF17171A), PanelBorder = C(0xFF222226),
                Card = C(0xFF1E1E22), Card2 = C(0xFF2A2A2F), Hover = C(0xFF1B1B1F), Fg = C(0xFFFFFFFF), Dim = C(0xFF8E8E96), Faint = C(0xFF5A5A62),
                Track = C(0xFF2A2A2F), Field = C(0xFF1E1E22), Line = C(0xFF3A3A40), Thumb = C(0xFF3A3A40), Overlay = C(0x00000000)
            },
            new Palette
            {
                Id = "light", Name = "簡約淺色", Desc = "乾淨的白底灰卡片", Dark = false, Glass = false,
                Bg = C(0xFFF5F5F7), Page = C(0xFFF5F5F7), Side = C(0xFFEDEDF0), Panel = C(0xFFFFFFFF), PanelBorder = C(0xFFE3E3E8),
                Card = C(0xFFEDEDF0), Card2 = C(0xFFE1E1E6), Hover = C(0xFFE6E6EA), Fg = C(0xFF1D1D1F), Dim = C(0xFF6E6E73), Faint = C(0xFFA1A1A6),
                Track = C(0xFFE1E1E6), Field = C(0xFFFFFFFF), Line = C(0xFFD2D2D7), Thumb = C(0xFFC7C7CC), Overlay = C(0x00000000)
            },
            new Palette
            {
                Id = "midnight", Name = "午夜藍", Desc = "深藍色調，比全黑柔和", Dark = true, Glass = false,
                Bg = C(0xFF0D1220), Page = C(0xFF0D1220), Side = C(0xFF111830), Panel = C(0xFF151D35), PanelBorder = C(0xFF1F2945),
                Card = C(0xFF1B2440), Card2 = C(0xFF26304F), Hover = C(0xFF18213A), Fg = C(0xFFEEF2FF), Dim = C(0xFF8C96B5), Faint = C(0xFF59617D),
                Track = C(0xFF26304F), Field = C(0xFF1B2440), Line = C(0xFF2E3A5C), Thumb = C(0xFF34405F), Overlay = C(0x00000000)
            },
            new Palette
            {
                Id = "paper", Name = "奶茶紙感", Desc = "米色暖色調，像筆記本", Dark = false, Glass = false,
                Bg = C(0xFFF4EFE6), Page = C(0xFFF4EFE6), Side = C(0xFFECE4D6), Panel = C(0xFFFFFBF4), PanelBorder = C(0xFFE6DCCB),
                Card = C(0xFFEDE5D7), Card2 = C(0xFFE2D8C7), Hover = C(0xFFE9E0D0), Fg = C(0xFF3B3127), Dim = C(0xFF85786A), Faint = C(0xFFB3A796),
                Track = C(0xFFE2D8C7), Field = C(0xFFFFFBF4), Line = C(0xFFD8CCB8), Thumb = C(0xFFCDBFA9), Overlay = C(0x00000000)
            },
        };

        /// <summary>強調色：（淺色風格用的、深色風格用的）</summary>
        public static readonly (string id, string name, Color light, Color dark)[] Accents =
        {
            ("teal", "青綠", C(0xFF24B3A0), C(0xFF34D3C0)),
            ("blue", "天藍", C(0xFF2F7FE0), C(0xFF4DA3FF)),
            ("purple", "紫", C(0xFF7A5AF0), C(0xFF9C84FF)),
            ("pink", "粉紅", C(0xFFE0508A), C(0xFFFF7AB0)),
            ("orange", "橘", C(0xFFE07A1F), C(0xFFFFA24A)),
            ("green", "綠", C(0xFF2EA44F), C(0xFF4CD964)),
            ("red", "紅", C(0xFFD9473F), C(0xFFFF6B6B)),
            ("gold", "金", C(0xFFB8901A), C(0xFFF2C94C)),
        };

        /// <summary>毛玻璃風格可選的背景（wallpaper、custom 以外的是內建漸層）</summary>
        public static readonly (string id, string name, Color[] stops)[] Backgrounds =
        {
            ("wallpaper", "Windows 桌布", null),
            ("dawn", "晨曦", new[] { C(0xFFF6D5C4), C(0xFFE8D7F1), C(0xFFC9D8F5) }),
            ("ocean", "海洋", new[] { C(0xFFA8E6F0), C(0xFF6FA8DC), C(0xFF3E5C9A) }),
            ("forest", "森林", new[] { C(0xFFDDEFD8), C(0xFF9CCB9E), C(0xFF4E7F64) }),
            ("dusk", "暮色", new[] { C(0xFFFBC2A8), C(0xFFC47FA8), C(0xFF4B3A75) }),
            ("aurora", "極光", new[] { C(0xFF0F2027), C(0xFF2C5364), C(0xFF3DD6B0) }),
            ("sakura", "櫻花", new[] { C(0xFFFDE2E4), C(0xFFF9C6D0), C(0xFFE7B8D9) }),
            ("mist", "霧灰", new[] { C(0xFFE9EBEF), C(0xFFCED3DB), C(0xFF9AA3B0) }),
            ("color", "自訂顏色", null),
            ("custom", "自選圖片…", null),
        };

        public static Palette Current { get; private set; } = Themes[0];
        public static bool IsDark => Current.Dark;
        public static bool IsGlass => Current.Glass;
        public static string BackgroundId { get; private set; } = "wallpaper";
        public static string BackgroundImage { get; private set; } = "";
        public static int Blur { get; private set; } = 1;
        public static Color BackgroundColor { get; private set; } = Color.FromRgb(0x8F, 0xB3, 0xD9);

        /// <summary>換了風格（主視窗會重畫背景、標題列）</summary>
        public static event Action Changed;

        public static Palette Find(string id) => Themes.FirstOrDefault(t => t.Id == id) ?? Themes[0];

        public static void Apply(AppSettings s)
        {
            if (s == null) return;
            BackgroundColor = ColorPicker.TryParse(s.HubBackgroundColor, out var bc) ? bc : Color.FromRgb(0x8F, 0xB3, 0xD9);
            try { Apply(s.HubTheme, s.HubAccent, s.HubBackground, s.HubBackgroundImage, s.HubBlur, s.HubCardOpacity); }
            catch (Exception ex) { Log.Error("UiTheme.Apply", ex); }
        }

        public static void Apply(string themeId, string accentId, string background, string image, int blur, int cardOpacity)
        {
            var p = Find(themeId);
            Current = p;
            BackgroundId = string.IsNullOrEmpty(background) ? "wallpaper" : background;
            BackgroundImage = image ?? "";
            Blur = Math.Clamp(blur, 0, 2);

            var acc = Accents.FirstOrDefault(a => a.id == accentId);
            if (acc.id == null) acc = Accents[0];
            Color accent = p.Dark ? acc.dark : acc.light;

            // 卡片透明度只影響毛玻璃風格
            double k = !p.Glass ? 1 : cardOpacity <= 0 ? 0.78 : cardOpacity >= 2 ? 1.18 : 1.0;
            Color Op(Color c) => p.Glass ? Color.FromArgb((byte)Math.Clamp(c.A * k, 0, 250), c.R, c.G, c.B) : c;

            Set(DarkUi.Bg, p.Bg);
            Set(DarkUi.Page, p.Page);
            Set(DarkUi.Side, Op(p.Side));
            Set(DarkUi.Panel, Op(p.Panel));
            Set(DarkUi.PanelBorder, p.PanelBorder);
            Set(DarkUi.Card, p.Card);
            Set(DarkUi.Card2, p.Card2);
            Set(DarkUi.Hover, p.Hover);
            Set(DarkUi.Fg, p.Fg);
            // 小字在每一種底（頁面、側欄、卡片）上都要看得清楚，不夠清楚的自動調深（淺色風格）或調亮（深色風格）
            var on = Surfaces(p);
            Set(DarkUi.Dim, Readable(p.Dim, TextContrast, on));
            Set(DarkUi.Faint, Readable(p.Faint, FaintContrast, on));
            Set(DarkUi.Track, p.Track);
            Set(DarkUi.Field, p.Field);
            Set(DarkUi.Line, p.Line);
            Set(DarkUi.Thumb, p.Thumb);
            Set(DarkUi.ThumbHover, Color.FromArgb((byte)Math.Min(255, p.Thumb.A + 0x30), p.Thumb.R, p.Thumb.G, p.Thumb.B));
            Set(DarkUi.Accent, accent);
            Set(DarkUi.AccentText, Readable(p.Dark ? accent : Mix(accent, Colors.Black, 0.18), TextContrast, on));
            Set(DarkUi.OnAccent, Luma(accent) > 0.55 ? Color.FromRgb(0x14, 0x14, 0x16) : Colors.White);
            Set(DarkUi.AccentSoft, Color.FromArgb(p.Dark ? (byte)0x33 : (byte)0x26, accent.R, accent.G, accent.B));
            Color solidBase = Color.FromRgb(p.Bg.R, p.Bg.G, p.Bg.B);
            Set(DarkUi.UserBubble, p.Dark ? Mix(solidBase, accent, 0.32) : Mix(Colors.White, accent, 0.22));
            Set(DarkUi.WarnFill, p.Dark ? Color.FromRgb(0xFF, 0xB0, 0x40) : Color.FromRgb(0xD9, 0x7A, 0x1A));
            Set(DarkUi.Warn, Readable(p.Dark ? Color.FromRgb(0xFF, 0xB0, 0x40) : Color.FromRgb(0xD9, 0x7A, 0x1A), TextContrast, on));
            Set(DarkUi.Good, Readable(p.Dark ? Color.FromRgb(0x30, 0xD1, 0x58) : Color.FromRgb(0x1F, 0x9D, 0x45), TextContrast, on));
            Set(DarkUi.Bad, Readable(p.Dark ? Color.FromRgb(0xFF, 0x6B, 0x6B) : Color.FromRgb(0xD6, 0x3E, 0x3E), TextContrast, on));
            DarkUi.RefreshResources();
            try { Changed?.Invoke(); } catch (Exception ex) { Log.Error("UiTheme.Changed", ex); }
        }

        private static void Set(SolidColorBrush b, Color c)
        {
            if (!b.IsFrozen) b.Color = c;
            else if (!_frozenWarned) { _frozenWarned = true; Log.Write("UiTheme: 有筆刷被凍結了，換不了顏色"); }
        }
        private static bool _frozenWarned;

        public static Color Mix(Color a, Color b, double t) => Color.FromArgb(255,
            (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

        private static double Luma(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

        // ================================================================
        //  看得清不清楚（WCAG 的對比算法：1＝一樣，21＝黑配白；小字要 4.5 以上）
        // ================================================================

        /// <summary>小字、提示字（輸入框裡的說明、過去的日期）至少要有的對比</summary>
        public const double TextContrast = 4.5, FaintContrast = 3.2;

        private static double RelativeLuminance(Color c)
        {
            static double F(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * F(c.R) + 0.7152 * F(c.G) + 0.0722 * F(c.B);
        }

        public static double ContrastRatio(Color a, Color b)
        {
            double x = RelativeLuminance(a), y = RelativeLuminance(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        /// <summary>
        /// 把顏色調到在這些底色上都看得清楚：淺底往深色調、深底往亮色調，調到剛好夠就停；原本就夠清楚的不動。
        /// </summary>
        public static Color Readable(Color c, double ratio, params Color[] on)
        {
            c = Color.FromRgb(c.R, c.G, c.B);
            if (on.Length == 0 || on.All(b => ContrastRatio(c, b) >= ratio)) return c;
            Color toward = on.Average(RelativeLuminance) > 0.18 ? Colors.Black : Colors.White;
            for (double t = 0.02; t < 1; t += 0.02)
            {
                var x = Mix(c, toward, t);
                if (on.All(b => ContrastRatio(x, b) >= ratio)) return x;
            }
            return toward;
        }

        /// <summary>
        /// 使用者自己挑的字色：看得出來就完全照他的；在現在的底色上幾乎看不到時（例如挑了深藍字，後來把風格換成深色）
        /// 才調到看得清楚，換回原本的風格又會是他挑的那個顏色。
        /// </summary>
        public static Color CustomInk(Color picked, Color bg) => ContrastRatio(picked, bg) < 3 ? Readable(picked, TextContrast, bg) : picked;

        /// <summary>半透明的顏色疊在底色上，看起來是什麼顏色</summary>
        public static Color Over(Color c, Color under) => Mix(Color.FromRgb(under.R, under.G, under.B), Color.FromRgb(c.R, c.G, c.B), c.A / 255.0);

        /// <summary>這個風格裡字會出現在哪些底上（毛玻璃是半透明的，用疊在底色上的樣子算）</summary>
        public static Color[] Surfaces(Palette p)
        {
            var panel = Over(p.Panel, p.Bg);
            return new[] { panel, Over(p.Page, p.Bg), Over(p.Side, p.Bg), Over(p.Card, panel) };
        }

        // ================================================================
        //  背景
        // ================================================================

        /// <summary>主視窗最底層：毛玻璃風格是（模糊的）圖或漸層，其他風格是實心底色</summary>
        public static UIElement BuildBackground()
        {
            var g = new Grid { ClipToBounds = true, IsHitTestVisible = false };
            var p = Current;
            if (!p.Glass)
            {
                g.Background = DarkUi.Page;
                return g;
            }
            g.Background = Gradient(Backgrounds.First(b => b.id == "dawn").stops);
            string path = BackgroundId == "wallpaper" ? PlannerStore.WallpaperPath() : BackgroundId == "custom" ? BackgroundImage : null;
            var grad = Backgrounds.FirstOrDefault(b => b.id == BackgroundId);
            if (BackgroundId == "color") g.Background = new SolidColorBrush(BackgroundColor);
            else if (grad.stops != null) g.Background = Gradient(grad.stops);
            else if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                var img = LoadImage(path, Blur == 0 ? 120 : Blur == 1 ? 260 : 1600);
                if (img != null)
                {
                    var im = new Image { Source = img, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality);
                    g.Children.Add(im);
                }
            }
            // 蓋一層淡淡的白（或黑），字比較好讀
            var ov = p.Overlay;
            if (Blur == 2) ov = Color.FromArgb((byte)Math.Min(255, ov.A + 0x20), ov.R, ov.G, ov.B);   // 不模糊時多蓋一點
            g.Children.Add(new Border { Background = new SolidColorBrush(ov) });
            return g;
        }

        public static Brush Gradient(Color[] stops)
        {
            var lg = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            for (int i = 0; i < stops.Length; i++) lg.GradientStops.Add(new GradientStop(stops[i], stops.Length == 1 ? 0 : i / (double)(stops.Length - 1)));
            lg.Freeze();
            return lg;
        }

        /// <summary>讀圖（縮小解碼：越小放大後越模糊，不用特效也不吃效能）</summary>
        public static BitmapImage LoadImage(string path, int decodeWidth)
        {
            try
            {
                var bi = new BitmapImage();
                using (var fs = File.OpenRead(path))
                {
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.DecodePixelWidth = decodeWidth;
                    bi.StreamSource = fs;
                    bi.EndInit();
                }
                bi.Freeze();
                return bi;
            }
            catch (Exception ex) { Log.Write("UiTheme: 讀圖失敗 " + ex.Message); return null; }
        }

        /// <summary>設定頁的小預覽：側欄＋兩張卡片，用那個風格的顏色畫</summary>
        public static FrameworkElement Preview(Palette p, Color accent, double w = 132, double h = 82)
        {
            var root = new Grid { Width = w, Height = h, ClipToBounds = true };
            Brush bg = p.Glass ? Gradient(new[] { Color.FromRgb(0xF6, 0xD5, 0xC4), Color.FromRgb(0xC9, 0xD8, 0xF5), Color.FromRgb(0x8E, 0xA6, 0xD8) }) : new SolidColorBrush(p.Page);
            if (p.Glass && p.Dark) bg = Gradient(new[] { Color.FromRgb(0x2C, 0x35, 0x55), Color.FromRgb(0x4B, 0x3A, 0x75), Color.FromRgb(0x1C, 0x22, 0x38) });
            root.Children.Add(new Border { Background = bg, CornerRadius = new CornerRadius(10) });
            if (p.Glass) root.Children.Add(new Border { Background = new SolidColorBrush(p.Overlay), CornerRadius = new CornerRadius(10) });
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w * 0.28) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var side = new Border { Background = new SolidColorBrush(p.Side), CornerRadius = new CornerRadius(10, 0, 0, 10) };
            var sideSp = new StackPanel { Margin = new Thickness(6, 8, 6, 0) };
            sideSp.Children.Add(new Border { Height = 6, Width = 14, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(accent), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) });
            for (int i = 0; i < 3; i++) sideSp.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(p.Dim) { Opacity = 0.55 }, Margin = new Thickness(0, 0, 4, 5) });
            side.Child = sideSp;
            g.Children.Add(side);
            var cards = new StackPanel { Margin = new Thickness(6, 7, 7, 0) };
            for (int i = 0; i < 2; i++)
            {
                var c = new Border { Background = new SolidColorBrush(p.Panel), CornerRadius = new CornerRadius(6), Height = i == 0 ? 30 : 26, Margin = new Thickness(0, 0, 0, 5), Padding = new Thickness(6, 5, 6, 0) };
                var csp = new StackPanel();
                csp.Children.Add(new Border { Height = 4, Width = 34, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(p.Fg), HorizontalAlignment = HorizontalAlignment.Left });
                csp.Children.Add(new Border { Height = 4, Width = i == 0 ? 52 : 40, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(i == 0 ? accent : p.Dim), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 5, 0, 0) });
                c.Child = csp;
                cards.Children.Add(c);
            }
            Grid.SetColumn(cards, 1);
            g.Children.Add(cards);
            root.Children.Add(g);
            return root;
        }

        public static Color AccentFor(Palette p, string accentId)
        {
            var acc = Accents.FirstOrDefault(a => a.id == accentId);
            if (acc.id == null) acc = Accents[0];
            return p.Dark ? acc.dark : acc.light;
        }
    }
}

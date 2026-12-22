using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace IslandBar
{
    /// <summary>
    /// 主視窗（首頁、設定、對話、對話小窗）共用的顏色。
    /// 名字沿用以前的 DarkUi，但現在顏色跟著「主視窗風格」變（<see cref="UiTheme"/>）：
    /// 這些筆刷不凍結，換風格時直接改顏色，畫面上用到的地方會一起變。
    /// </summary>
    public static class DarkUi
    {
        /// <summary>獨立視窗（對話小窗、對話框）的實心底色</summary>
        public static readonly SolidColorBrush Bg = M(0x0E, 0x0E, 0x10);
        /// <summary>主視窗內容區的底（毛玻璃風格是透明，看得到背景圖）</summary>
        public static readonly SolidColorBrush Page = M(0x0E, 0x0E, 0x10);
        public static readonly SolidColorBrush Side = M(0x15, 0x15, 0x18);
        /// <summary>大卡片（首頁的卡片、設定的內容區、對話的框）</summary>
        public static readonly SolidColorBrush Panel = M(0x17, 0x17, 0x1A);
        public static readonly SolidColorBrush PanelBorder = M(0x22, 0x22, 0x26);
        /// <summary>小按鈕、選項、對話泡泡的底</summary>
        public static readonly SolidColorBrush Card = M(0x1E, 0x1E, 0x22);
        public static readonly SolidColorBrush Card2 = M(0x2A, 0x2A, 0x2F);
        public static readonly SolidColorBrush Hover = M(0x1B, 0x1B, 0x1F);
        /// <summary>主要文字</summary>
        public static readonly SolidColorBrush Fg = M(0xFF, 0xFF, 0xFF);
        public static readonly SolidColorBrush Dim = M(0x8E, 0x8E, 0x96);
        public static readonly SolidColorBrush Faint = M(0x5A, 0x5A, 0x62);
        public static readonly SolidColorBrush Accent = M(0x34, 0xD3, 0xC0);
        /// <summary>寫在一般底色上的強調色文字（淺色風格會深一點才看得清楚）</summary>
        public static readonly SolidColorBrush AccentText = M(0x34, 0xD3, 0xC0);
        /// <summary>強調色按鈕上的字</summary>
        public static readonly SolidColorBrush OnAccent = M(0x0E, 0x0E, 0x10);
        public static readonly SolidColorBrush AccentSoft = M(0x14, 0x2A, 0x28);
        public static readonly SolidColorBrush UserBubble = M(0x17, 0x4E, 0x48);
        /// <summary>警告的字（淺色風格會深一點才看得清楚）</summary>
        public static readonly SolidColorBrush Warn = M(0xFF, 0xB0, 0x40);
        /// <summary>警告色的圖示、圓點、長條：不是字，維持亮一點的橘色</summary>
        public static readonly SolidColorBrush WarnFill = M(0xFF, 0xB0, 0x40);
        public static readonly SolidColorBrush Good = M(0x30, 0xD1, 0x58);
        public static readonly SolidColorBrush Bad = M(0xFF, 0x6B, 0x6B);
        public static readonly SolidColorBrush Track = M(0x2A, 0x2A, 0x2F);
        /// <summary>輸入框</summary>
        public static readonly SolidColorBrush Field = M(0x1E, 0x1E, 0x22);
        public static readonly SolidColorBrush Line = M(0x3A, 0x3A, 0x40);
        public static readonly SolidColorBrush Thumb = M(0x3A, 0x3A, 0x40);
        public static readonly SolidColorBrush ThumbHover = M(0x55, 0x55, 0x5D);

        public static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        public static readonly FontFamily Text = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft JhengHei UI");

        private static SolidColorBrush M(byte r, byte g, byte b) => new SolidColorBrush(Color.FromRgb(r, g, b));

        public static SolidColorBrush Frozen(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        public static TextBlock Glyph(string glyph, double size, Brush fg = null) => new TextBlock
        {
            Text = glyph, FontFamily = Icons, FontSize = size, Foreground = fg ?? Fg,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };

        public static Border RoundButton(string glyph, Brush bg, double size = 36, string tip = null)
        {
            var b = new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = bg, Cursor = Cursors.Hand,
                Child = Glyph(glyph, size * 0.42), ToolTip = tip
            };
            return b;
        }

        /// <summary>透明底的小圖示按鈕（滑鼠移上去變亮）</summary>
        public static Border IconButton(string glyph, string tip, Action click, double size = 30, double glyphSize = 14)
        {
            var g = Glyph(glyph, glyphSize, Dim);
            var b = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = g, ToolTip = tip };
            b.MouseEnter += (s, e) => { b.Background = Card2; g.Foreground = Fg; };
            b.MouseLeave += (s, e) => { b.Background = Brushes.Transparent; g.Foreground = Dim; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; click(); };
            return b;
        }

        public static Border Chip(string text, Action click, double fontSize = 12.5)
        {
            var b = new Border
            {
                Child = new TextBlock { Text = text, FontSize = fontSize, Foreground = Fg },
                Background = Card, CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 6, 12, 7), Margin = new Thickness(4), Cursor = Cursors.Hand
            };
            b.MouseEnter += (s, e) => b.Background = Card2;
            b.MouseLeave += (s, e) => b.Background = Card;
            b.MouseLeftButtonUp += (s, e) => click();
            return b;
        }

        public static TextBlock LinkButton(string text)
        {
            var t = new TextBlock { Text = text, Foreground = Dim, Cursor = Cursors.Hand, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            t.MouseEnter += (s, e) => t.Foreground = Fg;
            t.MouseLeave += (s, e) => t.Foreground = Dim;
            return t;
        }

        /// <summary>細捲軸、輸入框的樣式（顏色用 DynamicResource，換風格會跟著變）</summary>
        public static void ApplyScrollBarStyle(FrameworkElement root)
        {
            try
            {
                var dict = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(ScrollBarXaml);
                FillResources(dict);
                lock (_dicts) _dicts.Add(new WeakReference<ResourceDictionary>(dict));
                root.Resources.MergedDictionaries.Add(dict);
            }
            catch (Exception ex) { Log.Error("DarkUi.ScrollBar", ex); }
        }

        // 放進 ResourceDictionary 的筆刷會被凍結（不能再改顏色），
        // 所以字典裡放的是「目前顏色的複製品」，換風格時整組換新的（DynamicResource 會跟著更新）
        private static readonly System.Collections.Generic.List<WeakReference<ResourceDictionary>> _dicts = new System.Collections.Generic.List<WeakReference<ResourceDictionary>>();

        private static void FillResources(ResourceDictionary d)
        {
            static SolidColorBrush Copy(SolidColorBrush b) { var c = new SolidColorBrush(b.Color); c.Freeze(); return c; }
            d["UiField"] = Copy(Field);
            d["UiFg"] = Copy(Fg);
            d["UiLine"] = Copy(Line);
            d["UiAccent"] = Copy(Accent);
            d["UiThumb"] = Copy(Thumb);
            d["UiThumbHover"] = Copy(ThumbHover);
        }

        /// <summary>換風格後更新捲軸、輸入框的顏色</summary>
        public static void RefreshResources()
        {
            lock (_dicts)
            {
                _dicts.RemoveAll(w => !w.TryGetTarget(out _));
                foreach (var w in _dicts) if (w.TryGetTarget(out var d)) { try { FillResources(d); } catch { } }
            }
        }

        private const string ScrollBarXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style TargetType='TextBox'>
    <Setter Property='Background' Value='{DynamicResource UiField}' />
    <Setter Property='Foreground' Value='{DynamicResource UiFg}' />
    <Setter Property='BorderBrush' Value='{DynamicResource UiLine}' />
    <Setter Property='CaretBrush' Value='{DynamicResource UiFg}' />
    <Setter Property='SelectionBrush' Value='{DynamicResource UiAccent}' />
  </Style>
  <Style TargetType='ScrollBar'>
    <Setter Property='Width' Value='10' />
    <Setter Property='MinWidth' Value='10' />
    <Setter Property='Background' Value='Transparent' />
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ScrollBar'>
          <Grid Background='Transparent'>
            <Track x:Name='PART_Track' IsDirectionReversed='True'>
              <Track.Thumb>
                <Thumb>
                  <Thumb.Template>
                    <ControlTemplate TargetType='Thumb'>
                      <Border x:Name='T' Background='{DynamicResource UiThumb}' CornerRadius='3' Width='6' Margin='2,2,2,2' />
                      <ControlTemplate.Triggers>
                        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='T' Property='Background' Value='{DynamicResource UiThumbHover}' /></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Thumb.Template>
                </Thumb>
              </Track.Thumb>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>標題列跟著風格：深色風格用深色標題列</summary>
        public static void DarkTitleBar(Window w) => TitleBar(w, UiTheme.IsDark);

        public static void TitleBar(Window w, bool dark)
        {
            try
            {
                var h = new WindowInteropHelper(w).Handle;
                if (h == IntPtr.Zero) return;
                int on = dark ? 1 : 0;
                DwmSetWindowAttribute(h, 20, ref on, 4);   // DWMWA_USE_IMMERSIVE_DARK_MODE
            }
            catch { }
        }
    }
}

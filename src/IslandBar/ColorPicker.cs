using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace IslandBar
{
    /// <summary>
    /// 調色盤：左邊方塊選飽和度／亮度、下面的彩虹條選色相、可以直接打色碼，還有常用色。
    /// 拖曳時會一直回報（有節流，不會每一點都重畫整個動態島）。
    /// </summary>
    public sealed class ColorPicker : StackPanel
    {
        private double _h, _s, _v;
        private readonly Action<Color> _changed;
        private readonly Rectangle _svHue;
        private readonly Ellipse _svDot;
        private readonly Border _hueDot;
        private readonly Border _preview;
        private readonly TextBox _hex;
        private readonly Grid _sv;
        private readonly Grid _hue;
        private readonly DispatcherTimer _throttle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        private bool _pending, _updatingHex;
        private const double SvW = 220, SvH = 130, HueH = 14;

        public static readonly Color[] Presets =
        {
            Color.FromRgb(0x0D, 0x0D, 0x0F), Color.FromRgb(0x1C, 0x1F, 0x26), Color.FromRgb(0x14, 0x2A, 0x3F), Color.FromRgb(0x1F, 0x3B, 0x2F),
            Color.FromRgb(0x3A, 0x22, 0x4F), Color.FromRgb(0x4A, 0x1F, 0x2E), Color.FromRgb(0xF2, 0xF3, 0xF5), Color.FromRgb(0xF4, 0xEF, 0xE6),
            Color.FromRgb(0xDD, 0xEB, 0xF7), Color.FromRgb(0xE3, 0xF2, 0xE6), Color.FromRgb(0xF6, 0xE1, 0xEA), Color.FromRgb(0xFF, 0xFF, 0xFF),
        };

        public Color Value => FromHsv(_h, _s, _v);

        public ColorPicker(Color initial, Action<Color> changed, Brush text, Brush dim, Brush field)
        {
            _changed = changed;
            ToHsv(initial, out _h, out _s, out _v);
            Margin = new Thickness(0, 8, 0, 4);

            var top = new StackPanel { Orientation = Orientation.Horizontal };
            // 飽和度（左→右）× 亮度（上→下）
            _sv = new Grid { Width = SvW, Height = SvH, Cursor = Cursors.Cross, ClipToBounds = true };
            _svHue = new Rectangle { RadiusX = 8, RadiusY = 8 };
            _sv.Children.Add(_svHue);
            var white = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0);
            _sv.Children.Add(new Rectangle { RadiusX = 8, RadiusY = 8, Fill = white });
            var black = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90);
            _sv.Children.Add(new Rectangle { RadiusX = 8, RadiusY = 8, Fill = black });
            var canvas = new Canvas { IsHitTestVisible = false };
            _svDot = new Ellipse { Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2.5 };
            _svDot.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.7 };
            canvas.Children.Add(_svDot);
            _sv.Children.Add(canvas);
            _sv.MouseLeftButtonDown += (s, e) => { _sv.CaptureMouse(); PickSv(e.GetPosition(_sv)); };
            _sv.MouseMove += (s, e) => { if (_sv.IsMouseCaptured) PickSv(e.GetPosition(_sv)); };
            _sv.MouseLeftButtonUp += (s, e) => { _sv.ReleaseMouseCapture(); Flush(); };
            top.Children.Add(_sv);

            // 右邊：預覽、色碼、常用色
            var right = new StackPanel { Margin = new Thickness(14, 0, 0, 0), Width = 150 };
            _preview = new Border { Height = 40, CornerRadius = new CornerRadius(10), BorderBrush = dim, BorderThickness = new Thickness(1) };
            right.Children.Add(_preview);
            _hex = new TextBox { Margin = new Thickness(0, 8, 0, 0), FontSize = 12.5, Padding = new Thickness(6, 3, 6, 3), Background = field, Foreground = text, CaretBrush = text, FontFamily = new FontFamily("Consolas, Segoe UI") };
            _hex.TextChanged += (s, e) =>
            {
                if (_updatingHex) return;
                if (TryParse(_hex.Text, out var c)) { ToHsv(c, out _h, out _s, out _v); Refresh(false); Notify(); }
            };
            _hex.LostFocus += (s, e) => Refresh(true);
            right.Children.Add(_hex);
            var presets = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var pc in Presets)
            {
                var c = pc;
                var sw = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(c), Margin = new Thickness(0, 0, 5, 5), Cursor = Cursors.Hand, BorderBrush = dim, BorderThickness = new Thickness(1), ToolTip = Hex(c) };
                sw.MouseLeftButtonUp += (s, e) => { ToHsv(c, out _h, out _s, out _v); Refresh(true); Notify(); Flush(); };
                presets.Children.Add(sw);
            }
            right.Children.Add(presets);
            top.Children.Add(right);
            Children.Add(top);

            // 色相條
            _hue = new Grid { Width = SvW, Height = HueH, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.Hand };
            var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(FromHsv(i * 60 % 360, 1, 1), i / 6.0));
            _hue.Children.Add(new Border { CornerRadius = new CornerRadius(HueH / 2), Background = rainbow });
            var hc = new Canvas { IsHitTestVisible = false };
            _hueDot = new Border { Width = 8, Height = HueH + 4, CornerRadius = new CornerRadius(4), BorderBrush = Brushes.White, BorderThickness = new Thickness(2), Background = Brushes.Transparent };
            _hueDot.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.7 };
            Canvas.SetTop(_hueDot, -2);
            hc.Children.Add(_hueDot);
            _hue.Children.Add(hc);
            _hue.MouseLeftButtonDown += (s, e) => { _hue.CaptureMouse(); PickHue(e.GetPosition(_hue).X); };
            _hue.MouseMove += (s, e) => { if (_hue.IsMouseCaptured) PickHue(e.GetPosition(_hue).X); };
            _hue.MouseLeftButtonUp += (s, e) => { _hue.ReleaseMouseCapture(); Flush(); };
            Children.Add(_hue);

            _throttle.Tick += (s, e) => { _throttle.Stop(); if (_pending) { _pending = false; _changed?.Invoke(Value); } };
            Refresh(true);
        }

        private void PickSv(Point p)
        {
            _s = Math.Clamp(p.X / SvW, 0, 1);
            _v = 1 - Math.Clamp(p.Y / SvH, 0, 1);
            Refresh(true);
            Notify();
        }

        private void PickHue(double x)
        {
            _h = Math.Clamp(x / SvW, 0, 1) * 359.9;
            Refresh(true);
            Notify();
        }

        private void Notify()
        {
            _pending = true;
            if (!_throttle.IsEnabled) _throttle.Start();
        }

        private void Flush()
        {
            _throttle.Stop();
            if (_pending) { _pending = false; _changed?.Invoke(Value); }
        }

        private void Refresh(bool hexToo)
        {
            _svHue.Fill = new SolidColorBrush(FromHsv(_h, 1, 1));
            Canvas.SetLeft(_svDot, _s * SvW - 7);
            Canvas.SetTop(_svDot, (1 - _v) * SvH - 7);
            Canvas.SetLeft(_hueDot, _h / 360 * SvW - 4);
            _preview.Background = new SolidColorBrush(Value);
            if (hexToo) { _updatingHex = true; _hex.Text = Hex(Value); _updatingHex = false; }
        }

        // ---------------- 色彩換算 ----------------

        public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        public static bool TryParse(string s, out Color c)
        {
            c = Colors.Black;
            s = (s ?? "").Trim().TrimStart('#');
            if (s.Length == 3) s = string.Concat(s[0], s[0], s[1], s[1], s[2], s[2]);
            if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)) return false;
            c = Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
            return true;
        }

        public static Color FromHsv(double h, double s, double v)
        {
            h = (h % 360 + 360) % 360;
            double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
            double r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
        }

        public static void ToHsv(Color col, out double h, out double s, out double v)
        {
            double r = col.R / 255.0, g = col.G / 255.0, b = col.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            h = d == 0 ? 0 : max == r ? 60 * (((g - b) / d) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
            s = max == 0 ? 0 : d / max;
            v = max;
        }
    }
}

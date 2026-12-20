using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace IslandBar
{
    /// <summary>
    /// 全螢幕的截圖畫面（蓋住滑鼠所在的螢幕，底下是剛剛拍下來的畫面）：
    /// · 截圖工具列：拖曳框選，放開後在選取範圍旁邊出現工具列（Google 搜尋、翻譯、複製文字、複製圖片、存檔），可以重新框選
    /// · 取色器：滑鼠旁邊有放大鏡，點一下取那個像素的顏色；方向鍵一次移 1 像素、Enter 取色
    /// Esc 或右鍵取消。
    /// </summary>
    public sealed class SnipWindow : Window
    {
        public enum SnipMode { Snip, Pick }

        private readonly BitmapSource _shot;
        private readonly SnipMode _mode;
        private readonly Canvas _canvas = new Canvas();
        private readonly Path _dim = new Path { Fill = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0)), IsHitTestVisible = false };
        private readonly Rectangle _sel = new Rectangle { StrokeThickness = 1.5, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        private readonly Border _sizeTag = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 2, 6, 2), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        private readonly TextBlock _sizeText = new TextBlock { FontSize = 11, Foreground = Brushes.White };
        private Border _toolbar;
        private Point _start;
        private bool _dragging;
        private Rect _selRect = Rect.Empty;

        // 取色器
        private byte[] _pixels;
        private int _stride;
        private Border _loupe;
        private Rectangle _loupeImage;
        private ImageBrush _loupeBrush;
        private Border _loupeSwatch;
        private TextBlock _loupeHex, _loupeRgb;
        private Point _pickPx = new Point(-1, -1);
        private const int LoupeCells = 13, LoupeZoom = 10;

        private static readonly Brush AccentBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0xC0)));
        private static readonly Brush PanelBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xF2, 0x16, 0x16, 0x1A)));
        private static readonly FontFamily UiFont = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft JhengHei UI");

        /// <summary>截圖工具列：選了哪個動作（search／translate／text／image／save）和那塊圖</summary>
        public event Action<string, BitmapSource> ActionChosen;
        /// <summary>取色器：取到的顏色</summary>
        public event Action<Color> ColorPicked;

        public SnipWindow(BitmapSource screenshot, Rect area, SnipMode mode)
        {
            _shot = screenshot;
            _mode = mode;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = area.Left; Top = area.Top; Width = area.Width; Height = area.Height;
            FontFamily = UiFont;
            Cursor = Cursors.Cross;
            UseLayoutRounding = true;

            _canvas.Background = new ImageBrush(screenshot) { Stretch = Stretch.Fill };
            _sel.Stroke = AccentBrush;
            _sizeTag.Background = PanelBrush;
            _sizeTag.Child = _sizeText;
            if (mode == SnipMode.Snip)
            {
                _canvas.Children.Add(_dim);
                _canvas.Children.Add(_sel);
                _canvas.Children.Add(_sizeTag);
            }
            var hint = new Border
            {
                Background = PanelBrush, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 6, 14, 6), IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = mode == SnipMode.Snip ? "拖曳框選範圍，放開後選要做什麼　·　Esc 或右鍵取消" : "點一下複製色碼　·　方向鍵微調、Enter 取色　·　Esc 取消",
                    Foreground = Brushes.White, FontSize = 13
                }
            };
            hint.Loaded += (s, e) => Canvas.SetLeft(hint, (Width - hint.ActualWidth) / 2);
            Canvas.SetTop(hint, 18);
            _canvas.Children.Add(hint);
            if (mode == SnipMode.Pick) BuildLoupe();
            Content = _canvas;

            Loaded += (s, e) =>
            {
                UpdateDim(Rect.Empty);
                Activate();
                Focus();
                if (mode == SnipMode.Pick)
                {
                    var p = Mouse.GetPosition(_canvas);
                    if (p.X >= 0 && p.Y >= 0) MovePick(ToPixel(p));
                }
            };
            KeyDown += OnKey;
            MouseRightButtonUp += (s, e) => Close();
            MouseLeftButtonDown += OnDown;
            MouseMove += OnMove;
            MouseLeftButtonUp += OnUp;
        }

        private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { Close(); return; }
            if (_mode == SnipMode.Pick)
            {
                int dx = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0;
                int dy = e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
                if ((dx != 0 || dy != 0) && _pickPx.X >= 0)
                {
                    int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
                    MovePick(new Point(_pickPx.X + dx * step, _pickPx.Y + dy * step));
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter && _pickPx.X >= 0) { e.Handled = true; FinishPick(); }
                return;
            }
            if (!_selRect.IsEmpty)
            {
                if (e.Key == Key.Enter || (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))) { e.Handled = true; Choose("image"); }
                else if (e.Key == Key.S && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { e.Handled = true; Choose("save"); }
            }
        }

        private void UpdateDim(Rect sel)
        {
            var full = new RectangleGeometry(new Rect(0, 0, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height));
            _dim.Data = sel.IsEmpty ? (Geometry)full : new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(sel));
        }

        private double ScaleX => _shot.PixelWidth / (ActualWidth > 0 ? ActualWidth : Width);
        private double ScaleY => _shot.PixelHeight / (ActualHeight > 0 ? ActualHeight : Height);

        private Point ToPixel(Point dip) => new Point(Math.Floor(dip.X * ScaleX), Math.Floor(dip.Y * ScaleY));

        // ================================================================
        //  截圖工具列
        // ================================================================

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            if (_mode == SnipMode.Pick) return;
            if (_toolbar != null && _toolbar.IsMouseOver) return;
            RemoveToolbar();
            _start = e.GetPosition(_canvas);
            _dragging = true;
            CaptureMouse();
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (_mode == SnipMode.Pick) { MovePick(ToPixel(e.GetPosition(_canvas))); return; }
            if (!_dragging) return;
            var r = new Rect(_start, e.GetPosition(_canvas));
            ShowSelection(r);
        }

        private void ShowSelection(Rect r)
        {
            UpdateDim(r);
            _sel.Visibility = Visibility.Visible;
            Canvas.SetLeft(_sel, r.X);
            Canvas.SetTop(_sel, r.Y);
            _sel.Width = r.Width;
            _sel.Height = r.Height;
            _sizeTag.Visibility = Visibility.Visible;
            _sizeText.Text = $"{Math.Round(r.Width * ScaleX)} × {Math.Round(r.Height * ScaleY)}";
            Canvas.SetLeft(_sizeTag, r.X);
            Canvas.SetTop(_sizeTag, Math.Max(0, r.Y - 24));
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            if (_mode == SnipMode.Pick) { FinishPick(); return; }
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            var r = new Rect(_start, e.GetPosition(_canvas));
            if (r.Width < 4 || r.Height < 4)
            {
                // 只是點一下：如果之前有框選就恢復，不然繼續等
                if (!_selRect.IsEmpty) { ShowSelection(_selRect); ShowToolbar(); }
                return;
            }
            _selRect = r;
            ShowToolbar();
        }

        private void RemoveToolbar()
        {
            if (_toolbar != null) _canvas.Children.Remove(_toolbar);
            _toolbar = null;
        }

        private void ShowToolbar()
        {
            RemoveToolbar();
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            void Add(string glyph, string text, string action, string tip)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new TextBlock { Text = glyph, FontFamily = DarkUi.Icons, FontSize = 13, Foreground = AccentBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
                sp.Children.Add(new TextBlock { Text = text, FontSize = 12.5, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
                var b = new Border { Child = sp, Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip };
                var hover = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
                b.MouseEnter += (s, e) => b.Background = hover;
                b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
                b.MouseLeftButtonDown += (s, e) => e.Handled = true;
                b.MouseLeftButtonUp += (s, e) => { e.Handled = true; Choose(action); };
                row.Children.Add(b);
            }
            Add("\uE721", "Google 搜尋", "search", "辨識框起來的文字，用 Google 搜尋");
            Add("\uE8C1", "翻譯", "translate", "辨識框起來的文字，用 AI 翻譯（跟「畫面翻譯」同一套設定）");
            Add("\uE8D2", "複製文字", "text", "辨識框起來的文字，複製下來（Windows 內建識字，圖片不會傳出去）");
            Add("\uE8C8", "複製圖片", "image", "把這塊截圖放到剪貼簿（Enter 或 Ctrl＋C）");
            Add("\uE74E", "存檔", "save", "存成 PNG（Ctrl＋S）");
            var close = new Border { Child = new TextBlock { Text = "\uE711", FontFamily = DarkUi.Icons, FontSize = 11, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center }, Padding = new Thickness(10, 6, 10, 6), Cursor = Cursors.Hand, ToolTip = "取消（Esc）", Background = Brushes.Transparent };
            close.MouseLeftButtonDown += (s, e) => e.Handled = true;
            close.MouseLeftButtonUp += (s, e) => { e.Handled = true; Close(); };
            row.Children.Add(close);
            _toolbar = new Border { Child = row, Background = PanelBrush, CornerRadius = new CornerRadius(12), Padding = new Thickness(4), Cursor = Cursors.Arrow };
            _canvas.Children.Add(_toolbar);
            _toolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var sz = _toolbar.DesiredSize;
            double w = ActualWidth > 0 ? ActualWidth : Width, h = ActualHeight > 0 ? ActualHeight : Height;
            double x = Math.Clamp(_selRect.Right - sz.Width, 8, Math.Max(8, w - sz.Width - 8));
            double y = _selRect.Bottom + 8;
            if (y + sz.Height > h - 8) y = _selRect.Top - sz.Height - 8;       // 下面沒位置：放上面
            if (y < 8) y = Math.Max(8, _selRect.Bottom - sz.Height - 8);        // 上面也沒有：放在框裡面
            Canvas.SetLeft(_toolbar, x);
            Canvas.SetTop(_toolbar, y);
        }

        private void Choose(string action)
        {
            if (_selRect.IsEmpty) return;
            var crop = Crop(_selRect);
            Close();
            if (crop != null) ActionChosen?.Invoke(action, crop);
        }

        private BitmapSource Crop(Rect r)
        {
            int x = (int)Math.Max(0, Math.Floor(r.X * ScaleX));
            int y = (int)Math.Max(0, Math.Floor(r.Y * ScaleY));
            int w = (int)Math.Min(_shot.PixelWidth - x, Math.Ceiling(r.Width * ScaleX));
            int h = (int)Math.Min(_shot.PixelHeight - y, Math.Ceiling(r.Height * ScaleY));
            if (w <= 0 || h <= 0) return null;
            var crop = new CroppedBitmap(_shot, new Int32Rect(x, y, w, h));
            // 複製成獨立的點陣圖（剪貼簿、存檔不用一直抓著整張截圖）
            var wb = new WriteableBitmap(crop);
            wb.Freeze();
            return wb;
        }

        public static byte[] ToPng(BitmapSource bmp)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }

        // ================================================================
        //  取色器
        // ================================================================

        private void BuildLoupe()
        {
            var conv = new FormatConvertedBitmap(_shot, PixelFormats.Bgra32, null, 0);
            _stride = conv.PixelWidth * 4;
            _pixels = new byte[_stride * conv.PixelHeight];
            conv.CopyPixels(_pixels, _stride, 0);

            double size = LoupeCells * LoupeZoom;
            _loupeBrush = new ImageBrush(_shot) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(_loupeBrush, BitmapScalingMode.NearestNeighbor);
            _loupeImage = new Rectangle { Width = size, Height = size, Fill = _loupeBrush };
            RenderOptions.SetBitmapScalingMode(_loupeImage, BitmapScalingMode.NearestNeighbor);
            var grid = new Grid { Width = size, Height = size, ClipToBounds = true };
            grid.Children.Add(_loupeImage);
            // 中間那一格框起來
            grid.Children.Add(new Rectangle
            {
                Width = LoupeZoom + 2, Height = LoupeZoom + 2, Stroke = Brushes.White, StrokeThickness = 1.5,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
            grid.Children.Add(new Rectangle
            {
                Width = LoupeZoom + 4, Height = LoupeZoom + 4, Stroke = Brushes.Black, StrokeThickness = 1,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
            var imgBorder = new Border { Child = grid, CornerRadius = new CornerRadius(10), ClipToBounds = true, BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1) };

            _loupeSwatch = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), BorderBrush = new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1) };
            _loupeHex = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
            _loupeRgb = new TextBlock { FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)) };
            var txt = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            txt.Children.Add(_loupeHex);
            txt.Children.Add(_loupeRgb);
            var info = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 8, 2, 0) };
            info.Children.Add(_loupeSwatch);
            info.Children.Add(txt);
            var col = new StackPanel();
            col.Children.Add(imgBorder);
            col.Children.Add(info);
            _loupe = new Border { Child = col, Background = PanelBrush, CornerRadius = new CornerRadius(14), Padding = new Thickness(8), IsHitTestVisible = false };
            _canvas.Children.Add(_loupe);
        }

        private void MovePick(Point px)
        {
            if (_pixels == null) return;
            int x = (int)Math.Clamp(px.X, 0, _shot.PixelWidth - 1), y = (int)Math.Clamp(px.Y, 0, _shot.PixelHeight - 1);
            _pickPx = new Point(x, y);
            int half = LoupeCells / 2;
            _loupeBrush.Viewbox = new Rect(x - half, y - half, LoupeCells, LoupeCells);
            var c = ColorAt(x, y);
            _loupeSwatch.Background = new SolidColorBrush(c);
            _loupeHex.Text = Hex(c);
            _loupeRgb.Text = $"rgb({c.R}, {c.G}, {c.B})";
            // 放大鏡放在游標右下，靠邊就換邊
            double dx = x / ScaleX, dy = y / ScaleY;
            _loupe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var sz = _loupe.DesiredSize;
            double w = ActualWidth > 0 ? ActualWidth : Width, h = ActualHeight > 0 ? ActualHeight : Height;
            double lx = dx + 22, ly = dy + 22;
            if (lx + sz.Width > w - 4) lx = dx - 22 - sz.Width;
            if (ly + sz.Height > h - 4) ly = dy - 22 - sz.Height;
            Canvas.SetLeft(_loupe, lx);
            Canvas.SetTop(_loupe, ly);
        }

        private Color ColorAt(int x, int y)
        {
            int i = y * _stride + x * 4;
            return Color.FromRgb(_pixels[i + 2], _pixels[i + 1], _pixels[i]);
        }

        public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        private void FinishPick()
        {
            if (_pickPx.X < 0) return;
            var c = ColorAt((int)_pickPx.X, (int)_pickPx.Y);
            Close();
            ColorPicked?.Invoke(c);
        }

        /// <summary>自動測試：假裝框選了一塊</summary>
        internal void DebugSelect(Rect r) { _selRect = r; ShowSelection(r); ShowToolbar(); }
        /// <summary>自動測試：取色器移到某個點（DIP）</summary>
        internal void DebugPickAt(Point dip) => MovePick(ToPixel(dip));
    }
}
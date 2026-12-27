using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using IslandBar.Services;

namespace IslandBar
{
    /// <summary>
    /// 終端機複製：把終端機的內容整個列出來，一段一張卡片（一個指令＋輸出，或 Claude Code／Codex 對話裡的一則）。
    /// 點一段＝複製整段；拖曳＝複製框到的文字；Ctrl／Shift＋點＝多選。看到什麼就複製到什麼。
    /// 「安全貼上」先預覽剪貼簿，去掉結尾換行才貼回終端機，不會一貼就執行。
    /// </summary>
    public sealed class TerminalCopyWindow : Window
    {
        /// <summary>畫在文字框裡的一段：從第幾個字到第幾個字</summary>
        private sealed class Shown
        {
            public TerminalBlock b;
            public int start, end, cmdEnd;   // cmdEnd：指令那一行到哪（沒有指令就等於 start）
        }

        private readonly TerminalText.Result _src;
        private readonly Func<IntPtr, string, System.Threading.Tasks.Task<bool>> _paste;
        private readonly AppSettings _settings;
        private List<TerminalBlock> _blocks = new List<TerminalBlock>();
        private List<Shown> _shown = new List<Shown>();
        private readonly List<(Shown s, Rect r)> _rects = new List<(Shown, Rect)>();   // 現在看得到的卡片在哪
        private readonly HashSet<TerminalBlock> _picked = new HashSet<TerminalBlock>();
        private Shown _hover, _anchor;

        private readonly TextBox _text = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
            Padding = new Thickness(16, 12, 16, 12), Background = Brushes.Transparent, FontSize = 12.5, Cursor = Cursors.IBeam,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsInactiveSelectionHighlightEnabled = true, SelectionOpacity = 0.4
        };
        private readonly CardLayer _cards;
        private readonly StackPanel _chips = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
        private readonly Border _pill;
        private readonly TextBlock _pillText = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold };
        private readonly TextBox _search = new TextBox { Height = 28, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0), BorderThickness = new Thickness(1) };
        private readonly TextBlock _status = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) };
        private readonly TextBlock _empty = new TextBlock { FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        private Border _older1;
        private TextBlock _olderText, _copyText;
        private Grid _view;

        private static readonly FontFamily Mono = new FontFamily("Cascadia Mono, Cascadia Code, Consolas, Microsoft JhengHei UI");
        private const string Hint = "點一段＝複製整段　　拖曳＝複製框到的文字　　Ctrl＋點＝多選";

        public TerminalCopyWindow(TerminalText.Result src, Func<IntPtr, string, System.Threading.Tasks.Task<bool>> paste, AppSettings settings = null)
        {
            _src = src;
            _paste = paste;
            _settings = settings;
            Title = "終端機複製 — " + src.App;
            Width = 920; Height = 680; MinWidth = 560; MinHeight = 360;
            MaxHeight = Math.Max(360, SystemParameters.WorkArea.Height);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = DarkUi.Bg;
            Foreground = DarkUi.Fg;
            FontFamily = DarkUi.Text;
            ShowInTaskbar = true;
            Topmost = true;
            DarkUi.ApplyScrollBarStyle(this);
            SourceInitialized += (s, e) => DarkUi.DarkTitleBar(this);
            _text.FontFamily = Mono;
            _text.Foreground = DarkUi.Fg;
            TextBlock.SetLineHeight(_text, 18.5);
            _text.SelectionBrush = DarkUi.Accent;
            _status.Foreground = DarkUi.Dim;
            _empty.Foreground = DarkUi.Dim;

            var root = new Grid { Margin = new Thickness(14, 10, 14, 12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 上排：怎麼用、搜尋
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
            var searchHost = new Grid { Width = 230 };
            var ph = new TextBlock { Text = "搜尋（例如 error）…", Foreground = DarkUi.Dim, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontSize = 12.5 };
            _search.TextChanged += (s, e) => { ph.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Filter(); };
            searchHost.Children.Add(_search);
            searchHost.Children.Add(ph);
            DockPanel.SetDock(searchHost, Dock.Right);
            top.Children.Add(searchHost);
            top.Children.Add(new TextBlock { Text = Hint, FontSize = 12.5, Foreground = DarkUi.Fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            root.Children.Add(top);

            // 中間：卡片畫在下面，文字框蓋在上面（可以跨段拖曳），最上面是滑到的那一段的按鈕
            _cards = new CardLayer(this);
            _pill = new Border { Child = _pillText, Background = DarkUi.Accent, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 4, 12, 5), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            _pillText.Foreground = DarkUi.OnAccent;
            var floating = new Canvas { ClipToBounds = true };
            floating.Children.Add(_chips);
            floating.Children.Add(_pill);
            _view = new Grid { Background = Brushes.Transparent };
            _view.Children.Add(_cards);
            _view.Children.Add(_text);
            _view.Children.Add(_empty);
            _view.Children.Add(floating);
            var middle = new DockPanel();
            _older1 = Button("\uE70E", "", false, ShowOlder);
            _olderText = (TextBlock)((StackPanel)_older1.Child).Children[1];
            _older1.HorizontalAlignment = HorizontalAlignment.Center;
            _older1.Margin = new Thickness(0, 0, 0, 6);
            DockPanel.SetDock(_older1, Dock.Top);
            middle.Children.Add(_older1);
            middle.Children.Add(_view);
            Grid.SetRow(middle, 1);
            root.Children.Add(middle);

            // 下排：狀態、複製後關閉、安全貼上、重新整理、複製
            var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(right, Dock.Right);
            if (_settings != null)
                right.Children.Add(Toggle("複製後關閉", _settings.TerminalCloseAfterCopy, v => { _settings.TerminalCloseAfterCopy = v; try { _settings.Save(); } catch { } }, "點一段或框選複製後，視窗自己關掉"));
            right.Children.Add(Button("\uE77F", "安全貼上…", false, ShowSafePaste, "先看剪貼簿裡有什麼，去掉結尾換行再貼回終端機（不會一貼就執行）"));
            var refresh = Button("\uE72C", "重新整理", false, Reload, "重新讀取終端機的內容（F5）");
            refresh.Margin = new Thickness(8, 0, 0, 0);
            right.Children.Add(refresh);
            var copy = Button("\uE8C8", "複製全部", true, CopyButton, "選了就複製選的，沒選就複製全部（Enter）");
            _copyText = (TextBlock)((StackPanel)copy.Child).Children[1];
            copy.Margin = new Thickness(8, 0, 0, 0);
            right.Children.Add(copy);
            bottom.Children.Add(right);
            bottom.Children.Add(_status);
            Grid.SetRow(bottom, 2);
            root.Children.Add(bottom);

            Content = root;
            Loaded += (s, e) => { Build(); _text.Focus(); Activate(); };
            PreviewKeyDown += OnKey;
            _text.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) =>
            {
                Redraw();
                // 捲動時滑鼠沒動，但底下已經是另一段了
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_text.IsMouseOver && Mouse.LeftButton == MouseButtonState.Released) SetHover(At(Mouse.GetPosition(_text)));
                }), System.Windows.Threading.DispatcherPriority.Background);
            }));
            _text.SizeChanged += (s, e) => Redraw();
            _text.SelectionChanged += (s, e) => UpdateCopyButton();
            _text.PreviewMouseLeftButtonDown += OnDown;
            _text.PreviewMouseLeftButtonUp += OnUp;
            _view.PreviewMouseMove += (s, e) => Hover(e);
            _view.MouseLeave += (s, e) => SetHover(null);
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
            if (e.Key == Key.F5) { Reload(); e.Handled = true; return; }
            if (ctrl && e.Key == Key.F) { _search.Focus(); _search.SelectAll(); e.Handled = true; return; }
            if (!_text.IsKeyboardFocusWithin) return;   // 在搜尋、安全貼上裡打字
            if (e.Key == Key.Enter) { CopyButton(); e.Handled = true; }
            else if (ctrl && (e.Key == Key.C || e.Key == Key.Insert))
            {
                e.Handled = true;
                if (!CopyChosen()) SetStatus("先點一段，或拖曳框選要複製的文字", false);
            }
            else if (ctrl && e.Key == Key.A) ClearPicks();   // 文字框自己會全選
        }

        private bool _reloading;

        private async void Reload()
        {
            if (_reloading) return;
            _reloading = true;
            SetStatus("讀取中…", false);
            bool ok = false;
            try
            {
                // 在背景讀：終端機很忙或內容很長時，視窗不會卡住
                var read = System.Threading.Tasks.Task.Run(() => TerminalText.Read(_src.Hwnd));
                if (await System.Threading.Tasks.Task.WhenAny(read, System.Threading.Tasks.Task.Delay(8000)) == read)
                {
                    var r = await read;
                    if (!string.IsNullOrWhiteSpace(r.Text)) { _src.Text = r.Text; _src.Columns = r.Columns; ok = true; }
                }
                else _ = read.ContinueWith(x => _ = x.Exception, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
            }
            catch (Exception ex) { Log.Error("TerminalCopy.Reload", ex); }
            finally { _reloading = false; }
            if (!ok)
            {
                SetStatus("讀不到終端機的新內容（可能已經關掉或正在忙），上面還是上一次的", false);
                _status.Foreground = DarkUi.Warn;
                return;
            }
            Build();
            SetStatus($"已重新讀取（{DateTime.Now:HH:mm:ss}）", true);
        }

        private void SetStatus(string text, bool good)
        {
            _status.Text = text;
            _status.Foreground = good ? DarkUi.AccentText : DarkUi.Dim;
        }

        // ================================================================
        //  內容
        // ================================================================

        private const int FirstChars = 60_000;   // 先畫最近的這麼多字（幾十萬字一次畫會卡好幾秒）
        private int _limit = FirstChars;
        private int _older;                      // 前面還有幾段沒畫

        private void Build()
        {
            _blocks = TerminalText.Parse(_src.Text);
            _picked.Clear();
            _limit = FirstChars;
            Render(toEnd: true);
            SetStatus(_blocks.Count == 0 ? "" : $"共 {_blocks.Count} 段", false);
        }

        private List<TerminalBlock> Matching()
        {
            string q = _search.Text.Trim();
            return q.Length == 0 ? _blocks : _blocks.Where(b => b.FullText.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private void Render(bool toEnd)
        {
            var all = Matching();
            // 從最新的往前拿，拿到字數上限為止
            int from = all.Count, used = 0;
            var texts = new List<string>();
            while (from > 0)
            {
                string t = Shorten(all[from - 1].FullText);
                if (from < all.Count && used + t.Length > _limit) break;
                texts.Add(t);
                used += t.Length;
                from--;
            }
            texts.Reverse();
            _older = from;

            var sb = new StringBuilder();
            _shown = new List<Shown>();
            for (int i = 0; i < texts.Count; i++)
            {
                if (i > 0) sb.Append("\n\n");
                var b = all[from + i];
                var s = new Shown { b = b, start = sb.Length };
                sb.Append(texts[i]);
                s.end = sb.Length;
                s.cmdEnd = s.start + (b.Kind == BlockKind.Shell ? b.PromptLine.Length : 0);
                _shown.Add(s);
            }
            _hover = _anchor = null;
            _chips.Visibility = Visibility.Collapsed;
            _text.Text = sb.ToString();
            _older1.Visibility = _older > 0 ? Visibility.Visible : Visibility.Collapsed;
            _olderText.Text = $"顯示更早的內容（還有 {_older} 段）";
            _empty.Text = _blocks.Count == 0 ? "終端機裡沒有讀到文字" : all.Count == 0 ? $"找不到「{_search.Text.Trim()}」" : "";
            UpdateCopyButton();
            if (toEnd)
            {
                _text.UpdateLayout();
                _text.ScrollToEnd();
                Dispatcher.BeginInvoke(new Action(() => { _text.ScrollToEnd(); Redraw(); }), System.Windows.Threading.DispatcherPriority.Background);
            }
            else Redraw();
        }

        /// <summary>一段就好幾萬行的：中間不畫，複製整段還是完整的</summary>
        private static string Shorten(string t)
        {
            const int max = 40_000, head = 6_000, tail = 24_000;
            if (t.Length <= max) return t;
            int a = t.IndexOf('\n', head), z = t.LastIndexOf('\n', t.Length - tail);
            if (a < 0 || a > head * 2) a = head;
            if (z < a || z < t.Length - tail * 2) z = t.Length - tail;
            int lines = t.AsSpan(a, z - a).Count('\n');
            return t.Substring(0, a) + $"\n…（中間 {lines} 行沒有顯示；點這一段會複製完整的）…\n" + t.Substring(z).TrimStart('\n');
        }

        private void ShowOlder()
        {
            // 停在原本看的地方：從最後面數第幾個字
            int fromEnd = _text.Text.Length - Math.Max(0, VisibleChars().first);
            _limit *= 3;
            Render(toEnd: false);
            int target = Math.Max(0, _text.Text.Length - fromEnd);
            void Back()
            {
                // 很長的文字是慢慢排版的：先捲到最下面逼它排完，才問得到位置
                _text.ScrollToEnd();
                _text.UpdateLayout();
                var r = _text.GetRectFromCharacterIndex(target);
                if (!r.IsEmpty) _text.ScrollToVerticalOffset(Math.Max(0, _text.VerticalOffset + r.Top));
                _text.UpdateLayout();
                Redraw();
            }
            Back();
            Dispatcher.BeginInvoke(new Action(Back), System.Windows.Threading.DispatcherPriority.Background);
        }

        private System.Windows.Threading.DispatcherTimer _searchLater;

        /// <summary>打字停一下才搜尋</summary>
        private void Filter()
        {
            if (!IsLoaded) return;
            if (_searchLater == null)
            {
                _searchLater = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
                _searchLater.Tick += (s, e) =>
                {
                    _searchLater.Stop();
                    _picked.Clear();   // 之前選的可能已經看不到了
                    _limit = FirstChars;
                    Render(toEnd: true);
                    string q = _search.Text.Trim();
                    SetStatus(q.Length == 0 ? $"共 {_blocks.Count} 段" : $"{_shown.Count + _older} 段裡有「{q}」", false);
                };
            }
            _searchLater.Stop();
            _searchLater.Start();
        }

        // ================================================================
        //  卡片：畫在文字後面
        // ================================================================

        private sealed class CardLayer : FrameworkElement
        {
            private readonly TerminalCopyWindow _w;
            public CardLayer(TerminalCopyWindow w) { _w = w; IsHitTestVisible = false; ClipToBounds = true; }
            protected override void OnRender(DrawingContext dc) => _w.DrawCards(dc);
        }

        private void Redraw()
        {
            _cards.InvalidateVisual();
            Dispatcher.BeginInvoke(new Action(PlaceChips), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void DrawCards(DrawingContext dc)
        {
            _rects.Clear();
            if (_shown.Count == 0 || _text.ActualWidth < 40) return;
            try
            {
                var (c0, c1) = VisibleChars();
                if (c0 < 0) return;
                double w = Math.Max(10, _text.ActualWidth - (_text.ExtentHeight > _text.ViewportHeight ? 16 : 0) - 4);   // 右邊留給捲軸
                for (int i = FirstAt(c0); i < _shown.Count; i++)
                {
                    var s = _shown[i];
                    var a = _text.GetRectFromCharacterIndex(s.start);
                    var z = _text.GetRectFromCharacterIndex(Math.Max(s.start, s.end - 1), true);
                    if (a.IsEmpty) continue;
                    if (a.Top > _text.ActualHeight) break;   // 後面的都在畫面下面了
                    if (z.IsEmpty) z = a;
                    var r = new Rect(2, a.Top - 5, w, Math.Max(8, z.Bottom - a.Top + 10));
                    _rects.Add((s, r));
                    bool picked = _picked.Contains(s.b), hover = s == _hover;
                    var fill = s.b.Kind == BlockKind.User ? DarkUi.AccentSoft : hover ? DarkUi.Card : DarkUi.Panel;
                    dc.DrawRoundedRectangle(fill, picked ? new Pen(DarkUi.Accent, 2) : hover ? new Pen(DarkUi.Line, 1) : null, r, 9, 9);
                    if (s.cmdEnd > s.start)   // 指令那一行：左邊一條線，一眼看得出從哪開始
                    {
                        var e = _text.GetRectFromCharacterIndex(s.cmdEnd - 1, true);
                        if (!e.IsEmpty) dc.DrawRoundedRectangle(DarkUi.Accent, null, new Rect(7, a.Top + 1, 3, Math.Max(4, e.Bottom - a.Top - 2)), 1.5, 1.5);
                    }
                }
                string q = _search.Text.Trim();
                if (q.Length > 0)
                {
                    string all = _text.Text;
                    int n = 0;
                    for (int at = all.IndexOf(q, Math.Min(c0, all.Length), StringComparison.OrdinalIgnoreCase); at >= 0 && at < c1 && n++ < 300; at = at + q.Length < all.Length ? all.IndexOf(q, at + q.Length, StringComparison.OrdinalIgnoreCase) : -1)
                    {
                        var a = _text.GetRectFromCharacterIndex(at);
                        var z = _text.GetRectFromCharacterIndex(at + q.Length - 1, true);
                        if (a.IsEmpty || z.IsEmpty || Math.Abs(a.Top - z.Top) > 2) continue;
                        dc.PushOpacity(0.35);
                        dc.DrawRoundedRectangle(DarkUi.WarnFill, null, new Rect(a.Left - 1, a.Top, Math.Max(2, z.Right - a.Left + 2), a.Height), 3, 3);
                        dc.Pop();
                    }
                }
            }
            catch (Exception ex) { Log.Error("TerminalCopy.Draw", ex); }
        }

        /// <summary>
        /// 畫面上第一個和最後一個字。用座標問：自訂行距時，文字框「第幾行從第幾個字開始」會算錯
        /// </summary>
        private (int first, int last) VisibleChars()
        {
            int a = _text.GetCharacterIndexFromPoint(new Point(_text.Padding.Left + 1, 1), true);
            int z = _text.GetCharacterIndexFromPoint(new Point(Math.Max(1, _text.ActualWidth - 30), Math.Max(1, _text.ActualHeight - 1)), true);
            return (a, z < 0 ? _text.Text.Length : z + 1);
        }

        /// <summary>第一段結尾在這個字之後的</summary>
        private int FirstAt(int ch)
        {
            int lo = 0, hi = _shown.Count;
            while (lo < hi) { int mid = (lo + hi) / 2; if (_shown[mid].end < ch) lo = mid + 1; else hi = mid; }
            return lo;
        }

        private Shown At(Point p) => _rects.FirstOrDefault(x => x.r.Contains(p)).s;

        // ================================================================
        //  滑鼠：滑到哪段、點一下、拖曳
        // ================================================================

        private void Hover(MouseEventArgs e)
        {
            if (_chips.IsMouseOver) return;
            if (e.LeftButton == MouseButtonState.Pressed) { _chips.Visibility = Visibility.Collapsed; return; }   // 正在框選：按鈕不要擋著
            SetHover(At(e.GetPosition(_text)));
        }

        private void SetHover(Shown s)
        {
            if (s == _hover && (s == null || _chips.Visibility == Visibility.Visible)) return;
            _hover = s;
            _chips.Children.Clear();
            if (s != null)
            {
                if (s.b.Kind == BlockKind.Shell && s.b.Command.Length > 0 && s.b.Output.Count > 0)
                {
                    _chips.Children.Add(MiniChip("只複製指令", () => Copy(s.b.Command, "指令")));
                    _chips.Children.Add(MiniChip("只複製輸出", () => Copy(s.b.OutputText, "輸出")));
                }
                _chips.Children.Add(MiniChip("複製整段", () => { Pick(s); CopyChosen(); }));
            }
            _chips.Visibility = s == null ? Visibility.Collapsed : Visibility.Visible;
            Redraw();
        }

        private void PlaceChips()
        {
            if (_hover == null || _chips.Visibility != Visibility.Visible) return;
            var r = _rects.FirstOrDefault(x => x.s == _hover);
            if (r.s == null) { _chips.Visibility = Visibility.Collapsed; return; }
            _chips.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(_chips, Math.Max(0, r.r.Right - _chips.DesiredSize.Width - 6));
            Canvas.SetTop(_chips, Math.Max(4, r.r.Top + 4));
        }

        private Point _downAt;
        private bool _down;

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            _down = false;
            if (e.OriginalSource is DependencyObject d && IsInside<ScrollBar>(d)) return;
            var s = At(e.GetPosition(_text));
            var mod = Keyboard.Modifiers;
            if (s != null && mod.HasFlag(ModifierKeys.Control))
            {
                e.Handled = true;
                _text.Focus();
                _text.Select(_text.SelectionStart, 0);
                if (!_picked.Remove(s.b)) _picked.Add(s.b);
                _anchor = s;
                AfterPick();
                return;
            }
            if (s != null && mod.HasFlag(ModifierKeys.Shift) && _anchor != null && _text.SelectionLength == 0)
            {
                e.Handled = true;
                int a = _shown.IndexOf(_anchor), z = _shown.IndexOf(s);
                _picked.Clear();
                for (int i = Math.Min(a, z); i <= Math.Max(a, z); i++) _picked.Add(_shown[i].b);
                AfterPick();
                return;
            }
            _down = true;
            _downAt = e.GetPosition(_text);
            ClearPicks();
        }

        /// <summary>多選：每加一段，剪貼簿就跟著更新</summary>
        private void AfterPick()
        {
            Redraw();
            UpdateCopyButton();
            if (_picked.Count > 0) CopyChosen(keepOpen: true);
            else SetStatus("沒有選任何一段", false);
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            if (!_down) return;
            _down = false;
            var at = e.GetPosition(_text);
            // 等文字框自己把選取範圍算完
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_text.SelectionLength > 0) { CopyChosen(); return; }
                if (Math.Abs(at.X - _downAt.X) > 5 || Math.Abs(at.Y - _downAt.Y) > 5) return;
                var s = At(at);
                if (s == null) return;
                Pick(s);
                CopyChosen();
            }), System.Windows.Threading.DispatcherPriority.Input);
        }

        private void Pick(Shown s)
        {
            _text.Select(_text.SelectionStart, 0);
            _picked.Clear();
            _picked.Add(s.b);
            _anchor = s;
            Redraw();
            UpdateCopyButton();
        }

        private void ClearPicks()
        {
            if (_picked.Count == 0) return;
            _picked.Clear();
            Redraw();
            UpdateCopyButton();
        }

        private static bool IsInside<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null) { if (d is T) return true; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d); }
            return false;
        }

        // ================================================================
        //  複製
        // ================================================================

        private void UpdateCopyButton()
        {
            if (_copyText == null) return;
            _copyText.Text = _text.SelectionLength > 0 ? "複製選取的文字" : _picked.Count > 0 ? $"複製 {_picked.Count} 段" : "複製全部";
        }

        private void CopyButton()
        {
            if (CopyChosen()) return;
            var all = Matching();
            Copy(string.Join("\n\n", all.Select(b => b.FullText)), $"全部 {all.Count} 段");
        }

        /// <summary>複製框選的文字或選到的段落；都沒有就回 false</summary>
        private bool CopyChosen(bool keepOpen = false)
        {
            if (_text.SelectionLength > 0) { Copy(_text.SelectedText, "選取的文字", keepOpen); return true; }
            var chosen = _blocks.Where(_picked.Contains).ToList();
            if (chosen.Count == 0) return false;
            Copy(string.Join("\n\n", chosen.Select(b => b.FullText)), chosen.Count == 1 ? "整段" : $" {chosen.Count} 段", keepOpen);
            return true;
        }

        private void Copy(string text, string what, bool keepOpen = false)
        {
            if (string.IsNullOrEmpty(text)) { SetStatus("沒有東西可以複製", false); return; }
            try
            {
                text = text.Replace("\r\n", "\n");
                Conversion.FileOps.SetClipboardText(text.Replace("\n", "\r\n"));
                int lines = text.TrimEnd('\n').Split('\n').Length;
                SetStatus($"已複製{what}（{lines} 行、{text.Length} 字）", true);
                ShowPill($"✓ 已複製{what}");
                if (!keepOpen && _settings?.TerminalCloseAfterCopy == true) CloseSoon();
            }
            catch (Exception ex)
            {
                SetStatus("複製失敗：" + ex.Message, false);
                _status.Foreground = DarkUi.Warn;
            }
        }

        private async void CloseSoon()
        {
            await System.Threading.Tasks.Task.Delay(500);
            if (IsVisible) Close();
        }

        /// <summary>滑鼠旁邊跳一下「已複製」：眼睛在看那裡，不用去找下面的字</summary>
        private void ShowPill(string text)
        {
            _pillText.Text = text;
            _pill.Visibility = Visibility.Visible;
            _pill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var p = _view.IsMouseOver ? Mouse.GetPosition(_view) : new Point(_view.ActualWidth / 2, _view.ActualHeight - 60);
            Canvas.SetLeft(_pill, Math.Clamp(p.X + 14, 4, Math.Max(4, _view.ActualWidth - _pill.DesiredSize.Width - 20)));
            Canvas.SetTop(_pill, Math.Clamp(p.Y + 16, 4, Math.Max(4, _view.ActualHeight - _pill.DesiredSize.Height - 6)));
            var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(350)) { BeginTime = TimeSpan.FromMilliseconds(950) };
            fade.Completed += (s, e) => { if (_pill.Opacity < 0.01) _pill.Visibility = Visibility.Collapsed; };
            _pill.BeginAnimation(OpacityProperty, null);
            _pill.Opacity = 1;
            _pill.BeginAnimation(OpacityProperty, fade);
        }

        // ================================================================
        //  安全貼上
        // ================================================================

        private void ShowSafePaste()
        {
            string clip = "";
            try { if (Clipboard.ContainsText()) clip = Clipboard.GetText(); } catch { }
            if (string.IsNullOrEmpty(clip)) { _status.Text = "剪貼簿裡沒有文字"; return; }

            var overlay = new Border { Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)) };
            Grid.SetRowSpan(overlay, 3);
            var card = new Border { Background = DarkUi.Panel, CornerRadius = new CornerRadius(14), Padding = new Thickness(16), Margin = new Thickness(30), VerticalAlignment = VerticalAlignment.Center };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = "安全貼上", FontSize = 16, FontWeight = FontWeights.SemiBold });
            var warn = new TextBlock { Foreground = DarkUi.Warn, FontSize = 12, Margin = new Thickness(0, 6, 0, 8), TextWrapping = TextWrapping.Wrap };
            sp.Children.Add(warn);
            var box = new TextBox { FontFamily = Mono, FontSize = 12, Height = 220, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8) };
            sp.Children.Add(box);
            bool trimEnd = true, strip = HasPrompts(clip), oneLine = false;
            void Refresh()
            {
                string t = Transform(clip, trimEnd, strip, oneLine);
                box.Text = t;
                int lines = t.Replace("\r\n", "\n").Split('\n').Length;
                warn.Text = lines > 1
                    ? $"有 {lines} 行：貼到終端機後可能會一行一行直接執行。可以在下面修改，或合成一行。"
                    : (t.EndsWith("\n") ? "結尾有換行，貼上就會執行。" : "一行、結尾沒有換行：貼上後要自己按 Enter 才會執行。");
            }
            var opt = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            opt.Children.Add(Toggle("去掉結尾的換行（不會自己執行）", trimEnd, v => { trimEnd = v; Refresh(); }));
            opt.Children.Add(Toggle("去掉每行開頭的提示字元", strip, v => { strip = v; Refresh(); }, "從別人的教學複製的「$ npm install」「PS C:\\> dir」，前面的提示字元貼上會出錯"));
            opt.Children.Add(Toggle("多行合成一行（用 ; 連起來）", oneLine, v => { oneLine = v; Refresh(); }));
            sp.Children.Add(opt);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var body = (Grid)Content;
            btns.Children.Add(Button(null, "取消", false, () => body.Children.Remove(overlay)));
            var go = Button("\uE77F", "貼到終端機", true, async () =>
            {
                string t = box.Text;
                body.Children.Remove(overlay);
                try { Conversion.FileOps.SetClipboardText(t); } catch { }
                Hide();
                bool ok = await _paste(_src.Hwnd, t);
                if (!ok) { Show(); _status.Text = "沒辦法切回終端機，內容已經放在剪貼簿，請自己貼上"; return; }
                Close();
            });
            go.Margin = new Thickness(8, 0, 0, 0);
            btns.Children.Add(go);
            sp.Children.Add(btns);
            card.Child = sp;
            overlay.Child = card;
            body.Children.Add(overlay);
            Refresh();
        }

        private static bool HasPrompts(string text) => text.Replace("\r", "").Split('\n').Any(l => TerminalText.TryPrompt(l, out _, out _));

        public static string Transform(string text, bool trimEnd, bool stripPrompt, bool oneLine)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
            if (stripPrompt)
                lines = lines.Select(l => TerminalText.TryPrompt(l, out _, out string cmd) ? cmd : l).ToList();
            string t = oneLine
                ? string.Join("; ", lines.Select(l => l.Trim()).Where(l => l.Length > 0))
                : string.Join("\n", lines);
            if (trimEnd) t = t.TrimEnd('\n', '\r', ' ');
            return t.Replace("\n", "\r\n");
        }

        // ================================================================
        //  小元件
        // ================================================================

        private static Border MiniChip(string text, Action click)
        {
            var b = new Border { Child = new TextBlock { Text = text, FontSize = 12, Foreground = DarkUi.Fg }, Background = DarkUi.Card2, Padding = new Thickness(10, 4, 10, 5), CornerRadius = new CornerRadius(6), Margin = new Thickness(4, 0, 0, 0), Cursor = Cursors.Hand };
            b.MouseEnter += (s, e) => b.Background = DarkUi.Line;
            b.MouseLeave += (s, e) => b.Background = DarkUi.Card2;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; click(); };
            return b;
        }

        private static Border Button(string glyph, string text, bool accent, Action click, string tip = null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph ?? "", FontFamily = DarkUi.Icons, FontSize = 12, Foreground = accent ? DarkUi.OnAccent : DarkUi.Fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, glyph == null ? 0 : 6, 0) });
            sp.Children.Add(new TextBlock { Text = text, FontSize = 12.5, FontWeight = accent ? FontWeights.SemiBold : FontWeights.Normal, Foreground = accent ? DarkUi.OnAccent : DarkUi.Fg, VerticalAlignment = VerticalAlignment.Center });
            var bg = accent ? (Brush)DarkUi.Accent : DarkUi.Card;
            var b = new Border { Child = sp, Background = bg, Padding = new Thickness(14, 7, 14, 8), CornerRadius = new CornerRadius(9), Cursor = Cursors.Hand, ToolTip = tip };
            b.MouseEnter += (s, e) => b.Opacity = 0.88;
            b.MouseLeave += (s, e) => b.Opacity = 1;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; click(); };
            return b;
        }

        private static FrameworkElement Toggle(string text, bool value, Action<bool> changed, string tip = null)
        {
            var cb = new CheckBox { Content = new TextBlock { Text = text, Foreground = DarkUi.Fg, FontSize = 12.5 }, IsChecked = value, Margin = new Thickness(0, 4, 14, 6), VerticalAlignment = VerticalAlignment.Center, ToolTip = tip, Focusable = false };
            cb.Checked += (s, e) => changed(true);
            cb.Unchecked += (s, e) => changed(false);
            return cb;
        }

        /// <summary>自動測試</summary>
        internal void DebugSearch(string q) => _search.Text = q;
internal string DebugRows => $"畫了 {_shown.Count} 段、還沒畫 {_older} 段";
        internal TextBox DebugText => _text;
        internal string DebugStatus => _status.Text;
        /// <summary>第幾段在螢幕上的哪裡（實體像素）；看不到就回 null</summary>
        internal Rect? DebugRect(int index)
        {
            var r = _rects.FirstOrDefault(x => x.s == _shown[index]);
            if (r.s == null) return null;
            return new Rect(_text.PointToScreen(r.r.TopLeft), _text.PointToScreen(r.r.BottomRight));
        }
        internal int DebugCount => _shown.Count;
        internal string DebugTop() { int c = VisibleChars().first; return _text.Text.Substring(c, Math.Min(40, _text.Text.Length - c)); }
        internal void DebugOlder() => ShowOlder();
        /// <summary>畫面從上到下是不是都有卡片（段落之間的空隙不超過 40）</summary>
        internal bool DebugCovered()
        {
            double y = 0;
            foreach (var (_, r) in _rects) { if (r.Bottom < 0) continue; if (r.Top - y > 40) return false; y = r.Bottom; }
            return _text.ActualHeight - y < 40;
        }
        internal string DebugBlockText(int index) => _shown[index].b.FullText;
    }
}

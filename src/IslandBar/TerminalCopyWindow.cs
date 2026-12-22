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
    /// 終端機複製：把終端機／PowerShell 的內容依提示字元切成一塊一塊（每個指令＋它的輸出），
    /// 勾選要的區塊再複製（只要指令／只要輸出／兩個都要），也可以切到「全文」自由框選。
    /// 會自動去掉行尾空白、接回被視窗寬度折斷的長行；「安全貼上」先預覽剪貼簿，去掉結尾換行才貼回終端機，不會一貼就執行。
    /// </summary>
    public sealed class TerminalCopyWindow : Window
    {
        private readonly TerminalText.Result _src;
        private readonly Func<IntPtr, string, System.Threading.Tasks.Task<bool>> _paste;
        private List<TerminalBlock> _blocks;
        private readonly List<(TerminalBlock b, CheckBox cb, Border row)> _rows = new List<(TerminalBlock, CheckBox, Border)>();
        private readonly StackPanel _list = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        private readonly ScrollViewer _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly TextBox _full = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, BorderThickness = new Thickness(0), Padding = new Thickness(10),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 12.5
        };
        private readonly TextBox _search = new TextBox { Height = 28, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0), BorderThickness = new Thickness(1) };
        private readonly TextBlock _status = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        private Border _copyBtn;
        private TextBlock _copyText;
        private string _what = "both";     // both／cmd／out
        private bool _unwrap = true, _stripPrompt;
        private int _lastClicked = -1;
        private bool _fullMode;
        private Grid _body;

        private static readonly FontFamily Mono = new FontFamily("Cascadia Mono, Cascadia Code, Consolas, Microsoft JhengHei UI");

        public TerminalCopyWindow(TerminalText.Result src, Func<IntPtr, string, System.Threading.Tasks.Task<bool>> paste)
        {
            _src = src;
            _paste = paste;
            Title = "終端機複製 — " + src.App;
            Width = 760; Height = 600; MinWidth = 520; MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = DarkUi.Bg;
            Foreground = DarkUi.Fg;
            FontFamily = DarkUi.Text;
            ShowInTaskbar = true;
            Topmost = true;
            DarkUi.ApplyScrollBarStyle(this);
            SourceInitialized += (s, e) => DarkUi.DarkTitleBar(this);
            _full.FontFamily = Mono;
            _full.Background = DarkUi.Panel;
            _full.Foreground = DarkUi.Fg;
            _status.Foreground = DarkUi.Dim;

            var root = new Grid { Margin = new Thickness(14, 10, 14, 12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 上排：區塊／全文、搜尋、重新讀取
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10), LastChildFill = true };
            var modes = new StackPanel { Orientation = Orientation.Horizontal };
            Border blocksTab = null, fullTab = null;
            void SetMode(bool full)
            {
                _fullMode = full;
                blocksTab.Background = full ? Brushes.Transparent : DarkUi.Card2;
                fullTab.Background = full ? DarkUi.Card2 : Brushes.Transparent;
                _scroll.Visibility = full ? Visibility.Collapsed : Visibility.Visible;
                _full.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
                if (full) { _full.Text = TerminalText.Unwrap(_src.Text, _unwrap); _full.Focus(); _full.ScrollToEnd(); }
                UpdateCopyButton();
            }
            blocksTab = Tab("區塊", "依提示字元切好的每個指令", () => SetMode(false));
            fullTab = Tab("全文", "整個畫面的文字，用滑鼠自由框選，Ctrl＋C 複製", () => SetMode(true));
            modes.Children.Add(blocksTab);
            modes.Children.Add(fullTab);
            DockPanel.SetDock(modes, Dock.Left);
            top.Children.Add(modes);
            var reload = DarkUi.IconButton("\uE72C", "重新讀取終端機的內容", Reload, 30, 13);
            DockPanel.SetDock(reload, Dock.Right);
            top.Children.Add(reload);
            var searchHost = new Grid { Margin = new Thickness(12, 0, 6, 0) };
            var ph = new TextBlock { Text = "搜尋（例如 error）…", Foreground = DarkUi.Faint, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontSize = 12.5 };
            _search.TextChanged += (s, e) => { ph.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Filter(); };
            searchHost.Children.Add(_search);
            searchHost.Children.Add(ph);
            top.Children.Add(searchHost);
            root.Children.Add(top);

            // 中間
            _body = new Grid();
            Grid.SetRow(_body, 1);
            _scroll.Content = _list;
            _body.Children.Add(_scroll);
            _full.Visibility = Visibility.Collapsed;
            _body.Children.Add(_full);
            root.Children.Add(_body);

            // 選項
            var opts = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            opts.Children.Add(Segmented(new[] { ("指令＋輸出", "both"), ("只要指令", "cmd"), ("只要輸出", "out") }, _what, v => { _what = v; UpdateCopyButton(); }));
            opts.Children.Add(Toggle("接回折斷的長行", _unwrap, v => { _unwrap = v; if (_fullMode) _full.Text = TerminalText.Unwrap(_src.Text, _unwrap); }, "視窗太窄時一行會被折成好幾行，複製時接回去"));
            opts.Children.Add(Toggle("去掉提示字元", _stripPrompt, v => _stripPrompt = v, "複製指令時不要前面的「PS C:\\>」「user@host:~$」"));
            Grid.SetRow(opts, 2);
            root.Children.Add(opts);

            // 下排：狀態、安全貼上、複製
            var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(right, Dock.Right);
            var safe = Button("\uE77F", "安全貼上…", false, ShowSafePaste, "先看剪貼簿裡有什麼，去掉結尾換行再貼回終端機（不會一貼就執行）");
            right.Children.Add(safe);
            var refresh = Button("\uE72C", "重新整理", false, Reload, "重新讀取終端機的內容（F5）");
            refresh.Margin = new Thickness(8, 0, 0, 0);
            right.Children.Add(refresh);
            _copyBtn = Button("\uE8C8", "複製", true, CopySelected, "Enter");
            _copyText = (TextBlock)((StackPanel)_copyBtn.Child).Children[1];
            _copyBtn.Margin = new Thickness(8, 0, 0, 0);
            right.Children.Add(_copyBtn);
            bottom.Children.Add(right);
            bottom.Children.Add(_status);
            Grid.SetRow(bottom, 3);
            root.Children.Add(bottom);

            Content = root;
            Loaded += (s, e) => { SetMode(false); Build(); _scroll.ScrollToEnd(); Activate(); };
            PreviewKeyDown += OnKey;
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
            if (e.Key == Key.F5) { Reload(); e.Handled = true; return; }
            if (_fullMode || _search.IsKeyboardFocusWithin) return;
            if (e.Key == Key.Enter) { CopySelected(); e.Handled = true; }
            else if (e.Key == Key.A && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                bool all = _rows.Where(r => r.row.Visibility == Visibility.Visible).All(r => r.cb.IsChecked == true);
                foreach (var r in _rows) if (r.row.Visibility == Visibility.Visible) r.cb.IsChecked = !all;
                e.Handled = true;
            }
        }

        private bool _reloading;

        private async void Reload()
        {
            if (_reloading) return;
            _reloading = true;
            _status.Text = "讀取中…";
            _status.Foreground = DarkUi.Dim;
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
                _status.Text = "讀不到終端機的新內容（可能已經關掉或正在忙），下面還是上一次的";
                _status.Foreground = DarkUi.Warn;
                return;
            }
            Build();
            _scroll.ScrollToEnd();
            if (_fullMode) { _full.Text = TerminalText.Unwrap(_src.Text, _unwrap); _full.ScrollToEnd(); }
            _status.Text = $"已重新讀取（{DateTime.Now:HH:mm:ss}）";
            _status.Foreground = DarkUi.AccentText;
        }

        // ================================================================
        //  區塊
        // ================================================================

        private void Build()
        {
            _blocks = TerminalText.Split(_src.Text);
            _rows.Clear();
            _list.Children.Clear();
            // 內容很長時先畫最近的，舊的按「顯示更早的」或搜尋時才畫（一次畫幾千塊會卡好幾秒）
            _blocks.RemoveAll(b => b.IsPreamble && b.Output.Count == 0);
            _older = Math.Max(0, _blocks.Count - MaxFirst);
            _olderBtn = null;
            if (_older > 0)
            {
                _olderBtn = Button("\uE70E", "", false, () => ShowOlder(MaxFirst));
                _olderBtn.HorizontalAlignment = HorizontalAlignment.Center;
                _olderBtn.Margin = new Thickness(0, 0, 0, 8);
                _list.Children.Add(_olderBtn);
                UpdateOlderButton();
            }
            for (int i = _older; i < _blocks.Count; i++)
            {
                var row = MakeRow(_blocks[i]);
                _list.Children.Add(row.row);
                _rows.Add(row);
            }
            if (_rows.Count == 0)
                _list.Children.Add(new TextBlock { Text = "終端機裡沒有讀到文字。", Foreground = DarkUi.Dim, Margin = new Thickness(4, 20, 0, 0) });
            int cmds = _blocks.Count(b => !b.IsPreamble && !b.IsCurrent);
            _status.Text = cmds > 0 ? $"{cmds} 個指令・點區塊勾選，Shift＋點選一段，Ctrl＋A 全選" + (_older > 0 ? "（只含有顯示的）" : "") : "沒有找到提示字元，整段當成一塊；也可以切到「全文」自由框選";
            Filter();
            UpdateCopyButton();
        }

        private const int MaxFirst = 150;
        private int _older;            // 前面還有幾塊沒畫
        private Border _olderBtn;

        private void UpdateOlderButton()
        {
            if (_olderBtn == null) return;
            ((TextBlock)((StackPanel)_olderBtn.Child).Children[1]).Text = $"顯示更早的內容（還有 {_older} 塊）";
            _olderBtn.Visibility = _older > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>把更早的區塊畫出來，插在最前面</summary>
        private void ShowOlder(int count)
        {
            int from = Math.Max(0, _older - count);
            var add = new List<(TerminalBlock b, CheckBox cb, Border row)>();
            for (int i = from; i < _older; i++) add.Add(MakeRow(_blocks[i]));
            _older = from;
            for (int i = 0; i < add.Count; i++) _list.Children.Insert(1 + i, add[i].row);
            _rows.InsertRange(0, add);
            if (_lastClicked >= 0) _lastClicked += add.Count;
            UpdateOlderButton();
            Filter();
        }

        private static bool Matches(TerminalBlock b, string q) =>
            b.PromptLine.Contains(q, StringComparison.OrdinalIgnoreCase) || b.Output.Any(o => o.Replace("\u0001", "").Contains(q, StringComparison.OrdinalIgnoreCase));

        private (TerminalBlock b, CheckBox cb, Border row) MakeRow(TerminalBlock b)
        {
            var cb = new CheckBox { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 10, 0), Focusable = false };
            var col = new StackPanel();
            if (!b.IsPreamble)
            {
                var line = new TextBlock { FontFamily = Mono, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
                line.Inlines.Add(new System.Windows.Documents.Run(b.Prompt) { Foreground = DarkUi.Faint });
                line.Inlines.Add(new System.Windows.Documents.Run(b.IsCurrent && b.Command.Length == 0 ? "（目前這一行）" : b.Command) { Foreground = DarkUi.AccentText, FontWeight = FontWeights.SemiBold });
                col.Children.Add(line);
            }
            else col.Children.Add(new TextBlock { Text = "（第一個指令之前的內容）", Foreground = DarkUi.Dim, FontSize = 11.5 });

            var outLines = b.Output.Select(o => TerminalText.Unwrap(o, true)).ToList();
            const int preview = 8, MaxExpand = 400;
            TextBlock outText = null;
            if (outLines.Count > 0)
            {
                outText = new TextBlock
                {
                    FontFamily = Mono, FontSize = 12, Foreground = DarkUi.Fg, Opacity = 0.85, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
                    Text = string.Join("\n", outLines.Take(preview))
                };
                col.Children.Add(outText);
                if (outLines.Count > preview)
                {
                    var more = DarkUi.LinkButton($"展開（還有 {outLines.Count - preview} 行）");
                    more.FontSize = 11.5;
                    more.Margin = new Thickness(0, 4, 0, 0);
                    bool open = false;
                    more.MouseLeftButtonUp += (s, e) =>
                    {
                        e.Handled = true;
                        open = !open;
                        outText.Text = string.Join("\n", outLines.Take(open ? MaxExpand : preview)) +
                            (open && outLines.Count > MaxExpand ? $"\n…（太長，這裡只顯示前 {MaxExpand} 行；複製還是會複製全部 {outLines.Count} 行）" : "");
                        more.Text = open ? "收起" : $"展開（還有 {outLines.Count - preview} 行）";
                    };
                    col.Children.Add(more);
                }
            }

            // 右邊：這一塊單獨複製
            var quick = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Hidden };
            if (!b.IsPreamble && b.Command.Length > 0) quick.Children.Add(MiniChip("指令", () => CopyText(BlockText(b, "cmd"), "指令")));
            if (outLines.Count > 0) quick.Children.Add(MiniChip("輸出", () => CopyText(BlockText(b, "out"), "輸出")));
            if (!b.IsPreamble && outLines.Count > 0) quick.Children.Add(MiniChip("全部", () => CopyText(BlockText(b, "both"), "這一塊")));

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(cb);
            Grid.SetColumn(col, 1);
            grid.Children.Add(col);
            Grid.SetColumn(quick, 2);
            grid.Children.Add(quick);

            var row = new Border { Child = grid, Background = DarkUi.Panel, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 10, 10), Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand, BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent };
            if (b.IsCurrent) row.Opacity = 0.6;
            void Paint() => row.BorderBrush = cb.IsChecked == true ? DarkUi.Accent : Brushes.Transparent;
            cb.Checked += (s, e) => { Paint(); UpdateCopyButton(); };
            cb.Unchecked += (s, e) => { Paint(); UpdateCopyButton(); };
            row.MouseEnter += (s, e) => { row.Background = DarkUi.Card; quick.Visibility = Visibility.Visible; };
            row.MouseLeave += (s, e) => { row.Background = DarkUi.Panel; quick.Visibility = Visibility.Hidden; };
            row.MouseLeftButtonUp += (s, e) =>
            {
                int index = _rows.FindIndex(x => x.row == row);
                if (e.OriginalSource is DependencyObject d && IsInside<CheckBox>(d)) { _lastClicked = index; return; }
                bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                if (shift && _lastClicked >= 0)
                {
                    int a = Math.Min(_lastClicked, index), z = Math.Max(_lastClicked, index);
                    bool want = _rows[_lastClicked].cb.IsChecked == true;
                    for (int i = a; i <= z; i++) _rows[i].cb.IsChecked = want;
                }
                else cb.IsChecked = cb.IsChecked != true;
                _lastClicked = index;
            };
            return (b, cb, row);
        }

        private static bool IsInside<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null) { if (d is T) return true; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d); }
            return false;
        }

        private void Filter()
        {
            string q = _search.Text.Trim();
            // 要找的字在還沒畫的舊區塊裡：先畫到那裡
            if (q.Length > 0 && _older > 0)
            {
                int first = _blocks.FindIndex(0, _older, b => Matches(b, q));
                if (first >= 0) { ShowOlder(_older - first); return; }
            }
            foreach (var r in _rows)
            {
                bool show = q.Length == 0 || Matches(r.b, q);
                r.row.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }
            if (q.Length > 0)
            {
                var first = _rows.LastOrDefault(r => r.row.Visibility == Visibility.Visible);
                first.row?.BringIntoView();
            }
        }

        private string BlockText(TerminalBlock b, string what)
        {
            var sb = new StringBuilder();
            if (what != "out" && !b.IsPreamble && !(b.IsCurrent && b.Command.Length == 0))
                sb.Append(_stripPrompt ? b.Command : b.PromptLine).Append('\n');
            if (what != "cmd")
                foreach (var o in b.Output) sb.Append(TerminalText.Unwrap(o, _unwrap)).Append('\n');
            return sb.ToString().TrimEnd('\n');
        }

        private void UpdateCopyButton()
        {
            if (_copyText == null) return;
            if (_fullMode) { _copyText.Text = "複製選取的文字"; return; }
            int n = _rows.Count(r => r.cb.IsChecked == true);
            _copyText.Text = n == 0 ? "複製" : $"複製 {n} 塊";
            _copyBtn.Opacity = n == 0 ? 0.5 : 1;
        }

        private void CopySelected()
        {
            if (_fullMode)
            {
                string sel = _full.SelectedText;
                if (string.IsNullOrEmpty(sel)) { _status.Text = "先用滑鼠框選要複製的文字"; return; }
                CopyText(sel.Replace("\r\n", "\n").Replace("\n", "\r\n"), "選取的文字");
                return;
            }
            var chosen = _rows.Where(r => r.cb.IsChecked == true).Select(r => r.b).ToList();
            if (chosen.Count == 0) { _status.Text = "先點要複製的區塊（可以 Shift＋點選一段、Ctrl＋A 全選）"; return; }
            string sep = _what == "cmd" ? "\n" : "\n\n";
            string text = string.Join(sep, chosen.Select(b => BlockText(b, _what)).Where(t => t.Length > 0));
            CopyText(text, $"{chosen.Count} 塊");
        }

        private void CopyText(string text, string what)
        {
            if (string.IsNullOrEmpty(text)) { _status.Text = "沒有東西可以複製"; return; }
            try
            {
                Conversion.FileOps.SetClipboardText(text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
                int lines = text.Split('\n').Length;
                _status.Text = $"已複製{what}（{lines} 行、{text.Length} 字）";
                _status.Foreground = DarkUi.AccentText;
            }
            catch (Exception ex) { _status.Text = "複製失敗：" + ex.Message; }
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
            Grid.SetRowSpan(overlay, 4);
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

        private static Border Tab(string text, string tip, Action click)
        {
            var b = new Border { Child = new TextBlock { Text = text, FontSize = 12.5, Foreground = DarkUi.Fg }, Padding = new Thickness(14, 5, 14, 6), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand, ToolTip = tip, Margin = new Thickness(0, 0, 4, 0) };
            b.MouseLeftButtonUp += (s, e) => click();
            return b;
        }

        private static Border MiniChip(string text, Action click)
        {
            var b = new Border { Child = new TextBlock { Text = text, FontSize = 11, Foreground = DarkUi.Fg }, Background = DarkUi.Card2, Padding = new Thickness(8, 2, 8, 3), CornerRadius = new CornerRadius(6), Margin = new Thickness(4, 0, 0, 0), Cursor = Cursors.Hand, ToolTip = "只複製這一塊的" + text };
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

        private static FrameworkElement Segmented((string text, string value)[] items, string current, Action<string> changed)
        {
            var host = new Border { Background = DarkUi.Card, CornerRadius = new CornerRadius(9), Padding = new Thickness(3), Margin = new Thickness(0, 0, 12, 6) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var btns = new List<(Border b, string v)>();
            void Paint(string v) { foreach (var x in btns) x.b.Background = x.v == v ? DarkUi.Card2 : Brushes.Transparent; }
            foreach (var it in items)
            {
                var b = new Border { Child = new TextBlock { Text = it.text, FontSize = 12, Foreground = DarkUi.Fg }, Padding = new Thickness(10, 4, 10, 5), CornerRadius = new CornerRadius(7), Cursor = Cursors.Hand };
                string v = it.value;
                b.MouseLeftButtonUp += (s, e) => { Paint(v); changed(v); };
                btns.Add((b, v));
                sp.Children.Add(b);
            }
            Paint(current);
            host.Child = sp;
            return host;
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
        internal string DebugRows => $"畫了 {_rows.Count} 塊、看得到 {_rows.Count(r => r.row.Visibility == Visibility.Visible)} 塊、還沒畫 {_older} 塊";
    }
}

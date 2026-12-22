using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IslandBar.Conversion;
using IslandBar.Services;

namespace IslandBar
{
    /// <summary>
    /// 小工具：截圖工具列、取色器、終端機複製（快捷鍵、首頁「工具」小工具、系統匣都能叫出來）。
    /// </summary>
    public partial class MainWindow
    {
        private const int HotkeySnipId = 0xB008, HotkeyColorId = 0xB009, HotkeyTerminalId = 0xB00A;
        private string _snipHotkeyOn, _colorHotkeyOn, _terminalHotkeyOn;
        public string SnipHotkeyStatus { get; private set; } = "";
        public string ColorPickHotkeyStatus { get; private set; } = "";
        public string TerminalCopyHotkeyStatus { get; private set; } = "";

        private Window _snipWindow;
        private TerminalCopyWindow _terminalWindow;

        /// <summary>拍下滑鼠所在螢幕（先把自己的東西藏起來）；回傳截圖和那個螢幕的範圍（DIP）</summary>
        private async Task<(BitmapSource shot, Rect area)> CaptureScreenAtCursorAsync()
        {
            double islandOpacity = Island.Opacity, fabOpacity = FabBar.Opacity;
            double stripOpacity = _strip?.Opacity ?? 1;
            try
            {
                Island.Opacity = 0;
                FabBar.Opacity = 0;
                if (_strip != null) _strip.Opacity = 0;
                await Task.Delay(160);
                var mon = Monitors.AtCursor();
                var b = mon == null ? System.Windows.Forms.Screen.PrimaryScreen.Bounds
                    : new System.Drawing.Rectangle((int)mon.Bounds.X, (int)mon.Bounds.Y, (int)mon.Bounds.Width, (int)mon.Bounds.Height);
                BitmapSource shot;
                using (var bmp = new System.Drawing.Bitmap(b.Width, b.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                        g.CopyFromScreen(b.Left, b.Top, 0, 0, bmp.Size);
                    IntPtr h = bmp.GetHbitmap();
                    try
                    {
                        shot = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        shot.Freeze();
                    }
                    finally { DeleteObject(h); }
                }
                var area = mon?.BoundsDip ?? new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
                return (shot, area);
            }
            finally
            {
                Island.Opacity = islandOpacity;
                FabBar.Opacity = fabOpacity;
                if (_strip != null) _strip.Opacity = stripOpacity;
            }
        }

        // ================================================================
        //  截圖工具列
        // ================================================================

        public async void StartSnip()
        {
            if (_snipWindow != null) { try { _snipWindow.Activate(); } catch { } return; }
            try
            {
                if (_mode == IslandMode.Expanded) { SetMode(IslandMode.Compact); await Task.Delay(120); }
                var (shot, area) = await CaptureScreenAtCursorAsync();
                var win = new SnipWindow(shot, area, SnipWindow.SnipMode.Snip);
                _snipWindow = win;
                win.Closed += (s, e) => { if (_snipWindow == win) _snipWindow = null; };
                win.ActionChosen += (action, bmp) => _ = OnSnipActionAsync(action, bmp);
                win.Show();
            }
            catch (Exception ex)
            {
                Log.Error("Snip", ex);
                ShowNotice("截圖失敗：" + ex.Message, TimeSpan.FromSeconds(5));
            }
        }

        private async Task OnSnipActionAsync(string action, BitmapSource bmp)
        {
            try
            {
                switch (action)
                {
                    case "image":
                        _ignoreClip = false;
                        if (!bmp.IsFrozen && bmp.CanFreeze) bmp.Freeze();
                        bool copied = await ClipboardWriter.SetImageAsync(bmp);
                        ShowHud(GText, null, null, copied ? $"已複製圖片 {bmp.PixelWidth}×{bmp.PixelHeight}" : "複製失敗：剪貼簿正被別的程式佔用，請再試一次", TimeSpan.FromSeconds(3));
                        return;
                    case "save":
                        SaveSnip(bmp);
                        return;
                }

                // 下面都要先識字
                ShowNotice("識字中…", TimeSpan.FromSeconds(3));
                string text = await OcrOps.RecognizeAsync(SnipWindow.ToPng(bmp));
                text = (text ?? "").Trim();
                if (text.Length == 0) { ShowNotice("框起來的地方沒有辨識到文字", TimeSpan.FromSeconds(3)); return; }
                switch (action)
                {
                    case "text":
                    {
                        _ignoreClip = false;
                        FileOps.SetClipboardText(text);
                        string preview = text.Replace("\r", "").Replace("\n", " ");
                        if (preview.Length > 24) preview = preview.Substring(0, 24) + "…";
                        ShowHud(GText, null, null, $"已複製 {text.Length} 字：{preview}", TimeSpan.FromSeconds(4));
                        break;
                    }
                    case "search":
                    {
                        string q = text.Replace("\r", " ").Replace("\n", " ");
                        if (q.Length > 300) q = q.Substring(0, 300);
                        OpenUrl("https://www.google.com/search?q=" + Uri.EscapeDataString(q));
                        break;
                    }
                    case "translate":
                        await TranslateTextAsync(text);
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Snip." + action, ex);
                ShowNotice("失敗：" + ex.Message, TimeSpan.FromSeconds(5));
            }
        }

        private void SaveSnip(BitmapSource bmp)
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "IslandBar 截圖");
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "截圖存檔",
                Filter = "PNG 圖片|*.png|JPEG 圖片|*.jpg",
                FileName = $"截圖 {DateTime.Now:yyyy-MM-dd HHmmss}.png",
                InitialDirectory = Directory.Exists(dir) ? dir : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            };
            if (dlg.ShowDialog() != true) return;
            BitmapEncoder enc = dlg.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || dlg.FileName.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(dlg.FileName)) enc.Save(fs);
            ShowHud(GText, null, null, "已存檔：" + Path.GetFileName(dlg.FileName), TimeSpan.FromSeconds(3));
        }

        private static void OpenUrl(string url)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("OpenUrl", ex); }
        }

        /// <summary>把一段文字丟給「畫面翻譯」的同一套 AI 翻譯（結果顯示在摘要小卡）</summary>
        public async Task TranslateTextAsync(string text)
        {
            _summaryCts?.Cancel();
            var cts = _summaryCts = new CancellationTokenSource();
            var cap = ScreenSummary.ForSelection(GetForegroundWindowHandle());
            cap.App = "截圖";
            cap.Title = "框選的文字";
            var card = EnsureSummaryCard();
            card.Begin(cap.Describe(), true);
            if (!card.IsVisible) card.Show();
            card.Reposition();
            _lastCap = cap;
            _lastText = text;
            await RunAiAsync(card, true, cap, text, 0, cts.Token);
        }

        // ================================================================
        //  取色器
        // ================================================================

        public async void StartColorPicker()
        {
            if (_snipWindow != null) { try { _snipWindow.Activate(); } catch { } return; }
            try
            {
                if (_mode == IslandMode.Expanded) { SetMode(IslandMode.Compact); await Task.Delay(120); }
                var (shot, area) = await CaptureScreenAtCursorAsync();
                var win = new SnipWindow(shot, area, SnipWindow.SnipMode.Pick);
                _snipWindow = win;
                win.Closed += (s, e) => { if (_snipWindow == win) _snipWindow = null; };
                win.ColorPicked += OnColorPicked;
                win.Show();
            }
            catch (Exception ex)
            {
                Log.Error("ColorPicker", ex);
                ShowNotice("取色失敗：" + ex.Message, TimeSpan.FromSeconds(5));
            }
        }

        private void OnColorPicked(Color c)
        {
            string hex = SnipWindow.Hex(c);
            try
            {
                _ignoreClip = false;
                FileOps.SetClipboardText(hex);
            }
            catch (Exception ex) { ShowNotice("複製失敗：" + ex.Message, TimeSpan.FromSeconds(3)); return; }
            var recent = _settings.RecentColors ?? new System.Collections.Generic.List<string>();
            recent.Remove(hex);
            recent.Insert(0, hex);
            while (recent.Count > 12) recent.RemoveAt(recent.Count - 1);
            _settings.RecentColors = recent;
            try { _settings.Save(); } catch { }
            ShowHud("\uEF3C", null, null, $"已複製 {hex}　rgb({c.R}, {c.G}, {c.B})", TimeSpan.FromSeconds(4));
            HudGlyph.Foreground = new SolidColorBrush(c);
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4.2) };
            t.Tick += (s, e) => { t.Stop(); HudGlyph.ClearValue(System.Windows.Controls.TextBlock.ForegroundProperty); };
            t.Start();
        }

        // ================================================================
        //  終端機複製
        // ================================================================

        public async void StartTerminalCopy()
        {
            try
            {
                if (_terminalWindow != null) { _terminalWindow.Close(); _terminalWindow = null; }
                TrackForeground();
                IntPtr hwnd = TerminalText.FindTerminal(_lastExternalForeground);
                if (hwnd == IntPtr.Zero)
                {
                    ShowNotice("沒有找到終端機視窗（Windows Terminal、PowerShell、命令提示字元）", TimeSpan.FromSeconds(4));
                    return;
                }
                ShowNotice("讀取終端機內容…", TimeSpan.FromSeconds(2));
                var result = await Task.Run(() =>
                {
                    // UI Automation 放在自己的 MTA 執行緒（不卡畫面，也不會跟自己的視窗互鎖）
                    TerminalText.Result r = null;
                    var th = new Thread(() => { try { r = TerminalText.Read(hwnd); } catch (Exception ex) { r = new TerminalText.Result { Hwnd = hwnd, Error = ex.Message }; } });
                    th.SetApartmentState(ApartmentState.MTA);
                    th.IsBackground = true;
                    th.Start();
                    th.Join(TimeSpan.FromSeconds(8));
                    return r ?? new TerminalText.Result { Hwnd = hwnd, Error = "讀太久了" };
                });
                Log.Write($"TerminalCopy: {result.App} how={result.How} chars={result.Text?.Length ?? 0} err={result.Error}");
                if (string.IsNullOrWhiteSpace(result.Text))
                {
                    ShowNotice("讀不到這個終端機的文字：" + result.Error, TimeSpan.FromSeconds(5));
                    return;
                }
                var win = new TerminalCopyWindow(result, async (target, text) =>
                {
                    _ignoreClip = true;
                    return await PasteIntoAsync(target);
                });
                _terminalWindow = win;
                win.Closed += (s, e) => { if (_terminalWindow == win) _terminalWindow = null; };
                win.Show();
            }
            catch (Exception ex)
            {
                Log.Error("TerminalCopy", ex);
                ShowNotice("終端機複製失敗：" + ex.Message, TimeSpan.FromSeconds(5));
            }
        }

        // ================================================================
        //  自動測試用
        // ================================================================

        internal async Task<SnipWindow> DebugOpenSnip(bool pick)
        {
            var (shot, area) = await CaptureScreenAtCursorAsync();
            var win = new SnipWindow(shot, area, pick ? SnipWindow.SnipMode.Pick : SnipWindow.SnipMode.Snip);
            win.Show();
            return win;
        }

        internal void DebugHome(string profile, bool editing, bool gallery)
        {
            _settings.HomeProfile = profile;
            _homeEditing = editing;
            _homeGallery = gallery;
            DebugExpand("home");
            BuildHome();
        }
    }
}
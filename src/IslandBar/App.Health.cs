using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IslandBar.Conversion;
using IslandBar.Services;

namespace IslandBar
{
    /// <summary>
    /// 健康檢查（CI 用）：IslandBar.exe --health-test 資料夾
    /// · 記憶體：把每個定時工作連續跑很多次，看私有記憶體有沒有一直長
    /// · 檔案轉換：每種檔案、輪盤上每一格都真的跑一次
    /// · 終端機複製：很長的內容要多久才畫好
    /// </summary>
    public partial class App
    {
        private async void RunHealthTest(string dir)
        {
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "health.txt");
            var log = new StringBuilder();
            void Out(string s) { log.AppendLine(s); try { File.WriteAllText(file, log.ToString()); } catch { } }
            try
            {
                await Task.Delay(8000);
                try { await HealthConvert(Out); } catch (Exception ex) { Out("convert ERROR " + ex); }
                try { await HealthTerminal(Out); } catch (Exception ex) { Out("terminal ERROR " + ex); }
                try { await HealthSmallScreen(Out); } catch (Exception ex) { Out("small ERROR " + ex); }
                try { await HealthMemory(Out); } catch (Exception ex) { Out("memory ERROR " + ex); }
                Out("== done");
            }
            catch (Exception ex) { Out("ERROR " + ex); }
            Shutdown();
        }

        // ---------------- 記憶體 ----------------

        private static double PrivateMb()
        {
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            using var p = Process.GetCurrentProcess();
            return p.PrivateMemorySize64 / 1048576.0;
        }

        private async Task HealthMemory(Action<string> Out)
        {
            Out("== 記憶體（每一輪之後的私有 MB；一直長＝漏）");
            async Task Run(string name, int rounds, int per, Func<int, Task> work)
            {
                for (int i = 0; i < Math.Min(300, per); i++) await work(i);   // 先熱身，只看之後有沒有繼續長
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                double first = PrivateMb();
                var line = new StringBuilder($"{name}: {first:0.0}");
                var sw = Stopwatch.StartNew();
                double last = first;
                for (int r = 0; r < rounds; r++)
                {
                    for (int i = 0; i < per; i++) await work(r * per + i + 1);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    last = PrivateMb();
                    line.Append($" → {last:0.0}");
                }
                double kb = (last - first) * 1024 / (rounds * per);
                Out($"{line}  ｜每次 {kb:0.00} KB，{sw.ElapsedMilliseconds / (double)(rounds * per):0.0} ms");
            }

            await Run("空轉", 4, 5, _ => Task.Delay(300));
            await Run("量工作列（舊：逐個讀）", 4, 600, _ => Task.Run(() => { TaskbarStrip.MeasureTaskbar("left", 0, cached: false); }));
            await Run("量工作列（新：一次讀完）", 4, 600, _ => Task.Run(() => { TaskbarStrip.MeasureTaskbar("left", 0); }));
            await Run("工作列指紋", 5, 400, _ => { TaskbarStrip.TaskbarFingerprint(); return Task.CompletedTask; });
            _settings.IslandPlacement = "taskbar";
            _window.ApplySettings(_settings);
            await Task.Delay(3000);
            var strip = _window.TaskbarStripWindow;
            if (strip != null)
            {
                await Run("工作列重排", 3, 400, async i =>
                {
                    strip.DebugLayout(400 + i % 7);
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                });
                await Run("工作列實際執行（秒）", 5, 12, _ => Task.Delay(1000));
            }
            else Out("沒有工作列那條");
        }

        // ---------------- 終端機複製 ----------------

        private async Task HealthTerminal(Action<string> Out)
        {
            Out("== 終端機複製（很長的內容）");
            var sb = new StringBuilder();
            for (int i = 0; i < 1500; i++)
            {
                sb.Append("PS C:\\Users\\me> git log --stat ").Append(i).Append('\n');
                for (int j = 0; j < 12; j++) sb.Append("  src/IslandBar/File").Append(j).Append(".cs | 12 ++++++------ some output\n");
            }
            // 先開一個小的：第一次開視窗本來就比較慢，不算在裡面
            var warm = Stopwatch.StartNew();
            var w0 = new TerminalCopyWindow(new TerminalText.Result { App = "測試", Text = "PS C:\\> dir\nhi\nPS C:\\> " }, (h, t) => Task.FromResult(true));
            w0.Show();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Out($"很短的內容（第一次開）：{warm.ElapsedMilliseconds} ms");
            w0.Close();
            warm.Restart();
            var blocks = TerminalText.Split(sb.ToString());
            Out($"切區塊：{warm.ElapsedMilliseconds} ms，{blocks.Count} 塊");
            var sw = Stopwatch.StartNew();
            var w = new TerminalCopyWindow(new TerminalText.Result { App = "測試", Text = sb.ToString() }, (h, t) => Task.FromResult(true));
            w.Show();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Out($"{sb.Length} 字、1500 個指令：{sw.ElapsedMilliseconds} ms 畫好");
            sw.Restart();
            w.DebugSearch("--stat 3");
            await Task.Delay(260);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Out($"搜尋最舊的內容：{sw.ElapsedMilliseconds} ms，{w.DebugRows}");
            w.Close();
        }

        /// <summary>面板比螢幕大（手機遠端桌面）：以前算位置會當掉</summary>
        private async Task HealthSmallScreen(Action<string> Out)
        {
            Out("== 螢幕比面板小");
            double scale = _settings.Scale; var edge = _settings.AlongEdge; var pos = _settings.Position;
            try
            {
                foreach (var p in Enum.GetValues<IslandPosition>())
                {
                    _settings.IslandPlacement = "top"; _settings.Scale = 1.6; _settings.AlongEdge = 0.2; _settings.Position = p;
                    try
                    {
                        _window.ApplySettings(_settings);
                        await Task.Delay(300);
                        double cx = _window.Left + _window.Width / 2, cy = _window.Top + _window.Height / 2;
                        Out($"{p}: ✓ 視窗中心 {cx:0},{cy:0}（螢幕 {SystemParameters.PrimaryScreenWidth:0}×{SystemParameters.PrimaryScreenHeight:0}，面板最寬 {_window.DebugPanelHalf * 2:0}）");
                    }
                    catch (Exception ex) { Out($"{p}: ✗ {ex.GetType().Name} {ex.Message}"); }
                }
            }
            finally { _settings.Scale = scale; _settings.AlongEdge = edge; _settings.Position = pos; _window.ApplySettings(_settings); }
        }

        // ---------------- 檔案轉換 ----------------

        private async Task HealthConvert(Action<string> Out)
        {
            Out("== 檔案轉換");
            string root = Path.Combine(Path.GetTempPath(), "ib health 測試");
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.CreateDirectory(root);
            string P(string n) => Path.Combine(root, n);

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 640, 400));
                dc.DrawRectangle(Brushes.Teal, null, new Rect(20, 250, 200, 120));
                dc.DrawText(new FormattedText("Hello IslandBar 12345", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 44, Brushes.Black, 1), new Point(30, 60));
            }
            var bmp = new RenderTargetBitmap(640, 400, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            void SaveImg(BitmapEncoder enc, string path) { enc.Frames.Add(BitmapFrame.Create(bmp)); using var fs = File.Create(path); enc.Save(fs); }
            SaveImg(new JpegBitmapEncoder(), P("照片 1.jpg"));
            SaveImg(new PngBitmapEncoder(), P("圖 2.png"));
            // 2 秒的聲音
            using (var bw = new BinaryWriter(File.Create(P("聲音.wav"))))
            {
                int n = 44100 * 2;
                bw.Write(Encoding.ASCII.GetBytes("RIFF")); bw.Write(36 + n * 4); bw.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); bw.Write(16);
                bw.Write((short)1); bw.Write((short)2); bw.Write(44100); bw.Write(44100 * 4); bw.Write((short)4); bw.Write((short)16);
                bw.Write(Encoding.ASCII.GetBytes("data")); bw.Write(n * 4);
                for (int i = 0; i < n; i++) { short v = (short)(Math.Sin(i * 2 * Math.PI * 440 / 44100) * 8000); bw.Write(v); bw.Write(v); }
            }
            File.WriteAllText(P("筆記.txt"), "hello");
            var sets = new List<(string name, List<string> files)>
            {
                ("圖片 jpg", new List<string> { P("照片 1.jpg") }),
                ("圖片 多張", new List<string> { P("照片 1.jpg"), P("圖 2.png") }),
                ("音訊 wav", new List<string> { P("聲音.wav") }),
                ("其他 txt", new List<string> { P("筆記.txt") }),
            };
            try
            {
                var pdf = await ImageOps.ToPdf(new[] { P("照片 1.jpg"), P("圖 2.png") }, null);
                File.Copy(pdf.OutputPath, P("文件 a.pdf")); File.Copy(pdf.OutputPath, P("文件 b.pdf"));
                sets.Add(("PDF 單檔", new List<string> { P("文件 a.pdf") }));
                sets.Add(("PDF 多檔", new List<string> { P("文件 a.pdf"), P("文件 b.pdf") }));
                File.WriteAllText(P("壞檔.pdf"), "not a pdf");
                sets.Add(("PDF 有壞檔", new List<string> { P("文件 a.pdf"), P("壞檔.pdf"), P("文件 b.pdf") }));
            }
            catch (Exception ex) { Out("做不出測試 PDF：" + ex.Message); }
            try
            {
                var comp = new global::Windows.Media.Editing.MediaComposition();
                var img = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(P("照片 1.jpg"));
                comp.Clips.Add(await global::Windows.Media.Editing.MediaClip.CreateFromImageFileAsync(img, TimeSpan.FromSeconds(3)));
                var snd = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(P("聲音.wav"));
                comp.BackgroundAudioTracks.Add(await global::Windows.Media.Editing.BackgroundAudioTrack.CreateFromFileAsync(snd));
                var folder = await global::Windows.Storage.StorageFolder.GetFolderFromPathAsync(root);
                var outF = await folder.CreateFileAsync("影片.mp4", global::Windows.Storage.CreationCollisionOption.ReplaceExisting);
                var why = await comp.RenderToFileAsync(outF);
                Out("測試影片：" + why);
                sets.Add(("影片 mp4", new List<string> { P("影片.mp4") }));
                File.Copy(P("影片.mp4"), P("影片 b.mp4"));
                sets.Add(("影片 多檔", new List<string> { P("影片.mp4"), P("影片 b.mp4") }));
            }
            catch (Exception ex) { Out("做不出測試影片（影片轉換沒測到）：" + ex.GetType().Name + " " + ex.Message.Trim()); }

            int ok = 0, bad = 0;
            foreach (var (name, files) in sets)
            {
                var (p1, p2) = ConvertCatalog.For(files);
                foreach (var a in p1.Concat(p2 ?? new List<WheelAction>()))
                {
                    var sw = Stopwatch.StartNew();
                    string res;
                    try
                    {
                        var t = a.Run(files, new Progress<double>());
                        if (await Task.WhenAny(t, Task.Delay(60000)) != t) { res = "✗ 超過 60 秒"; bad++; }
                        else
                        {
                            var r = await t;
                            bool exists = r?.OutputPath == null || File.Exists(r.OutputPath) || Directory.Exists(r.OutputPath);
                            long len = r?.OutputPath != null && File.Exists(r.OutputPath) ? new FileInfo(r.OutputPath).Length : -1;
                            bool good = exists && len != 0;
                            res = (good ? "✓ " : "✗ ") + (r?.OutputPath != null ? Path.GetFileName(r.OutputPath) + (len >= 0 ? $" {len}B" : "（資料夾）") : "") + " " + r?.Message;
                            if (good) ok++; else bad++;
                        }
                    }
                    catch (Exception ex) { res = "✗ " + ex.GetType().Name + ": " + ex.Message.Trim().Replace("\r\n", " "); bad++; }
                    Out($"[{name}] {a.Label}: {res}  {sw.ElapsedMilliseconds} ms");
                }
            }
            Out($"轉換：成功 {ok}、失敗 {bad}");
        }
    }
}

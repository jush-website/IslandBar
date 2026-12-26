using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace IslandBar
{
    public partial class App
    {
        [DllImport("user32.dll", EntryPoint = "SetCursorPos")] private static extern bool ShotCursor(int x, int y);
        [DllImport("user32.dll", EntryPoint = "mouse_event")] private static extern void ShotMouse(uint flags, int dx, int dy, uint data, UIntPtr extra);

        /// <summary>自動測試：真的把 CPU 吃滿，看動態島有沒有說對是誰、點下去有沒有開工作管理員</summary>
        private async Task SlowPcShots(string dir, StringBuilder log)
        {
            var hogs = new System.Collections.Generic.List<System.Diagnostics.Process>();
            var oldIgnore = _settings.SlowPcIgnore;
            var taskmgrs = System.Diagnostics.Process.GetProcessesByName("Taskmgr").Select(x => x.Id).ToHashSet();
            Services.SlowPc.Culprit found = null;
            string balloon = null;
            int count = 0;
            void OnFound(Services.SlowPc.Culprit c) { found = c; count++; }
            void OnBalloon(string t) => balloon = t;
            Services.SlowPc.Found += OnFound;
            _window.SlowPcRaised += OnBalloon;
            try
            {
                Services.SlowPc.WarmupMs = 0;
                _window.DebugCompact();
                ShotCursor(5, 5);
                for (int i = 0; i < Environment.ProcessorCount + 1; i++)
                    hogs.Add(System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe", "-NoProfile -Command \"$t=[Environment]::TickCount; while([Environment]::TickCount - $t -lt 150000){}\"") { UseShellExecute = false, CreateNoWindow = true }));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (found == null && sw.Elapsed.TotalSeconds < 110) await Task.Delay(200);
                await Task.Delay(900);
                log.AppendLine($"{(found?.Name == "powershell" ? "✓" : "✗")} CPU 吃滿 {sw.Elapsed.TotalSeconds:0} 秒後：{found?.Text ?? "沒有說"}（{found?.Why}）");
                bool visible = _window.IslandVisual.Visibility == Visibility.Visible;
                log.AppendLine($"{(visible && balloon == null ? "✓" : "✗")} 動態島有跳出來：{_window.IslandVisual.Visibility}，Windows 通知 {balloon ?? "沒有用"}");
                var sb = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                using (var bmp = new System.Drawing.Bitmap(sb.Width, 220))
                {
                    using (var gfx = System.Drawing.Graphics.FromImage(bmp)) gfx.CopyFromScreen(sb.Left, sb.Bottom - 220, 0, 0, bmp.Size);
                    bmp.Save(Path.Combine(dir, "slowpc-notice.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                if (visible)
                {
                    var isl = _window.IslandVisual;
                    var at = isl.PointToScreen(new Point(isl.ActualWidth / 2, isl.ActualHeight / 2));
                    ShotCursor((int)at.X, (int)at.Y); await Task.Delay(300);
                    ShotMouse(0x0002, 0, 0, 0, UIntPtr.Zero); await Task.Delay(60); ShotMouse(0x0004, 0, 0, 0, UIntPtr.Zero);
                    System.Diagnostics.Process tm = null;
                    for (int i = 0; i < 100 && tm == null; i++) { await Task.Delay(200); tm = System.Diagnostics.Process.GetProcessesByName("Taskmgr").FirstOrDefault(x => !taskmgrs.Contains(x.Id)); }
                    log.AppendLine($"{(tm != null ? "✓" : "✗")} 點提示會開工作管理員");
                    try { tm?.Kill(); } catch { }
                }
                ShotCursor(5, 5);
                await Task.Delay(20000);
                log.AppendLine($"{(count == 1 ? "✓" : "✗")} CPU 還是滿的，沒有一直重複說（共 {count} 次）");
                foreach (var h in hogs) try { h.Kill(); } catch { }
                OpenSettings("notify", "電腦變慢");
                await Task.Delay(1800);
                Save(_hub.CurrentContent, Path.Combine(dir, "settings-slowpc.png"));
                _hub.Hide();
            }
            catch (Exception ex) { log.AppendLine("✗ 電腦變慢測試：" + ex); }
            finally
            {
                Services.SlowPc.Found -= OnFound;
                _window.SlowPcRaised -= OnBalloon;
                foreach (var h in hogs) { try { if (!h.HasExited) h.Kill(); } catch { } h.Dispose(); }
                _settings.SlowPcIgnore = oldIgnore;
                _window.DebugCompact();
                await Task.Delay(500);
            }
        }

        /// <summary>自動測試：工作列上真的用滑鼠拖曳換位置、點一下還是點擊；1～5 個裝置的電量各拍一張</summary>
        private async Task TaskbarDragShots(string dir, StringBuilder log)
        {
            void Shot(string name)
            {
                var sb = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                using var bmp = new System.Drawing.Bitmap(sb.Width, 90);
                using (var gfx = System.Drawing.Graphics.FromImage(bmp)) gfx.CopyFromScreen(sb.Left, sb.Bottom - 90, 0, 0, bmp.Size);
                bmp.Save(Path.Combine(dir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            var keepItems = _settings.TaskbarItems;
            var keepPriority = _settings.TaskbarPriority;
            try
            {
                _settings.TaskbarItems = new() { "battery", "cpu", "music", "net", "energy", "clip", "settings" };
                _settings.TaskbarPriority = new();
                foreach (int n in new[] { 1, 2, 3, 4, 99 })
                {
                    _window.DebugBatteries("ring", n);
                    _window.ApplySettings(_settings);
                    await Task.Delay(1800);
                    Shot($"taskbar-battery-{(n == 99 ? 5 : n)}");
                }
                _window.DebugBatteries("ring", 2);
                _window.ApplySettings(_settings);
                await Task.Delay(1800);
                var strip = _window.TaskbarStripWindow;
                string Now() => string.Join(",", strip.DebugIds);

                async Task Drag(int from, int to, int steps, string shot)
                {
                    var a = strip.DebugCenter(from);
                    // 要跨過的那幾個加起來多寬，就拖多遠（多一點點，手不會剛好）
                    double far = Enumerable.Range(Math.Min(from, to), Math.Abs(to - from) + 1).Where(i => i != from).Sum(i => strip.DebugWidth(i)) + 5;
                    if (to < from) far = -far;
                    ShotCursor((int)a.X, (int)a.Y); await Task.Delay(250);
                    ShotMouse(0x0002, 0, 0, 0, UIntPtr.Zero); await Task.Delay(60);
                    for (int i = 1; i <= steps; i++) { ShotCursor((int)(a.X + far * i / steps), (int)a.Y); await Task.Delay(10 + steps); }
                    if (shot != null) { await Task.Delay(1300); Shot(shot); }   // 停一下：每秒的更新不能把拖到一半的弄掉
                    ShotCursor((int)(a.X + far) + Math.Sign(far), (int)a.Y + 2);   // 放開的瞬間手還在動
                    ShotMouse(0x0004, 0, 0, 0, UIntPtr.Zero); await Task.Delay(500);
                }
                void Check(string what, bool ok) => log.AppendLine($"{(ok ? "✓" : "✗")} {what}：{Now()}｜優先 {string.Join(",", _settings.TaskbarPriority)}｜動態島 {_window.IslandVisual.Visibility}");

                string start = Now();
                log.AppendLine("拖曳前：" + start);
                int last = strip.DebugIds.Count - 1;
                if (last < 2) { log.AppendLine("✗ 項目太少，沒辦法測拖曳"); return; }
                string first = strip.DebugIds[0], third = strip.DebugIds[2];
                await Drag(0, 2, 16, "taskbar-dragging");
                Check("第 1 個往右拖到第 3 個", strip.DebugIds[2] == first && strip.DebugIds.Count == last + 1 && _window.IslandVisual.Visibility != Visibility.Visible);
                Shot("taskbar-dragged");
                await Drag(2, 0, 3, null);
                Check("再快速拖回來", Now() == start && _window.IslandVisual.Visibility != Visibility.Visible);
                await Drag(last, 0, 10, null);
                Check("最後一個拖到最前面，看得到的項目沒有少", strip.DebugIds.OrderBy(x => x).SequenceEqual(start.Split(',').OrderBy(x => x)) && Now() != start);
                // 連續拖很多次：偶爾拖不動、被當成點擊，用起來會很煩
                int bad = 0;
                var rnd = new Random(7);
                for (int k = 0; k < 120; k++)
                {
                    var ids = strip.DebugIds;
                    int f = rnd.Next(ids.Count), t = (f + 1 + rnd.Next(ids.Count - 1)) % ids.Count;
                    var expect = ids.ToList(); expect.RemoveAt(f); expect.Insert(t, ids[f]);
                    strip.DebugDragCancel = "";
                    await Drag(f, t, 1 + rnd.Next(12), null);
                    if (strip.DebugIds.SequenceEqual(expect) && _window.IslandVisual.Visibility != Visibility.Visible) continue;
                    bad++;
                    log.AppendLine($"  第 {k + 1} 次 {f}→{t}：應該是 {string.Join(",", expect)}，結果 {Now()}，動態島 {_window.IslandVisual.Visibility}，中斷：{strip.DebugDragCancel}");
                    ShotCursor(5, 5); _window.DebugCompact(); await Task.Delay(700);
                }
                Check($"連續拖 120 次，失敗 {bad} 次", bad == 0);
                var p = strip.DebugCenter(strip.DebugIds.IndexOf(third));
                ShotCursor((int)p.X, (int)p.Y); await Task.Delay(200);
                string beforeClick = Now();
                ShotMouse(0x0002, 0, 0, 0, UIntPtr.Zero); await Task.Delay(60); ShotCursor((int)p.X + 2, (int)p.Y); await Task.Delay(30); ShotMouse(0x0004, 0, 0, 0, UIntPtr.Zero);
                await Task.Delay(1200);
                Check("點一下（手抖 2 px）還是打開", _window.IslandVisual.Visibility == Visibility.Visible && Now() == beforeClick);
                ShotCursor(5, 5);
                _window.DebugCompact();
                await Task.Delay(700);

                // 設定頁的清單：拖把手換順序；在工作列上拖，清單也要跟著換
                OpenSettings("appearance", "顯示什麼");
                await Task.Delay(1500);
                System.Collections.Generic.List<FrameworkElement> Grips()
                {
                    var found = new System.Collections.Generic.List<FrameworkElement>();
                    void Walk(DependencyObject d)
                    {
                        if (d is System.Windows.Controls.Border { Tag: "grip" } g) found.Add(g);
                        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++) Walk(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
                    }
                    Walk(_hub.CurrentContent);
                    return found;
                }
                string Shown() => string.Join(",", Grips().Select(g => { DependencyObject d = g; while (d != null && !(d is System.Windows.Controls.StackPanel { Tag: string })) d = System.Windows.Media.VisualTreeHelper.GetParent(d); return (d as FrameworkElement)?.Tag as string; }));
                var before = _settings.TaskbarItems.ToList();
                var grips = Grips();
                var g0 = grips[0].PointToScreen(new Point(13, 13));
                var g1 = grips[1].PointToScreen(new Point(13, 13));
                ShotCursor((int)g0.X, (int)g0.Y); await Task.Delay(250);
                ShotMouse(0x0002, 0, 0, 0, UIntPtr.Zero); await Task.Delay(60);
                for (int i = 1; i <= 12; i++) { ShotCursor((int)g0.X, (int)(g0.Y + (g1.Y - g0.Y) * i / 12)); await Task.Delay(25); }
                await Task.Delay(300);
                Save(_hub.CurrentContent, Path.Combine(dir, "settings-dragging.png"));
                ShotMouse(0x0004, 0, 0, 0, UIntPtr.Zero); await Task.Delay(1500);
                var want = before.ToList(); (want[0], want[1]) = (want[1], want[0]);
                Check("設定清單：第 1 個拖到第 2 個，" + Shown(), _settings.TaskbarItems.SequenceEqual(want) && Shown() == string.Join(",", want) && _settings.TaskbarPriority.Count == 0);
                await Drag(0, 1, 10, null);
                Check("在工作列上拖，設定清單跟著換，" + Shown(), !_settings.TaskbarItems.SequenceEqual(want) && Shown() == string.Join(",", _settings.TaskbarItems));
                ShotCursor(5, 5);
                _hub.Hide();
                await Task.Delay(500);
            }
            catch (Exception ex) { log.AppendLine("✗ 拖曳測試：" + ex); }
            finally
            {
                _settings.TaskbarItems = keepItems;
                _settings.TaskbarPriority = keepPriority;
                _window.ApplySettings(_settings);
                await Task.Delay(1500);
            }
        }
    }
}

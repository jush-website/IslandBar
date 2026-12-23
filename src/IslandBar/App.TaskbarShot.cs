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
                    var b = strip.DebugCenter(to);
                    int over = to > from ? 14 : -14;   // 稍微拖過頭一點
                    ShotCursor((int)a.X, (int)a.Y); await Task.Delay(250);
                    ShotMouse(0x0002, 0, 0, 0, UIntPtr.Zero); await Task.Delay(60);
                    for (int i = 1; i <= steps; i++) { ShotCursor((int)(a.X + (b.X + over - a.X) * i / steps), (int)a.Y); await Task.Delay(25); }
                    if (shot != null) { await Task.Delay(1300); Shot(shot); }   // 停一下：每秒的更新不能把拖到一半的弄掉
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
                var p = strip.DebugCenter(strip.DebugIds.IndexOf(third));
                ShotCursor((int)p.X, (int)p.Y); await Task.Delay(200);
                string beforeClick = Now();
                ShotMouse(0x0002, 0, 0, 0, UIntPtr.Zero); await Task.Delay(60); ShotCursor((int)p.X + 2, (int)p.Y); await Task.Delay(30); ShotMouse(0x0004, 0, 0, 0, UIntPtr.Zero);
                await Task.Delay(1200);
                Check("點一下（手抖 2 px）還是打開", _window.IslandVisual.Visibility == Visibility.Visible && Now() == beforeClick);
                ShotCursor(5, 5);
                _window.DebugCompact();
                await Task.Delay(700);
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

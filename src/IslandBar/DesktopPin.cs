using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;

namespace IslandBar
{
    /// <summary>
    /// 把視窗「釘在桌面」：一直維持在最下層（桌布／桌面圖示之上、所有一般視窗之下），像桌面小工具；
    /// 按 Win＋D 顯示桌面時，桌面會被 Windows 拉到所有視窗上面，這時才把小工具移到桌面上面，回來再放回最下層。
    ///
    /// 以前是把「擁有者」設成檔案總管的桌面視窗（Progman）。那樣雖然簡單，但 Windows 會把兩個程式的
    /// 輸入佇列綁在一起：檔案總管一忙，IslandBar 整個畫面就跟著卡住（最長看過 40 秒）；檔案總管重開時小工具還會一起不見。
    /// </summary>
    internal static class DesktopPin
    {
        private const int WM_WINDOWPOSCHANGING = 0x0046;
        private const uint SWP_NOZORDER = 0x0004;
        private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS
        {
            public IntPtr hwnd, hwndInsertAfter;
            public int x, y, cx, cy;
            public uint flags;
        }

        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc p, IntPtr l);

        private static readonly List<IntPtr> Pinned = new List<IntPtr>();
        /// <summary>現在是「顯示桌面」：小工具要在桌面上面，不要硬壓到最下層</summary>
        private static volatile bool _raised;
        private static IntPtr _host;

        private static readonly HwndSourceHook Hook = (IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == WM_WINDOWPOSCHANGING && l != IntPtr.Zero && !_raised)
            {
                var pos = Marshal.PtrToStructure<WINDOWPOS>(l);
                pos.hwndInsertAfter = HWND_BOTTOM;
                pos.flags &= ~SWP_NOZORDER;
                Marshal.StructureToPtr(pos, l, false);
            }
            return IntPtr.Zero;
        };

        public static void Pin(Window w)
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            var src = HwndSource.FromHwnd(hwnd);
            src?.RemoveHook(Hook);
            src?.AddHook(Hook);
            lock (Pinned) if (!Pinned.Contains(hwnd)) { Pinned.Add(hwnd); w.Closed += (s, e) => { lock (Pinned) Pinned.Remove(hwnd); }; }
            if (_raised) ZOrder.ToTop(hwnd); else ZOrder.ToBottom(hwnd);
        }

        public static void Unpin(Window w)
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            HwndSource.FromHwnd(hwnd)?.RemoveHook(Hook);
            lock (Pinned) Pinned.Remove(hwnd);
        }

        /// <summary>
        /// （背景執行緒：每秒、以及前景視窗一換就呼叫）桌面有沒有被拉到小工具上面。
        /// 只讀疊放順序，不會送訊息給檔案總管，所以它卡住時這裡也不會卡。
        /// </summary>
        public static void Watch()
        {
            IntPtr[] all;
            lock (Pinned) all = Pinned.ToArray();
            if (all.Length == 0) return;
            var host = DesktopHost();
            if (host == IntPtr.Zero) return;   // 檔案總管正在重開
            long now = Environment.TickCount64;
            if (now < _restUntil) return;
            if (!_raised)
            {
                bool under = false;
                foreach (var h in all) if (NativeMethods.IsWindowVisible(h) && ZOrder.IsAbove(host, h)) { under = true; break; }
                if (!under) return;
                _raised = true;
                foreach (var h in all) ZOrder.ToTop(h);
            }
            else
            {
                // 桌面還在一般程式視窗上面就維持；有程式視窗回到桌面上面＝顯示桌面結束
                if (!AppWindowAbove(host)) return;
                _raised = false;
                foreach (var h in all) ZOrder.ToBottom(h);
            }
            // 保險：短時間內一直切來切去，代表這台電腦的疊放順序跟預期不同，先停一分鐘不要一直閃
            _flips = now - _lastFlip < 3000 ? _flips + 1 : 0;
            _lastFlip = now;
            if (_flips >= 6) { _flips = 0; _restUntil = now + 60_000; Log.Write("DesktopPin: 疊放順序一直在變，先停一分鐘"); }
        }

        private static long _lastFlip, _restUntil;
        private static int _flips;

        public static string DebugState => $"raised={_raised} pinned={Pinned.Count}";

        /// <summary>放桌面圖示的那個最上層視窗（Progman；有些桌布模式會是某個 WorkerW）</summary>
        private static IntPtr DesktopHost()
        {
            if (_host != IntPtr.Zero && FindWindowEx(_host, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return _host;
            var progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero && FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return _host = progman;
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (NativeMethods.GetClassName(h) == "WorkerW" && FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return _host = found != IntPtr.Zero ? found : progman;
        }

        /// <summary>桌面上面有沒有一般的程式視窗（最上層的工具視窗、工作列、IslandBar 自己的不算）</summary>
        private static bool AppWindowAbove(IntPtr host)
        {
            int guard = 0;
            for (var h = ZOrder.Prev(host); h != IntPtr.Zero && guard++ < 3000; h = ZOrder.Prev(h))
            {
                if (!NativeMethods.IsWindowVisible(h) || NativeMethods.IsIconic(h)) continue;
                long ex = NativeMethods.GetWindowLong(h, NativeMethods.GWL_EXSTYLE);
                if ((ex & (NativeMethods.WS_EX_TOOLWINDOW | 0x8 /* WS_EX_TOPMOST */)) != 0) continue;
                NativeMethods.GetWindowThreadProcessId(h, out uint pid);
                if (pid == (uint)Environment.ProcessId) continue;
                if (ZOrder.Cloaked(h)) continue;
                if (!NativeMethods.GetWindowRect(h, out var r) || r.Right - r.Left < 50 || r.Bottom - r.Top < 50) continue;
                string cls = NativeMethods.GetClassName(h) ?? "";
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow") continue;
                return true;
            }
            return false;
        }
    }
}

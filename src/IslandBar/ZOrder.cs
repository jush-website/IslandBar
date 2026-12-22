using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace IslandBar
{
    /// <summary>
    /// 視窗疊放順序的小工具。這裡的每個呼叫都不會等別的程式回應，任何執行緒都能用：
    /// 以前每秒在畫面執行緒上重設一次「最上層」，現在改成在背景看，真的被蓋住才動。
    /// </summary>
    internal static class ZOrder
    {
        private const uint GW_HWNDNEXT = 2, GW_HWNDPREV = 3;
        private const long WS_EX_TOPMOST = 0x00000008L;
        internal const uint SWP_ASYNCWINDOWPOS = 0x4000;
        private const uint Quiet = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS;

        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

        /// <summary>選單、提示框、輸入法候選字：只會出現一下，本來就該在最上面，不要去跟它們搶</summary>
        private static readonly HashSet<string> Transient = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "#32768", "tooltips_class32", "IME", "MSCTFIME UI", "Microsoft.UI.Content.PopupWindowSiteBridge", "Xaml_WindowedPopupClass", "SysShadow"
        };

        /// <summary>有沒有別的程式的視窗疊在上面、而且真的蓋到</summary>
        public static bool Covered(IntPtr hwnd)
        {
            if (!NativeMethods.GetWindowRect(hwnd, out var me)) return false;
            int guard = 0;
            for (var h = GetWindow(hwnd, GW_HWNDPREV); h != IntPtr.Zero && guard++ < 300; h = GetWindow(h, GW_HWNDPREV))
            {
                if (!NativeMethods.IsWindowVisible(h)) continue;
                if (!NativeMethods.GetWindowRect(h, out var r)) continue;
                if (r.Left >= me.Right || r.Right <= me.Left || r.Top >= me.Bottom || r.Bottom <= me.Top) continue;
                NativeMethods.GetWindowThreadProcessId(h, out uint pid);
                if (pid == (uint)Environment.ProcessId) continue;
                if (Cloaked(h)) continue;
                if (Transient.Contains(NativeMethods.GetClassName(h) ?? "")) continue;
                return true;
            }
            return false;
        }

        /// <summary>被蓋住、或「最上層」屬性不見了，才重新放到最上面（不等待，不會被別的程式拖住）</summary>
        public static bool KeepOnTop(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindowVisible(hwnd)) return false;
            bool top = (NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
            if (top && !Covered(hwnd)) return false;
            return NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, Quiet);
        }

        public static void ToTop(IntPtr hwnd) => NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, Quiet);
        public static void ToBottom(IntPtr hwnd) => NativeMethods.SetWindowPos(hwnd, new IntPtr(1) /* HWND_BOTTOM */, 0, 0, 0, 0, Quiet);

        /// <summary>a 是不是疊在 b 的上面（都是最上層的視窗時，從 b 往上找）</summary>
        public static bool IsAbove(IntPtr a, IntPtr b)
        {
            int guard = 0;
            for (var h = GetWindow(b, GW_HWNDPREV); h != IntPtr.Zero && guard++ < 3000; h = GetWindow(h, GW_HWNDPREV))
                if (h == a) return true;
            return false;
        }

        public static IntPtr Next(IntPtr h) => GetWindow(h, GW_HWNDNEXT);
        public static IntPtr Prev(IntPtr h) => GetWindow(h, GW_HWNDPREV);

        /// <summary>視窗還在、但被 Windows 藏起來（別的虛擬桌面、暫停的市集程式）</summary>
        public static bool Cloaked(IntPtr h) => DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int c, 4) == 0 && c != 0;
    }
}

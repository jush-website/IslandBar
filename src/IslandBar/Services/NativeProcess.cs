using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace IslandBar.Services
{
    /// <summary>
    /// 直接跟 Windows 問程序的事：有哪些程序、命令列、開了哪些連接埠。
    /// 以前是每分鐘開一次 PowerShell 來問（一次要一秒多的 CPU、一百多 MB 記憶體，而且沒裝 Antigravity 的電腦也照開）。
    /// </summary>
    internal static class NativeProcess
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] private static extern bool Process32First(IntPtr snap, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] private static extern bool Process32Next(IntPtr snap, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int length, out int returned);
        [DllImport("iphlpapi.dll")] private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int tableClass, int reserved);

        /// <summary>執行檔名稱符合條件的程序</summary>
        public static List<(int pid, string name)> Find(Func<string, bool> match)
        {
            var list = new List<(int, string)>();
            IntPtr snap = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return list;
            try
            {
                var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
                for (bool ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e))
                    if (match(e.szExeFile ?? "")) list.Add(((int)e.th32ProcessID, e.szExeFile));
            }
            finally { CloseHandle(snap); }
            return list;
        }

        /// <summary>程序的完整命令列；讀不到（權限不足、已經結束）傳回 null</summary>
        public static string CommandLine(int pid)
        {
            IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return null;
            IntPtr buf = IntPtr.Zero;
            try
            {
                NtQueryInformationProcess(h, 60 /* ProcessCommandLineInformation */, IntPtr.Zero, 0, out int size);
                if (size <= 0 || size > 1 << 20) return null;
                buf = Marshal.AllocHGlobal(size);
                if (NtQueryInformationProcess(h, 60, buf, size, out _) != 0) return null;
                // UNICODE_STRING：長度（位元組）、最大長度、（對齊）、字串指標
                int bytes = (ushort)Marshal.ReadInt16(buf);
                IntPtr text = Marshal.ReadIntPtr(buf, IntPtr.Size);
                return text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text, bytes / 2);
            }
            catch { return null; }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                CloseHandle(h);
            }
        }

        /// <summary>這個程序正在監聽哪些 TCP 連接埠（IPv4 與 IPv6）</summary>
        public static List<int> ListeningPorts(int pid)
        {
            var ports = new List<int>();
            Read(2 /* AF_INET */, 24, 8, 20);
            Read(23 /* AF_INET6 */, 56, 20, 52);
            return ports;

            void Read(int family, int rowSize, int portAt, int pidAt)
            {
                int size = 0;
                GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 3 /* OWNER_PID_LISTENER */, 0);
                for (int attempt = 0; attempt < 3 && size > 0; attempt++)
                {
                    IntPtr buf = Marshal.AllocHGlobal(size += 2048);   // 查大小跟真正讀取之間可能又多幾個連線
                    try
                    {
                        uint r = GetExtendedTcpTable(buf, ref size, false, family, 3, 0);
                        if (r == 122 /* ERROR_INSUFFICIENT_BUFFER */) continue;
                        if (r != 0) return;
                        int n = Marshal.ReadInt32(buf);
                        for (int i = 0; i < n; i++)
                        {
                            IntPtr row = buf + 4 + i * rowSize;
                            if (Marshal.ReadInt32(row, pidAt) != pid) continue;
                            int raw = Marshal.ReadInt32(row, portAt);
                            int port = ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);   // 網路位元組順序
                            if (port > 0 && !ports.Contains(port)) ports.Add(port);
                        }
                        return;
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
        }
    }
}

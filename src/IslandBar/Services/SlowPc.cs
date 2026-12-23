using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace IslandBar.Services
{
    /// <summary>
    /// 整台電腦變很慢的時候，把當下最吃 CPU、記憶體、硬碟的程式寫進記錄檔，事後才查得出來是誰。
    /// 只記程式名稱和用量，不記視窗標題、命令列、檔案。平常完全不花力氣：靠每秒本來就會做的取樣花多久來判斷。
    /// </summary>
    internal static class SlowPc
    {
        /// <summary>平常一次取樣約 1 ms；一分鐘內有三次超過一秒，就當作整台電腦變慢了。記過一次後 10 分鐘內不再記</summary>
        internal sealed class Detector
        {
            private const int SlowMs = 1000, Times = 3, WindowMs = 60_000, QuietMs = 600_000;
            private readonly Queue<long> _slow = new Queue<long>();
            private long _quietUntil = long.MinValue;

            public bool Add(long now, long tookMs)
            {
                if (tookMs < SlowMs) return false;
                lock (_slow)
                {
                    _slow.Enqueue(now);
                    while (_slow.Count > 0 && now - _slow.Peek() > WindowMs) _slow.Dequeue();
                    return _slow.Count >= Times && Claim(now);
                }
            }

            /// <summary>現在可以記嗎（可以的話，接下來 10 分鐘就不能再記）</summary>
            public bool Claim(long now)
            {
                lock (_slow)
                {
                    if (now < _quietUntil) return false;
                    _quietUntil = now + QuietMs;
                    _slow.Clear();
                    return true;
                }
            }
        }

        internal struct Proc
        {
            public long Pid, Created, CpuTicks, PrivateBytes, IoBytes;
            public uint HardFaults;
            public string Name;
        }

        private static readonly Detector Watch = new Detector();
        private static readonly long StartedAt = Environment.TickCount64;

        /// <summary>（背景）每次取樣完回報花了多久</summary>
        public static void Sampled(long ms)
        {
            long now = Environment.TickCount64;
            if (now - StartedAt < 120_000) return;   // 剛開機、剛啟動本來就忙
            if (Watch.Add(now, ms)) Record($"讀系統數字花了 {ms} ms（平常約 1 ms）");
        }

        /// <summary>（看門狗）畫面卡住了</summary>
        public static void Stuck(long ms)
        {
            if (Watch.Claim(Environment.TickCount64)) Record($"動態島的畫面 {ms / 1000} 秒沒有回應");
        }

        private static void Record(string why)
        {
            // 自己開一個優先權高一點的執行緒：電腦很忙時排隊等執行緒池，等到的時候已經過去了
            new Thread(() =>
            {
                try
                {
                    var a = Snapshot();
                    var sw = Stopwatch.StartNew();
                    Thread.Sleep(3000);
                    var b = Snapshot();
                    Log.Write($"SlowPc: 電腦變很慢（{why}）｜{Memory()}｜{Summarize(a, b, sw.Elapsed.TotalSeconds, Environment.ProcessorCount)}");
                }
                catch (Exception ex) { Log.Error("SlowPc", ex); }
            })
            { IsBackground = true, Name = "IslandBar slow-pc", Priority = ThreadPriority.AboveNormal }.Start();
        }

        /// <summary>兩次快照之間誰用得最多。同名的程式（例如十幾個 python）加在一起算</summary>
        internal static string Summarize(IReadOnlyList<Proc> before, IReadOnlyList<Proc> after, double seconds, int cores)
        {
            seconds = Math.Max(0.1, seconds);
            var old = before.GroupBy(p => (p.Pid, p.Created)).ToDictionary(g => g.Key, g => g.First());
            var rows = after.Where(p => p.Pid != 0).Select(p =>
            {
                old.TryGetValue((p.Pid, p.Created), out var o);   // 這幾秒才開的程式：從 0 開始算
                return (p.Name, cpu: Math.Max(0, p.CpuTicks - o.CpuTicks), io: Math.Max(0, p.IoBytes - o.IoBytes),
                        faults: (long)unchecked(p.HardFaults - o.HardFaults), mem: p.PrivateBytes);
            }).GroupBy(r => r.Name).Select(g => (
                name: g.Count() > 1 ? $"{g.Key}×{g.Count()}" : g.Key,
                cpu: g.Sum(r => r.cpu) / 1e7 / seconds / Math.Max(1, cores) * 100,
                io: g.Sum(r => r.io) / 1048576.0 / seconds,
                faults: g.Sum(r => r.faults) / seconds,
                mem: g.Sum(r => r.mem) / 1048576.0)).ToList();

            string Top(string title, Func<(string name, double cpu, double io, double faults, double mem), double> by, double atLeast, Func<double, string> show)
            {
                var top = rows.Where(r => by(r) >= atLeast).OrderByDescending(by).Take(5).Select(r => $"{r.name} {show(by(r))}").ToList();
                return title + "：" + (top.Count == 0 ? "沒有特別高的" : string.Join("、", top));
            }
            return string.Join("｜",
                Top($"CPU 共 {Math.Min(100, rows.Sum(r => r.cpu)):0}%", r => r.cpu, 1, v => $"{v:0}%"),
                Top("記憶體", r => r.mem, 200, v => v >= 1024 ? $"{v / 1024:0.0} GB" : $"{v:0} MB"),
                Top("讀寫", r => r.io, 1, v => $"{v:0} MB/s"),
                Top("從硬碟讀回記憶體", r => r.faults, 20, v => $"{v:0} 次/秒"));
        }

        private static string Memory()
        {
            var m = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
            if (!NativeMethods.GlobalMemoryStatusEx(ref m)) return "記憶體 ?";
            const double gb = 1024.0 * 1024 * 1024;
            return $"記憶體 {(m.ullTotalPhys - m.ullAvailPhys) / gb:0.0}/{m.ullTotalPhys / gb:0.0} GB，含分頁檔 {(m.ullTotalPageFile - m.ullAvailPageFile) / gb:0.0}/{m.ullTotalPageFile / gb:0.0} GB";
        }

        [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returned);

        /// <summary>
        /// 一次問完所有程式的用量（SYSTEM_PROCESS_INFORMATION）。
        /// 不用一個一個打開程式，權限比較高的也看得到，電腦很忙時也只要一次呼叫。
        /// </summary>
        internal static List<Proc> Snapshot()
        {
            var list = new List<Proc>();
            if (IntPtr.Size != 8) return list;   // 下面的位移是 64 位元的
            int size = 1 << 20;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    int r = NtQuerySystemInformation(5, buf, size, out int need);
                    if (r == unchecked((int)0xC0000004)) { size = Math.Max(need, size) + (1 << 18); continue; }   // 空間不夠
                    if (r != 0) return list;
                    IntPtr at = buf;
                    while (true)
                    {
                        int nameBytes = (ushort)Marshal.ReadInt16(at, 56);
                        IntPtr name = Marshal.ReadIntPtr(at, 64);
                        string n = name == IntPtr.Zero || nameBytes == 0 ? "System" : Marshal.PtrToStringUni(name, nameBytes / 2);
                        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
                        list.Add(new Proc
                        {
                            Name = n,
                            Pid = Marshal.ReadInt64(at, 80),
                            Created = Marshal.ReadInt64(at, 32),
                            CpuTicks = Marshal.ReadInt64(at, 40) + Marshal.ReadInt64(at, 48),
                            PrivateBytes = Marshal.ReadInt64(at, 8),          // 真的佔在記憶體裡、不跟別人共用的
                            HardFaults = (uint)Marshal.ReadInt32(at, 16),
                            IoBytes = Marshal.ReadInt64(at, 232) + Marshal.ReadInt64(at, 240)
                        });
                        int next = Marshal.ReadInt32(at);
                        if (next == 0) break;
                        at += next;
                    }
                    return list;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return list;
        }
    }
}

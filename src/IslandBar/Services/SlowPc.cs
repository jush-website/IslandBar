using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace IslandBar.Services
{
    /// <summary>
    /// 整台電腦變慢的時候，找出當下最吃 CPU、記憶體、硬碟的程式：寫進記錄檔，也在動態島上說是誰。
    /// 只看程式名稱和用量，不看視窗標題、命令列、檔案。平常完全不花力氣：靠每秒本來就會做的取樣來判斷。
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

        /// <summary>
        /// 一直很高才算：時間窗內的平均超過門檻就回報一次，之後要降下來兩分鐘才會再報。
        /// 訓練、編譯跑好幾個小時也只說一次。
        /// </summary>
        internal sealed class Sustained
        {
            private readonly double _limit;
            private readonly long _windowMs;
            private readonly Queue<(long at, double v)> _q = new Queue<(long, double)>();
            private double _sum;
            private bool _fired;
            private long _lowSince = -1;

            public Sustained(double limit, int seconds) { _limit = limit; _windowMs = seconds * 1000L; }

            public bool Add(long now, double value)
            {
                // 中間停很久（睡眠）：之前的不算
                if (_q.Count > 0 && now - _q.Last().at > 30_000) { _q.Clear(); _sum = 0; _lowSince = -1; }
                _q.Enqueue((now, value));
                _sum += value;
                while (now - _q.Peek().at > _windowMs) _sum -= _q.Dequeue().v;
                bool full = now - _q.Peek().at >= _windowMs * 9 / 10;
                bool high = _sum / _q.Count >= _limit;
                if (_fired)
                {
                    if (high) _lowSince = -1;
                    else if (_lowSince < 0) _lowSince = now;
                    else if (now - _lowSince >= 120_000) { _fired = false; _lowSince = -1; }
                    return false;
                }
                return full && high && (_fired = true);
            }
        }

        /// <summary>要不要跳出來說：10 分鐘內最多一次，同一個程式一小時內最多一次</summary>
        internal sealed class Gate
        {
            private long _next = long.MinValue;
            private readonly Dictionary<string, long> _byName = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

            public bool Pass(long now, string name)
            {
                if (now < _next || _byName.TryGetValue(name, out long until) && now < until) return false;
                _next = now + 600_000;
                _byName[name] = now + 3_600_000;
                return true;
            }
        }

        internal enum Reason { Cpu, Memory, Stuck }

        /// <summary>找到的結果。Name 是程式名稱（用來記「以後不提醒」），Text 是給人看的一句話</summary>
        internal sealed class Culprit
        {
            public string Name, Text;
            public Reason Why;
            public DateTime At = DateTime.Now;
        }

        /// <summary>（背景執行緒）找到是誰了</summary>
        public static event Action<Culprit> Found;
        /// <summary>最近一次，給設定頁顯示</summary>
        public static Culprit Last { get; private set; }

        internal struct Proc
        {
            public long Pid, Created, CpuTicks, PrivateBytes, IoBytes;
            public uint HardFaults;
            public string Name;
        }

        private static readonly Detector Watch = new Detector();
        private static readonly Sustained CpuHigh = new Sustained(90, 60), RamHigh = new Sustained(95, 30);
        private static readonly long StartedAt = Environment.TickCount64;
        /// <summary>剛開機、剛啟動本來就忙，先不算（自動測試會改成 0）</summary>
        internal static long WarmupMs = 120_000;

        /// <summary>（背景）每次取樣完回報花了多久</summary>
        public static void Sampled(long ms, double cpuPercent, double ramPercent)
        {
            long now = Environment.TickCount64;
            if (now - StartedAt < WarmupMs) return;
            // 三個都要餵，不能因為前一個成立就跳過
            bool slow = Watch.Add(now, ms), ram = RamHigh.Add(now, ramPercent), cpu = CpuHigh.Add(now, cpuPercent);
            if (slow) Record(Reason.Stuck, $"讀系統數字花了 {ms} ms（平常約 1 ms）", ramPercent);
            else if (ram) Record(Reason.Memory, "記憶體連續 30 秒平均超過 95%", ramPercent);
            else if (cpu) Record(Reason.Cpu, "CPU 連續 1 分鐘平均超過 90%", ramPercent);
        }

        /// <summary>（看門狗）畫面卡住了</summary>
        public static void Stuck(long ms)
        {
            if (Watch.Claim(Environment.TickCount64)) Record(Reason.Stuck, $"動態島的畫面 {ms / 1000} 秒沒有回應", null);
        }

        private static void Record(Reason reason, string why, double? ramPercent)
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
                    var rows = Usage(a, b, sw.Elapsed.TotalSeconds, Environment.ProcessorCount);
                    Log.Write($"SlowPc: 電腦變慢（{why}）｜{Memory()}｜{Summarize(rows)}");
                    var c = Blame(reason, rows, ramPercent ?? RamPercent());
                    if (c == null) return;   // 看不出是誰：只留記錄，不跳出來亂猜
                    Last = c;
                    Found?.Invoke(c);
                }
                catch (Exception ex) { Log.Error("SlowPc", ex); }
            })
            { IsBackground = true, Name = "IslandBar slow-pc", Priority = ThreadPriority.AboveNormal }.Start();
        }

        /// <summary>一個程式的用量：CPU 是佔整台電腦的百分比，Io 是 MB/s，Faults 是每秒從硬碟讀回記憶體幾次，Mem 是 MB</summary>
        internal struct Row
        {
            public string Name;
            public int Count;
            public double Cpu, Io, Faults, Mem;
            public string Label => Count > 1 ? $"{Name}×{Count}" : Name;
        }

        /// <summary>兩次快照之間每個程式用了多少。同名的程式（例如十幾個 python）加在一起算</summary>
        internal static List<Row> Usage(IReadOnlyList<Proc> before, IReadOnlyList<Proc> after, double seconds, int cores)
        {
            seconds = Math.Max(0.1, seconds);
            var old = before.GroupBy(p => (p.Pid, p.Created)).ToDictionary(g => g.Key, g => g.First());
            return after.Where(p => p.Pid != 0).Select(p =>
            {
                old.TryGetValue((p.Pid, p.Created), out var o);   // 這幾秒才開的程式：從 0 開始算
                return (p.Name, cpu: Math.Max(0, p.CpuTicks - o.CpuTicks), io: Math.Max(0, p.IoBytes - o.IoBytes),
                        faults: (long)unchecked(p.HardFaults - o.HardFaults), mem: p.PrivateBytes);
            }).GroupBy(r => r.Name).Select(g => new Row
            {
                Name = g.Key,
                Count = g.Count(),
                Cpu = g.Sum(r => r.cpu) / 1e7 / seconds / Math.Max(1, cores) * 100,
                Io = g.Sum(r => r.io) / 1048576.0 / seconds,
                Faults = g.Sum(r => r.faults) / seconds,
                Mem = g.Sum(r => r.mem) / 1048576.0
            }).ToList();
        }

        /// <summary>寫進記錄檔的那一行</summary>
        internal static string Summarize(IReadOnlyList<Row> rows)
        {
            string Top(string title, Func<Row, double> by, double atLeast, Func<double, string> show)
            {
                var top = rows.Where(r => by(r) >= atLeast).OrderByDescending(by).Take(5).Select(r => $"{r.Label} {show(by(r))}").ToList();
                return title + "：" + (top.Count == 0 ? "沒有特別高的" : string.Join("、", top));
            }
            return string.Join("｜",
                Top($"CPU 共 {Math.Min(100, rows.Sum(r => r.Cpu)):0}%", r => r.Cpu, 1, v => $"{v:0}%"),
                Top("記憶體", r => r.Mem, 200, Size),
                Top("讀寫", r => r.Io, 1, v => $"{v:0} MB/s"),
                Top("從硬碟讀回記憶體", r => r.Faults, 20, v => $"{v:0} 次/秒"));
        }

        private static string Size(double mb) => mb >= 1024 ? $"{mb / 1024:0.0} GB" : $"{mb:0} MB";

        /// <summary>是誰造成的，說成一句話；沒有特別突出的就回 null</summary>
        internal static Culprit Blame(Reason reason, IReadOnlyList<Row> rows, double ramPercent)
        {
            if (rows.Count == 0) return null;
            Row cpu = rows.MaxBy(r => r.Cpu), mem = rows.MaxBy(r => r.Mem), io = rows.MaxBy(r => r.Io);
            Culprit C(Row r, string text) => new Culprit { Name = r.Name, Why = reason, Text = text.Replace("） ", "）") };
            Culprit Cpu() => cpu.Cpu >= 25 ? C(cpu, $"{Friendly(cpu)} 用了 {Math.Min(100, cpu.Cpu):0}% CPU") : null;
            Culprit Mem() => mem.Mem >= 1024 ? C(mem, $"記憶體快滿了（{ramPercent:0}%），{Friendly(mem)} 佔了 {Size(mem.Mem)}") : null;
            Culprit Io() => io.Io >= 50 ? C(io, $"{Friendly(io)} 正在大量讀寫硬碟（{io.Io:0} MB/s）") : null;
            return reason switch
            {
                Reason.Cpu => Cpu(),
                Reason.Memory => Mem(),
                // 整台電腦卡住：記憶體滿了最容易這樣，再來是 CPU、硬碟
                _ => (ramPercent >= 92 ? Mem() : null) ?? Cpu() ?? Io()
            };
        }

        /// <summary>Windows 自己的程式，名字看不懂的加上說明</summary>
        internal static string Friendly(Row r)
        {
            string what = r.Name.ToLowerInvariant() switch
            {
                "msmpeng" => "Windows 掃毒",
                "searchindexer" or "searchprotocolhost" or "searchfilterhost" => "Windows 搜尋索引",
                "tiworker" or "trustedinstaller" => "Windows 更新",
                "vmmem" or "vmmemwsl" => "WSL／虛擬機",
                "svchost" => "Windows 服務",
                "dwm" => "Windows 畫面顯示",
                "explorer" => "檔案總管",
                "system" => "Windows 核心",
                "compattelrunner" => "Windows 相容性檢查",
                _ => null
            };
            return what == null ? r.Label : $"{what}（{r.Name}）";
        }

        private static double RamPercent()
        {
            var m = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
            return NativeMethods.GlobalMemoryStatusEx(ref m) && m.ullTotalPhys > 0 ? (m.ullTotalPhys - m.ullAvailPhys) * 100.0 / m.ullTotalPhys : 0;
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

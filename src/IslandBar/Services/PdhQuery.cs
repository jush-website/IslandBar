using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace IslandBar.Services
{
    /// <summary>
    /// 讀 Windows 效能計數器（PDH）：一次把某個分類所有執行個體的值讀回來，例如 \\GPU Engine(*)\\Utilization Percentage。
    /// 比 .NET 的 PerformanceCounter 省很多：那個每讀一次都要把整個分類的原始資料搬進來、為每個執行個體建物件。
    /// 用英文名稱，中文版 Windows 也找得到。不是執行緒安全的，同一個物件只能在一個執行緒用。
    /// </summary>
    internal sealed class PdhQuery : IDisposable
    {
        private const uint PDH_FMT_DOUBLE = 0x00000200, PDH_FMT_NOCAP100 = 0x00008000, PDH_MORE_DATA = 0x800007D2;

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
        [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);

        private IntPtr _query, _buffer;
        private uint _size;
        private readonly List<IntPtr> _counters = new List<IntPtr>();

        private PdhQuery() { }

        /// <summary>打開；這台電腦沒有這個計數器就傳回 null</summary>
        public static PdhQuery Open(params string[] paths)
        {
            var q = new PdhQuery();
            try
            {
                if (PdhOpenQueryW(null, IntPtr.Zero, out q._query) != 0) return null;
                foreach (var p in paths)
                {
                    if (PdhAddEnglishCounterW(q._query, p, IntPtr.Zero, out var c) != 0) { q.Dispose(); return null; }
                    q._counters.Add(c);
                }
                PdhCollectQueryData(q._query);   // 使用率這類要兩次才算得出來，先收第一次
                return q;
            }
            catch (Exception ex) { Log.Error("Pdh.Open", ex); q.Dispose(); return null; }
        }

        public bool Collect() => _query != IntPtr.Zero && PdhCollectQueryData(_query) == 0;

        /// <summary>第 index 個計數器現在每個執行個體的值；skipZero＝值是 0 的跳過（顯示卡引擎有幾百個，大多是 0）</summary>
        public bool Read(int index, Action<string, double> each, bool skipZero = false)
        {
            if (_query == IntPtr.Zero || index >= _counters.Count) return false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint size = _size, count;
                uint r = PdhGetFormattedCounterArrayW(_counters[index], PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, _buffer);
                if (r == PDH_MORE_DATA)
                {
                    if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
                    _size = size + 4096;   // 執行個體會一直多多少少，留一點餘裕
                    _buffer = Marshal.AllocHGlobal((int)_size);
                    continue;
                }
                if (r != 0) return false;
                // PDH_FMT_COUNTERVALUE_ITEM_W：名稱指標、狀態、（對齊）、double
                const int item = 24;
                for (int i = 0; i < count; i++)
                {
                    IntPtr p = _buffer + i * item;
                    uint status = (uint)Marshal.ReadInt32(p, 8);
                    if (status > 1) continue;   // 0＝有效、1＝新資料，其他是這次沒有值
                    double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p, 16));
                    if (double.IsNaN(v) || skipZero && v <= 0) continue;
                    each(Marshal.PtrToStringUni(Marshal.ReadIntPtr(p)) ?? "", v);
                }
                return true;
            }
            return false;
        }

        public void Dispose()
        {
            if (_query != IntPtr.Zero) { try { PdhCloseQuery(_query); } catch { } _query = IntPtr.Zero; }
            if (_buffer != IntPtr.Zero) { Marshal.FreeHGlobal(_buffer); _buffer = IntPtr.Zero; _size = 0; }
            _counters.Clear();
        }
    }
}

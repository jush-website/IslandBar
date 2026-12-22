using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace IslandBar
{
    /// <summary>
    /// 很輕的效能帳本：每個固定會跑的工作各記「跑幾次、總共多久、最久一次」，
    /// 跟著每 30 分鐘的健康紀錄寫進記錄檔。這樣才知道實際電腦上是誰在吃 CPU、是誰卡住畫面。
    /// </summary>
    internal static class Perf
    {
        private sealed class Slot
        {
            public readonly string Name;
            public long Ticks, Max;
            public int Count;
            public Slot(string name) { Name = name; }
        }

        private static readonly Dictionary<string, Slot> Slots = new Dictionary<string, Slot>();
        private static Slot Get(string name)
        {
            lock (Slots)
            {
                if (!Slots.TryGetValue(name, out var s)) Slots[name] = s = new Slot(name);
                return s;
            }
        }

        /// <summary>畫面執行緒現在做到哪一步（卡住時看門狗會寫出來）</summary>
        internal static volatile string Step;

        /// <summary>
        /// 用法：using (Perf.Track("工作列條")) { … }
        /// ui＝在畫面執行緒上跑（順便記下目前步驟給看門狗看）
        /// </summary>
        public static Scope Track(string name, bool ui = true) => new Scope(name, ui);

        public readonly struct Scope : IDisposable
        {
            private readonly string _name, _outer;
            private readonly long _start;
            private readonly bool _ui;
            public Scope(string name, bool ui)
            {
                _name = name;
                _ui = ui;
                _outer = ui ? Step : null;
                if (ui) Step = _outer == null ? name : _outer + " › " + name;
                _start = Stopwatch.GetTimestamp();
            }

            public void Dispose()
            {
                long dt = Stopwatch.GetTimestamp() - _start;
                if (_ui) Step = _outer;
                var s = Get(_name);
                Interlocked.Add(ref s.Ticks, dt);
                Interlocked.Increment(ref s.Count);
                long max = Interlocked.Read(ref s.Max);
                while (dt > max)
                {
                    long seen = Interlocked.CompareExchange(ref s.Max, dt, max);
                    if (seen == max) break;
                    max = seen;
                }
            }
        }

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        /// <summary>最花時間的幾項（寫完歸零，下次重新算）；沒有東西就是空字串</summary>
        public static string Report(int top = 8)
        {
            List<(string name, long ticks, int count, long max)> rows;
            lock (Slots)
            {
                rows = Slots.Values.Select(s => (s.Name, Interlocked.Exchange(ref s.Ticks, 0), Interlocked.Exchange(ref s.Count, 0), Interlocked.Exchange(ref s.Max, 0))).ToList();
            }
            return string.Join("；", rows.Where(r => r.count > 0).OrderByDescending(r => r.ticks).Take(top)
                .Select(r => $"{r.name} {r.count} 次共 {Ms(r.ticks) / 1000:0.0} 秒（最久 {Ms(r.max):0} ms）"));
        }
    }
}

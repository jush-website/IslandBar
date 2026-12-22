using System;
using System.Threading.Tasks;

namespace IslandBar
{
    /// <summary>
    /// 拖滑桿時每動一格就來一次的工作（音量、亮度）：在背景一次做一個，還沒做到的只留最新的那個值。
    /// 不會排一長串，也不會因為先後順序亂掉，最後停在舊的值。
    /// </summary>
    internal sealed class LatestOnly<T>
    {
        private readonly Action<T> _apply;
        private readonly object _lock = new object();
        private T _next;
        private bool _has, _running;

        public LatestOnly(Action<T> apply) { _apply = apply; }

        public void Set(T value)
        {
            lock (_lock)
            {
                _next = value;
                _has = true;
                if (_running) return;
                _running = true;
            }
            Task.Run(Drain);
        }

        private void Drain()
        {
            while (true)
            {
                T v;
                lock (_lock)
                {
                    if (!_has) { _running = false; return; }
                    v = _next;
                    _has = false;
                }
                try { _apply(v); }
                catch (Exception ex) { Log.Error("LatestOnly", ex); }
            }
        }
    }
}

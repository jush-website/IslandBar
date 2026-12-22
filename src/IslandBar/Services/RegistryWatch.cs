using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace IslandBar.Services
{
    /// <summary>
    /// 登錄檔某個機碼（含底下全部）一有變動就通知，平常完全不用 CPU。
    /// 連續變動會合併成一次（最多每 300 毫秒通知一次）。只看 HKEY_CURRENT_USER。
    /// </summary>
    internal sealed class RegistryWatch : IDisposable
    {
        private const int REG_NOTIFY_CHANGE_NAME = 1, REG_NOTIFY_CHANGE_LAST_SET = 4, REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000;

        [DllImport("advapi32.dll")]
        private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool subtree, int filter, SafeWaitHandle ev, bool async);

        private readonly RegistryKey _key;
        private readonly AutoResetEvent _event = new AutoResetEvent(false);
        private readonly Action _changed;
        private RegisteredWaitHandle _wait;
        private Timer _later;
        private volatile bool _disposed;

        public bool Active { get; private set; }

        public RegistryWatch(string path, Action changed)
        {
            _changed = changed;
            try
            {
                _key = Registry.CurrentUser.OpenSubKey(path);
                if (_key == null) return;
                _later = new Timer(_ => { if (!_disposed) try { _changed(); } catch (Exception ex) { Log.Error("RegistryWatch", ex); } }, null, Timeout.Infinite, Timeout.Infinite);
                _wait = ThreadPool.RegisterWaitForSingleObject(_event, (s, timedOut) => OnChanged(), null, Timeout.Infinite, executeOnlyOnce: false);
                Active = Arm();
            }
            catch (Exception ex) { Log.Error("RegistryWatch.Start", ex); }
        }

        private bool Arm() =>
            RegNotifyChangeKeyValue(_key.Handle, true, REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC, _event.SafeWaitHandle, true) == 0;

        private void OnChanged()
        {
            if (_disposed) return;
            try { Active = Arm(); } catch { Active = false; }   // 每通知一次就要重新登記一次
            try { _later?.Change(300, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            _disposed = true;
            try { _wait?.Unregister(null); } catch { }
            try { _later?.Dispose(); } catch { }
            try { _key?.Dispose(); } catch { }
            try { _event.Dispose(); } catch { }
        }
    }
}

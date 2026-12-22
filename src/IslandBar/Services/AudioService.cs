using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace IslandBar.Services
{
    /// <summary>
    /// 讀取 / 設定系統主音量，並在音量改變時通知（用來顯示音量 HUD）。
    /// 跟 Windows 音訊服務的往來全部在背景做，畫面只看記住的值：遠端桌面切換、睡眠喚醒、藍牙耳機斷線時，
    /// 音訊服務會停住好幾秒，以前展開動態島的那一下就得等它。
    /// 找不到音訊裝置時會定期重試；若 Core Audio 完全不能用，改用模擬鍵盤音量鍵。
    /// </summary>
    public sealed class AudioService : IMMNotificationClient, IDisposable
    {
        private readonly object _lock = new object();
        private MMDeviceEnumerator _enumerator;
        private MMDevice _device;
        private long _lastAttachAttempt = long.MinValue / 2;

        // 畫面看的值：音量一變 Windows 就會通知，所以一直是新的
        private volatile float _cachedVolume;
        private volatile bool _cachedMuted, _attached;
        private volatile string _cachedName = "";
        private readonly LatestOnly<float> _setVolume;
        private readonly LatestOnly<bool> _setMuted;
        private bool _noDeviceLogged;
        private const int LockTimeoutMs = 2000;   // 只有背景執行緒會等

        public AudioService()
        {
            _setVolume = new LatestOnly<float>(v => With("SetVolume", d => d.AudioEndpointVolume.MasterVolumeLevelScalar = v));
            _setMuted = new LatestOnly<bool>(m =>
            {
                // 沒有 Core Audio 可用 → 模擬靜音鍵
                if (!With("SetMute", d => d.AudioEndpointVolume.Mute = m)) SendKey(VK_VOLUME_MUTE);
            });
        }

        /// <summary>(裝置名稱, 是否連上) — 播放裝置連上 / 中斷（例如藍牙耳機），背景執行緒觸發</summary>
        public event Action<string, bool> DeviceConnectionChanged;
        private readonly Dictionary<string, DateTime> _lastDeviceEvent = new Dictionary<string, DateTime>();

        /// <summary>(音量 0~1, 是否靜音) — 有人調了音量，在背景執行緒觸發</summary>
        public event Action<float, bool> VolumeChanged;
        /// <summary>重新讀到目前的音量（剛接上播放裝置、展開時確認過）；不是有人調的，不用跳提示。背景執行緒觸發</summary>
        public event Action Refreshed;

        public void Init() => Task.Run(() =>
        {
            try
            {
                lock (_lock)
                {
                    _enumerator = new MMDeviceEnumerator();
                    try { _enumerator.RegisterEndpointNotificationCallback(this); }
                    catch (Exception ex) { Log.Error("Audio.RegisterEndpointNotificationCallback", ex); }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Audio.Init", ex);
                _enumerator = null;
            }
            AttachDefaultDevice(force: true);
            Raise();
        });

        private void Raise() { try { Refreshed?.Invoke(); } catch (Exception ex) { Log.Error("Audio.Refreshed", ex); } }

        /// <summary>（背景）接上預設的播放裝置，順便把音量、靜音、名稱讀好</summary>
        private void AttachDefaultDevice(bool force)
        {
            lock (_lock)
            {
                if (!force && Environment.TickCount64 - _lastAttachAttempt < 3000) return;
                _lastAttachAttempt = Environment.TickCount64;
                DropDevice();
                try
                {
                    if (_enumerator == null) _enumerator = new MMDeviceEnumerator();
                    _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    _device.AudioEndpointVolume.OnVolumeNotification += OnVolumeNotification;
                    _cachedVolume = _device.AudioEndpointVolume.MasterVolumeLevelScalar;
                    _cachedMuted = _device.AudioEndpointVolume.Mute;
                    _cachedName = _device.FriendlyName;
                    _attached = true;
                    _noDeviceLogged = false;
                    Log.Write($"Audio device: {_cachedName}  vol={_cachedVolume:0.00}");
                }
                catch (Exception ex)
                {
                    if (!_noDeviceLogged) Log.Error("Audio.GetDefaultAudioEndpoint（找不到預設播放裝置？）", ex);
                    _noDeviceLogged = true;   // 一直沒有播放裝置的電腦：只寫一次
                    DropDevice();
                }
            }
        }

        private void OnVolumeNotification(AudioVolumeNotificationData data)
        {
            try
            {
                _cachedVolume = data.MasterVolume;
                _cachedMuted = data.Muted;
                VolumeChanged?.Invoke(data.MasterVolume, data.Muted);
            }
            catch (Exception ex) { Log.Error("Audio.OnVolumeNotification", ex); }
        }

        /// <summary>（背景）對目前的播放裝置做一件事；裝置不能用傳回 false，下次會重新接</summary>
        private bool With(string what, Action<MMDevice> act)
        {
            if (!Monitor.TryEnter(_lock, LockTimeoutMs)) { Log.Write("Audio: 裝置忙碌中，略過這次操作"); return false; }
            try
            {
                if (_device == null) AttachDefaultDevice(force: false);
                if (_device == null) return false;
                act(_device);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Audio." + what, ex);
                DropDevice();
                return false;
            }
            finally { Monitor.Exit(_lock); }
        }

        /// <summary>沒有播放裝置（例如啟動時耳機還沒接上）：在背景重新找</summary>
        private void EnsureAttached()
        {
            if (_attached || Environment.TickCount64 - Interlocked.Read(ref _lastAttachAttempt) < 3000) return;
            Task.Run(() => { AttachDefaultDevice(force: false); if (_attached) Raise(); });
        }

        /// <summary>在背景重新讀一次（展開動態島時）：音訊服務重開過、通知漏掉也追得回來</summary>
        public void RefreshSoon() => Task.Run(() =>
        {
            float v = _cachedVolume; bool m = _cachedMuted;
            bool ok = With("Refresh", d => { _cachedVolume = d.AudioEndpointVolume.MasterVolumeLevelScalar; _cachedMuted = d.AudioEndpointVolume.Mute; });
            if (ok && (Math.Abs(v - _cachedVolume) > 0.004 || m != _cachedMuted)) Raise();
        });

        public bool Available { get { EnsureAttached(); return _attached; } }

        public string DeviceName => _attached ? _cachedName : "（沒有播放裝置）";

        public float Volume
        {
            get { EnsureAttached(); return _cachedVolume; }
            set { float v = Math.Clamp(value, 0f, 1f); _cachedVolume = v; _setVolume.Set(v); }
        }

        public bool Muted
        {
            get { EnsureAttached(); return _cachedMuted; }
            set { _cachedMuted = value; _setMuted.Set(value); }
        }

        /// <summary>相對調整音量（滾輪用）。Core Audio 不能用時改送鍵盤音量鍵（每下約 2%）。</summary>
        public void Step(float delta)
        {
            Task.Run(() =>
            {
                bool ok = With("Step", d =>
                {
                    var v = d.AudioEndpointVolume;
                    if (v.Mute && delta > 0) v.Mute = false;
                    v.MasterVolumeLevelScalar = Math.Clamp(v.MasterVolumeLevelScalar + delta, 0f, 1f);
                });
                if (!ok) SendKey(delta > 0 ? VK_VOLUME_UP : VK_VOLUME_DOWN);
            });
        }

        /// <summary>放掉目前的裝置（拔掉耳機、裝置失效）→ 下次用到時重新抓</summary>
        private void DropDevice()
        {
            _attached = false;
            var d = _device;
            _device = null;
            if (d == null) return;
            try { d.AudioEndpointVolume.OnVolumeNotification -= OnVolumeNotification; } catch { }
            try { d.Dispose(); } catch { }
        }

        // ---- 鍵盤音量鍵備援 ----
        private const byte VK_VOLUME_MUTE = 0xAD;
        private const byte VK_VOLUME_DOWN = 0xAE;
        private const byte VK_VOLUME_UP = 0xAF;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private static void SendKey(byte vk)
        {
            try
            {
                keybd_event(vk, 0, 0, UIntPtr.Zero);
                keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            }
            catch { }
        }

        // ---- IMMNotificationClient：預設輸出裝置切換時重新掛上 ----

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && role == Role.Multimedia)
            {
                // 不能在 COM 回呼裡直接建立裝置，丟到背景執行緒
                Task.Run(() =>
                {
                    try
                    {
                        Log.Write("Default audio device changed");
                        AttachDefaultDevice(force: true);
                        VolumeChanged?.Invoke(Volume, Muted);
                    }
                    catch (Exception ex) { Log.Error("Audio.OnDefaultDeviceChanged", ex); }
                });
            }
        }

        public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
            bool connected = newState == DeviceState.Active;
            bool gone = newState == DeviceState.Unplugged || newState == DeviceState.NotPresent;
            if (!connected && !gone) return;
            Task.Run(() =>
            {
                try
                {
                    lock (_lastDeviceEvent)
                    {
                        // 同一個裝置 3 秒內只報一次（藍牙連線時常常連續觸發）
                        string key = deviceId + connected;
                        if (_lastDeviceEvent.TryGetValue(key, out var t) && (DateTime.UtcNow - t).TotalSeconds < 3) return;
                        _lastDeviceEvent[key] = DateTime.UtcNow;
                    }
                    using var en = new MMDeviceEnumerator();
                    using var dev = en.GetDevice(deviceId);
                    if (dev.DataFlow != DataFlow.Render) return;
                    DeviceConnectionChanged?.Invoke(dev.FriendlyName, connected);
                }
                catch { }
            });
        }

        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnDeviceRemoved(string deviceId) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

        public void Dispose()
        {
            try { _enumerator?.UnregisterEndpointNotificationCallback(this); } catch { }
            if (Monitor.TryEnter(_lock, 500)) try { DropDevice(); } finally { Monitor.Exit(_lock); }
            try { _enumerator?.Dispose(); } catch { }
        }
    }
}

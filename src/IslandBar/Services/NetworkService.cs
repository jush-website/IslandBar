using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace IslandBar.Services
{
    public sealed class NetworkState
    {
        public bool Online { get; set; } = true;
        /// <summary>Wi‑Fi 名稱；有線網路是 null</summary>
        public string Ssid { get; set; }
        public int? Signal { get; set; }
        /// <summary>連線名稱（Wi‑Fi 名稱或「乙太網路」）</summary>
        public string Connection { get; set; } = "";
        public bool Vpn { get; set; }
        public string VpnName { get; set; }
        /// <summary>到網際網路的延遲（ms）</summary>
        public long? LatencyMs { get; set; }
        public DateTime? OfflineSince { get; set; }
    }

    /// <summary>
    /// 網路狀態：連線名稱（Wi‑Fi／有線）、訊號、VPN、延遲；每 5 秒檢查一次。
    /// 斷線、恢復、換網路時觸發事件（動態島顯示提示）。
    /// </summary>
    public sealed class NetworkService
    {
        private CancellationTokenSource _cts;
        private int _tick;
        private int _fails;
        private string _ssid;
        private int? _signal;

        public NetworkState State { get; private set; } = new NetworkState();
        public event Action Updated;
        /// <summary>斷線（true）／恢復（false，附上中斷多久）</summary>
        public event Action<bool, TimeSpan> OnlineChanged;
        /// <summary>換了網路（新的連線名稱）</summary>
        public event Action<string> ConnectionChanged;

        public void Start()
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(async () =>
            {
                string lastConn = null;
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        var prev = State;
                        var s = await SampleAsync();
                        State = s;
                        if (prev.Online && !s.Online) OnlineChanged?.Invoke(true, TimeSpan.Zero);
                        else if (!prev.Online && s.Online) OnlineChanged?.Invoke(false, DateTime.Now - (prev.OfflineSince ?? DateTime.Now));
                        if (s.Online && lastConn != null && s.Connection != lastConn && s.Connection.Length > 0) ConnectionChanged?.Invoke(s.Connection);
                        if (s.Online && s.Connection.Length > 0) lastConn = s.Connection;
                        Updated?.Invoke();
                    }
                    catch (Exception ex) { Log.Error("Network", ex); }
                    _tick++;
                    try { await Task.Delay(TimeSpan.FromSeconds(5), token); } catch { }
                }
            });
        }

        public void Stop() { _cts?.Cancel(); _cts = null; }

        private async Task<NetworkState> SampleAsync()
        {
            var s = new NetworkState();
            var nics = NicCache.Up();
            // 網路卡沒變就不用重新判斷哪張是實體的、哪張是 VPN（查閘道也要花時間）
            if (_nicVersion != NicCache.Version) { _nicVersion = NicCache.Version; Classify(nics); }
            s.Vpn = _vpnName != null;
            s.VpnName = _vpnName;

            // Wi‑Fi 名稱與訊號（每 15 秒讀一次就好）
            if (_hasWifi)
            {
                if (_tick % 3 == 0 || _ssid == null) ReadWifi();
                s.Ssid = _ssid;
                s.Signal = _signal;
            }
            else { _ssid = null; _signal = null; }
            s.Connection = s.Ssid ?? _physName;

            // 延遲：1.1.1.1 → 8.8.8.8；兩次都失敗才算斷線
            s.LatencyMs = await PingAsync("1.1.1.1") ?? await PingAsync("8.8.8.8");
            if (s.LatencyMs != null) _fails = 0;
            else if (!NetworkInterface.GetIsNetworkAvailable()) _fails = 99;
            else
            {
                // ICMP 被擋的網路（部分校園網路、雲端主機）：改試 HTTPS／DNS 連得上就算有網路
                if (await TcpReachable("1.1.1.1", 443) || await TcpReachable("8.8.8.8", 53) || await TcpReachable("www.msftconnecttest.com", 80)) _fails = 0;
                else _fails++;
            }

            s.Online = _fails < 2;
            s.OfflineSince = s.Online ? null : (State.OfflineSince ?? DateTime.Now);
            return s;
        }

        private int _nicVersion = -1;
        private string _vpnName, _physName = "";
        private bool _hasWifi;

        private void Classify(NetworkInterface[] nics)
        {
            _vpnName = nics.FirstOrDefault(IsVpn)?.Name;
            var phys = nics.Where(n => !IsVpn(n) && !IsVirtual(n) && n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any)))
                .ToList();
            // 實體網卡接在 Hyper-V 虛擬交換器後面時，有 IP 的是 vEthernet：找不到實體網卡就用任何有閘道的網卡
            if (phys.Count == 0)
                phys = nics.Where(n => !IsVpn(n) && n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any))).ToList();
            _hasWifi = phys.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
            _physName = phys.Count > 0 ? (phys.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet) ? "有線網路" : phys[0].Name) : "";
        }

        private static bool IsVpn(NetworkInterface n)
        {
            string d = (n.Description + " " + n.Name).ToLowerInvariant();
            return n.NetworkInterfaceType == NetworkInterfaceType.Ppp ||
                   d.Contains("vpn") || d.Contains("wireguard") || d.Contains("tailscale") || d.Contains("openvpn") ||
                   d.Contains("anyconnect") || d.Contains("fortinet") || d.Contains("forticlient") || d.Contains("zerotier") ||
                   d.Contains("globalprotect") || d.Contains("pangp") || d.Contains("tap-windows") || d.Contains("wintun");
        }

        private static bool IsVirtual(NetworkInterface n)
        {
            string d = (n.Description + " " + n.Name).ToLowerInvariant();
            return d.Contains("hyper-v") || d.Contains("virtualbox") || d.Contains("vmware") || d.Contains("vethernet") || d.Contains("wsl") || d.Contains("bluetooth");
        }

        private static async Task<long?> PingAsync(string host)
        {
            try
            {
                using var p = new Ping();
                var r = await p.SendPingAsync(host, 1500);
                return r.Status == IPStatus.Success ? r.RoundtripTime : (long?)null;
            }
            catch { return null; }
        }

        private static async Task<bool> TcpReachable(string host, int port)
        {
            try
            {
                using var c = new System.Net.Sockets.TcpClient();
                var t = c.ConnectAsync(host, port);
                // 逾時後連線被中止會丟例外，沒人接就會記成「背景工作」錯誤：在這裡接掉
                _ = t.ContinueWith(x => _ = x.Exception, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
                return await Task.WhenAny(t, Task.Delay(1500)) == t && c.Connected;
            }
            catch { return false; }
        }

        // ---------------- Wi‑Fi 名稱與訊號 ----------------
        // 直接問 Windows 的 Wi‑Fi 服務。以前是每 15 秒開一次 cmd ＋ netsh 再從文字裡找，等於一天多開一萬多個程式。
        // Windows 11 24H2 起，沒開「位置」權限時讀不到名稱（netsh 也一樣），那就只顯示連線名稱。

        [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] private static extern uint WlanQueryInterface(IntPtr handle, ref Guid iface, int opcode, IntPtr reserved, out int size, out IntPtr data, IntPtr valueType);
        [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr p);

        private IntPtr _wlan;
        private bool _wifiLogged;

        private void ReadWifi()
        {
            string ssid = null;
            int? signal = null;
            uint err = 0;
            try
            {
                if (_wlan == IntPtr.Zero && (err = WlanOpenHandle(2, IntPtr.Zero, out _, out _wlan)) != 0) { _wlan = IntPtr.Zero; return; }
                if ((err = WlanEnumInterfaces(_wlan, IntPtr.Zero, out var list)) != 0)
                {
                    // Wi‑Fi 服務重開過：下次重新連
                    WlanCloseHandle(_wlan, IntPtr.Zero);
                    _wlan = IntPtr.Zero;
                    return;
                }
                try
                {
                    int n = Marshal.ReadInt32(list);
                    for (int i = 0; i < n && ssid == null; i++)
                    {
                        var id = Marshal.PtrToStructure<Guid>(list + 8 + i * 532);   // WLAN_INTERFACE_INFO：GUID、256 字的說明、狀態
                        if ((err = WlanQueryInterface(_wlan, ref id, 7 /* current_connection */, IntPtr.Zero, out int size, out var data, IntPtr.Zero)) != 0) continue;
                        try
                        {
                            // WLAN_CONNECTION_ATTRIBUTES：520 開始是 SSID 長度與內容，576 是訊號品質（0~100）
                            if (size < 580) continue;
                            int len = Math.Clamp(Marshal.ReadInt32(data, 520), 0, 32);
                            var bytes = new byte[len];
                            Marshal.Copy(data + 524, bytes, 0, len);
                            if (len > 0) ssid = Encoding.UTF8.GetString(bytes);
                            signal = Math.Clamp(Marshal.ReadInt32(data, 576), 0, 100);
                        }
                        finally { WlanFreeMemory(data); }
                    }
                }
                finally { WlanFreeMemory(list); }
            }
            catch (Exception ex) { if (!_wifiLogged) { _wifiLogged = true; Log.Error("Network.Wifi", ex); } }
            finally
            {
                if (ssid == null && err != 0 && !_wifiLogged) { _wifiLogged = true; Log.Write($"Network: 讀不到 Wi‑Fi 名稱（錯誤 {err}{(err == 5 ? "，Windows 沒有開位置權限" : "")}）"); }
                _ssid = ssid;
                _signal = signal;
            }
        }
    }
}

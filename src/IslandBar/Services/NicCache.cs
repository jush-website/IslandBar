using System;
using System.Linq;
using System.Net.NetworkInformation;

namespace IslandBar.Services
{
    /// <summary>
    /// 電腦上的網路卡清單。列舉一次很貴，以前網速每秒、連線狀態每 5 秒都各自重新列舉；
    /// 現在網路真的有變（插拔網路線、換 Wi‑Fi、VPN 連上）才重新列舉，另外每 2 分鐘保底一次。
    /// </summary>
    internal static class NicCache
    {
        private static readonly object Lock = new object();
        private static NetworkInterface[] _all = Array.Empty<NetworkInterface>();
        private static long _readAt = long.MinValue / 2;
        private static volatile bool _dirty = true;

        /// <summary>清單每重新讀一次就加一：呼叫的人用來判斷自己算好的東西要不要重算</summary>
        public static int Version { get; private set; }

        static NicCache()
        {
            try
            {
                NetworkChange.NetworkAddressChanged += (s, e) => _dirty = true;
                NetworkChange.NetworkAvailabilityChanged += (s, e) => _dirty = true;
            }
            catch (Exception ex) { Log.Error("NicCache", ex); }
        }

        /// <summary>連線中的網路卡（不含本機回送、通道）</summary>
        public static NetworkInterface[] Up()
        {
            lock (Lock)
            {
                long now = Environment.TickCount64;
                if (_dirty || now - _readAt > 120_000)
                {
                    _dirty = false;
                    _readAt = now;
                    _all = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
                        n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel).ToArray();
                    Version++;
                }
                return _all;
            }
        }
    }
}

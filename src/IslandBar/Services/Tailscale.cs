using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace IslandBar.Services
{
    /// <summary>Tailscale 現在的狀態：有沒有連線、同一個私人網路裡有哪些手機</summary>
    public sealed class TailscaleStatus
    {
        public bool Running;
        public bool NeedsLogin;
        /// <summary>私人網路裡的手機和平板：名稱、在不在線上</summary>
        public List<(string name, bool online)> Phones = new List<(string, bool)>();
    }

    /// <summary>
    /// Tailscale（私人 VPN）：認得出它的網路介面，問它手機在不在線上。
    /// 只在本機執行官方程式的「tailscale status」，不登入、不改設定、不把名稱和位址寫進記錄檔。
    /// </summary>
    public static class Tailscale
    {
        private static readonly string Exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
        private static readonly string Gui = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale-ipn.exe");

        public static bool Installed => File.Exists(Exe);

        /// <summary>打開 Tailscale 的視窗（圖示在系統匣）</summary>
        public static void OpenApp() { if (File.Exists(Gui)) Shell.Open(Gui); }

        /// <summary>Tailscale 配給裝置的位址範圍 100.64.0.0/10（電信商也用這一段，所以不能只看位址）</summary>
        internal static bool InRange(IPAddress ip)
        {
            if (ip == null) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = ip.GetAddressBytes();
            return b[0] == 100 && b[1] >= 64 && b[1] <= 127;
        }

        /// <summary>這張網卡的這個位址是不是 Tailscale：名稱和位址都要對</summary>
        internal static bool IsAdapter(string nameAndDescription, IPAddress ip) =>
            (nameAndDescription ?? "").Contains("tailscale", StringComparison.OrdinalIgnoreCase) && InRange(ip);

        /// <summary>問 Tailscale 現在的狀態；沒安裝、沒回應就回 null</summary>
        public static async Task<TailscaleStatus> StatusAsync()
        {
            if (!Installed) return null;
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Exe, "status --json")
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
                });
                if (p == null) return null;
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    _ = p.StandardError.ReadToEndAsync(stop.Token).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    return Parse(await p.StandardOutput.ReadToEndAsync(stop.Token).ConfigureAwait(false));
                }
                catch (OperationCanceledException)
                {
                    try { p.Kill(); } catch { }
                    return null;
                }
            }
            catch (Exception ex) { Log.Write("Tailscale: 讀不到狀態 " + ex.GetType().Name); return null; }
        }

        internal static TailscaleStatus Parse(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                string state = Str(root, "BackendState");
                var s = new TailscaleStatus { Running = state == "Running", NeedsLogin = state is "NeedsLogin" or "NeedsMachineAuth" };
                if (root.TryGetProperty("Peer", out var peers) && peers.ValueKind == JsonValueKind.Object)
                    foreach (var p in peers.EnumerateObject().Select(x => x.Value))
                    {
                        if (p.ValueKind != JsonValueKind.Object || Str(p, "OS").ToLowerInvariant() is not ("ios" or "android")) continue;
                        bool online = p.TryGetProperty("Online", out var o) && o.ValueKind == JsonValueKind.True;
                        // 手機的 HostName 常常只是「localhost」：用私人網路裡的名稱
                        string name = Str(p, "DNSName").Split('.')[0];
                        s.Phones.Add((name.Length > 0 ? name : Str(p, "HostName"), online));
                    }
                s.Phones = s.Phones.OrderByDescending(x => x.online).ThenBy(x => x.name, StringComparer.OrdinalIgnoreCase).ToList();
                return s;
            }
            catch (JsonException) { return null; }
        }

        private static string Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    }
}

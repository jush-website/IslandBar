using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace IslandBar.Services
{
    public sealed class UpdateInfo
    {
        public Version Version { get; set; }
        public string Tag { get; set; } = "";
        public string MsiUrl { get; set; }
        /// <summary>GitHub 記的安裝檔 SHA-256（小寫十六進位）；問不到就是 null</summary>
        public string MsiSha256 { get; set; }
        public string PageUrl { get; set; } = "";
    }

    /// <summary>從 GitHub Releases 檢查 / 下載 / 安裝新版本</summary>
    public static class UpdateService
    {
        public const string Repo = "jush-website/IslandBar";
        public const string ReleasesPage = "https://github.com/" + Repo + "/releases";
        private const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";

        private static readonly HttpClient ApiClient = CreateClient(TimeSpan.FromSeconds(20));
        private static readonly HttpClient DownloadClient = CreateClient(TimeSpan.FromMinutes(15));

        private static HttpClient CreateClient(TimeSpan timeout)
        {
            var c = new HttpClient { Timeout = timeout };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("IslandBar-Updater/1.0");
            return c;
        }

        public static Version CurrentVersion
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        /// <summary>是不是透過 MSI 安裝的（%LocalAppData%\Programs\IslandBar）</summary>
        public static bool IsInstalled
        {
            get
            {
                try
                {
                    string exe = Environment.ProcessPath ?? "";
                    string dir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "IslandBar");
                    return exe.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
                }
                catch { return false; }
            }
        }

        /// <summary>上一次檢查失敗的原因（白話，給通知用）</summary>
        public static string LastError { get; private set; } = "";

        private static readonly HttpClient NoRedirectClient = CreateNoRedirectClient();

        private static HttpClient CreateNoRedirectClient()
        {
            var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("IslandBar-Updater/1.0");
            return c;
        }

        /// <summary>
        /// 取得最新 Release；失敗回傳 null（原因在 LastError）。
        /// 先問 GitHub API；API 失敗（最常見：同一個網路的人共用每小時 60 次的查詢額度被用完）
        /// 就改看 github.com/…/releases/latest 會轉址到哪個版本，這個不吃 API 額度。
        /// </summary>
        public static async Task<UpdateInfo> GetLatestAsync()
        {
            string apiWhy = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var info = await GetLatestFromApiAsync();
                    if (info != null) { LastError = ""; return info; }
                    apiWhy = _apiWhy;
                    if (_apiRateLimited) break;   // 額度用完，重試也沒用
                }
                catch (Exception ex) { apiWhy = Describe(ex); }
                if (attempt == 0) await Task.Delay(1500);
            }
            Log.Write("Update: GitHub API 失敗（" + apiWhy + "），改用網頁轉址判斷版本");
            try
            {
                var info = await GetLatestFromRedirectAsync();
                if (info != null) { LastError = ""; return info; }
                LastError = apiWhy ?? "GitHub 沒有回應";
            }
            catch (Exception ex)
            {
                LastError = Describe(ex);
            }
            Log.Write("Update: 檢查失敗：" + LastError);
            return null;
        }

        private static string _apiWhy;
        private static bool _apiRateLimited;

        private static async Task<UpdateInfo> GetLatestFromApiAsync()
        {
            _apiWhy = null;
            _apiRateLimited = false;
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestApi);
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await ApiClient.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
            {
                int code = (int)resp.StatusCode;
                string remaining = resp.Headers.TryGetValues("x-ratelimit-remaining", out var r) ? string.Join("", r) : null;
                if ((code == 403 || code == 429) && remaining == "0")
                {
                    _apiRateLimited = true;
                    string when = "";
                    if (resp.Headers.TryGetValues("x-ratelimit-reset", out var rs) && long.TryParse(string.Join("", rs), out long unix))
                        when = "，" + DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().ToString("HH:mm") + " 後恢復";
                    _apiWhy = "GitHub 暫時限制查詢次數（同一個網路的人共用額度）" + when;
                }
                else _apiWhy = $"GitHub 回應 {code}";
                return null;
            }

            string json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var ver)) { _apiWhy = "版本號看不懂：" + tag; return null; }

            var info = new UpdateInfo
            {
                Tag = tag,
                Version = new Version(ver.Major, ver.Minor, Math.Max(0, ver.Build)),
                PageUrl = root.TryGetProperty("html_url", out var page) ? page.GetString() ?? ReleasesPage : ReleasesPage
            };

            if (root.TryGetProperty("assets", out var assets))
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                    {
                        info.MsiUrl = a.GetProperty("browser_download_url").GetString();
                        if (a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String) info.MsiSha256 = Sha256Of(dg.GetString());
                        break;
                    }
                }
            }
            return info;
        }

        /// <summary>github.com/…/releases/latest 會轉址到 /releases/tag/v1.2.3：從網址讀版本，MSI 用固定的檔名規則</summary>
        private static async Task<UpdateInfo> GetLatestFromRedirectAsync()
        {
            using var resp = await NoRedirectClient.GetAsync(ReleasesPage + "/latest", HttpCompletionOption.ResponseHeadersRead);
            var loc = resp.Headers.Location?.ToString() ?? "";
            int i = loc.LastIndexOf("/tag/", StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            string tag = Uri.UnescapeDataString(loc.Substring(i + 5));
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var ver)) return null;
            var v = new Version(ver.Major, ver.Minor, Math.Max(0, ver.Build));
            Log.Write($"Update: 從網頁轉址讀到 {tag}");
            return new UpdateInfo
            {
                Tag = tag,
                Version = v,
                PageUrl = ReleasesPage + "/tag/" + tag,
                MsiUrl = $"https://github.com/{Repo}/releases/download/{tag}/IslandBar-Setup-{v}.msi"
            };
        }

        private static string Describe(Exception ex) => ex switch
        {
            TaskCanceledException => "連線逾時（網路慢或被擋）",
            HttpRequestException h when h.InnerException is System.Net.Sockets.SocketException => "連不上 GitHub（沒有網路或被防火牆擋住）",
            HttpRequestException h => "連線失敗：" + h.Message,
            _ => ex.GetType().Name + "：" + ex.Message
        };

        /// <summary>「sha256:abc…」→「abc…」；格式不對傳回 null</summary>
        internal static string Sha256Of(string digest)
        {
            const string prefix = "sha256:";
            if (digest == null || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            string hex = digest.Substring(prefix.Length).Trim().ToLowerInvariant();
            return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex : null;
        }

        /// <summary>下載安裝檔；跟 GitHub 記的 SHA-256 不一樣（下載不完整、被改過）就丟掉，不會拿去安裝</summary>
        public static async Task<string> DownloadAsync(UpdateInfo info)
        {
            string path = Path.Combine(Path.GetTempPath(), $"IslandBar-Setup-{info.Version}.msi");
            string tmp = path + ".part";

            using (var resp = await DownloadClient.GetAsync(info.MsiUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                using var src = await resp.Content.ReadAsStreamAsync();
                using var dst = File.Create(tmp);
                await src.CopyToAsync(dst);
            }
            if (info.MsiSha256 != null)
            {
                string actual;
                using (var fs = File.OpenRead(tmp)) actual = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(fs)).ToLowerInvariant();
                if (actual != info.MsiSha256)
                {
                    try { File.Delete(tmp); } catch { }
                    Log.Write($"Update: 安裝檔驗證失敗（應該是 {info.MsiSha256}，拿到 {actual}）");
                    throw new InvalidDataException("安裝檔下載不完整，已經丟掉");
                }
                Log.Write("Update: 安裝檔驗證通過");
            }

            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            return path;
        }

        /// <summary>以「只顯示進度列」模式執行安裝程式（安裝完會自動重新啟動 IslandBar）</summary>
        public static void RunInstaller(string msiPath)
        {
            // 透過一個隱藏的 PowerShell 等 msiexec 結束：失敗的話把舊版重新開回來，並帶上錯誤碼，
            // 不會「按了更新就消失」。安裝紀錄寫在 %TEMP%\IslandBar-update.log。
            string exe = Environment.ProcessPath ?? "";
            string script =
                $"$p = Start-Process msiexec.exe -ArgumentList '/i \"{Ps(msiPath)}\" /passive /norestart /l*v \"{Ps(InstallLogPath)}\"' -Wait -PassThru; " +
                $"if ($p.ExitCode -ne 0 -and $p.ExitCode -ne 3010) {{ Start-Sleep -Seconds 1; Start-Process \"{Ps(exe)}\" -ArgumentList '--update-failed', $p.ExitCode }}";
            Log.Write("Update: run installer " + msiPath);
            Process.Start(new ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"" + script.Replace("\"", "\\\"") + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }

        public static string InstallLogPath => Path.Combine(Path.GetTempPath(), "IslandBar-update.log");

        private static string Ps(string s) => (s ?? "").Replace("'", "''");

        /// <summary>msiexec 錯誤碼的白話說明</summary>
        public static string DescribeMsiError(int code) => code switch
        {
            1602 => "安裝被取消了",
            1603 => "安裝時發生錯誤（可能被防毒軟體擋住或檔案被占用）",
            1618 => "另一個安裝程式正在執行，請等它結束後再試",
            1619 => "安裝檔打不開（可能下載不完整）",
            1625 => "系統原則禁止安裝",
            1638 => "已經安裝了另一個版本",
            _ => "錯誤碼 " + code
        };

        /// <summary>
        /// 清掉以前更新留下來的東西：裝完的安裝檔（一個 80 MB），以及單一檔案版每一版各解壓一份的元件
        /// （%TEMP%\.net\IslandBar\版本）。正在用的那一份不動。
        /// </summary>
        public static void CleanLeftovers()
        {
            long bytes = 0;
            int count = 0;
            try
            {
                string temp = Path.GetTempPath();
                foreach (var f in new DirectoryInfo(temp).EnumerateFiles("IslandBar-Setup-*.msi*"))
                {
                    if (DateTime.UtcNow - f.LastWriteTimeUtc < TimeSpan.FromMinutes(30)) continue;   // 可能正在下載、正在裝
                    long len = f.Length;
                    try { f.Delete(); bytes += len; count++; } catch { }
                }
                var bundle = new DirectoryInfo(Path.Combine(temp, ".net", "IslandBar"));
                if (bundle.Exists && !bundle.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    string inUse = ExtractDir() ?? "";
                    foreach (var d in bundle.EnumerateDirectories())
                    {
                        if (d.Attributes.HasFlag(FileAttributes.ReparsePoint) || inUse.StartsWith(d.FullName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (DateTime.UtcNow - d.CreationTimeUtc < TimeSpan.FromMinutes(30)) continue;
                        try
                        {
                            long len = d.EnumerateFiles("*", SearchOption.AllDirectories).Sum(x => x.Length);
                            d.Delete(true);
                            bytes += len;
                            count++;
                        }
                        catch { }   // 別的 IslandBar（例如免安裝版）正在用：留著
                    }
                }
                if (count > 0) Log.Write($"Update: 清掉舊版留下的 {count} 個項目，{bytes / 1048576.0:0} MB");
            }
            catch (Exception ex) { Log.Error("Update.CleanLeftovers", ex); }
        }

        /// <summary>這個程序用的解壓縮資料夾（單一檔案版才有）</summary>
        private static string ExtractDir()
        {
            string root = Path.Combine(Path.GetTempPath(), ".net", "IslandBar");
            var dirs = (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? "").Split(Path.PathSeparator);
            return dirs.Select(d => d.TrimEnd('\\', '/')).FirstOrDefault(d => d.StartsWith(root, StringComparison.OrdinalIgnoreCase));
        }

        public static void OpenReleasesPage(string url = null)
        {
            try { Process.Start(new ProcessStartInfo(url ?? ReleasesPage) { UseShellExecute = true }); } catch { }
        }
    }
}

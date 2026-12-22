using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace IslandBar.Services
{
    /// <summary>一個額度視窗（例如 Claude 5 小時額度）</summary>
    public sealed class QuotaWindow
    {
        public string Label { get; set; } = "";      // 原始名稱，例如 "5 小時額度"、"每週 · 所有模型"
        public double? UsedPercent { get; set; }
        public DateTimeOffset? ResetsAt { get; set; }
        public bool ResetPassed { get; set; }
    }

    public sealed class ProviderUsage
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Installed { get; set; }
        public bool Available { get; set; }
        public bool Stale { get; set; }
        public string Message { get; set; }
        public string Attention { get; set; }          // 需要使用者處理的事（例如「Claude 需重新登入」）
        public string AttentionAction { get; set; }    // claude-login / codex-login
        public bool AttentionNotify { get; set; }      // true = 跳 Windows 通知
        public List<QuotaWindow> Windows { get; set; } = new List<QuotaWindow>();
        public DateTimeOffset? UpdatedAt { get; set; }
    }

    /// <summary>畫面上的一個項目（一顆點點 / 一列）</summary>
    public sealed class QuotaItem
    {
        public string Group { get; set; } = "";      // codex / claude / antigravity / sys
        public string Label { get; set; } = "";      // 例如 "Claude 5小時"、"AG Opus"、"CPU"
        public double? Percent { get; set; }          // 0~100（GPU 溫度用 °C 同刻度）
        public string Text { get; set; } = "";       // 顯示的數值文字
        public string Tip { get; set; } = "";
        public DateTimeOffset? ResetsAt { get; set; }
        public bool ResetPassed { get; set; }

        /// <summary>距離重置還有多久：「45分」「3時12分」「2天5時」；已過或不明回傳 ""（ResetPassed 時回傳「已重置」）</summary>
        public string ResetIn
        {
            get
            {
                if (ResetsAt == null) return ResetPassed ? "已重置" : "";
                var left = ResetsAt.Value - DateTimeOffset.Now;
                if (left.TotalSeconds <= 0) return "已重置";
                if (left.TotalMinutes < 60) return $"{Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))}分";
                if (left.TotalHours < 24) return $"{(int)left.TotalHours}時{left.Minutes}分";
                return $"{(int)left.TotalDays}天{left.Hours}時";
            }
        }
    }

    public sealed class QuotaSnapshot
    {
        public List<ProviderUsage> Providers { get; } = new List<ProviderUsage>();
        public DateTime UpdatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// 讀取這台電腦登入的 Codex / Claude Code / Antigravity 額度 —— 邏輯照搬 ai-quota-widget 的 usage.js：
    /// 憑證過期時請 Codex / Claude Code 自己刷新，失敗再退回本機紀錄或快取。
    /// 只讀自己的登入資訊、只向官方端點查詢；Antigravity 只連本機 127.0.0.1。
    /// </summary>
    public sealed class QuotaService
    {
        private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        private static readonly string AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        private static readonly string ClaudeCacheFile = Path.Combine(AppData, "IslandBar", "claude-live-cache.json");

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        private static readonly HttpClient LocalHttp = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (msg, cert, chain, errors) =>
                msg.RequestUri != null && msg.RequestUri.Host == "127.0.0.1"
        })
        { Timeout = TimeSpan.FromSeconds(5) };

        private static readonly TimeSpan ClaudeInterval = TimeSpan.FromMinutes(3);   // 每分鐘查會被擋（429），反而更久沒更新
        /// <summary>超過這麼久沒更新才標成「舊資料」</summary>
        private static readonly TimeSpan ClaudeStaleAfter = TimeSpan.FromMinutes(12);
        private const string ClaudeTemporaryProblem = "即時端點暫時無法更新，保留最後一次成功資料。";
        private const string ClaudeLoginHint = "找不到有效的 Claude Code 登入：請點「重新登入」。如果已經登入還是出現，請在系統匣開啟記錄檔，把「Claude 憑證搜尋」那一行傳給我。";

        private ProviderUsage _claudeLive;
        private DateTime _claudeNextFetch = DateTime.MinValue;
        private string _claudeProblem = ClaudeTemporaryProblem;
        private bool _claudeAuthFailed;   // 刷新後還是 401 = 真的要重新登入
        private DateTime _codexRefreshFailedAt = DateTime.MinValue;
        private (int port, string token, bool secure)? _agConn;
        private DateTime _agNextDiscovery = DateTime.MinValue;
        private string _agProblem = "not-running";
        private string _agProblemDetail = "";
        private ProviderUsage _agLast;
        private CancellationTokenSource _cts;

        public QuotaSnapshot Current { get; private set; } = new QuotaSnapshot();
        public event Action<QuotaSnapshot> Updated;

        public void Start()
        {
            _claudeLive = LoadClaudeCache();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try { await RefreshAsync(); } catch (Exception ex) { Log.Error("Quota.Refresh", ex); }
                    try { await Task.Delay(TimeSpan.FromSeconds(60), token); } catch { }
                }
            });
        }

        public void Stop() => _cts?.Cancel();

        /// <summary>重新登入後立刻重查（不等每分鐘的排程，也清掉失敗冷卻）</summary>
        public void RefreshSoon()
        {
            _claudeNextFetch = DateTime.MinValue;
            _claudeLive = null;
            _claudeDiagLogged = false;
            _claudeAuthFailed = false;
            _codexRefreshFailedAt = DateTime.MinValue;
            lock (WhereCache) WhereCache.Clear();
            Task.Run(async () =>
            {
                try { await RefreshAsync(); } catch (Exception ex) { Log.Error("Quota.RefreshSoon", ex); }
            });
        }

        public async Task RefreshAsync()
        {
            var tasks = new[] { Safe("codex", "Codex", ReadCodexAsync), Safe("claude", "Claude", ReadClaudeAsync), Safe("antigravity", "Antigravity", ReadAntigravityAsync) };
            var results = await Task.WhenAll(tasks);
            var snap = new QuotaSnapshot { UpdatedAt = DateTime.Now };
            snap.Providers.AddRange(results);
            Current = snap;
            Updated?.Invoke(snap);
        }

        private static async Task<ProviderUsage> Safe(string id, string name, Func<Task<ProviderUsage>> f)
        {
            try { return await f(); }
            catch (Exception ex)
            {
                Log.Error("Quota." + name, ex);
                return new ProviderUsage { Id = id, Name = name, Installed = true, Available = false, Message = ex.Message };
            }
        }

        // ================================================================
        //  畫面項目（照 widget.ps1 的 Get-Items）
        // ================================================================

        public static List<QuotaItem> BuildItems(QuotaSnapshot snap)
        {
            var items = new List<QuotaItem>();
            foreach (var p in snap.Providers)
            {
                if (p == null || !p.Installed) continue; // 沒安裝的服務不佔版面
                if (!p.Available || p.Windows.Count == 0)
                {
                    items.Add(new QuotaItem { Group = p.Id, Label = p.Name, Percent = null, Text = "—", Tip = p.Message ?? "暫無資料" });
                    continue;
                }
                foreach (var w in p.Windows)
                {
                    string tip = w.ResetsAt.HasValue ? "重置於 " + w.ResetsAt.Value.ToLocalTime().ToString("M/d HH:mm") : (w.ResetPassed ? "已重置" : "");
                    if (p.Stale && !string.IsNullOrEmpty(p.Message)) tip = (tip + "\n舊資料：" + p.Message).Trim();
                    string label;
                    if (p.Id == "antigravity")
                    {
                        // Antigravity 2 的分組額度（「Gemini 5h」「Claude/GPT 週」）原樣顯示；舊版是模型名稱，縮短
                        label = "AG " + (Regex.IsMatch(w.Label, @"(5h|週)$") ? w.Label : ShortModel(w.Label));
                        tip = ($"Antigravity {w.Label}\n{tip}").Trim();
                    }
                    else
                    {
                        string s = w.Label.Replace("額度", "").Replace("每週 · 所有模型", "週").Replace("每週 · ", "週·");
                        s = Regex.Replace(s, @"\s+", "");
                        label = $"{p.Name} {s}";
                    }
                    items.Add(new QuotaItem
                    {
                        Group = p.Id, Label = label, Percent = w.UsedPercent,
                        Text = w.UsedPercent.HasValue ? $"{Math.Round(w.UsedPercent.Value)}%" : "—", Tip = tip,
                        ResetsAt = w.ResetsAt, ResetPassed = w.ResetPassed
                    });
                }
            }
            return items;
        }

        /// <summary>「Claude Opus 5.5」→「Opus」：去掉廠牌字與含數字的版本號</summary>
        private static string ShortModel(string label)
        {
            var parts = Regex.Split(label ?? "", @"\s+")
                .Where(p => p.Length > 0 && !Regex.IsMatch(p, @"^(Claude|Gemini)$") && !Regex.IsMatch(p, @"\d"));
            string s = string.Join(" ", parts);
            return string.IsNullOrEmpty(s) ? label : s;
        }

        // ================================================================
        //  共用小工具
        // ================================================================

        private static readonly Dictionary<string, string> WhereCache = new Dictionary<string, string>();

        /// <summary>where.exe 找指令（結果快取）</summary>
        private static string Where(string command)
        {
            lock (WhereCache)
            {
                if (WhereCache.TryGetValue(command, out var cached) && (cached == null || File.Exists(cached))) return cached;
            }
            string found = null;
            try
            {
                var psi = new ProcessStartInfo("where.exe", command)
                { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                using var p = Process.Start(psi);
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(5000);
                if (p.ExitCode == 0)
                    found = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).FirstOrDefault();
            }
            catch { }
            lock (WhereCache) WhereCache[command] = found;
            return found;
        }

        private static string FirstExisting(IEnumerable<string> paths) => paths.Where(p => !string.IsNullOrEmpty(p)).FirstOrDefault(File.Exists);

        private static double? Num(JsonElement e, string name)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d)) return d;
            if (v.ValueKind == JsonValueKind.String &&
                double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double s)) return s;
            return null;
        }

        private static DateTimeOffset? Unix(double? v)
        {
            if (v == null) return null;
            return v.Value > 10_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds((long)v.Value) : DateTimeOffset.FromUnixTimeSeconds((long)v.Value);
        }

        private static DateTimeOffset? AnyTime(JsonElement e, string name)
        {
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                return dto;
            return Unix(Num(e, name));
        }

        private static string Stamp(DateTimeOffset? t) => t.HasValue ? t.Value.ToLocalTime().ToString("M/d HH:mm") : "不明時間";

        // ================================================================
        //  Codex
        // ================================================================

        private static string CodexHome => Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(Home, ".codex");

        private static string CodexWindowLabel(string name, double? windowMinutes, string model = null)
        {
            if (model != null) return "每週 · " + model;
            if (windowMinutes is double m)
            {
                if (Math.Abs(m - 300) < 0.5) return "5 小時額度";
                if (Math.Abs(m - 10080) < 0.5) return "每週 · 所有模型";
                if (m > 0 && Math.Abs(m % 1440) < 0.5) return $"{m / 1440:0} 天額度";
            }
            return name == "primary" ? "主要額度" : "次要額度";
        }

        private static QuotaWindow CodexWindow(string name, JsonElement w, bool fromWham, string model = null)
        {
            if (w.ValueKind != JsonValueKind.Object) return null;
            double? minutes = fromWham
                ? (Num(w, "limit_window_seconds") is double s ? s / 60 : (double?)null)
                : Num(w, "window_minutes");
            return new QuotaWindow
            {
                Label = CodexWindowLabel(name, minutes, model),
                UsedPercent = Num(w, "used_percent"),
                ResetsAt = Unix(Num(w, fromWham ? "reset_at" : "resets_at"))
            };
        }

        private async Task<ProviderUsage> ReadCodexAsync()
        {
            string home = CodexHome;
            if (!Directory.Exists(home) && Where("codex") == null)
                return new ProviderUsage { Id = "codex", Name = "Codex", Installed = false, Message = "這台電腦尚未安裝 Codex。" };

            var fromLogs = ReadCodexLogs(home);
            try
            {
                JsonDocument live;
                try { live = await FetchCodexLive(home); }
                catch (QuotaHttpException ex) when (ex.Status == 401)
                {
                    try { await RefreshCodexCredentials(); }
                    catch (Exception refreshError)
                    {
                        ex.NeedsLogin = !refreshError.Message.Contains("not found");
                        throw;
                    }
                    live = await FetchCodexLive(home);
                }

                using (live)
                {
                    var windows = new List<QuotaWindow>();
                    if (live.RootElement.TryGetProperty("rate_limit", out var rl))
                    {
                        foreach (var (key, name) in new[] { ("primary_window", "primary"), ("secondary_window", "secondary") })
                            if (rl.TryGetProperty(key, out var w)) { var qw = CodexWindow(name, w, true); if (qw != null) windows.Add(qw); }
                    }
                    if (windows.Count > 0)
                        return new ProviderUsage { Id = "codex", Name = "Codex", Installed = true, Available = true, Windows = windows, UpdatedAt = DateTimeOffset.Now };
                }
            }
            catch (Exception ex)
            {
                var r = CodexLogFallback(fromLogs, ex as QuotaHttpException);
                if (r.Attention == null && (ex.Message.Contains("access token not found") || ex is FileNotFoundException))
                {
                    r.Attention = "Codex 尚未登入";
                    r.AttentionAction = "codex-login";
                    r.AttentionNotify = false;
                }
                return r;
            }
            return CodexLogFallback(fromLogs, null);
        }

        private sealed class QuotaHttpException : Exception
        {
            public int Status { get; }
            public bool NeedsLogin { get; set; }
            public QuotaHttpException(int status, string message) : base(message) { Status = status; }
        }

        private static async Task<JsonDocument> FetchCodexLive(string home)
        {
            using var auth = JsonDocument.Parse(File.ReadAllText(Path.Combine(home, "auth.json")));
            var tokens = auth.RootElement.TryGetProperty("tokens", out var t) ? t : default;
            string token = tokens.ValueKind == JsonValueKind.Object && tokens.TryGetProperty("access_token", out var at) ? at.GetString() : null;
            string account = tokens.ValueKind == JsonValueKind.Object && tokens.TryGetProperty("account_id", out var ai) ? ai.GetString() : "";
            if (string.IsNullOrEmpty(token)) throw new InvalidOperationException("Codex access token not found");

            using var req = new HttpRequestMessage(HttpMethod.Get, "https://chatgpt.com/backend-api/wham/usage");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            req.Headers.TryAddWithoutValidation("ChatGPT-Account-Id", account ?? "");
            using var resp = await Http.SendAsync(req);
            if (!resp.IsSuccessStatusCode) throw new QuotaHttpException((int)resp.StatusCode, $"Codex usage API returned {(int)resp.StatusCode}");
            return JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        }

        internal static string FindCodexCli()
        {
            string found = Where("codex");
            if (found != null) return found;
            string desktop = Path.Combine(LocalAppData, "Programs", "OpenAI", "Codex", "bin", "codex.exe");
            return File.Exists(desktop) ? desktop : null;
        }

        /// <summary>access_token 過期時請 Codex 自己的 app-server 查一次額度：它會用 refresh_token 換新憑證並寫回 auth.json</summary>
        private async Task RefreshCodexCredentials()
        {
            if (DateTime.UtcNow - _codexRefreshFailedAt < TimeSpan.FromMinutes(10)) throw new InvalidOperationException("Codex refresh cooling down");
            try
            {
                string cli = FindCodexCli() ?? throw new InvalidOperationException("Codex CLI not found");
                var psi = new ProcessStartInfo(cli, "app-server")
                {
                    CreateNoWindow = true, UseShellExecute = false,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using var p = Process.Start(psi);
                _ = p.StandardError.ReadToEndAsync();
                var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void Send(string json) { try { p.StandardInput.WriteLine(json); p.StandardInput.Flush(); } catch { } }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        string line;
                        while ((line = await p.StandardOutput.ReadLineAsync()) != null)
                        {
                            try
                            {
                                using var msg = JsonDocument.Parse(line);
                                if (!msg.RootElement.TryGetProperty("id", out var id) || !id.TryGetInt32(out int idv)) continue;
                                if (idv == 1)
                                {
                                    Send("{\"method\":\"initialized\"}");
                                    Send("{\"id\":2,\"method\":\"account/rateLimits/read\"}");
                                }
                                else if (idv == 2)
                                {
                                    if (msg.RootElement.TryGetProperty("error", out var err) && err.ValueKind != JsonValueKind.Null)
                                        done.TrySetException(new InvalidOperationException("Codex refresh failed"));
                                    else done.TrySetResult(true);
                                    return;
                                }
                            }
                            catch { }
                        }
                        done.TrySetException(new InvalidOperationException("Codex app-server exited"));
                    }
                    catch (Exception ex) { done.TrySetException(ex); }
                });

                Send("{\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"ai-quota-widget\",\"version\":\"1\"}}}");
                var finished = await Task.WhenAny(done.Task, Task.Delay(20000));
                try { if (!p.HasExited) p.Kill(true); } catch { }
                if (finished != done.Task) throw new InvalidOperationException("Codex refresh timed out");
                await done.Task;
                Log.Write("Codex credentials refreshed via app-server");
            }
            catch
            {
                _codexRefreshFailedAt = DateTime.UtcNow;
                throw;
            }
        }

        /// <summary>即時查詢失敗時退回「最後一次使用 Codex」的本機紀錄；已過重置時間的額度實際上是 0%</summary>
        private static ProviderUsage CodexLogFallback(ProviderUsage r, QuotaHttpException error)
        {
            if (!r.Available) return r;
            var now = DateTimeOffset.Now;
            foreach (var w in r.Windows)
            {
                if (w.ResetsAt.HasValue && w.ResetsAt.Value <= now) { w.UsedPercent = 0; w.ResetsAt = null; w.ResetPassed = true; }
            }
            r.Stale = true;
            string shown = $"目前顯示最後一次使用 Codex 時的紀錄（{Stamp(r.UpdatedAt)}），已過重置時間的額度以 0% 顯示。";
            if (error != null && error.Status == 401 && error.NeedsLogin)
            {
                r.Attention = "Codex 需重新登入";
                r.AttentionAction = "codex-login";
                r.AttentionNotify = true;
                r.Message = $"Codex 的登入已失效，自動刷新也失敗，{shown}請重新登入 Codex。";
            }
            else if (error != null && error.Status == 401)
            {
                r.Attention = "Codex 憑證過期";
                r.AttentionAction = "codex-login";
                r.AttentionNotify = false;
                r.Message = $"Codex 的登入憑證已過期，{shown}開啟 Codex 使用一次就會恢復即時資料。";
            }
            else r.Message = $"無法即時查詢 Codex 額度，{shown}";
            return r;
        }

        private static ProviderUsage ReadCodexLogs(string home)
        {
            var result = new ProviderUsage { Id = "codex", Name = "Codex", Installed = true, Available = false, Message = "已安裝 Codex，但尚未找到用量資料；請先執行一次 Codex。" };
            try
            {
                string root = Path.Combine(home, "sessions");
                if (!Directory.Exists(root)) return result;
                var files = new DirectoryInfo(root).EnumerateFiles("*.jsonl", SearchOption.AllDirectories)
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(40).ToList();

                DateTimeOffset newestTime = DateTimeOffset.MinValue;
                string newestLine = null;
                foreach (var f in files)
                {
                    string tail;
                    try { tail = ReadTail(f.FullName, 1024 * 1024); } catch { continue; }
                    var lines = tail.Split('\n');
                    for (int i = lines.Length - 1; i >= 0; i--)
                    {
                        if (!lines[i].Contains("\"rate_limits\"")) continue;
                        try
                        {
                            using var ev = JsonDocument.Parse(lines[i]);
                            if (!ev.RootElement.TryGetProperty("payload", out var pl) || !pl.TryGetProperty("rate_limits", out _)) continue;
                            DateTimeOffset ts = ev.RootElement.TryGetProperty("timestamp", out var tsv) && tsv.ValueKind == JsonValueKind.String &&
                                                DateTimeOffset.TryParse(tsv.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                                ? parsed : new DateTimeOffset(f.LastWriteTimeUtc);
                            if (ts > newestTime) { newestTime = ts; newestLine = lines[i]; }
                            break;
                        }
                        catch { }
                    }
                }
                if (newestLine == null) return result;

                using var doc = JsonDocument.Parse(newestLine);
                var rl = doc.RootElement.GetProperty("payload").GetProperty("rate_limits");
                var windows = new List<QuotaWindow>();
                if (rl.TryGetProperty("primary", out var p1)) { var w = CodexWindow("primary", p1, false); if (w != null) windows.Add(w); }
                if (rl.TryGetProperty("secondary", out var p2)) { var w = CodexWindow("secondary", p2, false); if (w != null) windows.Add(w); }
                if (rl.TryGetProperty("individual_limit", out var ind) && ind.ValueKind == JsonValueKind.Object)
                {
                    string model = null;
                    foreach (var key in new[] { "limit_name", "name", "model_name", "limit_id" })
                        if (ind.TryGetProperty(key, out var mv) && mv.ValueKind == JsonValueKind.String) { model = mv.GetString(); break; }
                    model ??= "特定模型";
                    if (ind.TryGetProperty("primary", out var ip) || ind.TryGetProperty("secondary", out _))
                    {
                        if (ind.TryGetProperty("primary", out ip)) { var w = CodexWindow("individual-primary", ip, false, model); if (w != null) windows.Add(w); }
                        if (ind.TryGetProperty("secondary", out var isec)) { var w = CodexWindow("individual-secondary", isec, false, model); if (w != null) windows.Add(w); }
                    }
                    else { var w = CodexWindow("individual", ind, false, model); if (w != null) windows.Add(w); }
                }
                result.Available = windows.Count > 0;
                result.Windows = windows;
                result.UpdatedAt = newestTime;
                result.Message = null;
            }
            catch (Exception ex) { Log.Error("Quota.CodexLogs", ex); }
            return result;
        }

        private static string ReadTail(string path, int maxBytes)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long len = Math.Min(fs.Length, maxBytes);
            fs.Seek(-len, SeekOrigin.End);
            var buf = new byte[len];
            int read = 0;
            while (read < len) { int n = fs.Read(buf, read, (int)len - read); if (n <= 0) break; read += n; }
            string text = Encoding.UTF8.GetString(buf, 0, read);
            if (fs.Length > len) { int nl = text.IndexOf('\n'); if (nl >= 0) text = text.Substring(nl + 1); }
            return text;
        }

        // ================================================================
        //  Claude Code
        // ================================================================

        /// <summary>Claude Code 的設定資料夾：CLAUDE_CONFIG_DIR（官方環境變數）→ CLAUDE_HOME → ~/.claude</summary>
        private static IEnumerable<string> ClaudeDirs()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dirs = new List<string>
            {
                Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"),
                UserEnv("CLAUDE_CONFIG_DIR"),   // IslandBar 啟動後才設定的使用者環境變數
                Environment.GetEnvironmentVariable("CLAUDE_HOME"),
                Path.Combine(Home, ".claude"),
                Path.Combine(Home, ".config", "claude")
            };
            // Claude 桌面版（Microsoft Store / MSIX）內建的 Claude Code：檔案會被重新導向到套件資料夾
            try
            {
                string packages = Path.Combine(LocalAppData, "Packages");
                if (Directory.Exists(packages))
                {
                    foreach (var pkg in Directory.GetDirectories(packages, "Claude_*"))
                    {
                        dirs.Add(Path.Combine(pkg, "LocalCache", "Roaming", "Claude", ".claude"));
                        dirs.Add(Path.Combine(pkg, "LocalCache", "Roaming", ".claude"));
                        dirs.Add(Path.Combine(pkg, "LocalCache", "Local", ".claude"));
                    }
                }
            }
            catch { }
            foreach (var d in dirs)
            {
                if (!string.IsNullOrWhiteSpace(d) && seen.Add(d)) yield return d;
            }
        }

        private static string UserEnv(string name)
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Environment");
                return k?.GetValue(name) as string;
            }
            catch { return null; }
        }

        internal static string ClaudeConfigDir => ClaudeHome;

        private static string ClaudeHome => ClaudeDirs().FirstOrDefault(Directory.Exists) ?? Path.Combine(Home, ".claude");

        internal static string FindClaudeCli()
        {
            string direct = FirstExisting(new[]
            {
                Environment.GetEnvironmentVariable("CLAUDE_CLI_PATH"),
                Path.Combine(Home, ".local", "bin", "claude.exe"),
                Path.Combine(AppData, "npm", "claude.cmd")
            });
            if (direct != null) return direct;
            string found = Where("claude");
            if (found != null) return found;

            // Claude 桌面版內含的 Claude Code
            try
            {
                string packages = Path.Combine(LocalAppData, "Packages");
                if (Directory.Exists(packages))
                {
                    var candidates = new List<string>();
                    foreach (var pkg in Directory.GetDirectories(packages, "Claude_*"))
                    {
                        string versions = Path.Combine(pkg, "LocalCache", "Roaming", "Claude", "claude-code");
                        if (!Directory.Exists(versions)) continue;
                        candidates.AddRange(Directory.GetDirectories(versions).Select(v => Path.Combine(v, "claude.exe")));
                    }
                    return candidates.OrderByDescending(c => c, StringComparer.OrdinalIgnoreCase).FirstOrDefault(File.Exists);
                }
            }
            catch { }
            return null;
        }

        internal sealed class ClaudeCred
        {
            public string Token;
            public double? ExpiresAt;
        }

        private static bool _claudeDiagLogged;

        /// <summary>
        /// 找 Claude Code 的 OAuth 憑證：先找各設定資料夾的 .credentials.json，
        /// 再找 Windows 認證管理員（新版 Claude Code 可能存在這裡）。只回傳 token，不寫進記錄檔。
        /// </summary>
        private static ClaudeCred ReadClaudeCred()
        {
            var diag = new List<string>();
            foreach (var dir in ClaudeDirs())
            {
                string file = Path.Combine(dir, ".credentials.json");
                // 不先用 File.Exists：沒有權限時它也會回答「不存在」。直接試著打開，失敗就記下真正原因。
                string text = TryReadShared(file, out string why);
                if (text == null) { diag.Add($"{file}: {why}"); continue; }
                try
                {
                    var cred = ParseClaudeCredJson(text, out string keys);
                    if (cred != null) return cred;
                    diag.Add($"{file}: 有檔案但沒有 accessToken（欄位：{keys}）");
                }
                catch (Exception ex) { diag.Add($"{file}: 內容無法解析 {ex.GetType().Name}"); }
            }

            try
            {
                var fromVault = CredentialVault.FindClaude(out var targets);
                if (fromVault != null) return fromVault;
                diag.Add(targets.Count == 0 ? "認證管理員：沒有 Claude 相關項目" : "認證管理員：" + string.Join(", ", targets) + "（沒有 accessToken）");
            }
            catch (Exception ex) { diag.Add("認證管理員：讀取失敗 " + ex.GetType().Name); }

            if (!_claudeDiagLogged)
            {
                _claudeDiagLogged = true;
                Log.Write("Claude 憑證搜尋（IslandBar 權限：" + ProcessIntegrity() + "）：" + string.Join(" | ", diag));
                _ = LogCliStatusAsync();
            }
            return null;
        }

        /// <summary>以共用模式讀檔（Claude Code 可能正開著它）；失敗回傳 null 並說明原因</summary>
        private static string TryReadShared(string file, out string why)
        {
            why = null;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs, Encoding.UTF8, true);
                return sr.ReadToEnd();
            }
            catch (FileNotFoundException) { why = "不存在"; }
            catch (DirectoryNotFoundException) { why = "資料夾不存在"; }
            catch (UnauthorizedAccessException) { why = "沒有權限讀取（存取被拒）"; }
            catch (IOException ex)
            {
                why = $"無法讀取（{ex.Message.Trim()}，0x{ex.HResult:X8}）";
                // 0x800701C0：路徑經過「未受信任的掛接點」（.claude 是 junction，而 IslandBar 被套用了重新導向防護）
                if (ex.HResult == unchecked((int)0x800701C0)) ClaudeUntrustedMount = true;
            }
            catch (Exception ex) { why = $"讀取失敗 {ex.GetType().Name}：{ex.Message.Trim()}"; }
            // 補充：資料夾看得到哪些 .credentials 檔案（只列檔名）
            try
            {
                string dir = Path.GetDirectoryName(file);
                if (Directory.Exists(dir))
                {
                    var names = Directory.EnumerateFiles(dir, ".cred*").Select(Path.GetFileName).ToList();
                    why += names.Count == 0 ? "；資料夾裡看不到任何 .cred* 檔案" : "；資料夾裡看得到：" + string.Join(",", names);
                }
            }
            catch (Exception ex) { why += "；列出資料夾失敗 " + ex.GetType().Name; }
            return null;
        }

        /// <summary>讀 Claude 資料夾時遇到「未受信任的掛接點」：重新開啟 IslandBar（不是重新登入）才會好</summary>
        public static bool ClaudeUntrustedMount { get; private set; }

        private static string ProcessIntegrity()
        {
            try
            {
                using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                var sids = id.Groups?.Select(g => g.Value).ToList() ?? new List<string>();
                string level = sids.Contains("S-1-16-16384") ? "System" : sids.Contains("S-1-16-12288") ? "High（系統管理員）" :
                               sids.Contains("S-1-16-8192") ? "Medium（一般）" : sids.Contains("S-1-16-4096") ? "Low" : "未知";
                return $"{id.Name}，{level}" + (Stability.RedirectionGuardEnforced ? "，重新導向防護：開啟" : "");
            }
            catch { return "未知"; }
        }

        /// <summary>從 IslandBar 的身分執行 claude auth status，記下 Claude Code 自己怎麼看（輸出不含金鑰）</summary>
        private static async Task LogCliStatusAsync()
        {
            try
            {
                string cli = FindClaudeCli();
                if (cli == null) return;
                var psi = new ProcessStartInfo(cli, "auth status")
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
                };
                using var p = Process.Start(psi);
                var outTask = p.StandardOutput.ReadToEndAsync();
                if (!await Task.Run(() => p.WaitForExit(15000))) { try { p.Kill(true); } catch { } return; }
                string o = await outTask;
                var m1 = Regex.Match(o, "\"loggedIn\"\\s*:\\s*(true|false)");
                var m2 = Regex.Match(o, "\"authMethod\"\\s*:\\s*\"([^\"]*)\"");
                var m3 = Regex.Match(o, "\"configDirectory\"\\s*:\\s*\"([^\"]*)\"");
                Log.Write($"Claude CLI（以 IslandBar 身分）：loggedIn={m1.Groups[1].Value} authMethod={m2.Groups[1].Value} configDirectory={m3.Groups[1].Value.Replace("\\\\", "\\")}");
            }
            catch (Exception ex) { Log.Error("Claude.CliStatus", ex); }
        }

        internal static ClaudeCred ParseClaudeCredJson(string json, out string keys)
        {
            keys = "";
            using var doc = JsonDocument.Parse(json.Trim('\0', '﻿', ' ', '\r', '\n'));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            keys = string.Join(",", root.EnumerateObject().Select(p => p.Name));
            foreach (var candidate in new[] { "claudeAiOauth", "claude_ai_oauth", "oauth" })
            {
                if (root.TryGetProperty(candidate, out var o) && o.ValueKind == JsonValueKind.Object)
                {
                    var c = TokenFrom(o);
                    if (c != null) return c;
                }
            }
            return TokenFrom(root);
        }

        private static ClaudeCred TokenFrom(JsonElement o)
        {
            foreach (var k in new[] { "accessToken", "access_token" })
            {
                if (o.TryGetProperty(k, out var at) && at.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(at.GetString()))
                    return new ClaudeCred { Token = at.GetString(), ExpiresAt = Num(o, "expiresAt") ?? Num(o, "expires_at") };
            }
            return null;
        }

        // 檔案在不代表有登入：Claude Code 登出或刷新失敗時會留下 token 為空字串的檔案
        private static bool ClaudeLoggedIn() => ReadClaudeCred() != null;

        /// <summary>請 Claude Code CLI 自己刷新憑證（等同執行一次 /usage）</summary>
        private static async Task RefreshClaudeCredentialsWithCli()
        {
            string cli = FindClaudeCli() ?? throw new InvalidOperationException("Claude Code CLI not found");
            var psi = new ProcessStartInfo(cli)
            {
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            _ = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            try { await p.StandardInput.WriteAsync("/usage\n/exit\n"); p.StandardInput.Close(); } catch { }
            var exited = await Task.Run(() => p.WaitForExit(15000));
            if (!exited) { try { p.Kill(true); } catch { } throw new InvalidOperationException("Claude CLI refresh timed out"); }
            Log.Write("Claude credentials refresh via CLI exit=" + p.ExitCode);
        }

        private static async Task<JsonDocument> FetchClaudeUsage()
        {
            var cred = ReadClaudeCred() ?? throw new InvalidOperationException("Claude OAuth credentials not found");
            if (cred.ExpiresAt.HasValue && cred.ExpiresAt.Value <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 30_000)
            {
                await RefreshClaudeCredentialsWithCli();
                cred = ReadClaudeCred() ?? throw new InvalidOperationException("Claude OAuth credentials not found");
            }

            async Task<HttpResponseMessage> Request(string token)
            {
                var req = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage");
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
                return await Http.SendAsync(req);
            }

            var resp = await Request(cred.Token);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                resp.Dispose();
                await RefreshClaudeCredentialsWithCli();
                cred = ReadClaudeCred() ?? throw new InvalidOperationException("Claude OAuth credentials not found");
                resp = await Request(cred.Token);
            }
            using (resp)
            {
                if (!resp.IsSuccessStatusCode) throw new QuotaHttpException((int)resp.StatusCode, $"Claude usage API returned {(int)resp.StatusCode}");
                return JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            }
        }

        private static QuotaWindow ClaudeWindow(string id, JsonElement v)
        {
            if (v.ValueKind != JsonValueKind.Object) return null;
            var labels = new Dictionary<string, string>
            {
                ["five_hour"] = "5 小時額度", ["seven_day"] = "7 天額度",
                ["seven_day_opus"] = "Opus 7 天額度", ["seven_day_sonnet"] = "Sonnet 7 天額度"
            };
            return new QuotaWindow
            {
                Label = labels.TryGetValue(id, out var l) ? l : id.Replace("_", " "),
                UsedPercent = Num(v, "used_percentage") ?? Num(v, "utilization") ?? Num(v, "percent"),
                ResetsAt = AnyTime(v, "resets_at")
            };
        }

        private static List<QuotaWindow> LiveClaudeWindows(JsonElement usage)
        {
            var windows = new List<QuotaWindow>();
            if (usage.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Array && limits.GetArrayLength() > 0)
            {
                int index = 0;
                foreach (var l in limits.EnumerateArray())
                {
                    var w = ClaudeWindow($"limit-{index++}", l);
                    if (w == null) continue;
                    string kind = l.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                    string model = null;
                    if (l.TryGetProperty("scope", out var sc) && sc.ValueKind == JsonValueKind.Object && sc.TryGetProperty("model", out var md) &&
                        md.ValueKind == JsonValueKind.Object && md.TryGetProperty("display_name", out var dn) && dn.ValueKind == JsonValueKind.String)
                        model = dn.GetString();
                    w.Label = kind switch
                    {
                        "session" => "5 小時額度",
                        "weekly_all" => "每週 · 所有模型",
                        "weekly_scoped" => model != null ? "每週 · " + model : "每週 · 特定模型",
                        null => w.Label,
                        _ => kind
                    };
                    windows.Add(w);
                }
                return windows;
            }
            foreach (var key in new[] { "five_hour", "seven_day", "seven_day_opus", "seven_day_sonnet" })
                if (usage.TryGetProperty(key, out var v)) { var w = ClaudeWindow(key, v); if (w != null) windows.Add(w); }
            return windows;
        }

        private async Task<ProviderUsage> ReadClaudeAsync()
        {
            var result = await ReadClaudeInner();
            if (result.Installed && !(result.Available && !result.Stale) && ClaudeUntrustedMount)
            {
                // 帳號其實是登入的，只是這個 IslandBar 程序走不進 junction：重新開啟就好
                result.Attention = "Claude 資料夾讀不到，點這裡重新開啟 IslandBar";
                result.AttentionAction = "islandbar-restart";
                result.AttentionNotify = true;
            }
            else if (result.Installed && !(result.Available && !result.Stale) && (!ClaudeLoggedIn() || _claudeAuthFailed))
            {
                result.Attention = "Claude 需重新登入";
                result.AttentionAction = "claude-login";
                result.AttentionNotify = true;
            }
            return result;
        }

        private ProviderUsage CopyClaude(ProviderUsage src, bool stale, string message) => new ProviderUsage
        {
            Id = src.Id, Name = src.Name, Installed = true, Available = src.Available, Stale = stale,
            Message = message, Windows = src.Windows, UpdatedAt = src.UpdatedAt
        };

        private async Task<ProviderUsage> ReadClaudeInner()
        {
            string cli = FindClaudeCli();
            if (cli == null && !Directory.Exists(ClaudeHome))
                return new ProviderUsage { Id = "claude", Name = "Claude", Installed = false, Message = "這台電腦尚未安裝 Claude Code。" };

            var recent = _claudeLive;
            TimeSpan age = recent?.UpdatedAt != null ? DateTimeOffset.Now - recent.UpdatedAt.Value : TimeSpan.MaxValue;
            if (recent != null && age < ClaudeInterval) return recent;
            // Claude Code 狀態列送來的額度（不需要讀憑證）：比較新就用它
            var fromStatusLine = ReadClaudeStatusLine();
            if (recent != null && DateTime.UtcNow < _claudeNextFetch) return NewerClaude(fromStatusLine, age > ClaudeStaleAfter || _claudeAuthFailed ? CopyClaude(recent, true, _claudeProblem) : recent);

            if (DateTime.UtcNow >= _claudeNextFetch)
            {
                try
                {
                    using (var usage = await FetchClaudeUsage())
                    {
                        var windows = LiveClaudeWindows(usage.RootElement);
                        if (windows.Count > 0)
                        {
                            var live = new ProviderUsage
                            {
                                Id = "claude", Name = "Claude", Installed = true, Available = true,
                                Windows = windows, UpdatedAt = DateTimeOffset.Now
                            };
                            _claudeNextFetch = DateTime.UtcNow + ClaudeInterval;
                            _claudeAuthFailed = false;
                            _claudeLive = live;
                            SaveClaudeCache(live);
                            return live;
                        }
                    }
                }
                catch (Exception ex)
                {
                    int status = (ex as QuotaHttpException)?.Status ?? 0;
                    if (status == 401 || status == 403) _claudeAuthFailed = true;
                    _claudeNextFetch = DateTime.UtcNow + (status == 429 ? TimeSpan.FromMinutes(5) : ClaudeInterval);
                    _claudeProblem = ClaudeLoggedIn() ? ClaudeTemporaryProblem : ClaudeLoginHint;
                    Log.Write("Claude usage fetch failed: " + ex.Message);
                }
            }

            if (fromStatusLine != null && (recent?.UpdatedAt == null || fromStatusLine.UpdatedAt > recent.UpdatedAt)) return fromStatusLine;
            if (recent != null) return age > ClaudeStaleAfter || _claudeAuthFailed ? CopyClaude(recent, true, _claudeProblem) : recent;

            // 最後退回 Claude Code 自己的 usage-cache.json
            try
            {
                using var cache = JsonDocument.Parse(File.ReadAllText(Path.Combine(ClaudeHome, "usage-cache.json")));
                var root = cache.RootElement;
                JsonElement rl = root.TryGetProperty("rate_limits", out var a) ? a : (root.TryGetProperty("rateLimits", out var b) ? b : default);
                var windows = new List<QuotaWindow>();
                if (rl.ValueKind == JsonValueKind.Object)
                    foreach (var prop in rl.EnumerateObject()) { var w = ClaudeWindow(prop.Name, prop.Value); if (w != null) windows.Add(w); }
                return new ProviderUsage
                {
                    Id = "claude", Name = "Claude", Installed = true, Available = windows.Count > 0, Stale = true, Windows = windows,
                    UpdatedAt = Unix(Num(root, "fetchedAt") ?? Num(root, "fetched_at")),
                    Message = _claudeProblem == ClaudeLoginHint ? ClaudeLoginHint + " 目前顯示本機舊快取。"
                        : windows.Count > 0 ? "即時查詢失敗，目前顯示本機舊快取。" : "Claude 快取中還沒有額度資料。"
                };
            }
            catch
            {
                bool loggedIn = ClaudeLoggedIn();
                return new ProviderUsage
                {
                    Id = "claude", Name = "Claude", Installed = cli != null || Directory.Exists(ClaudeHome), Available = false,
                    Message = cli != null && !loggedIn ? ClaudeLoginHint : "Claude Code 已登入，但暫時無法取得即時用量，也沒有可用的本機快取。"
                };
            }
        }

        // ================================================================
        //  Claude Code 狀態列（statusLine）送來的額度
        // ================================================================

        /// <summary>IslandBar.exe --statusline 寫的檔案：Claude Code 每次更新狀態列時的 rate_limits</summary>
        public static string StatusLineFile =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IslandBar", "claude-statusline.json");

        private static ProviderUsage NewerClaude(ProviderUsage statusLine, ProviderUsage other) =>
            statusLine != null && (other?.UpdatedAt == null || statusLine.UpdatedAt > other.UpdatedAt) ? statusLine : other;

        private static ProviderUsage ReadClaudeStatusLine()
        {
            try
            {
                if (!File.Exists(StatusLineFile)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(StatusLineFile));
                var r = doc.RootElement;
                var windows = new List<QuotaWindow>();
                foreach (var (key, label) in new[] { ("five_hour", "5 小時額度"), ("seven_day", "每週 · 所有模型") })
                {
                    if (!r.TryGetProperty(key, out var w) || w.ValueKind != JsonValueKind.Object) continue;
                    double? pct = Num(w, "used_percentage") ?? Num(w, "utilization");
                    if (pct == null) continue;
                    var reset = AnyTime(w, "resets_at");
                    windows.Add(new QuotaWindow
                    {
                        Label = label, UsedPercent = pct, ResetsAt = reset,
                        ResetPassed = reset.HasValue && reset.Value < DateTimeOffset.Now
                    });
                }
                if (windows.Count == 0) return null;
                var updated = AnyTime(r, "updatedAt") ?? new DateTimeOffset(File.GetLastWriteTime(StatusLineFile));
                return new ProviderUsage
                {
                    Id = "claude", Name = "Claude", Installed = true, Available = true, Windows = windows, UpdatedAt = updated,
                    Message = $"來自 Claude Code 狀態列（{Stamp(updated)}，用 Claude Code 時更新）"
                };
            }
            catch { return null; }
        }

        private static void SaveClaudeCache(ProviderUsage live)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ClaudeCacheFile));
                var data = new
                {
                    updatedAt = live.UpdatedAt,
                    windows = live.Windows.Select(w => new { label = w.Label, usedPercent = w.UsedPercent, resetsAt = w.ResetsAt })
                };
                File.WriteAllText(ClaudeCacheFile, JsonSerializer.Serialize(data));
            }
            catch { }
        }

        private static ProviderUsage LoadClaudeCache()
        {
            try
            {
                if (!File.Exists(ClaudeCacheFile)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(ClaudeCacheFile));
                var root = doc.RootElement;
                var windows = new List<QuotaWindow>();
                foreach (var w in root.GetProperty("windows").EnumerateArray())
                {
                    windows.Add(new QuotaWindow
                    {
                        Label = w.GetProperty("label").GetString(),
                        UsedPercent = w.TryGetProperty("usedPercent", out var u) && u.ValueKind == JsonValueKind.Number ? u.GetDouble() : (double?)null,
                        ResetsAt = w.TryGetProperty("resetsAt", out var r) && r.ValueKind == JsonValueKind.String ? r.GetDateTimeOffset() : (DateTimeOffset?)null
                    });
                }
                DateTimeOffset? updated = root.TryGetProperty("updatedAt", out var ua) && ua.ValueKind == JsonValueKind.String ? ua.GetDateTimeOffset() : (DateTimeOffset?)null;
                return windows.Count == 0 ? null : new ProviderUsage { Id = "claude", Name = "Claude", Installed = true, Available = true, Windows = windows, UpdatedAt = updated };
            }
            catch { return null; }
        }

        // ================================================================
        //  Antigravity（本機 language_server）
        // ================================================================

        private async Task<ProviderUsage> ReadAntigravityAsync()
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            bool installDir = new[]
            {
                Path.Combine(LocalAppData, "Programs", "antigravity"), Path.Combine(pf, "Antigravity"),
                Path.Combine(pf86, "Antigravity"), Path.Combine(Home, ".antigravity")
            }.Any(Directory.Exists);

            string json = null;
            try { json = await FetchAntigravityStatus(); } catch { }

            // 裝在不認得的位置也沒關係：只要找到執行中的 Antigravity 就算已安裝
            if (!installDir && json == null && _agLast == null && _agProblem == "not-running")
                return new ProviderUsage { Id = "antigravity", Name = "Antigravity", Installed = false, Message = "這台電腦尚未安裝 Antigravity。" };

            var windows = json != null ? ParseAntigravity(json) : new List<QuotaWindow>();
            if (windows.Count > 0)
            {
                _agLast = new ProviderUsage { Id = "antigravity", Name = "Antigravity", Installed = true, Available = true, Windows = windows, UpdatedAt = DateTimeOffset.Now };
                return _agLast;
            }

            string problem = json != null ? "已連上 Antigravity，但它沒有回傳任何模型額度。" : _agProblem switch
            {
                "no-token" => "找到執行中的 Antigravity，但讀不到它的連線驗證資訊（可能是 Antigravity 版本不同）。",
                "request-failed" => $"找到 Antigravity 的背景服務，但查詢額度失敗（{_agProblemDetail}）。",
                _ => "請先開啟 Antigravity；額度由執行中的 Antigravity 提供。"
            };
            if (_agLast != null)
                return new ProviderUsage
                {
                    Id = "antigravity", Name = "Antigravity", Installed = true, Available = true, Stale = true,
                    Windows = _agLast.Windows, UpdatedAt = _agLast.UpdatedAt, Message = problem + " 目前顯示最後一次取得的資料。"
                };
            return new ProviderUsage { Id = "antigravity", Name = "Antigravity", Installed = true, Available = false, Message = problem };
        }

        // Antigravity 2 的額度在 RetrieveUserQuotaSummary（Gemini／Claude·GPT 兩組，各有 5 小時與每週）；舊版在 GetUserStatus
        private static readonly string[] AgEndpoints = { "RetrieveUserQuotaSummary", "GetUserStatus" };
        private string _agDiagSig = "";

        private async Task<string> FetchAntigravityStatus()
        {
            if (_agConn is { } c)
            {
                var r = await AgQuery(c.port, c.token, c.secure, null);
                if (r != null) return r;
                _agConn = null;
            }
            // 找程序要開 PowerShell（約 1 秒），Antigravity 沒開時最多每 30 秒找一次
            if (DateTime.UtcNow < _agNextDiscovery) return null;
            _agNextDiscovery = DateTime.UtcNow.AddSeconds(30);

            var servers = await FindAntigravityServers();
            if (servers.Count == 0) { _agProblem = "not-running"; AgDiag("沒有找到執行中的 Antigravity 背景服務（language_server）"); return null; }
            if (servers.All(sv => sv.token == null && sv.extToken == null)) { _agProblem = "no-token"; AgDiag("找到程序但讀不到連線 token（命令列和 daemon 檔都沒有）：" + string.Join(" / ", servers.Select(sv => sv.desc))); return null; }

            // 每個 Antigravity 背景程序都試：所有監聽中的連接埠（HTTPS → HTTP），最後試 extension server 的連接埠（HTTP）
            var notes = new List<string>();
            foreach (var srv in servers)
            {
                var tries = new List<(int port, string token, bool secure)>();
                foreach (int port in srv.ports)
                {
                    foreach (var tok in new[] { srv.token, srv.extToken }.Where(t => t != null).Distinct())
                    {
                        tries.Add((port, tok, true));
                        tries.Add((port, tok, false));
                    }
                }
                if (srv.extPort > 0 && !srv.ports.Contains(srv.extPort)) tries.Add((srv.extPort, srv.extToken ?? srv.token, false));
                foreach (var t in tries)
                {
                    var r = await AgQuery(t.port, t.token, t.secure, notes);
                    if (r != null)
                    {
                        _agConn = t;
                        AgDiag($"已連上：{(t.secure ? "https" : "http")} 連接埠 {t.port}（{srv.desc}）");
                        return r;
                    }
                }
            }
            _agProblem = "request-failed";
            _agProblemDetail = "連接埠都沒有回傳額度";
            AgDiag("找到 " + servers.Count + " 個程序，但查不到額度。程序：" + string.Join(" / ", servers.Select(sv => sv.desc)) +
                   "。嘗試：" + string.Join("；", notes.Take(12)));
            return null;
        }

        /// <summary>同樣的狀況只記一次，方便看記錄檔</summary>
        private void AgDiag(string text)
        {
            if (text == _agDiagSig) return;
            _agDiagSig = text;
            Log.Write("Antigravity: " + text);
        }

        /// <summary>依序試各個端點，回傳第一個解析得到額度的回應</summary>
        private static async Task<string> AgQuery(int port, string token, bool secure, List<string> notes)
        {
            foreach (var ep in AgEndpoints)
            {
                var (status, body) = await AgRequest(port, token, secure, ep);
                if (status == 200 && body != null)
                {
                    try { if (ParseAntigravity(body).Count > 0) return body; } catch { }
                    notes?.Add($"{port}/{(secure ? "https" : "http")}/{ep}: 200 但沒有額度（欄位：{TopKeys(body)}）");
                }
                else notes?.Add($"{port}/{(secure ? "https" : "http")}/{ep}: {(status == 0 ? "連不上" : status.ToString())}");
                if (status == 0) break;   // 這個協定根本連不上，不用再試其他端點
            }
            return null;
        }

        private static string TopKeys(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return root.ValueKind.ToString();
                return string.Join(",", root.EnumerateObject().Select(p =>
                    p.Value.ValueKind == JsonValueKind.Object ? p.Name + "{" + string.Join(",", p.Value.EnumerateObject().Select(q => q.Name).Take(6)) + "}" : p.Name).Take(8));
            }
            catch { return "非 JSON"; }
        }

        private static async Task<(int status, string body)> AgRequest(int port, string token, bool secure, string endpoint)
        {
            try
            {
                string url = $"{(secure ? "https" : "http")}://127.0.0.1:{port}/exa.language_server_pb.LanguageServerService/{endpoint}";
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent("{\"metadata\":{\"ideName\":\"antigravity\",\"extensionName\":\"antigravity\",\"ideVersion\":\"unknown\",\"locale\":\"en\"}}",
                        Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("Connect-Protocol-Version", "1");
                if (!string.IsNullOrEmpty(token))
                {
                    req.Headers.TryAddWithoutValidation("X-Codeium-Csrf-Token", token);
                    req.Headers.TryAddWithoutValidation("X-Csrf-Token", token);
                }
                using var resp = await LocalHttp.SendAsync(req);
                string body = await resp.Content.ReadAsStringAsync();
                return ((int)resp.StatusCode, body);
            }
            catch { return (0, null); }
        }

        /// <summary>
        /// Antigravity 2.34 以後：language_server 啟動時把連線資訊寫在 %USERPROFILE%\.gemini\&lt;app_data_dir&gt;\daemon\
        /// 的 hub_&lt;port&gt;.json／ls_&lt;id&gt;.json（pid、httpsPort、httpPort、csrfToken）。優先用 pid 對得上的那一份。
        /// </summary>
        private static (string token, List<int> ports) DaemonInfo(string dataDir, int pid)
        {
            var found = new List<(string token, List<int> ports, bool pidMatch, DateTime time)>();
            try
            {
                var dirs = new List<string> { Path.Combine(Home, ".gemini", dataDir, "daemon") };
                string gemini = Path.Combine(Home, ".gemini");
                if (Directory.Exists(gemini))
                    foreach (var sub in Directory.GetDirectories(gemini)) { string dd = Path.Combine(sub, "daemon"); if (!dirs.Contains(dd)) dirs.Add(dd); }
                foreach (var dir in dirs.Where(Directory.Exists))
                {
                    foreach (var f in Directory.GetFiles(dir, "*.json").Where(f => Path.GetFileName(f).StartsWith("hub_") || Path.GetFileName(f).StartsWith("ls_")))
                    {
                        try
                        {
                            string text;
                            using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                            using (var sr = new StreamReader(fs)) text = sr.ReadToEnd();
                            using var doc = JsonDocument.Parse(text);
                            var r = doc.RootElement;
                            string tok = r.TryGetProperty("csrfToken", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                            if (string.IsNullOrWhiteSpace(tok) || tok.Any(char.IsControl)) continue;
                            var ps = new List<int>();
                            foreach (var k in new[] { "httpsPort", "httpPort" })
                                if (r.TryGetProperty(k, out var pv) && pv.TryGetInt32(out int port) && port > 0) ps.Add(port);
                            int fpid = r.TryGetProperty("pid", out var pp) && pp.TryGetInt32(out int pidv) ? pidv : 0;
                            found.Add((tok, ps, pid != 0 && fpid == pid, File.GetLastWriteTimeUtc(f)));
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex) { Log.Write("Antigravity: 讀 daemon 檔失敗 " + ex.Message); }
            var best = found.OrderByDescending(x => x.pidMatch).ThenByDescending(x => x.time).FirstOrDefault();
            return (best.token, best.ports ?? new List<int>());
        }

        /// <summary>找所有 Antigravity 的 language_server 程序；desc 是給記錄檔看的說明（只有參數名稱，不含 token 值）</summary>
        private static async Task<List<(string token, List<int> ports, int extPort, string extToken, string desc)>> FindAntigravityServers()
        {
            // 程式名稱依版本可能是 language_server.exe、language_server_windows_x64.exe 或 language-server.exe
            const string script =
                "$ps = @(Get-CimInstance Win32_Process -Filter \"Name LIKE 'language%server%'\" | Where-Object { $_.CommandLine -match 'antigravity' }); " +
                "$out = @($ps | ForEach-Object { [pscustomobject]@{ name = $_.Name; pid = $_.ProcessId; cmd = $_.CommandLine; " +
                "ports = @(Get-NetTCPConnection -State Listen -OwningProcess $_.ProcessId -ErrorAction SilentlyContinue | Select-Object -ExpandProperty LocalPort -Unique) } }); " +
                "ConvertTo-Json -InputObject $out -Compress -Depth 4";
            var list = new List<(string token, List<int> ports, int extPort, string extToken, string desc)>();
            try
            {
                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + encoded)
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
                };
                using var p = Process.Start(psi);
                var outTask = p.StandardOutput.ReadToEndAsync();
                if (await Task.WhenAny(outTask, Task.Delay(15000)) != outTask) { try { p.Kill(); } catch { } return list; }
                string output = outTask.Result.Trim();
                if (string.IsNullOrEmpty(output)) return list;
                using var doc = JsonDocument.Parse(output);
                var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
                foreach (var it in items)
                {
                    string cmd = it.TryGetProperty("cmd", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
                    int pid = it.TryGetProperty("pid", out var pe) && pe.TryGetInt32(out int pv) ? pv : 0;
                    string name = it.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : "?";
                    string Arg(string flag)
                    {
                        var m = Regex.Match(cmd, @"(?:^|\s)--" + flag + @"(?:=|\s+)""?([^\s""]+)");
                        return m.Success ? m.Groups[1].Value : null;
                    }
                    var ports = new List<int>();
                    if (it.TryGetProperty("ports", out var ps))
                    {
                        if (ps.ValueKind == JsonValueKind.Array) { foreach (var x in ps.EnumerateArray()) if (x.TryGetInt32(out int v) && !ports.Contains(v)) ports.Add(v); }
                        else if (ps.TryGetInt32(out int single)) ports.Add(single);
                    }
                    int.TryParse(Arg("extension_server_port"), out int extPort);
                    // 記錄檔只寫參數名稱（app_data_dir 寫值），token 不寫
                    var flags = Regex.Matches(cmd, @"(?:^|\s)--([A-Za-z0-9_\-]+)").Select(m => m.Groups[1].Value).Distinct().ToList();
                    string dataDir = Arg("app_data_dir");
                    string desc = $"{name} 連接埠[{string.Join(",", ports)}] 參數[{string.Join(" ", flags)}]" + (dataDir != null ? $" app_data_dir={dataDir}" : "");
                    string token = Arg("csrf_token");
                    // Antigravity 2.34 起 token 不放在命令列了：改寫在 %USERPROFILE%\.gemini\<app_data_dir>\daemon\hub_*.json
                    if (token == null)
                    {
                        var d = DaemonInfo(dataDir ?? "antigravity", pid);
                        if (d.token != null)
                        {
                            token = d.token;
                            foreach (int dp in d.ports) if (!ports.Contains(dp)) ports.Insert(0, dp);
                            desc += "（token 從 daemon 檔讀到）";
                        }
                    }
                    list.Add((token, ports, extPort, Arg("extension_server_csrf_token"), desc));
                }
                // 桌面版（不是 antigravity-ide）優先
                list = list.OrderBy(x => x.desc.Contains("antigravity-ide") ? 1 : 0).ToList();
            }
            catch (Exception ex) { Log.Error("Quota.FindAntigravity", ex); }
            return list;
        }

        /// <summary>
        /// Antigravity 2：RetrieveUserQuotaSummary 的 response.groups[].buckets[]（每組一個 5 小時、一個每週額度）。
        /// 標籤做成「Gemini 5h」「Claude/GPT 週」。
        /// </summary>
        private static List<QuotaWindow> ParseAntigravitySummary(string json)
        {
            var list = new List<QuotaWindow>();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return list;
            if (root.TryGetProperty("response", out var resp) && resp.ValueKind == JsonValueKind.Object) root = resp;
            if (!root.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array) return list;
            foreach (var g in groups.EnumerateArray())
            {
                string gname = g.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? "" : "";
                string group = Regex.IsMatch(gname, "gemini", RegexOptions.IgnoreCase) ? "Gemini"
                    : Regex.IsMatch(gname, "claude|gpt", RegexOptions.IgnoreCase) ? "Claude/GPT"
                    : Regex.Replace(gname, @"\s*models?\s*$", "", RegexOptions.IgnoreCase).Trim();
                if (!g.TryGetProperty("buckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array) continue;
                var rows = new List<(int order, QuotaWindow w)>();
                foreach (var b in buckets.EnumerateArray())
                {
                    if (b.TryGetProperty("disabled", out var dis) && dis.ValueKind == JsonValueKind.True) continue;
                    string bname = b.TryGetProperty("displayName", out var bd) ? bd.GetString() ?? "" : "";
                    string id = (b.TryGetProperty("bucketId", out var bi) ? bi.GetString() : "") + " " + bname;
                    bool weekly = Regex.IsMatch(id, "week", RegexOptions.IgnoreCase);
                    bool fiveHour = Regex.IsMatch(id, @"5h|five|hour", RegexOptions.IgnoreCase) && !weekly;
                    // remaining：{remainingFraction: x} 或 {case: "remainingFraction", value: x}；有 remaining 但沒有數字＝用完（protobuf 省略 0）
                    double? remaining = null;
                    if (b.TryGetProperty("remaining", out var rem) && rem.ValueKind == JsonValueKind.Object)
                        remaining = Num(rem, "remainingFraction") ?? Num(rem, "value") ?? 0;
                    else if (b.TryGetProperty("remainingFraction", out _))
                        remaining = Num(b, "remainingFraction");
                    if (remaining == null) continue;
                    var reset = AnyTime(b, "resetTime");
                    rows.Add((fiveHour ? 0 : weekly ? 1 : 2, new QuotaWindow
                    {
                        Label = group + " " + (fiveHour ? "5h" : weekly ? "週" : bname),
                        UsedPercent = Math.Round((1 - Math.Clamp(remaining.Value, 0, 1)) * 1000) / 10,
                        ResetsAt = reset
                    }));
                }
                list.AddRange(rows.OrderBy(r => r.order).Select(r => r.w));
            }
            return list;
        }

        /// <summary>同一模型的 High/Medium/Low 共用額度，合併成一列，取用得最多的那個</summary>
        private static List<QuotaWindow> ParseAntigravity(string json)
        {
            var summary = ParseAntigravitySummary(json);
            if (summary.Count > 0) return summary;
            var families = new Dictionary<string, (double remaining, DateTimeOffset? resets)>();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("userStatus", out var us) ||
                !us.TryGetProperty("cascadeModelConfigData", out var cm) ||
                !cm.TryGetProperty("clientModelConfigs", out var configs) || configs.ValueKind != JsonValueKind.Array)
                return new List<QuotaWindow>();

            foreach (var cfg in configs.EnumerateArray())
            {
                if (!cfg.TryGetProperty("quotaInfo", out var q) || !cfg.TryGetProperty("label", out var lb)) continue;
                string label = lb.GetString();
                if (string.IsNullOrEmpty(label)) continue;
                // protobuf JSON 會省略 0：有 quotaInfo 卻沒有 remainingFraction 代表已用完
                double remaining = Math.Clamp(Num(q, "remainingFraction") ?? 0, 0, 1);
                string family = Regex.Replace(label, @"\s*\((?:high|medium|low|thinking)\)\s*$", "", RegexOptions.IgnoreCase).Trim();
                if (!families.TryGetValue(family, out var prev) || remaining < prev.remaining)
                    families[family] = (remaining, AnyTime(q, "resetTime"));
            }

            return families.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => new QuotaWindow
            {
                Label = f.Key,
                UsedPercent = Math.Round((1 - f.Value.remaining) * 1000) / 10,
                ResetsAt = f.Value.resets
            }).ToList();
        }
    }
}

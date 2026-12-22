using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace IslandBar
{
    /// <summary>
    /// 不會寫到一半壞掉的存檔：先完整寫到暫存檔、確定進硬碟，再一次換掉原本的檔案，上一份留成 .bak。
    /// 以前設定是直接覆寫，寫到一半停電或當掉，下次開起來讀不到就會變回全部預設值。
    /// </summary>
    public static class SafeFile
    {
        private static readonly Dictionary<string, string> Queue = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly object WriteLock = new object();
        private static bool _working;

        /// <summary>馬上寫（會等硬碟）</summary>
        public static void Write(string path, string text)
        {
            lock (WriteLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp = path + ".tmp";
                var bytes = new UTF8Encoding(false).GetBytes(text);
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                if (File.Exists(path))
                {
                    try { File.Replace(tmp, path, path + ".bak", true); return; }
                    catch (IOException) { }   // 有些磁碟格式、同步軟體不支援：退回一般的改名
                    catch (UnauthorizedAccessException) { }
                    catch (PlatformNotSupportedException) { }
                }
                File.Move(tmp, path, true);
            }
        }

        /// <summary>
        /// 寫別的程式的設定檔（Claude Code、Codex）：一樣先寫好暫存檔再一次換掉，寫到一半當掉不會弄壞它；不另外留 .bak。
        /// 檔案本身是連結（symlink）的話直接寫進去，不要把連結換成一般檔案。
        /// </summary>
        public static void WriteForeign(string path, string text)
        {
            lock (WriteLock)
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Attributes.HasFlag(FileAttributes.ReparsePoint)) { File.WriteAllText(path, text); return; }
                string tmp = path + ".islandbar.tmp";
                File.WriteAllText(tmp, text);
                File.Move(tmp, path, true);
            }
        }

        /// <summary>在背景寫（同一個檔案連續存很多次只寫最後一次）；結束程式前要呼叫 FlushAll</summary>
        public static void WriteLater(string path, string text)
        {
            lock (Queue)
            {
                Queue[path] = text;
                if (_working) return;
                _working = true;
            }
            Task.Run(Drain);
        }

        private static void Drain()
        {
            while (true)
            {
                KeyValuePair<string, string>[] items;
                lock (Queue)
                {
                    if (Queue.Count == 0) { _working = false; Monitor.PulseAll(Queue); return; }
                    items = Queue.ToArray();
                    Queue.Clear();
                }
                foreach (var (path, text) in items)
                {
                    for (int attempt = 0; ; attempt++)
                    {
                        try { Write(path, text); break; }
                        catch (Exception ex)
                        {
                            // 防毒、備份軟體可能正好鎖著：等一下再試
                            if (attempt < 4) { Thread.Sleep(150 * (attempt + 1)); continue; }
                            Log.Error("存檔 " + Path.GetFileName(path), ex);
                            break;
                        }
                    }
                }
            }
        }

        /// <summary>等背景的存檔都寫完（最多等 ms 毫秒）</summary>
        public static bool FlushAll(int ms = 3000)
        {
            long end = Environment.TickCount64 + ms;
            lock (Queue)
            {
                while (_working)
                {
                    int left = (int)(end - Environment.TickCount64);
                    if (left <= 0 || !Monitor.Wait(Queue, left)) return !_working;
                }
                return true;
            }
        }

        /// <summary>
        /// 讀檔並解析：主檔不見了、空的或壞掉就改用 .bak。兩份都不行傳回 null，而且把壞掉的主檔另外留一份（.broken），不會直接被蓋掉。
        /// recovered＝用了備份；note＝發生什麼事（給記錄檔）
        /// </summary>
        public static T Read<T>(string path, Func<string, T> parse, out bool recovered, out string note) where T : class
        {
            recovered = false;
            note = null;
            bool mainExists = File.Exists(path);
            if (!mainExists && !File.Exists(path + ".bak")) return null;   // 第一次使用
            var main = TryRead(path, parse, out string why);
            if (main != null) return main;
            var bak = TryRead(path + ".bak", parse, out string why2);
            if (mainExists)
            {
                try { File.Copy(path, path + ".broken", true); } catch { }
            }
            note = $"{Path.GetFileName(path)} 讀不到（{why}）" + (bak != null ? "，改用備份" : $"，備份也不行（{why2}）");
            recovered = bak != null;
            return bak;
        }

        private static T TryRead<T>(string path, Func<string, T> parse, out string why) where T : class
        {
            why = "沒有這個檔案";
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    if (!File.Exists(path)) return null;
                    string text;
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs, Encoding.UTF8)) text = sr.ReadToEnd();
                    if (string.IsNullOrWhiteSpace(text.Trim('\0'))) { why = "檔案是空的"; return null; }
                    var v = parse(text);
                    if (v == null) why = "內容是空的";
                    return v;
                }
                catch (IOException ex) { why = ex.Message; Thread.Sleep(80); }   // 被別的程式鎖住：等一下再試
                catch (Exception ex) { why = ex.GetType().Name + "：" + ex.Message; return null; }
            }
            return null;
        }
    }
}

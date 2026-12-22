using System;
using System.IO;
using System.Text;
using System.Threading;

namespace IslandBar
{
    /// <summary>
    /// 簡易記錄檔：%AppData%\IslandBar\log.txt（超過 1 MB 就換一份新的，上一份留在 log.old.txt）。
    /// 寫檔在背景做、每 0.3 秒合併寫一次：呼叫的人（常常是畫面執行緒）不用等硬碟。
    /// 當掉、卡住、結束程式時會馬上寫完。
    /// </summary>
    public static class Log
    {
        private const long MaxBytes = 1024 * 1024;
        private static readonly object FileLock = new object();
        private static readonly StringBuilder Pending = new StringBuilder();
        private static readonly Timer Later = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        private static bool _scheduled;

        public static string FilePath { get; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IslandBar", "log.txt");

        static Log()
        {
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Flush();
        }

        public static void Write(string message)
        {
            try
            {
                string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}";
                lock (Pending)
                {
                    if (Pending.Length > 512 * 1024) Pending.Clear();   // 一直寫不進去（檔案被鎖住、硬碟滿了）：不要無限長大
                    Pending.Append(line);
                    if (_scheduled) return;
                    _scheduled = true;
                }
                Later.Change(300, Timeout.Infinite);
            }
            catch { }
        }

        /// <summary>把還沒寫的馬上寫進檔案</summary>
        public static void Flush()
        {
            string text;
            lock (Pending)
            {
                _scheduled = false;
                if (Pending.Length == 0) return;
                text = Pending.ToString();
                Pending.Clear();
            }
            try
            {
                lock (FileLock)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        // 保留上一份，方便回報問題時看得到出事前的紀錄
                        try { File.Move(FilePath, Path.Combine(Path.GetDirectoryName(FilePath), "log.old.txt"), true); } catch { }
                    }
                    File.AppendAllText(FilePath, text);
                }
            }
            catch (IOException)
            {
                // 別的程式正好在讀寫（例如 Claude Code 的 hook 也在寫）：放回去，等一下再試
                lock (Pending)
                {
                    Pending.Insert(0, text);
                    if (_scheduled) return;
                    _scheduled = true;
                }
                try { Later.Change(1000, Timeout.Infinite); } catch { }
            }
            catch { }
        }

        public static void Error(string where, Exception ex)
        {
            // 連線類的錯誤，外層只會說「請看內部例外」：把真正的原因也寫下來
            var inner = ex.InnerException == null ? null : ex.GetBaseException();
            Write($"[ERROR] {where}: {ex.GetType().Name}: {ex.Message}" + (inner == null ? "" : $" ← {inner.GetType().Name}: {inner.Message}"));
        }

        /// <summary>嚴重錯誤：連同呼叫堆疊整個寫下來，而且馬上寫進檔案（程式可能就要結束了）</summary>
        public static void Fatal(string where, Exception ex)
        {
            Write($"[FATAL] {where}: {ex}");
            Flush();
        }
    }
}

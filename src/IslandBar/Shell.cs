using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace IslandBar
{
    /// <summary>
    /// 打開檔案、資料夾、網址、Windows 設定。Windows 會先去問檔案總管、瀏覽器、防毒軟體，有時要好幾秒，
    /// 所以一律在背景開，不讓動態島跟著等。
    /// </summary>
    internal static class Shell
    {
        public static void Open(string target, string args = null)
        {
            if (string.IsNullOrWhiteSpace(target)) return;
            Task.Run(() =>
            {
                try { using var p = Process.Start(new ProcessStartInfo(target, args ?? "") { UseShellExecute = true }); }
                catch (Exception ex) { Log.Write($"打不開 {Describe(target)}：{ex.Message}"); }
            });
        }

        /// <summary>在檔案總管裡選取這個檔案</summary>
        public static void Reveal(string path) => Open("explorer.exe", $"/select,\"{path}\"");

        /// <summary>寫進記錄檔的樣子：網址只留網站名稱（會議連結、行事曆網址裡有私人內容）</summary>
        internal static string Describe(string target)
        {
            if (Uri.TryCreate(target, UriKind.Absolute, out var u) && !u.IsFile) return u.Scheme + ":" + (u.Host.Length > 0 ? "//" + u.Host + "/…" : "…");
            try { return Path.GetFileName(target.TrimEnd('\\', '/')); } catch { return "檔案"; }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace IslandBar.Services
{
    /// <summary>這一段是什麼：指令＋輸出、一般文字、跟 AI 說的話、AI 的回覆、AI 用的工具、狀態列之類</summary>
    public enum BlockKind { Shell, Text, User, Reply, Tool, Note }

    /// <summary>一段：指令＋它印出來的輸出，或 AI 對話裡的一則</summary>
    public sealed class TerminalBlock
    {
        public string Prompt = "";          // 「PS C:\Users\me> 」
        public string Command = "";         // 「git status」
        public List<string> Output = new List<string>();
        public bool IsPreamble;             // 第一個提示字元之前的內容
        public bool IsCurrent;              // 最後一個、還在等輸入的那一行
        public BlockKind Kind;
        public string PromptLine => Prompt + Command;

        /// <summary>整段的文字（畫面上顯示的、複製出去的都是這個）</summary>
        public string FullText
        {
            get
            {
                var parts = new List<string>();
                if (PromptLine.Length > 0) parts.Add(PromptLine);
                parts.AddRange(Output.Select(o => TerminalText.Unwrap(o, true)));
                return string.Join("\n", parts);
            }
        }
        public string OutputText => string.Join("\n", Output.Select(o => TerminalText.Unwrap(o, true)));
    }

    /// <summary>
    /// 讀終端機視窗裡的文字：
    /// · Windows Terminal、新版主控台：用無障礙介面（UI Automation 的 TextPattern）整個讀出來
    /// · 舊的主控台視窗（conhost）讀不到時：暫時附加到那個主控台，直接讀畫面緩衝區
    /// 讀到的文字再依提示字元（PS C:\>、C:\>、user@host:~$ …）切成一塊一塊。
    /// </summary>
    public static class TerminalText
    {
        public sealed class Result
        {
            public IntPtr Hwnd;
            public string App = "";
            public string Text = "";
            public int Columns;            // 知道寬度時（直接讀緩衝區）才有；用來接回被折斷的長行
            public string How = "";
            public string Error;
        }

        private static readonly string[] TerminalClasses = { "CASCADIA_HOSTING_WINDOW_CLASS", "ConsoleWindowClass", "PseudoConsoleWindow" };

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);

        public static string ClassOf(IntPtr h)
        {
            var sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static bool IsTerminal(IntPtr h) => h != IntPtr.Zero && TerminalClasses.Contains(ClassOf(h));

        /// <summary>前景是終端機就用它；不然找畫面上最上面的終端機視窗</summary>
        public static IntPtr FindTerminal(IntPtr preferred)
        {
            if (IsTerminal(preferred)) return preferred;
            var fg = GetForegroundWindow();
            if (IsTerminal(fg)) return fg;
            for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = GetWindow(h, 2 /* GW_HWNDNEXT */))
                if (IsWindowVisible(h) && !IsIconic(h) && IsTerminal(h)) return h;
            return IntPtr.Zero;
        }

        public static Result Read(IntPtr hwnd)
        {
            var r = new Result { Hwnd = hwnd };
            string cls = ClassOf(hwnd);
            r.App = cls == "CASCADIA_HOSTING_WINDOW_CLASS" ? "Windows Terminal" : "主控台";
            try
            {
                string t = ReadUia(hwnd);
                if (!string.IsNullOrWhiteSpace(t)) { r.Text = Clean(t); r.How = "uia"; return r; }
            }
            catch (Exception ex) { r.Error = "UIA: " + ex.Message; }
            if (cls == "ConsoleWindowClass")
            {
                try
                {
                    string t = ReadConsoleBuffer(hwnd, out int cols);
                    if (!string.IsNullOrWhiteSpace(t)) { r.Text = Clean(t); r.Columns = cols; r.How = "buffer"; r.Error = null; return r; }
                }
                catch (Exception ex) { r.Error = (r.Error == null ? "" : r.Error + "；") + "buffer: " + ex.Message; }
            }
            r.Error ??= "讀不到這個視窗的文字";
            return r;
        }

        /// <summary>UI Automation：找有 TextPattern 的元件（有焦點的那個分頁／窗格優先）</summary>
        private static string ReadUia(IntPtr hwnd)
        {
            var root = AutomationElement.FromHandle(hwnd);
            var cands = root.FindAll(TreeScope.Subtree, new PropertyCondition(AutomationElement.IsTextPatternAvailableProperty, true));
            AutomationElement best = null;
            double bestArea = -1;
            foreach (AutomationElement el in cands)
            {
                try
                {
                    if (el.Current.IsOffscreen) continue;
                    if (el.Current.HasKeyboardFocus) { best = el; break; }
                    var rc = el.Current.BoundingRectangle;
                    double area = rc.IsEmpty ? 0 : rc.Width * rc.Height;
                    if (area > bestArea) { bestArea = area; best = el; }
                }
                catch { }
            }
            if (best == null) return null;
            var tp = (TextPattern)best.GetCurrentPattern(TextPattern.Pattern);
            return tp.DocumentRange.GetText(-1);
        }

        // ---- 舊主控台：直接讀緩衝區 ----

        [StructLayout(LayoutKind.Sequential)] private struct COORD { public short X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct SMALL_RECT { public short Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct CONSOLE_SCREEN_BUFFER_INFO { public COORD dwSize; public COORD dwCursorPosition; public ushort wAttributes; public SMALL_RECT srWindow; public COORD dwMaximumWindowSize; }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(uint pid);
        [DllImport("kernel32.dll")] private static extern bool FreeConsole();
        [DllImport("kernel32.dll")] private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetConsoleScreenBufferInfo(IntPtr h, out CONSOLE_SCREEN_BUFFER_INFO info);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool ReadConsoleOutputCharacter(IntPtr h, [Out] StringBuilder buf, uint len, COORD at, out uint read);

        private static readonly object ConsoleLock = new object();

        private static string ReadConsoleBuffer(IntPtr hwnd, out int cols)
        {
            cols = 0;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return null;
            lock (ConsoleLock)
            {
                FreeConsole();
                SetConsoleCtrlHandler(IntPtr.Zero, true);   // 附加的這一下如果剛好有人按 Ctrl+C，不要連 IslandBar 一起結束
                if (!AttachConsole(pid)) throw new InvalidOperationException("無法附加到主控台（錯誤 " + Marshal.GetLastWin32Error() + "）");
                try
                {
                    var h = CreateFile("CONOUT$", 0x80000000 | 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                    if (h == IntPtr.Zero || h == new IntPtr(-1)) throw new InvalidOperationException("打不開主控台緩衝區");
                    try
                    {
                        if (!GetConsoleScreenBufferInfo(h, out var info)) throw new InvalidOperationException("讀不到緩衝區大小");
                        cols = info.dwSize.X;
                        int last = Math.Min(info.dwSize.Y - 1, Math.Max(info.dwCursorPosition.Y, info.srWindow.Bottom));
                        var sb = new StringBuilder();
                        var line = new StringBuilder(cols + 2);
                        for (short y = 0; y <= last; y++)
                        {
                            line.Clear();
                            line.EnsureCapacity(cols);
                            if (!ReadConsoleOutputCharacter(h, line, (uint)cols, new COORD { X = 0, Y = y }, out uint read)) break;
                            string s = line.ToString(0, (int)Math.Min(read, (uint)line.Length));
                            // 寫滿一整行（最後一格不是空白）：是被折斷的，標一下等等接回去
                            bool wrapped = s.Length >= cols && s[cols - 1] != ' ';
                            sb.Append(s.TrimEnd());
                            sb.Append(wrapped ? "\u0001" : "\n");
                        }
                        return sb.ToString();
                    }
                    finally { CloseHandle(h); }
                }
                finally { FreeConsole(); }
            }
        }

        /// <summary>統一換行、去掉每行結尾空白、去掉最後的空行</summary>
        internal static string Clean(string t)
        {
            var lines = t.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.TrimEnd()).ToList();
            while (lines.Count > 0 && lines[^1].Replace("\u0001", "").Length == 0) lines.RemoveAt(lines.Count - 1);
            while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
            return string.Join("\n", lines);
        }

        /// <summary>接回被視窗寬度折斷的長行（\u0001 是讀緩衝區時標的折行；沒有標記就照原樣）</summary>
        public static string Unwrap(string text, bool join) => join ? text.Replace("\u0001", "") : text.Replace("\u0001", "\n");

        // ---- 切區塊 ----

        private static readonly Regex[] PromptPatterns =
        {
            new Regex(@"^(\([\w.\-]+\) )?PS [^>]{1,260}> ?", RegexOptions.Compiled),                  // PowerShell：PS C:\Users\me>
            new Regex(@"^(\([\w.\-]+\) )?[A-Za-z]:\\[^>]{0,260}>", RegexOptions.Compiled),            // cmd：C:\Users\me>
            new Regex(@"^(\([\w.\-]+\) )?[\w.\-]+@[\w.\-]+(:[^$#]{0,260})?[$#] ", RegexOptions.Compiled), // bash：user@host:~/dir$
            new Regex(@"^(\([\w.\-]+\) )?(❯|➜|λ|\$|>>>) ", RegexOptions.Compiled),                // zsh／starship／python
        };

        public static bool TryPrompt(string line, out string prompt, out string command)
        {
            foreach (var re in PromptPatterns)
            {
                var m = re.Match(line);
                if (m.Success)
                {
                    prompt = m.Value;
                    command = line.Substring(m.Length);
                    return true;
                }
            }
            prompt = command = null;
            return false;
        }

        /// <summary>切成一段一段：AI 對話（Claude Code、Codex）照對話切，其他照提示字元切；正在輸入的那一行不算</summary>
        public static List<TerminalBlock> Parse(string text)
        {
            var blocks = AiTerminal.Detect(text) ? AiTerminal.Split(text) : Split(text);
            var result = new List<TerminalBlock>();
            foreach (var b in blocks)
            {
                if (b.IsPreamble) b.Kind = BlockKind.Text;
                if (b.IsCurrent && b.Command.Trim().Length == 0) continue;
                if (b.Kind != BlockKind.Text) { result.Add(b); continue; }
                // 看不出指令的文字：空行隔開的各算一段
                TerminalBlock cur = null;
                foreach (var line in b.Output)
                {
                    if (line.Replace("\u0001", "").Trim().Length == 0) { cur = null; continue; }
                    if (cur == null) result.Add(cur = new TerminalBlock { IsPreamble = true, Kind = BlockKind.Text });
                    cur.Output.Add(line);
                }
            }
            return result;
        }

        public static List<TerminalBlock> Split(string text)
        {
            var blocks = new List<TerminalBlock>();
            TerminalBlock cur = null;
            foreach (var raw in (text ?? "").Split('\n'))
            {
                if (TryPrompt(raw.Replace("\u0001", ""), out string p, out string c))
                {
                    // 指令本身太長被折到下一行：\u0001 接起來
                    cur = new TerminalBlock { Prompt = p, Command = raw.Replace("\u0001", "").Substring(p.Length) };
                    blocks.Add(cur);
                    continue;
                }
                if (cur == null) { cur = new TerminalBlock { IsPreamble = true }; blocks.Add(cur); }
                cur.Output.Add(raw);
            }
            // 最後一塊：只有提示字元、沒有輸出＝正在等輸入的那一行
            if (blocks.Count > 0)
            {
                var last = blocks[^1];
                if (!last.IsPreamble && last.Output.Count == 0) last.IsCurrent = true;
            }
            // 每塊結尾的空行去掉
            foreach (var b in blocks)
                while (b.Output.Count > 0 && b.Output[^1].Replace("\u0001", "").Trim().Length == 0) b.Output.RemoveAt(b.Output.Count - 1);
            return blocks;
        }
    }
}

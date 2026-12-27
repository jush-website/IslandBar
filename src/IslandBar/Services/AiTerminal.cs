using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace IslandBar.Services
{
    /// <summary>
    /// 看得懂終端機裡的 AI 對話（Claude Code、Codex）：每一則你說的話、每一則回覆、每次用工具各算一段。
    /// 回覆前面的圓點和縮排是畫面排版用的，拿掉；被視窗寬度折斷的長句接回來，貼到別的地方才不會斷成一截一截。
    /// </summary>
    internal static class AiTerminal
    {
        private static readonly Regex Dot = new Regex(@"^[●⏺][ \u00a0]", RegexOptions.Compiled);
        private static readonly Regex CodexDot = new Regex(@"^•[ \u00a0]", RegexOptions.Compiled);
        private static readonly Regex Ask = new Regex(@"^[❯›][ \u00a0]", RegexOptions.Compiled);
        private static readonly Regex AskOld = new Regex(@"^>[ \u00a0]", RegexOptions.Compiled);
        private static readonly Regex Busy = new Regex(@"^[✻✽✶✳✢✺∴][ \u00a0]", RegexOptions.Compiled);
        private static readonly Regex Rule = new Regex(@"^[─━]{10,}", RegexOptions.Compiled);
        private static readonly Regex ToolCall = new Regex(@"^[A-Za-z][\w .:\-]{0,60}\(", RegexOptions.Compiled);
        private static readonly Regex ListItem = new Regex(@"^([-*•◦▪☐☒✓✗✔]|\d{1,3}[.)、])\s+", RegexOptions.Compiled);

        private static string[] Lines(string text) => (text ?? "").Replace("\u0001", "").Split('\n');

        public static bool Detect(string text)
        {
            bool dot = false, codex = false, ask = false, askCodex = false, tool = false;
            foreach (var l in Lines(text))
            {
                if (l.Length == 0) continue;
                dot |= Dot.IsMatch(l);
                codex |= CodexDot.IsMatch(l);
                ask |= Ask.IsMatch(l) || AskOld.IsMatch(l) || l == "❯" || l == ">";
                askCodex |= l[0] == '›';
                tool |= l.StartsWith("  ⎿", StringComparison.Ordinal);
            }
            return dot && (ask || tool) || codex && askCodex;
        }

        public static List<TerminalBlock> Split(string text)
        {
            var lines = Lines(text);
            bool claude = lines.Any(l => Dot.IsMatch(l));
            var dot = claude ? Dot : CodexDot;
            // 舊版 Claude Code 用「> 」；有「❯」的時候「> 」就只是內容
            var ask = lines.Any(l => Ask.IsMatch(l) || l == "❯") ? Ask : AskOld;
            int end = InputBox(lines);

            var blocks = new List<TerminalBlock>();
            TerminalBlock cur = null;
            for (int i = 0; i < end; i++)
            {
                string l = lines[i];
                if (Rule.IsMatch(l)) { cur = null; continue; }     // 上下框線不是內容
                if (dot.IsMatch(l))
                {
                    string first = l.Substring(2);
                    bool tool = ToolCall.IsMatch(first) || i + 1 < end && Regex.IsMatch(lines[i + 1], @"^\s+[⎿└]");
                    blocks.Add(cur = new TerminalBlock { Kind = tool ? BlockKind.Tool : BlockKind.Reply });
                    cur.Output.Add(first);
                }
                else if (ask.IsMatch(l))
                {
                    blocks.Add(cur = new TerminalBlock { Kind = BlockKind.User });
                    cur.Output.Add(l.Substring(2));
                }
                else if (Busy.IsMatch(l))
                {
                    blocks.Add(cur = new TerminalBlock { Kind = BlockKind.Note });
                    cur.Output.Add(l);
                }
                else if (TerminalText.TryPrompt(l, out string p, out string c) && !Ask.IsMatch(l))
                    blocks.Add(cur = new TerminalBlock { Kind = BlockKind.Shell, Prompt = p, Command = c });
                else
                {
                    if (cur == null) { if (l.Trim().Length == 0) continue; blocks.Add(cur = new TerminalBlock { Kind = BlockKind.Text, IsPreamble = true }); }
                    // 對話裡的內容都縮排兩格
                    bool dent = cur.Kind is BlockKind.Reply or BlockKind.User or BlockKind.Tool;
                    cur.Output.Add(dent && l.StartsWith("  ", StringComparison.Ordinal) ? l.Substring(2) : l);
                }
            }
            int width = WrapWidth(lines, blocks);
            foreach (var b in blocks)
            {
                while (b.Output.Count > 0 && b.Output[^1].Trim().Length == 0) b.Output.RemoveAt(b.Output.Count - 1);
                if (width > 0 && b.Kind is BlockKind.Reply or BlockKind.User) b.Output = Join(b.Output, width);
            }
            if (blocks.Count > 0 && blocks[^1] is { Kind: BlockKind.Shell, Output.Count: 0 } last) last.IsCurrent = true;
            blocks.RemoveAll(b => b.Output.Count == 0 && b.PromptLine.Length == 0);
            return blocks;
        }

        /// <summary>最下面的輸入框和狀態列從第幾行開始（沒有就是總行數）</summary>
        private static int InputBox(string[] lines)
        {
            for (int i = lines.Length - 1; i > 0 && i >= lines.Length - 40; i--)
                if (lines[i].Length > 0 && "❯>›".IndexOf(lines[i][0]) >= 0 && Rule.IsMatch(lines[i - 1])
                    && lines.Skip(i + 1).Any(l => Rule.IsMatch(l)))   // 上下都有線才是輸入框
                    return i - 1;
            return lines.Length;
        }

        /// <summary>對話在多寬的地方換行（不含縮排）；看不出來就 0，不接行</summary>
        private static int WrapWidth(string[] lines, List<TerminalBlock> blocks)
        {
            int rule = lines.Where(l => Rule.IsMatch(l)).Select(Width).DefaultIfEmpty(0).Max();
            if (rule < 40) return 0;
            int longest = blocks.Where(b => b.Kind == BlockKind.Reply).SelectMany(b => b.Output).Select(Width).Where(w => w <= rule).DefaultIfEmpty(0).Max();
            return longest >= rule - 12 ? longest : 0;
        }

        /// <summary>下一行的第一個字放不下才換行的，就是被視窗折斷的：接回去。清單、表格、縮排不同的不接</summary>
        internal static List<string> Join(List<string> src, int width)
        {
            var res = new List<string>();
            int lastWidth = 0, hang = 0;    // 上一行原本多寬；接續行應該縮多少
            foreach (var l in src)
            {
                string body = l.TrimStart(' ');
                int indent = l.Length - body.Length;
                bool join = res.Count > 0 && body.Length > 0 && res[^1].Length > 0
                    && indent == hang && !ListItem.IsMatch(body) && !Boxy(body) && !Boxy(res[^1])
                    && lastWidth >= width * 6 / 10
                    && lastWidth + 1 + Width(FirstWord(body)) > width;
                if (join)
                {
                    bool cut = lastWidth >= width - 1 && (Wide(res[^1][^1]) || Wide(body[0]));   // 中文寫滿一行，中間本來就沒有空格
                    res[^1] += (cut ? "" : " ") + body;
                }
                else
                {
                    res.Add(l);
                    var m = ListItem.Match(body);
                    hang = indent + (m.Success ? m.Length : 0);
                }
                lastWidth = Width(l);
            }
            return res;
        }

        private static string FirstWord(string s) { int i = s.IndexOf(' '); return i < 0 ? s : s.Substring(0, i); }
        private static bool Boxy(string s) => s.Any(ch => ch >= 0x2500 && ch <= 0x257F);
        private static bool Wide(char c) => c >= 0x1100 && c <= 0x115F || c >= 0x2E80 && c <= 0xA4CF || c >= 0xAC00 && c <= 0xD7A3 || c >= 0xF900 && c <= 0xFAFF || c >= 0xFE30 && c <= 0xFE6F || c >= 0xFF00 && c <= 0xFF60 || c >= 0xFFE0 && c <= 0xFFE6;
        internal static int Width(string s) => s.Sum(c => Wide(c) ? 2 : 1);   // 表情符號兩個 char，剛好也是 2
    }
}

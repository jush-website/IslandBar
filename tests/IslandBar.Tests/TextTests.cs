using System;
using System.Linq;
using IslandBar.Services;
using IslandBar.Services.Voice;
using Xunit;

namespace IslandBar.Tests
{
    /// <summary>文字解析：終端機、歌詞、語音指令的數字與時間、hook 事件、訓練紀錄</summary>
    public class TextTests
    {
        // ---------------- 終端機複製 ----------------

        [Theory]
        [InlineData(@"PS C:\Users\me> git status", @"PS C:\Users\me> ", "git status")]
        [InlineData(@"(base) PS C:\Users\me> python a.py", @"(base) PS C:\Users\me> ", "python a.py")]
        [InlineData(@"C:\Users\me>dir /b", @"C:\Users\me>", "dir /b")]
        [InlineData("me@host:~/專案$ ls -la", "me@host:~/專案$ ", "ls -la")]
        [InlineData("root@host:/# whoami", "root@host:/# ", "whoami")]
        [InlineData("❯ npm run build", "❯ ", "npm run build")]
        [InlineData(">>> print(1)", ">>> ", "print(1)")]
        public void 認得提示字元(string line, string prompt, string command)
        {
            Assert.True(TerminalText.TryPrompt(line, out string p, out string c));
            Assert.Equal(prompt, p);
            Assert.Equal(command, c);
        }

        [Theory]
        [InlineData("    at Foo.Bar() in C:\\a.cs:line 3")]
        [InlineData("價錢是 $ 100")]
        [InlineData("")]
        [InlineData("-> 完成")]
        public void 不是提示字元(string line) => Assert.False(TerminalText.TryPrompt(line, out _, out _));

        [Fact]
        public void 切成一塊一塊()
        {
            var b = TerminalText.Split("Windows PowerShell\n\nPS C:\\> echo 1\n1\n\nPS C:\\> echo 2\n2\n2b\nPS C:\\> ");
            Assert.Equal(4, b.Count);
            Assert.True(b[0].IsPreamble);
            Assert.Equal("echo 1", b[1].Command);
            Assert.Equal(new[] { "1" }, b[1].Output);          // 結尾的空行去掉
            Assert.Equal(new[] { "2", "2b" }, b[2].Output);
            Assert.True(b[3].IsCurrent);
            Assert.False(b[2].IsCurrent);
            Assert.DoesNotContain(TerminalText.Split(""), x => !x.IsPreamble);
        }

        [Fact]
        public void 被視窗寬度折斷的長行接得回來()
        {
            string raw = TerminalText.Clean("PS C:\\> echo aaaa\u0001bbbb\naaaa\u0001bbbb   \n\n\n");
            var b = Assert.Single(TerminalText.Split(raw));
            Assert.Equal("echo aaaabbbb", b.Command);
            Assert.Equal("aaaabbbb", TerminalText.Unwrap(b.Output[0], true));
            Assert.Equal("aaaa\nbbbb", TerminalText.Unwrap(b.Output[0], false));
        }

        // ---------------- 歌詞 ----------------

        [Fact]
        public void 歌詞時間()
        {
            var l = LyricsService.Parse("[ar:某人]\r\n[00:10.50]第二句\r\n[00:01.00][01:02]第一句\r\n沒有時間");
            Assert.Equal(new[] { 1.0, 10.5, 62.0 }, l.Select(x => x.Time.TotalSeconds));
            Assert.Equal(-1, LyricsService.IndexAt(l, TimeSpan.FromSeconds(0.5)));
            Assert.Equal(0, LyricsService.IndexAt(l, TimeSpan.FromSeconds(1)));
            Assert.Equal(1, LyricsService.IndexAt(l, TimeSpan.FromSeconds(61.9)));
            Assert.Equal(2, LyricsService.IndexAt(l, TimeSpan.FromHours(1)));
            Assert.Equal(-1, LyricsService.IndexAt(null, TimeSpan.Zero));
        }

        [Theory]
        [InlineData("某歌 (Official Music Video)", "某人", "某歌", "某人")]
        [InlineData("某人 - 某歌【官方完整版 MV】", "某人 - Topic", "某歌", "某人")]
        [InlineData("Song (Part 2) Name (Official Video)", "A", "Song (Part 2) Name", "A")]   // 前面的括號不能一起被吃掉
        [InlineData("某歌 feat. 別人", "SomeoneVEVO", "某歌", "Someone")]
        [InlineData(null, null, "", "")]
        public void 整理歌名(string title, string artist, string t, string a) => Assert.Equal((t, a), LyricsService.Clean(title, artist));

        // ---------------- 語音指令：數字與時間 ----------------

        [Theory]
        [InlineData("5", 5)]
        [InlineData("十", 10)]
        [InlineData("十五", 15)]
        [InlineData("二十", 20)]
        [InlineData("兩百五十", 250)]
        [InlineData("一百零五", 105)]
        [InlineData("一百五", 150)]
        [InlineData("零", 0)]
        public void 中文數字(string s, int expected) => Assert.Equal(expected, Commands.ParseNumber(s));

        [Theory]
        [InlineData("")]
        [InlineData("很多")]
        [InlineData(null)]
        public void 不是數字(string s) => Assert.Null(Commands.ParseNumber(s));

        [Theory]
        [InlineData("5分鐘", 300)]
        [InlineData("半小時", 1800)]
        [InlineData("一個半小時", 5400)]
        [InlineData("兩小時半", 9000)]
        [InlineData("1小時30分", 5400)]
        [InlineData("九十秒", 90)]
        [InlineData("2.5 hours", 9000)]
        [InlineData("10 mins", 600)]
        public void 時間長度(string s, int seconds)
        {
            Assert.True(Commands.TryDuration(s, out var d));
            Assert.Equal(seconds, d.TotalSeconds);
        }

        [Theory]
        [InlineData("等一下")]
        [InlineData("30小時")]    // 一天以上不收
        [InlineData("")]
        public void 不是時間長度(string s) => Assert.False(Commands.TryDuration(s, out _));

        // ---------------- hook ----------------

        [Fact]
        public void Claude_Code_的事件()
        {
            var ev = new AgentEvent();
            HookBridge.ParseClaude(@"{""hook_event_name"":""Notification"",""message"":""需要確認"",""cwd"":""C:\\work\\IslandBar\\""}", ev);
            Assert.Equal(("notification", "需要確認", "IslandBar"), (ev.Kind, ev.Text, ev.Folder));
            ev = new AgentEvent();
            HookBridge.ParseClaude("不是 JSON", ev);
            Assert.Equal("stop", ev.Kind);
        }

        [Fact]
        public void Codex_的事件太長會截短()
        {
            var ev = new AgentEvent();
            HookBridge.ParseCodex("{\"type\":\"agent-turn-complete\",\"last-assistant-message\":\"" + new string('長', 300) + "\",\"cwd\":\"/home/me/proj\"}", ev);
            Assert.Equal("agent-turn-complete", ev.Kind);
            Assert.Equal(121, ev.Text.Length);
            Assert.Equal("proj", ev.Folder);
        }

        // ---------------- 訓練紀錄 ----------------

        [Fact]
        public void 訓練紀錄取最後一筆()
        {
            var t = MainWindow.ParseTrainingTail("Epoch 1/100 loss: 0.93\nEpoch [12/100] train_loss=1.2e-3 val_loss: 0.45\n 34%|███▍      | 34/100");
            Assert.Equal(("12/100", "0.45", "34%"), t);
            Assert.Equal(((string)null, (string)null, (string)null), MainWindow.ParseTrainingTail("hello"));
        }
    }
}

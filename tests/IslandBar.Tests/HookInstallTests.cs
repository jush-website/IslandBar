using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using IslandBar.Services;
using Xunit;

namespace IslandBar.Tests
{
    /// <summary>
    /// 會改到別的程式的設定檔（Claude Code 的 settings.json、Codex 的 config.toml）：
    /// 使用者原本的內容一個都不能少，解除之後要跟原本一樣。全部在暫存資料夾裡測，不碰真正的設定。
    /// </summary>
    public sealed class HookInstallTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "islandbar-test-" + Guid.NewGuid().ToString("N"));
        private readonly string _oldClaude = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"), _oldCodex = Environment.GetEnvironmentVariable("CODEX_HOME"), _oldLine = HookBridge.StatusLineFile;
        private string Claude => Path.Combine(_dir, "claude", "settings.json");
        private string Codex => Path.Combine(_dir, "codex", "config.toml");

        public HookInstallTests()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Claude));
            Directory.CreateDirectory(Path.GetDirectoryName(Codex));
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Path.GetDirectoryName(Claude));
            Environment.SetEnvironmentVariable("CODEX_HOME", Path.GetDirectoryName(Codex));
            HookBridge.StatusLineFile = Path.Combine(_dir, "claude-statusline.json");
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", _oldClaude);
            Environment.SetEnvironmentVariable("CODEX_HOME", _oldCodex);
            HookBridge.StatusLineFile = _oldLine;
            try { Directory.Delete(_dir, true); } catch { }
        }

        private const string Mine = @"{ ""model"": ""opus"", ""permissions"": { ""allow"": [""Bash(git status)""] },
            ""hooks"": { ""Stop"": [ { ""hooks"": [ { ""type"": ""command"", ""command"": ""echo 我自己的"" } ] } ] },
            ""statusLine"": { ""type"": ""command"", ""command"": ""node \""C:/額度 測試/line.js\"""", ""padding"": 1 } }";

        private static bool Same(string a, string b) => JsonNode.DeepEquals(JsonNode.Parse(a), JsonNode.Parse(b));

        [Fact]
        public void 裝上通知再移除_設定跟原本一樣()
        {
            File.WriteAllText(Claude, Mine);
            Assert.Equal(Claude, HookBridge.InstallClaude());
            HookBridge.InstallClaude();   // 按兩次也只有一份
            var hooks = JsonNode.Parse(File.ReadAllText(Claude))["hooks"];
            Assert.Equal(2, hooks["Stop"].AsArray().Count);
            Assert.Contains("我自己的", hooks["Stop"][0]["hooks"][0]["command"].ToString());
            Assert.Contains("--hook claude", hooks["Notification"][0]["hooks"][0]["command"].ToString());
            Assert.True(HookBridge.IsClaudeInstalled());

            HookBridge.UninstallClaude();
            Assert.True(Same(Mine, File.ReadAllText(Claude)));
            Assert.False(HookBridge.IsClaudeInstalled());
        }

        [Fact]
        public void 接手狀態列再還原_原本的狀態列還在()
        {
            File.WriteAllText(Claude, Mine);
            HookBridge.InstallClaudeStatusLine();
            var line = JsonNode.Parse(File.ReadAllText(Claude))["statusLine"];
            Assert.EndsWith("--statusline --chain", line["command"].ToString());
            Assert.Equal(1, (int)line["padding"]);
            HookBridge.InstallClaudeStatusLine();   // 已經接手過：不能把自己當成使用者原本的狀態列，也不能把後面接的弄丟
            Assert.EndsWith("--statusline --chain", JsonNode.Parse(File.ReadAllText(Claude))["statusLine"]["command"].ToString());

            HookBridge.UninstallClaudeStatusLine();
            Assert.True(Same(Mine, File.ReadAllText(Claude)));
        }

        [Fact]
        public void 沒有設定檔就新建_移除後不留東西()
        {
            HookBridge.InstallClaude();
            HookBridge.InstallClaudeStatusLine();
            Assert.True(HookBridge.IsClaudeStatusLineInstalled());
            HookBridge.UninstallClaudeStatusLine();
            HookBridge.UninstallClaude();
            Assert.True(Same("{}", File.ReadAllText(Claude)));
            Assert.DoesNotContain(Directory.GetFiles(Path.GetDirectoryName(Claude)), f => f.EndsWith(".tmp"));
        }

        [Fact]
        public void 設定檔壞掉時不會把它蓋掉()
        {
            File.WriteAllText(Claude, "{ 不是 JSON");
            Assert.ThrowsAny<Exception>(() => HookBridge.InstallClaude());
            Assert.Equal("{ 不是 JSON", File.ReadAllText(Claude));
        }

        [Fact]
        public void Codex_加在最上面_移除後原本的都在()
        {
            var mine = new[] { "model = \"gpt-5\"", "", "[projects.'C:\\work']", "trust_level = \"trusted\"" };
            File.WriteAllLines(Codex, mine);
            HookBridge.InstallCodex();
            HookBridge.InstallCodex();
            var lines = File.ReadAllLines(Codex);
            Assert.StartsWith("notify = [", lines[0]);
            Assert.Equal(mine, lines.Skip(1));
            Assert.True(HookBridge.IsCodexInstalled());
            HookBridge.UninstallCodex();
            Assert.Equal(mine, File.ReadAllLines(Codex));
        }

        [Fact]
        public void Codex_已經有別的通知就不動()
        {
            var mine = new[] { "notify = [\"python\", \"my.py\"]", "model = \"gpt-5\"" };
            File.WriteAllLines(Codex, mine);
            Assert.Throws<InvalidOperationException>(() => HookBridge.InstallCodex());
            Assert.Equal(mine, File.ReadAllLines(Codex));
        }
    }
}

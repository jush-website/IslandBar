using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace IslandBar.Tests
{
    /// <summary>存檔不會因為寫到一半停電、檔案壞掉而整份設定不見</summary>
    public sealed class SafeFileTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "islandbar-test-" + Guid.NewGuid().ToString("N"));
        private string F(string name) => Path.Combine(_dir, name);
        public SafeFileTests() => Directory.CreateDirectory(_dir);
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private static string Parse(string s) => s.StartsWith("ok") ? s : throw new FormatException("壞掉了");

        [Fact]
        public void 第一次使用沒有檔案()
        {
            Assert.Null(SafeFile.Read(F("a.json"), Parse, out bool recovered, out string note));
            Assert.False(recovered);
            Assert.Null(note);   // 不是問題，不要記成錯誤
        }

        [Fact]
        public void 寫入後讀得回來而且留一份備份()
        {
            SafeFile.Write(F("a.json"), "ok 1");
            SafeFile.Write(F("a.json"), "ok 2");
            Assert.Equal("ok 2", SafeFile.Read(F("a.json"), Parse, out bool recovered, out _));
            Assert.False(recovered);
            Assert.Equal("ok 1", File.ReadAllText(F("a.json.bak")));
            Assert.False(File.Exists(F("a.json.tmp")));
        }

        [Theory]
        [InlineData("")]
        [InlineData("\0\0\0\0")]          // 停電後常見：檔案長度對，內容全是 0
        [InlineData("{ 寫到一半")]
        public void 主檔壞掉改用備份(string broken)
        {
            SafeFile.Write(F("a.json"), "ok 1");
            SafeFile.Write(F("a.json"), "ok 2");
            File.WriteAllText(F("a.json"), broken);
            Assert.Equal("ok 1", SafeFile.Read(F("a.json"), Parse, out bool recovered, out string note));
            Assert.True(recovered);
            Assert.Contains("改用備份", note);
            Assert.True(File.Exists(F("a.json.broken")));   // 壞掉的那份留著
        }

        [Fact]
        public void 主檔不見了改用備份()
        {
            SafeFile.Write(F("a.json"), "ok 1");
            SafeFile.Write(F("a.json"), "ok 2");
            File.Delete(F("a.json"));
            Assert.Equal("ok 1", SafeFile.Read(F("a.json"), Parse, out bool recovered, out _));
            Assert.True(recovered);
        }

        [Fact]
        public void 兩份都壞掉就說清楚()
        {
            File.WriteAllText(F("a.json"), "bad");
            File.WriteAllText(F("a.json.bak"), "bad");
            Assert.Null(SafeFile.Read(F("a.json"), Parse, out bool recovered, out string note));
            Assert.False(recovered);
            Assert.Contains("備份也不行", note);
        }

        [Fact]
        public void 背景連續存很多次最後一次為準()
        {
            for (int i = 0; i < 200; i++) SafeFile.WriteLater(F("b.json"), "ok " + i);
            Assert.True(SafeFile.FlushAll(10000));
            Assert.Equal("ok 199", File.ReadAllText(F("b.json")));
        }

        [Fact]
        public async Task 檔案暫時被別的程式鎖住也寫得進去()
        {
            SafeFile.Write(F("c.json"), "ok 1");
            var hold = new FileStream(F("c.json"), FileMode.Open, FileAccess.Read, FileShare.None);
            SafeFile.WriteLater(F("c.json"), "ok 2");
            await Task.Delay(300);
            hold.Dispose();
            Assert.True(SafeFile.FlushAll(10000));
            Assert.Equal("ok 2", File.ReadAllText(F("c.json")));
        }
    }
}

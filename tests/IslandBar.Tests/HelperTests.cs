using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace IslandBar.Tests
{
    public class HelperTests
    {
        [Fact]
        public async Task 拖滑桿最後一定停在最後的值而且一次只做一個()
        {
            var seen = new List<int>();
            int running = 0;
            bool overlap = false;
            var latest = new LatestOnly<int>(v =>
            {
                if (Interlocked.Increment(ref running) > 1) overlap = true;
                Thread.Sleep(3);   // 音訊服務要一點時間
                lock (seen) seen.Add(v);
                Interlocked.Decrement(ref running);
            });
            for (int i = 1; i <= 300; i++) { latest.Set(i); if (i % 50 == 0) await Task.Delay(5); }
            for (int i = 0; i < 200; i++) { lock (seen) if (seen.LastOrDefault() == 300) break; await Task.Delay(10); }
            lock (seen)
            {
                Assert.Equal(300, seen.Last());
                Assert.Equal(seen.OrderBy(x => x), seen);   // 不會倒退
                Assert.True(seen.Count < 200, "中間的值應該跳過，不是每個都做");
            }
            Assert.False(overlap);
        }

        [Fact]
        public async Task 其中一次失敗不影響後面()
        {
            int last = 0;
            var latest = new LatestOnly<int>(v => { if (v == 1) throw new InvalidOperationException("測試"); last = v; });
            latest.Set(1);
            await Task.Delay(50);
            latest.Set(2);
            for (int i = 0; i < 100 && last != 2; i++) await Task.Delay(10);
            Assert.Equal(2, last);
        }

        [Theory]
        [InlineData("https://meet.google.com/abc-defg-hij?authuser=0", "https://meet.google.com/…")]
        [InlineData("ms-settings:bluetooth", "ms-settings:…")]
        [InlineData(@"C:\Users\me\文件\秘密計畫.docx", "秘密計畫.docx")]
        [InlineData(@"D:\下載\", "下載")]
        [InlineData("notepad.exe", "notepad.exe")]
        public void 記錄檔裡不寫完整網址(string target, string expected) => Assert.Equal(expected, Shell.Describe(target));
    }
}

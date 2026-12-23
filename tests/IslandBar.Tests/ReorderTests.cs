using System.Collections.Generic;
using System.Linq;
using IslandBar.Services;
using Xunit;

namespace IslandBar.Tests
{
    public class ReorderTests
    {
        private static readonly double[] Sizes = { 50, 100, 30, 80 };

        [Theory]
        [InlineData(0, 0, 0)]
        [InlineData(0, 49, 0)]      // 還沒超過第 2 個的一半
        [InlineData(0, 51, 1)]
        [InlineData(0, 116, 2)]     // 100 + 15
        [InlineData(0, 9999, 3)]
        [InlineData(3, -14, 3)]
        [InlineData(3, -16, 2)]
        [InlineData(3, -9999, 0)]
        [InlineData(1, -26, 0)]
        public void 拖多遠算換過去(int from, double delta, int to) => Assert.Equal(to, DragReorder.Target(Sizes, from, delta));

        [Fact]
        public void 旁邊的讓開()
        {
            Assert.Equal(new[] { 0, -1, -1, 0 }, Enumerable.Range(0, 4).Select(i => DragReorder.Shift(i, 0, 2)));
            Assert.Equal(new[] { 0, 1, 1, 0 }, Enumerable.Range(0, 4).Select(i => DragReorder.Shift(i, 3, 1)));
        }

        [Theory]
        [InlineData("a,b,c", "a,b,c", 0, 2, "b,c,a")]
        [InlineData("a,b,c", "a,b,c", 2, 0, "c,a,b")]
        [InlineData("a,b,c", "a,b,c", 1, 1, "a,b,c")]
        [InlineData("a,x,b,y,c", "a,b,c", 0, 1, "x,b,a,y,c")]   // x、y 現在沒顯示：不見的項目不會被刪掉
        [InlineData("a,x,b,y,c", "a,b,c", 2, 1, "a,x,c,b,y")]
        [InlineData("a,b", "a,b", 0, 5, "a,b")]
        [InlineData("a,b", "a,z", 0, 1, "a,b")]                 // 清單剛好被改過
        public void 換順序(string all, string visible, int from, int to, string expected) =>
            Assert.Equal(expected, string.Join(",", TaskbarOrder.Move(all.Split(','), visible.Split(','), from, to)));

        [Fact]
        public void 空間不夠時照原本的優先順序()
        {
            var items = new List<string> { "c", "new", "a", "b" };
            Assert.Equal(items, TaskbarOrder.ByPriority(items, x => x, new List<string>()));
            Assert.Equal(new[] { "a", "b", "c", "new" }, TaskbarOrder.ByPriority(items, x => x, new[] { "a", "b", "c" }));
        }
    }

    public class SlowPcTests
    {
        [Fact]
        public void 一分鐘內三次很慢才記而且十分鐘一次()
        {
            var d = new SlowPc.Detector();
            Assert.False(d.Add(0, 5000));
            Assert.False(d.Add(1000, 20));          // 正常的不算
            Assert.False(d.Add(2000, 1200));
            Assert.True(d.Add(5000, 1500));
            for (int i = 0; i < 100; i++) Assert.False(d.Add(6000 + i * 5000, 3000));
            Assert.False(d.Claim(500_000));
            Assert.True(d.Add(700_000, 3000) || d.Add(701_000, 3000) || d.Add(702_000, 3000));

            var sparse = new SlowPc.Detector();     // 偶爾頓一下（切換遠端桌面）不算
            for (int i = 0; i < 20; i++) Assert.False(sparse.Add(i * 40_000L, 2000));
        }

        [Fact]
        public void 列出誰用得最多()
        {
            SlowPc.Proc P(string n, long pid, double cpuSec, double mb, double ioMb = 0, uint faults = 0) =>
                new SlowPc.Proc { Name = n, Pid = pid, Created = pid, CpuTicks = (long)(cpuSec * 1e7), PrivateBytes = (long)(mb * 1048576), IoBytes = (long)(ioMb * 1048576), HardFaults = faults };
            var a = new[] { P("Idle", 0, 100, 0), P("python", 1, 10, 3000), P("python", 2, 20, 3000), P("chrome", 3, 5, 900, 10, 100) };
            var b = new[] { P("Idle", 0, 110, 0), P("python", 1, 12, 3000), P("python", 2, 24, 3000), P("chrome", 3, 5, 900, 40, 700), P("node", 4, 1.2, 50) };
            string s = SlowPc.Summarize(a, b, 3, 4);
            Assert.Contains("CPU 共 60%：python×2 50%、node 10%", s);   // (2+4)/3 秒/4 核心
            Assert.Contains("記憶體：python×2 5.9 GB、chrome 900 MB", s);
            Assert.Contains("讀寫：chrome 10 MB/s", s);
            Assert.Contains("從硬碟讀回記憶體：chrome 200 次/秒", s);
            Assert.DoesNotContain("Idle", s);
        }

        [Fact]
        public void 真的讀得到每個程式的用量()
        {
            var list = SlowPc.Snapshot();
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            var mine = list.Single(p => p.Pid == me.Id);
            Assert.Equal(me.ProcessName, mine.Name);
            Assert.InRange(mine.PrivateBytes, 1_000_000, 4_000_000_000);
            Assert.InRange(mine.CpuTicks / 1e7, me.TotalProcessorTime.TotalSeconds - 5, me.TotalProcessorTime.TotalSeconds + 1);
            Assert.True(list.Count > 20);
            Assert.True(list.Sum(p => p.IoBytes) > 0);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using Xunit;

namespace IslandBar.Tests
{
    /// <summary>每一種風格、強調色的字都要看得清楚（WCAG 對比）</summary>
    public class ThemeTests
    {
        public static IEnumerable<object[]> Themes => UiTheme.Themes.Select(t => new object[] { t.Id });

        [Fact]
        public void 對比算法()
        {
            Assert.Equal(21, UiTheme.ContrastRatio(Colors.Black, Colors.White), 3);
            Assert.Equal(1, UiTheme.ContrastRatio(Colors.Red, Colors.Red), 3);
            Assert.Equal(4.54, UiTheme.ContrastRatio(Color.FromRgb(0x76, 0x76, 0x76), Colors.White), 2);
        }

        [Theory]
        [MemberData(nameof(Themes))]
        public void 每種風格的字都看得清楚(string id)
        {
            var p = UiTheme.Find(id);
            var on = UiTheme.Surfaces(p);
            void AtLeast(double ratio, Color c, string what)
            {
                double worst = on.Min(b => UiTheme.ContrastRatio(c, b));
                Assert.True(worst >= ratio, $"{p.Name} 的{what}只有 {worst:0.0}，要 {ratio}");
            }
            AtLeast(7, p.Fg, "主要文字");
            AtLeast(UiTheme.TextContrast, UiTheme.Readable(p.Dim, UiTheme.TextContrast, on), "小字");
            AtLeast(UiTheme.FaintContrast, UiTheme.Readable(p.Faint, UiTheme.FaintContrast, on), "提示字");
            foreach (var a in UiTheme.Accents)
                AtLeast(UiTheme.TextContrast, UiTheme.Readable(p.Dark ? a.dark : a.light, UiTheme.TextContrast, on), "強調色 " + a.name);
        }

        [Fact]
        public void 深色底上原本的顏色不會被改掉()
        {
            var dark = Color.FromRgb(0x0D, 0x0D, 0x0F);
            foreach (var c in new[] { Color.FromRgb(0xFF, 0x5C, 0x5C), Color.FromRgb(0xFA, 0xCC, 0x15), Color.FromRgb(0x4A, 0xDE, 0x80), Color.FromRgb(0x60, 0xA5, 0xFA), Color.FromRgb(0xFF, 0xB4, 0x54) })
                Assert.Equal(c, UiTheme.Readable(c, UiTheme.TextContrast, dark));
        }

        [Fact]
        public void 任何底色和任何顏色都調得到看得清楚()
        {
            var rnd = new Random(7);
            Color R() => Color.FromRgb((byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256));
            for (int i = 0; i < 2000; i++)
            {
                Color bg = R(), c = UiTheme.Readable(R(), 4.5, bg);
                Assert.True(UiTheme.ContrastRatio(c, bg) >= 4.5, $"底 {bg} 字 {c}");
            }
        }

        [Fact]
        public void 自己挑的字色只在看不到時才調()
        {
            var navy = Color.FromRgb(0x14, 0x2A, 0x3F);
            Color cream = Color.FromRgb(0xF4, 0xEF, 0xE6), black = Color.FromRgb(0x0E, 0x0E, 0x10);
            Assert.Equal(navy, UiTheme.CustomInk(navy, cream));        // 看得到：完全照使用者的
            var fixedInk = UiTheme.CustomInk(navy, black);             // 換成深色風格：原本幾乎看不到
            Assert.True(UiTheme.ContrastRatio(fixedInk, black) >= 4.5);
            Assert.True(fixedInk.B > fixedInk.R);                      // 還是偏藍
        }

        [Fact]
        public void 半透明疊在底色上()
        {
            Assert.InRange(UiTheme.Over(Color.FromArgb(128, 0, 0, 0), Colors.White).R, 126, 128);
            Assert.Equal(Colors.White, UiTheme.Over(Color.FromArgb(0, 0, 0, 0), Colors.White));
        }
    }
}

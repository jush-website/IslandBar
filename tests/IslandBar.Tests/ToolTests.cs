using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Windows.Media;
using IslandBar.Services;
using Xunit;

namespace IslandBar.Tests
{
    /// <summary>手機傳檔、更新、耗電、裝置、首頁排列、顏色</summary>
    public class ToolTests
    {
        // ---------------- 手機傳檔 ----------------

        [Theory]
        [InlineData("照片.jpg", "照片.jpg")]
        [InlineData(@"..\..\Windows\System32\evil.dll", "evil.dll")]
        [InlineData("../../etc/passwd", "passwd")]
        [InlineData("a:b*c?.txt", "abc.txt")]
        [InlineData("名字 . ", "名字")]
        [InlineData(".htaccess", "htaccess")]
        [InlineData("CON.txt", "_CON.txt")]
        [InlineData("com1", "_com1")]
        [InlineData("a\u0000\u001fb.txt", "ab.txt")]
        public void 檔名只留安全的部分(string name, string expected) => Assert.Equal(expected, PhoneShare.SafeName(name));

        [Theory]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("...")]
        [InlineData("/")]
        public void 沒有檔名就取一個(string name) => Assert.StartsWith("手機檔案_", PhoneShare.SafeName(name));

        [Fact]
        public void 太長的檔名保留副檔名()
        {
            string n = PhoneShare.SafeName(new string('長', 400) + ".jpeg");
            Assert.Equal(150, n.Length);
            Assert.EndsWith(".jpeg", n);
        }

        [Fact]
        public void 同名檔案不會蓋掉()
        {
            string dir = Path.Combine(Path.GetTempPath(), "islandbar-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                Assert.Equal(Path.Combine(dir, "a.txt"), PhoneShare.UniquePath(dir, "a.txt"));
                File.WriteAllText(Path.Combine(dir, "a.txt"), "");
                Directory.CreateDirectory(Path.Combine(dir, "a (2).txt"));
                Assert.Equal(Path.Combine(dir, "a (3).txt"), PhoneShare.UniquePath(dir, "a.txt"));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Theory]
        [InlineData("192.168.1.5", true)]
        [InlineData("10.0.0.1", true)]
        [InlineData("172.16.0.1", true)]
        [InlineData("172.32.0.1", false)]
        [InlineData("100.100.1.1", true)]      // Tailscale
        [InlineData("8.8.8.8", false)]
        [InlineData("::1", true)]
        [InlineData("fe80::1", true)]
        [InlineData("fd00::1", true)]
        [InlineData("2001:4860:4860::8888", false)]
        [InlineData("::ffff:192.168.1.5", true)]
        [InlineData("::ffff:8.8.8.8", false)]
        public void 只接受區域網路(string ip, bool local) => Assert.Equal(local, PhoneShare.IsLocal(IPAddress.Parse(ip)));

        // ---------------- 更新 ----------------

        [Theory]
        [InlineData("sha256:E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
        [InlineData("sha256:1234", null)]
        [InlineData("sha512:abc", null)]
        [InlineData(null, null)]
        [InlineData("sha256:Z3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855", null)]
        public void 安裝檔的雜湊值(string digest, string expected) => Assert.Equal(expected, UpdateService.Sha256Of(digest));

        // ---------------- 耗電 ----------------

        [Fact]
        public void 有整機功耗就不重複加()
        {
            var all = new[] { "RAPL_Package0_PKG", "RAPL_Package0_PP0", "RAPL_Package0_PP1", "RAPL_Package0_DRAM", "_Total" };
            Assert.Equal(new[] { "RAPL_Package0_PKG", "RAPL_Package0_DRAM" }, all.Where(EnergyService.PickRapl(all)));
            var laptop = all.Append("RAPL_Package0_PSYS").ToArray();
            Assert.Equal(new[] { "RAPL_Package0_PSYS" }, laptop.Where(EnergyService.PickRapl(laptop)));
        }

        [Theory]
        [InlineData("Intel(R) Core(TM) i5-6500 CPU @ 3.20GHz", 65)]
        [InlineData("13th Gen Intel(R) Core(TM) i7-13700K", 125)]
        [InlineData("11th Gen Intel(R) Core(TM) i5-1135G7 @ 2.40GHz", 15)]
        [InlineData("Intel(R) Core(TM) i7-7700HQ CPU", 45)]
        [InlineData("AMD Ryzen 7 7800X3D 8-Core Processor", 120)]
        [InlineData("AMD Ryzen 5 5600U with Radeon Graphics", 15)]
        [InlineData("沒聽過的", 0)]
        public void 猜處理器功耗(string name, double watts) => Assert.Equal(watts, EnergyService.GuessTdp(name));

        [Fact]
        public void 電費級距()
        {
            var s = new AppSettings { EnergyTier = 1, EnergyCustomPrice = 0 };
            Assert.Equal(2.26, EnergyService.PricePerKwh(s, new DateTime(2026, 1, 1)));
            Assert.Equal(2.55, EnergyService.PricePerKwh(s, new DateTime(2026, 7, 1)));
            s.EnergyCustomPrice = 4;
            Assert.Equal(4, EnergyService.PricePerKwh(s, new DateTime(2026, 7, 1)));
            s.EnergyCustomPrice = 0;
            s.EnergyTier = 99;
            Assert.True(EnergyService.PricePerKwh(s, new DateTime(2026, 7, 1)) > 0);
        }

        // ---------------- 裝置 ----------------

        [Fact]
        public void 同一個裝置只列一次()
        {
            var g = Guid.NewGuid();
            DeviceBattery D(string id, string name, Guid? c = null) => new DeviceBattery { Id = id, Name = name, ContainerId = c };
            Assert.True(DeviceBatteryService.SameDevice(D("1", "Logitech MX Master 3S"), D("2", "MX Master 3S")));
            Assert.True(DeviceBatteryService.SameDevice(D("1", "滑鼠", g), D("2", "Mouse", g)));
            Assert.False(DeviceBatteryService.SameDevice(D("1", "滑鼠", Guid.Empty), D("2", "鍵盤", Guid.Empty)));
            Assert.False(DeviceBatteryService.SameDevice(D("1", ""), D("2", "")));
        }

        // ---------------- 首頁排列 ----------------

        [Fact]
        public void 預設的首頁排得下()
        {
            foreach (var (id, _) in MainWindow.HomeProfiles)
            {
                var placed = MainWindow.PlaceHome(MainWindow.DefaultHomeLayout(id), out int used, out var over);
                Assert.Empty(over);
                Assert.Equal(MainWindow.HomeCols * MainWindow.HomeRows, used);
                Assert.Equal(used, Cells(placed).Distinct().Count());   // 沒有重疊
            }
        }

        [Fact]
        public void 放不下的會列出來_亂寫的大小會修正()
        {
            var list = new List<HomeWidget> { new HomeWidget("clock", 99, 99), new HomeWidget("media", 0, 0) };
            var placed = MainWindow.PlaceHome(list, out int used, out var over);
            Assert.Single(placed);
            Assert.Equal(8, used);
            Assert.Single(over);
            Assert.Equal((1, 1), (over[0].W, over[0].H));
        }

        private static IEnumerable<(int, int)> Cells(List<(HomeWidget w, int row, int col)> placed) =>
            placed.SelectMany(p => Enumerable.Range(p.row, p.w.H).SelectMany(r => Enumerable.Range(p.col, p.w.W).Select(c => (r, c))));

        // ---------------- 顏色 ----------------

        [Theory]
        [InlineData("#142A3F", "#142A3F")]
        [InlineData("abc", "#AABBCC")]
        [InlineData(" #ffffff ", "#FFFFFF")]
        public void 色碼(string s, string expected)
        {
            Assert.True(ColorPicker.TryParse(s, out var c));
            Assert.Equal(expected, ColorPicker.Hex(c));
        }

        [Theory]
        [InlineData("")]
        [InlineData("#12345")]
        [InlineData("zzzzzz")]
        [InlineData(null)]
        public void 不是色碼(string s) => Assert.False(ColorPicker.TryParse(s, out _));

        [Fact]
        public void 色彩換算轉過去再轉回來不變()
        {
            for (int r = 0; r < 256; r += 17) for (int g = 0; g < 256; g += 17) for (int b = 0; b < 256; b += 17)
            {
                var c = Color.FromRgb((byte)r, (byte)g, (byte)b);
                ColorPicker.ToHsv(c, out double h, out double s, out double v);
                Assert.Equal(c, ColorPicker.FromHsv(h, s, v));
            }
        }

        // ---------------- 模型名稱 ----------------

        [Theory]
        [InlineData("ggml-org/gemma-3-1b-it-GGUF:Q4_K_M", "gemma-3-1b-it")]
        [InlineData("llama3.1:8b", "llama3.1:8b")]
        [InlineData("", "")]
        public void 模型名稱縮短(string id, string expected) => Assert.Equal(expected, PairService.ShortModel(id));
    }
}

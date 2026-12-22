using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using IslandBar.Services;
using Xunit;

namespace IslandBar.Tests
{
    /// <summary>
    /// 自動更新：這裡壞掉，之後的修正就送不到使用者手上。
    /// 預設不連網路；設了 ISLANDBAR_NET_TEST=1 才會真的去 GitHub 問版本、下載安裝檔、驗證（發布後跑一次）。
    /// </summary>
    public class UpdateTests
    {
        private static bool Net => Environment.GetEnvironmentVariable("ISLANDBAR_NET_TEST") == "1";

        [Fact]
        public async Task 真的從GitHub下載並驗證安裝檔()
        {
            if (!Net) return;
            var info = await UpdateService.GetLatestAsync();
            Assert.NotNull(info);
            Assert.Equal("", UpdateService.LastError);
            Assert.EndsWith(".msi", info.MsiUrl);
            Assert.Equal(64, info.MsiSha256?.Length);          // GitHub 有給驗證碼
            string path = await UpdateService.DownloadAsync(info);
            try
            {
                Assert.True(new FileInfo(path).Length > 30_000_000);
                Assert.False(File.Exists(path + ".part"));
                using var fs = File.OpenRead(path);            // 沒有被鎖住，msiexec 打得開
                var head = new byte[4];
                Assert.Equal(4, fs.Read(head, 0, 4));
                Assert.Equal(new byte[] { 0xD0, 0xCF, 0x11, 0xE0 }, head);   // MSI 的檔頭
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public async Task 內容跟驗證碼不一樣就丟掉()
        {
            if (!Net) return;
            var info = await UpdateService.GetLatestAsync();
            info.MsiSha256 = new string('0', 64);
            await Assert.ThrowsAsync<InvalidDataException>(() => UpdateService.DownloadAsync(info));
            string path = Path.Combine(Path.GetTempPath(), $"IslandBar-Setup-{info.Version}.msi");
            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + ".part"));
        }
    }
}

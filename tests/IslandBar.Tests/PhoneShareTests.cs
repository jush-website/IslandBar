using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using IslandBar.Services;
using Xunit;

namespace IslandBar.Tests
{
    /// <summary>手機傳檔的小伺服器：真的連上去測（只連 127.0.0.1）</summary>
    public sealed class PhoneShareTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "islandbar-test-" + Guid.NewGuid().ToString("N"));
        private readonly PhoneShare _s;
        private readonly HttpClient _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(15) };

        public PhoneShareTests()
        {
            Directory.CreateDirectory(_dir);
            _s = PhoneShare.Start(_dir, 0);
        }

        public void Dispose()
        {
            _s.Dispose();
            _http.Dispose();
            try { Directory.Delete(_dir, true); } catch { }
        }

        private string Root => $"http://127.0.0.1:{_s.Port}";
        private string U(string path) => $"{Root}/s/{_s.Token}/{path}";
        private Task<HttpResponseMessage> Up(string name, byte[] body) => _http.PostAsync(U("up?name=" + Uri.EscapeDataString(name)), new ByteArrayContent(body));
        private string[] Files() => Directory.GetFiles(_dir).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray();

        [Fact]
        public async Task 密碼不對什麼都拿不到()
        {
            string t = _s.Token;
            foreach (var path in new[] { "/", "/s/", "/s/wrong/", "/s/wrong/state", $"/s/{t[..^1]}/state", $"/s/{t}x/state", $"/x/{t}/state", "/state" })
            {
                using var r = await _http.GetAsync(Root + path);
                Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
                Assert.DoesNotContain(t, await r.Content.ReadAsStringAsync());
            }
            using var up = await _http.PostAsync($"{Root}/s/wrong/up?name=a.txt", new StringContent("x"));
            Assert.Equal(HttpStatusCode.NotFound, up.StatusCode);
            Assert.Empty(Files());
        }

        [Fact]
        public async Task 上傳只會存進指定的資料夾()
        {
            var got = new List<string>();
            _s.FileReceived += (name, path) => { lock (got) got.Add(path); };
            foreach (var name in new[] { @"..\..\evil.txt", "../evil.txt", "C:\\Windows\\evil.txt" })
                using (var r = await Up(name, Encoding.UTF8.GetBytes(name))) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal(new[] { "evil (2).txt", "evil (3).txt", "evil.txt" }, Files());   // 同名不會蓋掉
            Assert.Equal(@"..\..\evil.txt", File.ReadAllText(Path.Combine(_dir, "evil.txt")));
            Assert.All(got, p => Assert.Equal(_dir, Path.GetDirectoryName(p)));
        }

        [Fact]
        public async Task 大一點的檔案內容一模一樣()
        {
            var data = new byte[3 * 1024 * 1024 + 7];
            new Random(1).NextBytes(data);
            using (var r = await Up("a.bin", data)) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(_dir, "a.bin")));

            var offer = _s.OfferFile(Path.Combine(_dir, "a.bin"));
            Assert.Equal(data, await _http.GetByteArrayAsync(U("f/" + offer.Id)));
        }

        [Fact]
        public async Task 沒有分享的檔案拿不到()
        {
            File.WriteAllText(Path.Combine(_dir, "secret.txt"), "x");
            foreach (var id in new[] { "secret.txt", "..%2Fsecret.txt", "f1", "0" })
                using (var r = await _http.GetAsync(U("f/" + id))) Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        }

        [Fact]
        public async Task 文字雙向()
        {
            var got = new TaskCompletionSource<string>();
            _s.TextReceived += t => got.TrySetResult(t);
            using (var r = await _http.PostAsync(U("text"), new StringContent("第一行\r\n第二行", Encoding.UTF8))) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("第一行\n第二行", await got.Task.WaitAsync(TimeSpan.FromSeconds(5)));

            var offer = _s.OfferText("給手機的文字");
            Assert.Equal("給手機的文字", await _http.GetStringAsync(U("f/" + offer.Id)));
            _s.RemoveOffer(offer.Id);
            using var gone = await _http.GetAsync(U("f/" + offer.Id));
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }

        [Fact]
        public async Task 文字太長會說明原因()
        {
            using var r = await _http.PostAsync(U("text"), new StringContent(new string('a', 300 * 1024)));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, r.StatusCode);
            Assert.Contains("文字太長", await r.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task 傳到一半斷線不會留下半個檔案()
        {
            var failed = new TaskCompletionSource<string>();
            _s.UploadFailed += (name, why) => failed.TrySetResult(why);
            using (var c = new TcpClient())
            {
                await c.ConnectAsync(IPAddress.Loopback, _s.Port);
                var head = Encoding.ASCII.GetBytes($"POST /s/{_s.Token}/up?name=half.bin HTTP/1.1\r\nHost: x\r\nContent-Length: 1000000\r\n\r\n12345");
                await c.GetStream().WriteAsync(head);
                await Task.Delay(300);
            }
            Assert.Contains("斷線", await failed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Empty(Files());
        }

        [Fact]
        public async Task 亂傳的請求不會弄壞伺服器()
        {
            foreach (var junk in new[] { "\r\n\r\n", "GET\r\n\r\n", "GET / HTTP/1.1\r\n", new string('x', 20000), "POST /s/" + _s.Token + "/up?name=a HTTP/1.1\r\nContent-Length: -5\r\n\r\n" })
                using (var c = new TcpClient())
                {
                    await c.ConnectAsync(IPAddress.Loopback, _s.Port);
                    try { await c.GetStream().WriteAsync(Encoding.ASCII.GetBytes(junk)); } catch (IOException) { }
                }
            using var ok = await _http.GetAsync(U("state"));
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            Assert.Empty(Files());
        }

        [Fact]
        public async Task 停止之後連不上()
        {
            _s.Stop("測試");
            Assert.False(_s.Running);
            await Assert.ThrowsAnyAsync<Exception>(() => _http.GetAsync(U("state")));
        }
    }
}

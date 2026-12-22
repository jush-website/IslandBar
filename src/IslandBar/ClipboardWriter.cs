using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IslandBar.Conversion;

namespace IslandBar
{
    /// <summary>
    /// 寫剪貼簿都在背景執行緒做：剪貼簿一次只能有一個程式開著，被別的程式（遠端桌面、Office、其他剪貼簿工具）佔住時
    /// 要等一下再試，大張圖片也要花時間交出去，在畫面執行緒上做整個動態島會頓住。
    /// </summary>
    internal static class ClipboardWriter
    {
        public static Task<bool> SetTextAsync(string text) => Put(() => Clipboard.SetText(text));
        public static Task<bool> SetImageAsync(BitmapSource image) => Put(() => Clipboard.SetImage(image));
        /// <summary>png：剪貼簿歷史存的壓縮圖片</summary>
        public static Task<bool> SetPngAsync(byte[] png) => Put(() => Clipboard.SetImage(Decode(png)));

        private static Task<bool> Put(Action set) => Sta.Run(() =>
        {
            for (int i = 0; ; i++)
            {
                try { set(); return true; }
                catch (Exception ex)
                {
                    if (i >= 6) { Log.Write("Clipboard: 寫不進剪貼簿 " + ex.Message); return false; }
                    Thread.Sleep(80);
                }
            }
        });

        internal static BitmapSource Decode(byte[] png)
        {
            using var ms = new MemoryStream(png);
            var f = BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            f.Freeze();
            return f;
        }

        /// <summary>原尺寸壓成 PNG，另外做一張小縮圖給清單用（可以在任何執行緒做，結果是凍結的）</summary>
        internal static (byte[] png, BitmapSource thumb) Pack(BitmapSource src, int thumbHeight)
        {
            var enc = new PngBitmapEncoder { Interlace = PngInterlaceOption.Off };
            enc.Frames.Add(BitmapFrame.Create(src));
            using var ms = new MemoryStream();
            enc.Save(ms);
            double k = Math.Min(1.0, thumbHeight / (double)Math.Max(1, src.PixelHeight));
            var small = new WriteableBitmap(new TransformedBitmap(src, new ScaleTransform(k, k)));   // 複製一份，不留著原圖
            small.Freeze();
            return (ms.ToArray(), small);
        }
    }
}

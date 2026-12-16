using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace DotaQuizBot.Render;

// Downloads icons once and keeps them in memory and on disk.
// Small icons (Valve items are 88x64) are also upscaled 3x with a sharp filter and unsharp mask:
// it cannot invent detail, but it looks far cleaner than letting the phone stretch 88 pixels.
public static class ImageCache
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    static readonly ConcurrentDictionary<string, byte[]> Memory = new();
    static readonly ConcurrentDictionary<string, byte[]> Sharp = new();
    static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "cache", "img");

    public static async Task<byte[]?> GetBytesAsync(string url)
    {
        try
        {
            if (Memory.TryGetValue(url, out var bytes)) return bytes;
            var file = Path.Combine(Dir, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))) + ".png");
            if (File.Exists(file))
                bytes = await File.ReadAllBytesAsync(file);
            else
            {
                bytes = await Http.GetByteArrayAsync(url);
                Directory.CreateDirectory(Dir);
                await File.WriteAllBytesAsync(file, bytes);
            }
            return Memory[url] = bytes;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Картинка не скачалась: {url} ({ex.Message})");
            return null;
        }
    }

    public static async Task<SKImage?> GetAsync(string url)
    {
        var bytes = await GetSharpPngAsync(url);
        return bytes is null ? null : SKImage.FromEncodedData(bytes);
    }

    // PNG of the icon, upscaled and sharpened when it is small.
    public static async Task<byte[]?> GetSharpPngAsync(string url)
    {
        if (Sharp.TryGetValue(url, out var done)) return done;
        var raw = await GetBytesAsync(url);
        if (raw is null) return null;
        using var src = SKBitmap.Decode(raw);
        if (src is null) return null;
        if (src.Width > 160) return Sharp[url] = raw;

        const int scale = 3;
        var info = new SKImageInfo(src.Width * scale, src.Height * scale, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var big = new SKBitmap(info);
        using (var canvas = new SKCanvas(big))
        using (var img = SKImage.FromBitmap(src))
            canvas.DrawImage(img, new SKRect(0, 0, info.Width, info.Height), new SKSamplingOptions(SKCubicResampler.CatmullRom));

        UnsharpMask(big, radius: 2.2f, amount: 0.7f);

        using var outImg = SKImage.FromBitmap(big);
        using var data = outImg.Encode(SKEncodedImageFormat.Png, 100);
        return Sharp[url] = data.ToArray();
    }

    // result = original + amount * (original - blurred): restores edges that upscaling softened.
    static void UnsharpMask(SKBitmap bmp, float radius, float amount)
    {
        using var blurred = new SKBitmap(bmp.Info);
        using (var canvas = new SKCanvas(blurred))
        using (var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(radius, radius, SKShaderTileMode.Clamp) })
            canvas.DrawBitmap(bmp, 0, 0, paint);

        var a = bmp.Pixels;
        var b = blurred.Pixels;
        for (var i = 0; i < a.Length; i++)
        {
            var p = a[i]; var q = b[i];
            a[i] = new SKColor(Mix(p.Red, q.Red, amount), Mix(p.Green, q.Green, amount), Mix(p.Blue, q.Blue, amount), p.Alpha);
        }
        bmp.Pixels = a;
    }

    static byte Mix(byte orig, byte blur, float amount) => (byte)Math.Clamp(orig + amount * (orig - blur), 0, 255);
}

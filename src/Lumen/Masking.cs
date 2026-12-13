using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Lumen;

/// <summary>
/// Limits an edit to a painted area: the model edits the whole picture, then only the painted part
/// (with a soft edge) is taken over, so everything outside stays pixel-for-pixel the original.
/// </summary>
static class Masking
{
    public static byte[] Composite(string originalPath, byte[] edited, string maskPath)
    {
        var orig = Load(File.ReadAllBytes(originalPath), null, null);
        int w = orig.PixelWidth, h = orig.PixelHeight;
        var edit = Load(edited, w, h);
        var mask = LoadGray(File.ReadAllBytes(maskPath), w, h);
        Feather(mask, w, h, Math.Max(2, (int)(Math.Max(w, h) * 0.012)));

        var a = Pixels(orig); var b = Pixels(edit);
        for (var i = 0; i < w * h; i++)
        {
            var m = mask[i] / 255.0;
            for (var c = 0; c < 3; c++)
                a[i * 4 + c] = (byte)Math.Round(a[i * 4 + c] * (1 - m) + b[i * 4 + c] * m);
        }
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, a, w * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(result));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// The engine's live preview is a rough 1/8-size sketch. Enlarge it smoothly and soften it, so it reads as
    /// a picture coming into focus instead of blocks of pixels. Safe off the UI thread.
    /// </summary>
    public static BitmapSource Soften(byte[] frame, int width = 768)
    {
        using var ms = new MemoryStream(frame);
        BitmapSource src = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        src = new FormatConvertedBitmap(src, PixelFormats.Bgr32, null, 0);
        var k = (double)width / src.PixelWidth;
        src = new TransformedBitmap(src, new ScaleTransform(k, k));
        int w = src.PixelWidth, h = src.PixelHeight;
        var px = new byte[w * h * 4];
        src.CopyPixels(px, w * 4, 0);
        var ch = new byte[w * h];
        // A rough 1/8 sketch needs real softening; a real decoder's half-size frame only needs a touch.
        var r = src.PixelWidth >= 256 * k ? 1 : Math.Max(2, (int)(k * 0.9));
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < ch.Length; i++) ch[i] = px[i * 4 + c];
            Feather(ch, w, h, r);
            for (var i = 0; i < ch.Length; i++) px[i * 4 + c] = ch[i];
        }
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, w * 4);
        result.Freeze();
        return result;
    }

    /// <summary>Saves painted strokes as a white-on-black mask at the photo's own size.</summary>
    public static void SaveMask(System.Windows.Ink.StrokeCollection strokes, double canvasWidth, double canvasHeight, int width, int height, string path)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, height));
            dc.PushTransform(new ScaleTransform(width / canvasWidth, height / canvasHeight));
            foreach (var s in strokes)
            {
                var copy = s.Clone();
                copy.DrawingAttributes.Color = Colors.White;
                copy.Draw(dc);
            }
            dc.Pop();
        }
        var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    static BitmapSource Load(byte[] bytes, int? w, int? h)
    {
        using var ms = new MemoryStream(bytes);
        BitmapSource src = BitmapFrame.Create(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        src = new FormatConvertedBitmap(src, PixelFormats.Bgr32, null, 0);
        if (w is { } tw && h is { } th && (src.PixelWidth != tw || src.PixelHeight != th))
            src = new TransformedBitmap(src, new ScaleTransform((double)tw / src.PixelWidth, (double)th / src.PixelHeight));
        return src;
    }

    static byte[] LoadGray(byte[] bytes, int w, int h)
    {
        var src = new FormatConvertedBitmap(Load(bytes, w, h), PixelFormats.Gray8, null, 0);
        var stride = (src.PixelWidth + 3) & ~3;
        var raw = new byte[stride * src.PixelHeight];
        src.CopyPixels(raw, stride, 0);
        var g = new byte[w * h];
        for (var y = 0; y < h; y++) Buffer.BlockCopy(raw, y * stride, g, y * w, w);
        return g;
    }

    static byte[] Pixels(BitmapSource s)
    {
        var p = new byte[s.PixelWidth * s.PixelHeight * 4];
        s.CopyPixels(p, s.PixelWidth * 4, 0);
        return p;
    }

    /// <summary>Three box blurs ≈ a Gaussian: a soft seam that does not show.</summary>
    static void Feather(byte[] m, int w, int h, int r)
    {
        var tmp = new byte[m.Length];
        for (var pass = 0; pass < 3; pass++)
        {
            for (var y = 0; y < h; y++)
            {
                int sum = 0, row = y * w;
                for (var x = -r; x <= r; x++) sum += m[row + Math.Clamp(x, 0, w - 1)];
                for (var x = 0; x < w; x++)
                {
                    tmp[row + x] = (byte)(sum / (2 * r + 1));
                    sum += m[row + Math.Min(x + r + 1, w - 1)] - m[row + Math.Max(x - r, 0)];
                }
            }
            for (var x = 0; x < w; x++)
            {
                var sum = 0;
                for (var y = -r; y <= r; y++) sum += tmp[Math.Clamp(y, 0, h - 1) * w + x];
                for (var y = 0; y < h; y++)
                {
                    m[y * w + x] = (byte)(sum / (2 * r + 1));
                    sum += tmp[Math.Min(y + r + 1, h - 1) * w + x] - tmp[Math.Max(y - r, 0) * w + x];
                }
            }
        }
    }
}

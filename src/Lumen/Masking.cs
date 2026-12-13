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

    /// <summary>
    /// Finishes an edit against its original. Local edit: finds what really changed, keeps every other pixel of the original
    /// (its own texture, at its own size) and blends the change in with a soft edge. Any edit: puts the original's grain
    /// and fine texture back on the new pixels, so they do not look smoother than the photo around them. Any thread.
    /// </summary>
    public static byte[] Finish(string originalPath, byte[] edited, bool autoKeep)
    {
        var orig = Load(File.ReadAllBytes(originalPath), null, null);
        int w = orig.PixelWidth, h = orig.PixelHeight, n = w * h;
        var a = Pixels(orig);
        var b = Pixels(Load(edited, w, h));

        var mask = new byte[n];
        if (autoKeep)
        {
            // Compare strongly softened copies: stars, grain and tiny shifts must not count as change, only real objects.
            var da = Luma(a, n); var db = Luma(b, n);
            var soft = Math.Max(3, Math.Max(w, h) / 160);
            Feather(da, w, h, soft); Feather(db, w, h, soft);
            for (var i = 0; i < n; i++) mask[i] = Math.Abs(da[i] - db[i]) > 10 ? (byte)255 : (byte)0;
            // Opening: scattered small changes vanish, solid regions (the edited object) stay.
            var open = Math.Max(4, Math.Max(w, h) / 90);
            Feather(mask, w, h, open);
            var changed = 0;
            for (var i = 0; i < n; i++) { mask[i] = mask[i] > 150 ? (byte)255 : (byte)0; if (mask[i] != 0) changed++; }
            // Mostly changed, or nothing solid found: it is really a new picture, so take it whole.
            if (changed > n * 0.6 || changed < n * 0.002) Array.Fill(mask, (byte)255);
            else
            {
                var grow = Math.Max(4, Math.Max(w, h) / 100);
                Feather(mask, w, h, grow);                                   // reach past the object's edge
                for (var i = 0; i < n; i++) mask[i] = mask[i] > 6 ? (byte)255 : (byte)0;
                Feather(mask, w, h, Math.Max(3, grow / 2));                  // soft seam
            }
        }
        else Array.Fill(mask, (byte)255);

        // Grain: how much fine noise the original has that the new pixels lack, added back as natural luma grain.
        var add = Math.Sqrt(Math.Max(0, Math.Pow(Noise(a, w, h), 2) - Math.Pow(Noise(b, w, h), 2)));
        var rng = new Random(7);
        for (var i = 0; i < n; i++)
        {
            var m = mask[i] / 255.0;
            if (m <= 0) continue;
            var g = add > 0.2 ? Gauss(rng) * add : 0;
            for (var c = 0; c < 3; c++)
            {
                var v = Math.Clamp(b[i * 4 + c] + g, 0, 255);
                a[i * 4 + c] = (byte)Math.Round(a[i * 4 + c] * (1 - m) + v * m);
            }
        }
        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, a, w * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(result));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    static byte[] Luma(byte[] px, int n)
    {
        var y = new byte[n];
        for (var i = 0; i < n; i++) y[i] = (byte)((px[i * 4] * 29 + px[i * 4 + 1] * 150 + px[i * 4 + 2] * 77) >> 8);
        return y;
    }

    /// <summary>Fine-noise level: the spread of luma around its 3×3 mean, measured robustly (median absolute deviation).</summary>
    static double Noise(byte[] px, int w, int h)
    {
        var y = Luma(px, w * h);
        var hist = new int[256];
        for (var r = 1; r < h - 1; r += 2)
            for (var c = 1; c < w - 1; c += 2)
            {
                var i = r * w + c;
                var mean = (y[i - w - 1] + y[i - w] + y[i - w + 1] + y[i - 1] + y[i + 1] + y[i + w - 1] + y[i + w] + y[i + w + 1]) / 8.0;
                hist[Math.Min(255, (int)Math.Abs(y[i] - mean))]++;
            }
        long total = hist.Sum(), seen = 0;
        for (var k = 0; k < 256; k++) { seen += hist[k]; if (seen * 2 >= total) return k * 1.4826; }
        return 0;
    }

    static double Gauss(Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());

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

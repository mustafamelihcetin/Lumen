using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Lumen.Core;

namespace Lumen;

/// <summary>Picture work that never touches the window: decoding, preparing, checking, compositing. Safe on any thread.</summary>
static class Pictures
{
    /// <summary>Original and result next to each other at the same height, for the edit check. Safe off the UI thread.</summary>
    public static byte[]? SideBySide(string source, byte[] result)
    {
        var a = DecodeFile(source, 0);
        if (a is null) return null;
        var b = Decode(result, 0);
        const int h = 768, gap = 16;
        static byte[] Row(BitmapSource img, int h, out int w)
        {
            BitmapSource s = new FormatConvertedBitmap(img, PixelFormats.Bgr32, null, 0);
            s = new TransformedBitmap(s, new ScaleTransform((double)h / s.PixelHeight, (double)h / s.PixelHeight));
            w = s.PixelWidth;
            var px = new byte[w * s.PixelHeight * 4];
            s.CopyPixels(px, w * 4, 0);
            return px;
        }
        var pa = Row(a, h, out var wa);
        var pb = Row(b, h, out var wb);
        int ha = pa.Length / (wa * 4), hb = pb.Length / (wb * 4), w = wa + gap + wb, rows = Math.Max(ha, hb);
        var outPx = new byte[w * rows * 4];
        for (var y = 0; y < rows; y++)
        {
            if (y < ha) Buffer.BlockCopy(pa, y * wa * 4, outPx, y * w * 4, wa * 4);
            if (y < hb) Buffer.BlockCopy(pb, y * wb * 4, outPx, (y * w + wa + gap) * 4, wb * 4);
        }
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, rows, 96, 96, PixelFormats.Bgr32, null, outPx, w * 4)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>A painted region keeps everything outside it exactly as in the original.</summary>
    public static IReadOnlyList<byte[]> LimitTo(IReadOnlyList<byte[]> pictures, string? source, string? maskPath, bool autoKeep = false)
    {
        if (source is null || !File.Exists(source)) return pictures;
        if (maskPath is not null && File.Exists(maskPath)) return [.. pictures.Select(p => Masking.Composite(source, p, maskPath))];
        return [.. pictures.Select(p => Masking.Finish(source, p, autoKeep))];
    }

    /// <summary>GPU use by something else (a game, a video editor) right before we start, in percent; 0 if unknown.</summary>
    public static int OtherGpuLoad()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("nvidia-smi", "--query-gpu=utilization.gpu --format=csv,noheader,nounits")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            if (p is null || !p.WaitForExit(2000)) return 0;
            return int.TryParse(p.StandardOutput.ReadToEnd().Trim().Split('\n')[0], out var v) ? v : 0;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return 0; }
    }

    public static BitmapSource Decode(byte[] bytes, int width)
    {
        using var ms = new MemoryStream(bytes);
        return Decode(ms, width);
    }

    public static BitmapSource Decode(Stream stream, int width)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.DecodePixelWidth = width;
        img.StreamSource = stream;
        img.EndInit();
        img.Freeze();
        return img;
    }

    public static BitmapSource? DecodeFile(string path, int width)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return Decode(fs, width);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException) { return null; }
    }

    /// <summary>Opaque 8-bit colour, at most 2048 px on the long side: plenty for the model, light on memory. Any thread.</summary>
    public static byte[] Prepare(BitmapSource source)
    {
        BitmapSource img = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
        var longest = Math.Max(img.PixelWidth, img.PixelHeight);
        if (longest > 2048)
        {
            var k = 2048.0 / longest;
            img = new TransformedBitmap(img, new ScaleTransform(k, k));
        }
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(img));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}

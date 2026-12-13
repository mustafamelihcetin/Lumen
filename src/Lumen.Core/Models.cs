using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Lumen.Core;

/// <summary>A model file Lumen needs, where ComfyUI looks for it and where to get it.</summary>
public sealed record ModelFile(string Folder, string File, string Url, long Size)
{
    public string Gb => $"{Size / 1e9:0.0} GB";
}

/// <summary>
/// The models behind each feature, all from Comfy-Org's official repositories. Downloads only ever
/// fetch these public files; nothing about the user is sent.
/// </summary>
public static class Models
{
    const string Z = "https://huggingface.co/Comfy-Org/z_image_turbo/resolve/main/split_files/";
    const string Q = "https://huggingface.co/Comfy-Org/Qwen-Image-2.1/resolve/main/";

    public static readonly IReadOnlyList<ModelFile> Draw =
    [
        new("diffusion_models", "z_image_turbo_bf16.safetensors", Z + "diffusion_models/z_image_turbo_bf16.safetensors", 12_309_866_400),
        new("text_encoders", "qwen_3_4b.safetensors", Z + "text_encoders/qwen_3_4b.safetensors", 8_044_982_048),
        new("vae", "ae.safetensors", Z + "vae/ae.safetensors", 335_304_388),
        new("upscale_models", Graph.Upscaler, "https://huggingface.co/Comfy-Org/Real-ESRGAN_repackaged/resolve/main/RealESRGAN_x4plus.safetensors", 66_857_836),
    ];

    public static readonly IReadOnlyList<ModelFile> Edit =
    [
        new("diffusion_models", Graph.EditModel, Q + "diffusion_models/" + Graph.EditModel, 14_230_280_616),
        new("text_encoders", Graph.EditEncoder, Q + "text_encoders/" + Graph.EditEncoder, 9_350_798_360),
        new("vae", Graph.EditVae, Q + "vae/" + Graph.EditVae, 675_509_688),
    ];

    /// <summary>The ones ComfyUI does not list yet.</summary>
    public static async Task<List<ModelFile>> MissingAsync(ComfyClient client, IEnumerable<ModelFile> wanted, CancellationToken ct)
    {
        var missing = new List<ModelFile>();
        foreach (var group in wanted.GroupBy(m => m.Folder))
        {
            var have = await client.ListModelsAsync(group.Key, ct);
            missing.AddRange(group.Where(m => !have.Contains(m.File, StringComparer.OrdinalIgnoreCase)));
        }
        return missing;
    }
}

/// <summary>
/// Fetches model files in parallel byte ranges, resumes after an interruption, and checks every file
/// against the SHA-256 the server publishes before it is put in place.
/// </summary>
public sealed class ModelDownloader(string modelsRoot)
{
    const int Parts = 12;
    static readonly HttpClient Http = new(new SocketsHttpHandler { MaxConnectionsPerServer = Parts * 2 }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <param name="progress">Bytes done so far, across all files.</param>
    public async Task DownloadAsync(IReadOnlyList<ModelFile> files, IProgress<long> progress, CancellationToken ct)
    {
        long done = 0;
        foreach (var f in files)
        {
            var (size, sha) = await HeadAsync(f.Url, ct);
            var dir = Path.Combine(modelsRoot, f.Folder);
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, f.File);
            var step = size / Parts + 1;
            var counters = new long[Parts];

            var tasks = Enumerable.Range(0, Parts).Select(i => Task.Run(async () =>
            {
                var from = i * step;
                var to = Math.Min(size - 1, (i + 1) * step - 1);
                var part = $"{target}.part{i}";
                await RangeAsync(f.Url, part, from, to, n => { Interlocked.Add(ref counters[i], n); progress.Report(done + counters.Sum()); }, ct);
            }, ct)).ToList();
            await Task.WhenAll(tasks);

            var temp = target + ".download";
            await using (var output = File.Create(temp))
                for (var i = 0; i < Parts; i++)
                {
                    await using (var input = File.OpenRead($"{target}.part{i}")) await input.CopyToAsync(output, ct);
                    File.Delete($"{target}.part{i}");
                }

            if (sha is not null)
            {
                await using var check = File.OpenRead(temp);
                var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, ct));
                if (actual != sha)
                {
                    File.Delete(temp);
                    throw new ComfyException($"{f.File} indirilirken bozuldu. Yeniden dene.");
                }
            }
            File.Move(temp, target, overwrite: true);
            done += size;
            progress.Report(done);
        }
    }

    static async Task<(long Size, string? Sha)> HeadAsync(string url, CancellationToken ct)
    {
        // Hugging Face answers the first hop with the file's size and SHA-256 in X-Linked-* headers.
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var http = new HttpClient(handler);
        using var r = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), ct);
        var size = r.Headers.TryGetValues("X-Linked-Size", out var s) ? long.Parse(s.First()) : r.Content.Headers.ContentLength ?? 0;
        var sha = r.Headers.TryGetValues("X-Linked-ETag", out var e) ? e.First().Trim('"') : null;
        if (size <= 0) throw new ComfyException("Model sunucusuna ulaşılamadı. İnternet bağlantını kontrol edip \"Devam et\"e bas.");
        return (size, sha is { Length: 64 } ? sha : null);
    }

    static async Task RangeAsync(string url, string part, long from, long to, Action<long> report, CancellationToken ct)
    {
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        report(have);
        for (var attempt = 0; from + have <= to; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Range = new RangeHeaderValue(from + have, to);
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                await using var body = await resp.Content.ReadAsStreamAsync(ct);
                await using var file = new FileStream(part, FileMode.Append, FileAccess.Write, FileShare.None, 1 << 20);
                var buffer = new byte[1 << 20];
                int n;
                // A stalled connection is dropped after 30 s and picked up again where it stopped.
                while (true)
                {
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    stall.CancelAfter(TimeSpan.FromSeconds(30));
                    n = await body.ReadAsync(buffer, stall.Token);
                    if (n == 0) break;
                    await file.WriteAsync(buffer.AsMemory(0, n), ct);
                    have += n;
                    report(n);
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested && attempt < 200 &&
                                      e is HttpRequestException or IOException or OperationCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 2 + attempt)), ct);
            }
        }
    }
}

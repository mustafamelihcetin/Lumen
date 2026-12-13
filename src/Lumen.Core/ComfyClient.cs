using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Lumen.Core;

public sealed class ComfyException(string message) : Exception(message);

/// <summary>Talks to the local ComfyUI server. It only ever connects to the loopback address.</summary>
public sealed class ComfyClient : IDisposable
{
    public const int Port = 8188;
    static readonly Uri Base = new($"http://127.0.0.1:{Port}/");
    readonly HttpClient http = new() { BaseAddress = Base, Timeout = TimeSpan.FromMinutes(10) };

    public async Task<bool> IsUpAsync(CancellationToken ct = default)
    {
        try
        {
            using var r = await http.GetAsync("system_stats", ct);
            return r.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>Puts a PNG into ComfyUI's input folder and returns the name LoadImage needs.</summary>
    /// <summary>The writer can look at pictures (Qwen3-VL), so it can check a result against the request.</summary>
    public bool CanSee => Writer.Type == "qwen_image";

    public async Task<string> UploadAsync(byte[] png, CancellationToken ct)
    {
        var name = Guid.NewGuid().ToString("N") + ".png";
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(png);
        file.Headers.ContentType = new("image/png");
        form.Add(file, "image", name);
        form.Add(new StringContent(UploadFolder), "subfolder");
        form.Add(new StringContent("input"), "type");
        using var r = await http.PostAsync("upload/image", form, ct);
        if (!r.IsSuccessStatusCode) throw new ComfyException("Fotoğraf motora aktarılamadı. Fotoğrafı yeniden ekleyip tekrar dene.");
        var n = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct));
        var sub = (string?)n?["subfolder"];
        return string.IsNullOrEmpty(sub) ? (string)n!["name"]! : $"{sub}/{(string)n!["name"]!}";
    }

    public const string UploadFolder = "lumen";

    /// <summary>
    /// Runs the local Qwen3-4B text encoder as a small language model and returns what it writes.
    /// Greedy decoding, so the same instruction always gives the same answer.
    /// </summary>
    /// <summary>
    /// The model that reads and writes prompts. The 8B Qwen3-VL from the edit pack understands Turkish clearly
    /// better (13/14 vs 12/14 on Lumen's follow-up set, cleaner translations); the 4B one is the fallback.
    /// </summary>
    public (string Clip, string Type) Writer { get; set; } = ("qwen_3_4b.safetensors", "lumina2");

    public async Task<string> WriteAsync(string instruction, CancellationToken ct, string? image = null)
    {
        var graph = new JsonObject
        {
            ["2"] = new JsonObject { ["class_type"] = "CLIPLoader", ["inputs"] = new JsonObject { ["clip_name"] = Writer.Clip, ["type"] = Writer.Type, ["device"] = "default" } },
            ["30"] = new JsonObject { ["class_type"] = "TextGenerate", ["inputs"] = new JsonObject { ["clip"] = new JsonArray("2", 0), ["prompt"] = instruction, ["max_length"] = 220, ["sampling_mode"] = "off" } },
            ["31"] = new JsonObject { ["class_type"] = "PreviewAny", ["inputs"] = new JsonObject { ["source"] = new JsonArray("30", 0) } },
        };
        if (image is not null)
        {
            graph["1"] = new JsonObject { ["class_type"] = "LoadImage", ["inputs"] = new JsonObject { ["image"] = image } };
            graph["30"]!["inputs"]!["image"] = new JsonArray("1", 0);
        }
        var id = await QueueAsync(graph, Guid.NewGuid().ToString("N"), ct);
        while (true)
        {
            await Task.Delay(250, ct);
            var h = JsonNode.Parse(await http.GetStringAsync($"history/{id}", ct))?[id];
            var status = (string?)h?["status"]?["status_str"];
            if (status == "error") throw new ComfyException("İsteğin anlaşılamadı. \"Yeniden çiz\" ile tekrar dene.");
            if (status is not null)
            {
                await ForgetAsync(id);
                return (string?)h?["outputs"]?["31"]?["text"]?[0] ?? "";
            }
        }
    }

    async Task<string> QueueAsync(JsonObject graph, string clientId, CancellationToken ct)
    {
        var body = new JsonObject { ["prompt"] = graph, ["client_id"] = clientId }.ToJsonString();
        using var resp = await http.PostAsync("prompt", new StringContent(body, Encoding.UTF8, "application/json"), ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw new ComfyException(Explain(text));
        return JsonNode.Parse(text)?["prompt_id"]?.GetValue<string>() ?? throw new ComfyException("Motor isteği kabul etmedi. \"Yeniden çiz\" ile tekrar dene. Sürerse Lumen'i kapatıp aç.");
    }

    /// <summary>Runs a graph and returns its pictures. Progress goes from 0 to 1.</summary>
    public async Task<IReadOnlyList<byte[]>> GenerateAsync(JsonObject graph, IProgress<double> progress, CancellationToken ct, IProgress<byte[]>? preview = null)
    {
        var clientId = Guid.NewGuid().ToString("N");
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{Port}/ws?clientId={clientId}"), ct);

        var id = await QueueAsync(graph, clientId, ct);

        try
        {
            await WaitAsync(ws, id, progress, graph.ContainsKey(Graph.RefineNode), ct, preview);
        }
        catch (OperationCanceledException)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { using var _ = await http.PostAsync("interrupt", null, stop.Token); } catch (Exception) { /* server may be gone; nothing to stop */ }
            throw;
        }

        var history = JsonNode.Parse(await http.GetStringAsync($"history/{id}", ct))?[id];
        var images = history?["outputs"]?[Graph.OutputNode]?["images"]?.AsArray()
                     ?? throw new ComfyException("Motor görsel döndürmedi. \"Yeniden çiz\" ile tekrar dene.");
        var result = new List<byte[]>();
        foreach (var img in images)
        {
            var q = $"view?filename={Uri.EscapeDataString((string)img!["filename"]!)}" +
                    $"&subfolder={Uri.EscapeDataString((string?)img["subfolder"] ?? "")}&type={Uri.EscapeDataString((string?)img["type"] ?? "temp")}";
            result.Add(await http.GetByteArrayAsync(q, ct));
            if ((string?)img["type"] == "temp") Engine.ForgetTemp((string?)img["subfolder"] ?? "", (string)img["filename"]!);
        }
        await ForgetAsync(id);
        return result;
    }

    public static byte[]? PreviewImage(byte[] m)
    {
        if (m.Length < 8) return null;
        var kind = (m[0] << 24) | (m[1] << 16) | (m[2] << 8) | m[3];
        var start = kind switch
        {
            1 => 8,
            4 => 8 + ((m[4] << 24) | (m[5] << 16) | (m[6] << 8) | m[7]),
            _ => -1,
        };
        return start > 0 && start < m.Length ? m[start..] : null;
    }

    static async Task WaitAsync(ClientWebSocket ws, string id, IProgress<double> progress, bool refine, CancellationToken ct, IProgress<byte[]>? preview)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            message.SetLength(0);
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(buffer, ct);
                if (r.MessageType == WebSocketMessageType.Close)
                    throw new ComfyException("Motorla bağlantı koptu. Lumen motoru yeniden başlatıyor; birazdan tekrar dene.");
                message.Write(buffer, 0, r.Count);
            } while (!r.EndOfMessage);

            if (r.MessageType != WebSocketMessageType.Text)
            {
                // Live preview frames: [event:4][…]. 1 = [format:4][image], 4 = [json length:4][json][image].
                if (preview is not null && PreviewImage(message.ToArray()) is { } frame) preview.Report(frame);
                continue;
            }
            var node = JsonNode.Parse(message.ToArray());
            var data = node?["data"];
            if ((string?)data?["prompt_id"] != id) continue;

            switch ((string?)node?["type"])
            {
                case "progress":
                    var max = (double?)data!["max"] ?? 0;
                    if (max <= 0) break;
                    var p = Math.Clamp(((double?)data["value"] ?? 0) / max, 0, 1);
                    // With HD the drawing is the first 60 %, the detail pass the last 40 %.
                    if (refine) p = (string?)data["node"] == Graph.RefineNode ? 0.6 + 0.4 * p : 0.6 * p;
                    progress.Report(p);
                    break;
                case "executing" when data!["node"] is null:
                case "execution_success":
                    return;
                case "execution_error":
                    throw new ComfyException("Görsel çizilemedi. \"Yeniden çiz\" ile tekrar dene. Sürerse Lumen'i kapatıp aç. (Ayrıntı: " + ((string?)data!["exception_message"] ?? "bilinmiyor").Trim() + ")");
                case "execution_interrupted":
                    throw new OperationCanceledException();
            }
        }
    }

    static string Explain(string body)
    {
        try
        {
            var n = JsonNode.Parse(body);
            var msg = (string?)n?["error"]?["message"];
            if (!string.IsNullOrWhiteSpace(msg)) return "Motor isteği reddetti: " + msg;
        }
        catch (System.Text.Json.JsonException) { }
        return "Motor isteği reddetti.";
    }

    /// <summary>The model files ComfyUI can see in one of its folders.</summary>
    public async Task<List<string>> ListModelsAsync(string folder, CancellationToken ct)
    {
        var json = JsonNode.Parse(await http.GetStringAsync($"models/{folder}", ct));
        return json is JsonArray a ? [.. a.Select(x => (string?)x ?? "")] : [];
    }

    /// <summary>Drops a finished job from ComfyUI's history, so the prompt text does not stay in its memory.</summary>
    async Task ForgetAsync(string id)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var body = new JsonObject { ["delete"] = new JsonArray(id) }.ToJsonString();
            using var _ = await http.PostAsync("history", new StringContent(body, Encoding.UTF8, "application/json"), cts.Token);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
    }

    public async Task InterruptAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var _ = await http.PostAsync("interrupt", null, cts.Token);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
    }

    /// <summary>Lets ComfyUI drop its models from graphics and system memory while Lumen is idle.</summary>
    public async Task FreeAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var _ = await http.PostAsync("free",
                new StringContent("{\"unload_models\":true,\"free_memory\":true}", Encoding.UTF8, "application/json"), cts.Token);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
    }

    public void Dispose() => http.Dispose();
}

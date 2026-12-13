using System.Diagnostics;

namespace Lumen.Core;

/// <summary>
/// Makes sure a ComfyUI server is listening on the loopback address. If none is, it starts the
/// one Comfy Desktop installed, hidden and bound to 127.0.0.1 only, and stops it again on Dispose.
/// </summary>
public sealed class Engine : IDisposable
{
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public static string Root { get; } = Path.Combine(Local, "Comfy-Desktop", "ComfyUI-Installs", "ComfyUI", "ComfyUI");
    /// <summary>Removes a photo Lumen uploaded, so nothing of the user's lingers in ComfyUI's input folder.</summary>
    public static void Forget(string uploaded)
    {
        foreach (var dir in new[] { Path.Combine(Shared, "input"), Path.Combine(Root, "input") })
        {
            var path = Path.GetFullPath(Path.Combine(dir, uploaded));
            if (!path.StartsWith(Path.Combine(dir, ComfyClient.UploadFolder), StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Removes a picture ComfyUI left in its temp folder once Lumen has its own copy.</summary>
    public static void ForgetTemp(string subfolder, string filename)
    {
        var dir = Path.GetFullPath(Path.Combine(Root, "temp"));
        var path = Path.GetFullPath(Path.Combine(dir, subfolder, filename));
        if (!path.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    static string Shared => Path.Combine(Local, "Comfy-Desktop", "ComfyUI-Shared");

    public const string DownloadPage = "https://www.comfy.org/download";

    public static bool IsInstalled => File.Exists(Path.Combine(Root, ".venv", "Scripts", "python.exe")) && File.Exists(Path.Combine(Root, "main.py"));

    /// <summary>Where new model files go: Comfy Desktop's shared models folder when there is one.</summary>
    public static string ModelsRoot => Directory.Exists(Path.Combine(Shared, "models")) ? Path.Combine(Shared, "models") : Path.Combine(Root, "models");

    Process? own;
    readonly Queue<string> tail = new();

    public bool OwnsServer => own is { HasExited: false };

    public async Task EnsureRunningAsync(ComfyClient client, CancellationToken ct)
    {
        if (await client.IsUpAsync(ct)) return;
        if (OwnsServer) { await WaitUpAsync(client, ct); return; }

        var python = Path.Combine(Root, ".venv", "Scripts", "python.exe");
        var main = Path.Combine(Root, "main.py");
        if (!File.Exists(python) || !File.Exists(main))
            throw new ComfyException("ComfyUI bulunamadı. Comfy Desktop'ı bir kez açıp kurulumunu tamamla.");

        var psi = new ProcessStartInfo(python)
        {
            WorkingDirectory = Root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in Arguments(main)) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        own = Process.Start(psi) ?? throw new ComfyException("Motor başlatılamadı. Lumen'i kapatıp yeniden aç.");

        own.OutputDataReceived += (_, e) => Keep(e.Data);
        own.ErrorDataReceived += (_, e) => Keep(e.Data);
        own.BeginOutputReadLine();
        own.BeginErrorReadLine();
        await WaitUpAsync(client, ct);
        // The desktop comes first: the engine gets what is left over, so the PC stays responsive while it draws.
        KillWithParent.LowerChildren();
    }

    /// <summary>Watchdog: a stuck or crashed server of ours is killed and started fresh.</summary>
    public async Task RestartAsync(ComfyClient client, CancellationToken ct)
    {
        if (own is not null)
        {
            try { if (!own.HasExited) own.Kill(entireProcessTree: true); await own.WaitForExitAsync(ct); } catch (InvalidOperationException) { }
            own.Dispose();
            own = null;
        }
        await EnsureRunningAsync(client, ct);
    }

    public static IEnumerable<string> Arguments(string main)
    {
        yield return main;
        yield return "--listen"; yield return "127.0.0.1";
        yield return "--port"; yield return ComfyClient.Port.ToString();
        yield return "--disable-auto-launch";
        // Gentler on the graphics driver: no huge pinned RAM buffers or parallel copy streams, and VRAM headroom so
        // Windows never has to page the card's memory. Costs a few seconds, avoids driver timeouts under full load.
        yield return "--disable-pinned-memory";
        yield return "--disable-async-offload";
        yield return "--reserve-vram"; yield return "1.5";
        // Live previews while drawing: a fast, low-detail look at the picture forming.
        yield return "--preview-method"; yield return "taesd"; // a real decoder where installed, rough colors otherwise
        var paths = Directory.Exists(Path.Combine(Roaming, "Comfy Desktop", "instance-model-paths"))
            ? new DirectoryInfo(Path.Combine(Roaming, "Comfy Desktop", "instance-model-paths")).GetFiles("*.yaml")
                .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
            : null;
        if (paths is not null) { yield return "--extra-model-paths-config"; yield return paths.FullName; }
        if (Directory.Exists(Shared))
        {
            yield return "--input-directory"; yield return Path.Combine(Shared, "input");
            yield return "--output-directory"; yield return Path.Combine(Shared, "output");
        }
    }

    async Task WaitUpAsync(ComfyClient client, CancellationToken ct)
    {
        var until = DateTime.UtcNow.AddMinutes(4);
        while (DateTime.UtcNow < until)
        {
            if (own is { HasExited: true })
                throw new ComfyException("Motor açılırken kapandı. Lumen'i kapatıp yeniden aç; sürerse Comfy Desktop'ı bir kez açıp kapat." + Detail());
            if (await client.IsUpAsync(ct)) return;
            await Task.Delay(700, ct);
        }
        throw new ComfyException("Motor zamanında açılmadı. Lumen'i kapatıp yeniden aç; bilgisayar yeni açıldıysa bir dakika bekle." + Detail());
    }

    void Keep(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (tail) { tail.Enqueue(line); while (tail.Count > 20) tail.Dequeue(); }
    }

    string Detail() => LastLine() is { Length: > 0 } l ? " (Ayrıntı: " + l.Trim() + ")" : "";

    string LastLine()
    {
        lock (tail)
        {
            var err = tail.LastOrDefault(l => l.Contains("Error", StringComparison.OrdinalIgnoreCase));
            return err is null ? "" : "\n" + err.Trim();
        }
    }

    public void Dispose()
    {
        if (own is null) return;
        try { if (!own.HasExited) own.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        own.Dispose();
        own = null;
    }
}

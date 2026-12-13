using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Lumen.Core;

namespace Lumen;

/// <summary>
/// Automatic updates from GitHub Releases. At most once every 20 hours, after the window opens, Lumen asks GitHub for
/// the latest release. If it is newer, the installer is downloaded from this repository only, checked against the
/// SHA-256 digest GitHub publishes for it, and installed silently after Lumen closes, so nothing is interrupted.
/// Nothing about the user goes out: the request carries only "Lumen/version". Chats, pictures and settings stay as
/// they are. Turn off by writing "off" in %LOCALAPPDATA%\Lumen\updates.txt.
/// </summary>
static class AutoUpdate
{
    const string Repo = "mustafamelihcetin/Lumen";
    static string? pending;
    static bool started;

    static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen");
    static string PrefFile => Path.Combine(Folder, "updates.txt");
    static Version Current => Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0);

    public static void Start()
    {
        if (started) return;
        started = true;
        // Only an installed copy updates itself; a build run from the source tree never does.
        var programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") + "\\";
        if (Environment.ProcessPath is not { } exe || !exe.StartsWith(programs, StringComparison.OrdinalIgnoreCase)) return;
        Application.Current.Exit += (_, _) => InstallPending();
        _ = Task.Run(CheckAndDownload);
    }

    static async Task CheckAndDownload()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var pref = File.Exists(PrefFile) ? File.ReadAllText(PrefFile).Split('|') : [];
            if (pref.Length > 0 && pref[0].Trim() == "off") return;
            if (pref.Length > 1 && DateTime.TryParse(pref[1], null, System.Globalization.DateTimeStyles.RoundtripKind, out var last)
                && DateTime.UtcNow - last < TimeSpan.FromHours(20)) return;
            File.WriteAllText(PrefFile, "on|" + DateTime.UtcNow.ToString("O"));

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Lumen", Current.ToString(3)));
            using var doc = JsonDocument.Parse(await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest"));
            var tag = doc.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v', 'V') ?? "";
            if (!Version.TryParse(tag.Contains('.') ? tag : tag + ".0", out var latest)) return;
            var cur = new Version(Current.Major, Current.Minor, Math.Max(0, Current.Build));
            if (new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build)) <= cur) return;

            string? url = null, digest = null;
            foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                if (!name.StartsWith("Lumen-Setup-", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                url = asset.GetProperty("browser_download_url").GetString();
                digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
            }
            // Only this repository's own download, and only with a digest to check it against.
            if (url is null || !url.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase)) return;
            if (digest is null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return;

            var file = Path.Combine(Path.GetTempPath(), $"Lumen-Setup-{latest}.exe");
            var part = file + ".part";
            await using (var src = await http.GetStreamAsync(url))
            await using (var dst = File.Create(part))
                await src.CopyToAsync(dst);

            string actual;
            await using (var fs = File.OpenRead(part))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(fs));
            if (!string.Equals(actual, digest["sha256:".Length..], StringComparison.OrdinalIgnoreCase)) { File.Delete(part); return; }
            File.Move(part, file, overwrite: true);
            pending = file;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException
                                   or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException or FormatException) { }
    }

    static void InstallPending()
    {
        if (pending is null || !File.Exists(pending)) return;
        // Outside Lumen's job, so it keeps running after Lumen has closed; the setup waits for Lumen to be gone.
        KillWithParent.StartOutside(pending, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART");
    }
}

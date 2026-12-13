using System.Text.Json;

namespace Lumen.Core;

public sealed class Entry
{
    public bool IsUser { get; set; }
    public string Prompt { get; set; } = "";
    public string Shape { get; set; } = "";
    public int Count { get; set; } = 1;
    public string? Photo { get; set; }
    public List<string> Images { get; set; } = [];
    public string Status { get; set; } = "";
    public bool IsError { get; set; }
    public bool Hd { get; set; }
    public string Style { get; set; } = "Otomatik";
    public string? English { get; set; }
    public long? Seed { get; set; }
    /// <summary>For an edit: the picture it started from, for the before/after view.</summary>
    public string? Source { get; set; }
    /// <summary>Painted area an edit is limited to (white = change).</summary>
    public string? Mask { get; set; }
    /// <summary>Extra reference photos for an edit.</summary>
    public List<string> Refs { get; set; } = [];
    public bool Upscale { get; set; }
    public bool Cutout { get; set; }
}

public sealed class Session
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime Updated { get; set; } = DateTime.Now;
    public List<Entry> Entries { get; set; } = [];
}

/// <summary>Chats saved as JSON under the user's own profile. Nothing leaves the machine.</summary>
public sealed class SessionStore(string root)
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen");

    public string Root { get; } = root;
    public string Folder => Path.Combine(Root, "Sessions");
    public string Photos => Path.Combine(Root, "Photos");
    public string Gallery => Path.Combine(Root, "Gallery");

    /// <summary>Pictures and photos of a temporary chat. Emptied when the chat ends and at every start.</summary>
    public string Temporary => Path.Combine(Root, "Temporary");

    public void WipeTemporary()
    {
        try { if (Directory.Exists(Temporary)) Directory.Delete(Temporary, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public List<Session> List()
    {
        var list = new List<Session>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var file in Directory.EnumerateFiles(Folder, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<Session>(File.ReadAllText(file), Json) is { } s && s.Entries.Count > 0) list.Add(s);
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { /* skip a damaged file, keep the rest */ }
        }
        return [.. list.OrderByDescending(s => s.Updated)];
    }

    public void Save(Session s)
    {
        Directory.CreateDirectory(Folder);
        var path = PathOf(s);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Json));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Deletes the chat and every picture and photo it holds, but only files inside Lumen's own folder.</summary>
    public void Delete(Session s)
    {
        foreach (var e in s.Entries)
            foreach (var f in e.Images.Append(e.Photo).Append(e.Mask).Concat(e.Refs))
                if (f is not null && IsOwn(f)) TryDelete(f);
        TryDelete(PathOf(s));
    }

    string PathOf(Session s) => Path.Combine(Folder, s.Id + ".json");

    bool IsOwn(string path) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static string TitleOf(string prompt)
    {
        var t = string.Join(' ', prompt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (t.Length == 0) return "Fotoğraf";
        return t.Length <= 42 ? t : t[..41].TrimEnd() + "…";
    }

    public static string GroupOf(DateTime when, DateTime now)
    {
        var days = (now.Date - when.Date).TotalDays;
        return days switch { <= 0 => "Bugün", <= 1 => "Dün", <= 7 => "Son 7 gün", <= 30 => "Son 30 gün", _ => "Daha eski" };
    }
}

using System.Text.Json;

namespace Lumen.Core;

/// <summary>
/// Remembers how a request was understood, so the same words next time skip the language model.
/// Each entry belongs to the chat it came from and is forgotten when that chat is deleted;
/// temporary chats are never written to disk.
/// </summary>
public sealed class PromptCache(string root)
{
    sealed record Item(string English, string Session);

    readonly string path = Path.Combine(root, "understood.json");
    Dictionary<string, Item>? items;

    Dictionary<string, Item> Items => items ??= Load();

    public bool TryGet(string kind, string text, out string english)
    {
        english = Items.TryGetValue(Key(kind, text), out var i) ? i.English : "";
        return english.Length > 0;
    }

    public void Put(string kind, string text, string english, string session)
    {
        Items[Key(kind, text)] = new Item(english, session);
        Save();
    }

    public void Forget(string session)
    {
        if (Items.Values.All(i => i.Session != session)) return;
        foreach (var k in Items.Where(p => p.Value.Session == session).Select(p => p.Key).ToList()) Items.Remove(k);
        Save();
    }

    static string Key(string kind, string text) => kind + "\n" + string.Join(' ', text.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    Dictionary<string, Item> Load()
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, Item>>(File.ReadAllText(path)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(root);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Items));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

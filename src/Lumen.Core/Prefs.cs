using System.Text.Json;

namespace Lumen.Core;

/// <summary>Small choices worth remembering between launches.</summary>
public sealed class Prefs
{
    public string Shape { get; set; } = Graph.Shapes[0].Label;
    public int Count { get; set; } = 1;
    public bool Hd { get; set; } = true;
    public string Style { get; set; } = "Otomatik";
    public bool SidebarOpen { get; set; } = true;

    public static Prefs Load(string root)
    {
        try { return JsonSerializer.Deserialize<Prefs>(File.ReadAllText(Path.Combine(root, "settings.json"))) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(string root)
    {
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "settings.json"), JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

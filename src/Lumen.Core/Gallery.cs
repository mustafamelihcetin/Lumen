namespace Lumen.Core;

/// <summary>Where finished pictures live: the user's own profile, nowhere else.</summary>
public static class Gallery
{
    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen", "Gallery");

    public static string Save(string folder, byte[] png, DateTime when, int index)
    {
        Directory.CreateDirectory(folder);
        var stem = $"{when:yyyyMMdd-HHmmss}-{index + 1}";
        var path = Path.Combine(folder, stem + ".png");
        for (var n = 2; File.Exists(path); n++)
            path = Path.Combine(folder, $"{stem}-{n}.png");
        File.WriteAllBytes(path, png);
        return path;
    }
}

using System.Text.RegularExpressions;

namespace Lumen.Core;

/// <summary>
/// Turns what the user typed (any language, often Turkish) into the English prompt Z-Image reads best,
/// using the local Qwen3-4B. The model is small, so everything it writes is checked and repaired here.
/// </summary>
public static partial class Prompting
{
    /// <summary>Looks the user can pick. The suffix is plain photographic / art vocabulary the model knows well.</summary>
    public static readonly IReadOnlyList<(string Label, string Suffix)> Styles =
    [
        ("Otomatik", ""),
        ("Fotoğraf", "photorealistic photograph, natural light, 35mm lens, fine detail, true-to-life colors"),
        ("Sinematik", "cinematic film still, dramatic lighting, anamorphic lens, shallow depth of field, color graded"),
        ("İllüstrasyon", "detailed digital illustration, clean lines, rich colors"),
        ("Anime", "anime style, cel shading, vibrant colors, expressive characters"),
        ("3D", "3D render, soft global illumination, physically based materials, studio lighting"),
        ("Yağlı boya", "oil painting on canvas, visible brush strokes, rich texture, classical lighting"),
    ];

    /// <summary>Adds the chosen style to an English prompt; "Otomatik" leaves it as it is.</summary>
    public static string WithStyle(string prompt, string style)
    {
        var suffix = Styles.FirstOrDefault(s => s.Label == style).Suffix;
        return string.IsNullOrEmpty(suffix) ? prompt : prompt.TrimEnd(' ', '.', ',') + ", " + suffix;
    }

    public static string First(string request) =>
        "Translate the image request into one English image prompt, then add visual detail.\n" +
        "Rules: translate every word; keep only people's proper names exactly as written, letter for letter. Keep every subject, count, action and place. " +
        "Translate idioms by meaning (Turkish 'altın saat' = golden hour, 'gün batımı' = sunset). " +
        "If the request is already English, keep its wording. " +
        "After the faithful translation, add lighting, setting, composition and style only where the request leaves them open. " +
        "One paragraph, under 90 words, no quotes, no notes.\n\n" +
        "Example request: sahilde koşan iki köpek\n" +
        "Example prompt: Two dogs running along a sandy beach at the water's edge, splashing through shallow waves, late afternoon sun, warm light, low-angle action shot, sharp detail, photorealistic.\n\n" +
        "Request: " + request.Trim();

    /// <summary>Turns a request about a photo into the precise English edit instruction Qwen-Image expects.</summary>
    /// <summary>With reference photos: image 1 is edited, the others are what to take from.</summary>
    public static string WithRefs(string instruction, int refs) => refs == 0 ? instruction :
        "Edit image 1. " + string.Join(" ", Enumerable.Range(2, refs).Select(i => $"Image {i} is a reference.")) + " " + instruction;

    public static string Edit(string request) =>
        "Rewrite the user's request about their photo as one precise English image-editing instruction.\n" +
        "Rules: translate every word into English and say exactly what to change, faithfully. Keep only people's proper names as written. " +
        "Translate idioms by meaning. If the request changes the time of day, the weather or the light, relight the whole scene consistently, " +
        "the main subject included. Then add: 'Keep everything else exactly as in the photo: the same people, faces, identity, pose, framing " +
        "and composition. Keep it a real photograph with natural skin and material texture, no smoothing, no artificial look.' " +
        "Turkish suffixes belong to ordinary words (tilkiye = to the fox, kediyi = the cat); a word is a name only if it names a person. " +
        "No quotes, no notes.\n\n" +
        "Request: " + request.Trim();

    /// <summary>One small question with a one-word answer: does the message change the last picture, or ask for a new one?</summary>
    public static string Decide(string previous, string message) =>
        "Previous image: " + previous.Trim() + "\n\nUser message (any language): " + message.Trim() + "\n\n" +
        "Is the message a change to the previous image (EDIT) or a request for a new, unrelated picture (NEW)?\n" +
        "EDIT: it describes how the previous image should change: time of day, weather, light, season, colors, style, background, place, " +
        "camera, adding, removing or swapping something. Examples: 'make it night', 'put a scarf on it', 'closer', 'a wolf instead', 'same in a city'.\n" +
        "NEW: it describes a whole new picture with its own main subject and does not mention changing anything. " +
        "Examples: 'draw a cat', 'a red sports car', 'sunset over the Bosphorus', 'now an astronaut'.\n" +
        "Answer with one word: EDIT or NEW.";

    /// <summary>Second check before starting over: a NEW picture must name something to draw. "sabah olsun" names nothing, so it stays an edit.</summary>
    public static string NamesSubject(string message) =>
        "User message (any language): " + message.Trim() + "\n\nDoes this message name a thing, animal, person, building or place to draw? " +
        "Words about time, weather, light, color, style, pose or gaze do not count. Answer YES or NO.";

    /// <summary>Asks the vision writer whether a finished picture shows what was asked.</summary>
    public static string Check(string request) =>
        "User request (any language): " + request.Trim() + "\n\n" +
        "Look at the image. Does it clearly show every concrete thing the request asks for (subjects, counts, objects, clothing, colors, " +
        "time of day, weather, place, style)? Ignore wording and small details. " +
        "Answer YES, or NO followed by a short English phrase naming what is missing or wrong.";

    /// <summary>Checks an edit: the original and the result side by side, so a changed face or scene is caught too.</summary>
    public static string CheckEdit(string request) =>
        "User request (any language): " + request.Trim() + "\n\n" +
        "The left half of the image is the original photo, the right half is the edited result. " +
        "Does the right half do what the request asks, while everything the request does not mention stays the same as on the left, " +
        "especially any person's face and identity? Ignore small details. " +
        "Answer YES, or NO followed by a short English phrase naming what is wrong.";

    /// <summary>What the check says is missing; null when the picture passes.</summary>
    public static string? Missing(string reply)
    {
        var r = reply.Trim();
        if (!r.StartsWith("NO", StringComparison.OrdinalIgnoreCase)) return null;
        var rest = r[2..].TrimStart(' ', ',', '.', ':', '-', '\n').Trim();
        return rest.Length == 0 ? "" : rest.Split('\n')[0].Trim();
    }

    public static bool IsYes(string reply) => reply.Contains("YES", StringComparison.OrdinalIgnoreCase);

    public static bool IsNew(string reply) =>
        reply.Contains("NEW", StringComparison.OrdinalIgnoreCase) && !reply.Contains("EDIT", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The follow-up prompt, put together in code so nothing can be lost: the requested change first, where the
    /// model weighs words most, then the whole previous scene. The small model only ever translates.
    /// </summary>
    public static string Combine(string previous, string change) =>
        change.Trim().TrimEnd('.', ',') + ". " + previous.Trim();

    /// <summary>Tidies a reply into a usable prompt, or returns "" when it is not one.</summary>
    public static string Clean(string reply)
    {
        if (Cjk().IsMatch(reply)) return "";
        // The model sometimes splits the prompt over lines, or adds a shorter copy: keep the fullest line.
        var line = reply.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Label().Replace(Decision().Replace(l, ""), "").Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('<'))
            .MaxBy(l => l.Length) ?? "";
        var text = line.Trim('"', '\'', '“', '”').Trim();

        // Drop phrases the model repeats when it loops.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parts = text.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0 && seen.Add(p)).ToList();
        text = string.Join(", ", parts);

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 130) text = string.Join(' ', words[..130]);
        return words.Length < 2 ? "" : text;
    }

    /// <summary>Just the change, in English: used when the model could not rewrite the whole prompt.</summary>
    public static string Change(string message) =>
        "Translate the user's request into English as one short phrase that describes how the image should look. " +
        "Translate meaning, not word by word. Output only the phrase, no quotes, no notes.\n\nRequest: " + message.Trim();

    /// <summary>Two prompts that differ only in case, spacing or punctuation are the same prompt.</summary>
    public static bool Same(string a, string b)
    {
        static string Norm(string x) => new([.. x.ToLowerInvariant().Where(char.IsLetterOrDigit)]);
        return Norm(a) == Norm(b);
    }

    [GeneratedRegex(@"[぀-ヿ㐀-鿿가-힯]")]
    private static partial Regex Cjk();

    [GeneratedRegex(@"^(EDIT|NEW)\b[\s:.\-]*", RegexOptions.IgnoreCase)]
    private static partial Regex Decision();

    [GeneratedRegex(@"^(Prompt|Updated prompt|English prompt|Example prompt)\s*:\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Label();

}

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
        "Colors and places exactly: lacivert = navy blue, bordo = burgundy, haki = khaki, eflatun = lilac; Trakya = Thrace, Ege = the Aegean coast, Karadeniz = the Black Sea coast, Kapadokya = Cappadocia. " +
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

    /// <summary>Only the change, in English. What to keep is added in code (<see cref="Keep"/>), matched to the kind of edit.</summary>
    public static string Edit(string request) =>
        "Rewrite the user's request about their photo as one precise English image-editing instruction that says only what should change.\n" +
        "Rules: translate every word into English, faithfully and completely; keep every requested detail. Keep only people's proper names as written. " +
        "Translate idioms by meaning. Turkish suffixes belong to ordinary words (tilkiye = to the fox, kediyi = the cat); a word is a name only if it names a person. " +
        "Colors and places exactly: lacivert = navy blue, bordo = burgundy, haki = khaki, eflatun = lilac, gri = gray, krem = cream; Trakya = Thrace, Ege = the Aegean coast, Karadeniz = the Black Sea coast, Kapadokya = Cappadocia. " +
        "Do not add what to keep, and no quotes or notes.\n\n" +
        "Request: " + request.Trim();

    /// <summary>
    /// SCENE: a new place, background, time of day, pose, action or where someone looks. LOCAL: a change on the photo as it
    /// is (an object, clothing, a color, a detail). A scene edit may not keep pose and framing; a local edit must keep them.
    /// </summary>
    public static string Scope(string request) =>
        "User request about a photo (any language): " + request.Trim() + "\n\n" +
        "Does it put the subject into a different place or background, change the time of day or the whole lighting, or change a person's pose, " +
        "action or where they look (SCENE)? Or does it change something on the photo as it is, such as adding or removing an object, " +
        "clothing, a color or a detail (LOCAL)? Answer with one word: SCENE or LOCAL.";

    /// <summary>Asked of the vision writer with the photo: the pose and props a scene edit must leave behind.</summary>
    public const string Pose =
        "Describe in one short English phrase only the person's pose, gesture and anything they hold or do in this photo " +
        "(for example: taking a mirror selfie, holding a phone up to his face). No other words.";

    /// <summary>A scene edit as a new photograph of the same person, explicitly dropping the old pose so it is not copied.</summary>
    public static string SceneEdit(string change, string oldPose) =>
        "Create a new photograph of the same person from the photo. In the new photo: " + change.Trim().TrimEnd('.', ' ') + "." +
        (oldPose.Length > 0 ? " The person is no longer " + oldPose.Trim().TrimEnd('.', ' ').ToLowerInvariant() + "; pose, hands and gaze follow the new scene." : "");

    /// <summary>A photo arrives while a picture is on screen: put what the photo shows into that picture, or edit the photo itself?</summary>
    public static string Into(string previous, string message) =>
        "On screen is a picture: " + previous.Trim() + "\n\nThe user now attached a new photo and wrote (any language): " + message.Trim() + "\n\n" +
        "Does the user want the person or thing from the new photo put into the picture on screen, for example in place of its person " +
        "(INTO)? Or do they want the new photo itself changed (EDIT)? Answer with one word: INTO or EDIT.";

    public static bool IsInto(string reply) => reply.Contains("INTO", StringComparison.OrdinalIgnoreCase) && !reply.Contains("EDIT", StringComparison.OrdinalIgnoreCase);

    /// <summary>Image 1 is the scene on screen, image 2 the user's photo: the person takes the scene person's place, pose and light.</summary>
    public static string PutInto(string wish) =>
        "Edit image 1. Image 2 is a reference. Put the person from image 2 into image 1 in place of its main person: face, identity, hairstyle, " +
        "facial hair and build from image 2. Keep image 1's pose, place, framing, props, clothing and lighting, and light the person with the " +
        "scene's own light and shadows so they truly stand in it." + (wish.Length > 0 ? " The user's wish: " + wish.Trim().TrimEnd('.', ' ') + "." : "") +
        " Everything else stays exactly as in image 1. A real photograph: natural skin with pores and fine texture, no smoothing, no plastic look.";

    /// <summary>Asked of the vision writer about an edited picture: a plain photographic description for the texture pass.</summary>
    public const string Describe =
        "Describe this photo in one English sentence as a photographer would: subject, clothing, setting, light. No opinions, no quotes.";

    /// <summary>The texture pass prompt: what is in the picture, and what real photographic detail looks like.</summary>
    public static string Texture(string description) =>
        "Unretouched photograph. " + description.Trim().TrimEnd('.', ' ') + ". Real skin texture with visible pores, fine hair and natural " +
        "imperfections, real fabric weave, natural film grain, sharp focus. No smoothing, no airbrushing, no plastic look.";

    public static bool IsScene(string reply) => reply.Contains("SCENE", StringComparison.OrdinalIgnoreCase);

    /// <summary>What must stay, for each kind of edit. Written once here so it is always right, never left to the model.</summary>
    public static string Keep(bool scene) => scene
        ? " Keep the same person: identical face, identity, hairstyle, body shape and clothing. Change pose, framing and camera as the request needs, " +
          "and relight the person with the new scene's own light, with matching shadows, color, perspective and scale, so they truly stand in it. " +
          "A real photograph: natural skin with pores and fine texture, real fabric texture, no smoothing, no plastic or airbrushed look. " +
          "Skin that becomes visible matches the person's nearby skin: same tone, pores, fine hair and natural shading."
        : " Keep everything else exactly as in the photo: the same people, faces, identity, pose, framing, lighting and colors. " +
          "A real photograph: natural skin with pores and fine texture, real material texture, no smoothing, no plastic or airbrushed look. " +
          "Skin that becomes visible matches the person's nearby skin: same tone, pores, fine hair and natural shading.";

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
        "time of day, weather, place, style)? People must have natural skin texture and believable anatomy, light and shadows must be " +
        "physically consistent. Ignore wording and small details. " +
        "Answer YES, or NO followed by one short English instruction that fixes it, saying what the image should show " +
        "(for example: NO, show a red scarf around the fox's neck).";

    /// <summary>Checks an edit: the original and the result side by side, so a changed face or scene is caught too.</summary>
    public static string CheckEdit(string request) =>
        "User request (any language): " + request.Trim() + "\n\n" +
        "The left half of the image is the original photo, the right half is the edited result. " +
        "Does the right half do what the request asks, while everything the request does not mention stays the same as on the left, " +
        "especially any person's face and identity? It must also look like a real photograph: natural skin texture, light and shadows that " +
        "match the scene, believable proportions and physics, and nothing invented that the request did not ask for. Ignore small details. " +
        "Answer YES, or NO followed by one short English instruction that fixes it, saying what the result should show " +
        "(for example: NO, show the starry night sky behind the man).";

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

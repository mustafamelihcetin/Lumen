using System.Text.Json.Nodes;

namespace Lumen.Core;

/// <summary>An output size the user can pick. Sides are multiples of 16, as the model needs; about one megapixel each.</summary>
public sealed record Shape(string Label, string Ratio, int Width, int Height)
{
    public override string ToString() => Label;
}

/// <summary>Builds the Z-Image Turbo graph that ComfyUI runs.</summary>
public static class Graph
{
    public const string OutputNode = "10";
    public const string RefineNode = "26";
    public const string Upscaler = "RealESRGAN_x4plus.safetensors";
    public const int MaxCount = 4;

    public static readonly IReadOnlyList<Shape> Shapes =
    [
        new("Kare", "1:1", 1024, 1024),
        new("Portre", "3:4", 896, 1152),
        new("Dikey", "9:16", 768, 1344),
        new("Yatay", "4:3", 1152, 896),
        new("Geniş", "16:9", 1344, 768),
        new("Sinema", "21:9", 1536, 640),
    ];

    public static JsonObject Build(string prompt, Shape shape, int count, long seed, bool hd = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxCount);
        if (shape.Width % 16 != 0 || shape.Height % 16 != 0)
            throw new ArgumentException("Sides must be multiples of 16.", nameof(shape));

        static JsonArray Link(string node) => [node, 0];
        static JsonObject Node(string type, JsonObject inputs) => new() { ["class_type"] = type, ["inputs"] = inputs };

        var graph = new JsonObject
        {
            ["1"] = Node("UNETLoader", new() { ["unet_name"] = "z_image_turbo_bf16.safetensors", ["weight_dtype"] = "default" }),
            ["2"] = Node("CLIPLoader", new() { ["clip_name"] = "qwen_3_4b.safetensors", ["type"] = "lumina2", ["device"] = "default" }),
            ["3"] = Node("VAELoader", new() { ["vae_name"] = "ae.safetensors" }),
            ["4"] = Node("ModelSamplingAuraFlow", new() { ["shift"] = 3, ["model"] = Link("1") }),
            ["5"] = Node("CLIPTextEncode", new() { ["text"] = prompt.Trim(), ["clip"] = Link("2") }),
            ["6"] = Node("ConditioningZeroOut", new() { ["conditioning"] = Link("5") }),
            ["7"] = Node("EmptySD3LatentImage", new() { ["width"] = shape.Width, ["height"] = shape.Height, ["batch_size"] = count }),
            ["8"] = Node("KSampler", new()
            {
                ["seed"] = seed, ["steps"] = 8, ["cfg"] = 1, ["sampler_name"] = "res_multistep", ["scheduler"] = "simple", ["denoise"] = 1,
                ["model"] = Link("4"), ["positive"] = Link("5"), ["negative"] = Link("6"), ["latent_image"] = Link("7"),
            }),
            ["9"] = Node("VAEDecode", new() { ["samples"] = Link("8"), ["vae"] = Link("3") }),
            // PreviewImage writes to ComfyUI's temp folder, which ComfyUI empties itself; Lumen keeps its own copy.
            [OutputNode] = Node("PreviewImage", new() { ["images"] = Link("9") }),
        };
        if (hd) AddRefine(graph, prompt.Trim(), seed);
        return graph;
    }

    public const string EditModel = "qwen_image_2.1_turbo_bf16.safetensors";
    public const string EditEncoder = "qwen3vl_8b_int8_convrot.safetensors";
    public const string EditVae = "qwen_image_2.1_vae_bf16.safetensors";
    public const string EditSigmas = "1.0, 0.978453, 0.95418, 0.926626, 0.89508, 0.845148, 0.704534, 0.414568, 0";

    /// <summary>
    /// Edits a photo with Qwen-Image 2.1 Turbo, following ComfyUI's official template: the photo is both the
    /// target canvas and a reference the vision encoder reads, so only what the instruction names changes.
    /// The output keeps the photo's own size and proportions.
    /// </summary>
    public static JsonObject BuildEdit(string instruction, string image, int count, long seed, IReadOnlyList<string>? refs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instruction);
        ArgumentException.ThrowIfNullOrWhiteSpace(image);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxCount);
        static JsonArray Out(string node, int slot = 0) => [node, slot];
        static JsonObject Node(string type, JsonObject inputs) => new() { ["class_type"] = type, ["inputs"] = inputs };
        var g = new JsonObject
        {
            ["40"] = Node("UNETLoader", new() { ["unet_name"] = EditModel, ["weight_dtype"] = "default" }),
            ["41"] = Node("QwenImage21Cache", new() { ["model"] = Out("40"), ["device"] = "auto", ["dtype"] = "default" }),
            ["42"] = Node("CLIPLoader", new() { ["clip_name"] = EditEncoder, ["type"] = "qwen_image", ["device"] = "default" }),
            ["43"] = Node("VAELoader", new() { ["vae_name"] = EditVae }),
            ["44"] = Node("LoadImage", new() { ["image"] = image }),
            ["45"] = Node("TextEncodeQwenImage21", new()
            {
                ["clip"] = Out("42"), ["prompt"] = instruction.Trim(), ["negative_prompt"] = "", ["resolution"] = 0,
                ["images.image_1"] = Out("44"), ["vae"] = Out("43"),
            }),
            ["46"] = Node("CFGGuider", new() { ["model"] = Out("41"), ["positive"] = Out("45", 0), ["negative"] = Out("45", 1), ["cfg"] = 1 }),
            ["47"] = Node("KSamplerSelect", new() { ["sampler_name"] = "euler" }),
            ["48"] = Node("ManualSigmas", new() { ["sigmas"] = EditSigmas }),
            ["49"] = Node("RandomNoise", new() { ["noise_seed"] = seed }),
            ["52"] = Node("RepeatLatentBatch", new() { ["samples"] = Out("45", 2), ["amount"] = count }),
            ["50"] = Node("SamplerCustomAdvanced", new() { ["noise"] = Out("49"), ["guider"] = Out("46"), ["sampler"] = Out("47"), ["sigmas"] = Out("48"), ["latent_image"] = Out("52") }),
            ["51"] = Node("VAEDecode", new() { ["samples"] = Out("50"), ["vae"] = Out("43") }),
            [OutputNode] = Node("PreviewImage", new() { ["images"] = Out("51") }),
        };
        // Reference photos ("put this person into that place") go in as image_2, image_3…; the model takes up to 16.
        for (var i = 0; i < (refs?.Count ?? 0) && i < MaxRefs; i++)
        {
            g["6" + i] = Node("LoadImage", new() { ["image"] = refs![i] });
            g["45"]!["inputs"]!["images.image_" + (i + 2)] = Out("6" + i);
        }
        return g;
    }

    public const int MaxRefs = 3;

    /// <summary>
    /// Texture pass after an edit: Z-Image redraws only fine detail (pores, stubble, fabric) over the edited picture at low
    /// denoise. Shapes, faces and light stay; the smooth, painted look of the edit model goes.
    /// </summary>
    public static JsonObject BuildTexture(string image, string text, long seed, double denoise = 0.3)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(image);
        static JsonArray Link(string node) => [node, 0];
        static JsonObject Node(string type, JsonObject inputs) => new() { ["class_type"] = type, ["inputs"] = inputs };
        return new JsonObject
        {
            ["1"] = Node("UNETLoader", new() { ["unet_name"] = "z_image_turbo_bf16.safetensors", ["weight_dtype"] = "default" }),
            ["2"] = Node("CLIPLoader", new() { ["clip_name"] = "qwen_3_4b.safetensors", ["type"] = "lumina2", ["device"] = "default" }),
            ["3"] = Node("VAELoader", new() { ["vae_name"] = "ae.safetensors" }),
            ["4"] = Node("ModelSamplingAuraFlow", new() { ["shift"] = 3, ["model"] = Link("1") }),
            ["5"] = Node("CLIPTextEncode", new() { ["text"] = text.Trim(), ["clip"] = Link("2") }),
            ["6"] = Node("ConditioningZeroOut", new() { ["conditioning"] = Link("5") }),
            ["44"] = Node("LoadImage", new() { ["image"] = image }),
            ["23"] = Node("VAEEncode", new() { ["pixels"] = Link("44"), ["vae"] = Link("3") }),
            ["8"] = Node("KSampler", new()
            {
                ["seed"] = seed, ["steps"] = 8, ["cfg"] = 1, ["sampler_name"] = "res_multistep", ["scheduler"] = "simple", ["denoise"] = denoise,
                ["model"] = Link("4"), ["positive"] = Link("5"), ["negative"] = Link("6"), ["latent_image"] = Link("23"),
            }),
            ["9"] = Node("VAEDecode", new() { ["samples"] = Link("8"), ["vae"] = Link("3") }),
            [OutputNode] = Node("PreviewImage", new() { ["images"] = Link("9") }),
        };
    }

    public const string CutoutModel = "birefnet.safetensors";

    /// <summary>Background removed for real: BiRefNet finds the subject, the rest becomes transparent (PNG with alpha).</summary>
    public static JsonObject BuildCutout(string image)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(image);
        static JsonArray Out(string node) => [node, 0];
        static JsonObject Node(string type, JsonObject inputs) => new() { ["class_type"] = type, ["inputs"] = inputs };
        return new JsonObject
        {
            ["44"] = Node("LoadImage", new() { ["image"] = image }),
            ["70"] = Node("LoadBackgroundRemovalModel", new() { ["bg_removal_name"] = CutoutModel }),
            ["71"] = Node("RemoveBackground", new() { ["bg_removal_model"] = Out("70"), ["image"] = Out("44") }),
            // The node gives a foreground mask; JoinImageWithAlpha treats its input as "what to hide", so invert it.
            ["72"] = Node("InvertMask", new() { ["mask"] = Out("71") }),
            ["73"] = Node("JoinImageWithAlpha", new() { ["image"] = Out("44"), ["alpha"] = Out("72") }),
            [OutputNode] = Node("PreviewImage", new() { ["images"] = Out("73") }),
        };
    }

    /// <summary>Plain 2x enlargement of a photo with RealESRGAN (x4, then halved): sharp, nothing redrawn.</summary>
    public static JsonObject BuildUpscale(string image)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(image);
        static JsonArray Out(string node) => [node, 0];
        static JsonObject Node(string type, JsonObject inputs) => new() { ["class_type"] = type, ["inputs"] = inputs };
        return new JsonObject
        {
            ["44"] = Node("LoadImage", new() { ["image"] = image }),
            ["20"] = Node("UpscaleModelLoader", new() { ["model_name"] = Upscaler }),
            ["21"] = Node("ImageUpscaleWithModel", new() { ["upscale_model"] = Out("20"), ["image"] = Out("44") }),
            ["22"] = Node("ImageScaleBy", new() { ["upscale_method"] = "lanczos", ["scale_by"] = 0.5, ["image"] = Out("21") }),
            [OutputNode] = Node("PreviewImage", new() { ["images"] = Out("22") }),
        };
    }

    /// <summary>
    /// ComfyUI's official Z-Image 2K recipe: RealESRGAN x4, halve (net 2x), then a light 5-step
    /// pass at denoise 0.33 that redraws fine detail without changing the picture.
    /// </summary>
    static void AddRefine(JsonObject g, string text, long seed)
    {
        static JsonArray Link(string node) => [node, 0];
        static JsonObject Node(string type, JsonObject inputs) => new() { ["class_type"] = type, ["inputs"] = inputs };
        g["20"] = Node("UpscaleModelLoader", new() { ["model_name"] = Upscaler });
        g["21"] = Node("ImageUpscaleWithModel", new() { ["upscale_model"] = Link("20"), ["image"] = Link("9") });
        g["22"] = Node("ImageScaleBy", new() { ["upscale_method"] = "lanczos", ["scale_by"] = 0.5, ["image"] = Link("21") });
        g["23"] = Node("VAEEncode", new() { ["pixels"] = Link("22"), ["vae"] = Link("3") });
        g["24"] = Node("CLIPTextEncode", new() { ["text"] = text, ["clip"] = Link("2") });
        g["25"] = Node("CLIPTextEncode", new() { ["text"] = "", ["clip"] = Link("2") });
        g[RefineNode] = Node("KSampler", new()
        {
            ["seed"] = seed, ["steps"] = 5, ["cfg"] = 1, ["sampler_name"] = "dpmpp_2m_sde", ["scheduler"] = "beta", ["denoise"] = 0.33,
            ["model"] = Link("4"), ["positive"] = Link("24"), ["negative"] = Link("25"), ["latent_image"] = Link("23"),
        });
        g["27"] = Node("VAEDecode", new() { ["samples"] = Link(RefineNode), ["vae"] = Link("3") });
        g[OutputNode]!["inputs"]!["images"] = Link("27");
    }
}

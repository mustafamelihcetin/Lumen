using Lumen.Core;

public class GraphTests
{
    [Fact]
    public void Build_PutsPromptShapeCountAndSeedInPlace()
    {
        var g = Graph.Build("  a fox  ", Graph.Shapes[1], 2, 42);
        Assert.Equal("a fox", (string?)g["5"]!["inputs"]!["text"]);
        Assert.Equal(896, (int)g["7"]!["inputs"]!["width"]!);
        Assert.Equal(1152, (int)g["7"]!["inputs"]!["height"]!);
        Assert.Equal(2, (int)g["7"]!["inputs"]!["batch_size"]!);
        Assert.Equal(42L, (long)g["8"]!["inputs"]!["seed"]!);
        Assert.Equal("PreviewImage", (string?)g[Graph.OutputNode]!["class_type"]);
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("   ", 1)]
    public void Build_RejectsEmptyPrompt(string prompt, int count) =>
        Assert.ThrowsAny<ArgumentException>(() => Graph.Build(prompt, Graph.Shapes[0], count, 1));

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Build_RejectsCountOutOfRange(int count) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Graph.Build("x", Graph.Shapes[0], count, 1));

    [Fact]
    public void Build_RejectsSidesNotMultipleOf16() =>
        Assert.Throws<ArgumentException>(() => Graph.Build("x", new Shape("Bad", "", 1000, 1024), 1, 1));

    [Fact]
    public void Shapes_AreAllValid()
    {
        foreach (var s in Graph.Shapes) Assert.True(s.Width % 16 == 0 && s.Height % 16 == 0, s.Label);
    }

    [Fact]
    public void Build_EveryLinkPointsToAnExistingNode()
    {
        var g = Graph.Build("x", Graph.Shapes[0], 1, 1);
        foreach (var (_, node) in g)
            foreach (var (_, input) in node!["inputs"]!.AsObject())
                if (input is System.Text.Json.Nodes.JsonArray link)
                    Assert.True(g.ContainsKey((string)link[0]!), $"missing {link[0]}");
    }
}

public class GalleryTests
{
    [Fact]
    public void Save_NeverOverwrites()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lumen-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var when = new DateTime(2026, 12, 12, 21, 0, 0);
            var a = Gallery.Save(dir, [1], when, 0);
            var b = Gallery.Save(dir, [2], when, 0);
            Assert.NotEqual(a, b);
            Assert.Equal("20261212-210000-1.png", Path.GetFileName(a));
            Assert.Equal([1], File.ReadAllBytes(a));
            Assert.Equal([2], File.ReadAllBytes(b));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class EngineTests
{
    [Fact]
    public void Arguments_BindToLoopbackOnly()
    {
        var args = Engine.Arguments("main.py").ToList();
        var i = args.IndexOf("--listen");
        Assert.True(i >= 0);
        Assert.Equal("127.0.0.1", args[i + 1]);
        Assert.DoesNotContain("--enable-manager", args);
    }
}

public class EditGraphTests
{
    [Fact]
    public void BuildEdit_FollowsOfficialQwenTurboTemplate()
    {
        var g = Graph.BuildEdit("make it night", "lumen/a.png", 2, 9);
        Assert.Equal(Graph.EditModel, (string?)g["40"]!["inputs"]!["unet_name"]);
        Assert.Equal("lumen/a.png", (string?)g["44"]!["inputs"]!["image"]);
        Assert.Equal("44", (string?)g["45"]!["inputs"]!["images.image_1"]![0]);
        Assert.Equal(0, (int)g["45"]!["inputs"]!["resolution"]!);
        Assert.Equal(1, (int)g["46"]!["inputs"]!["cfg"]!);
        Assert.Equal("euler", (string?)g["47"]!["inputs"]!["sampler_name"]);
        Assert.Equal(Graph.EditSigmas, (string?)g["48"]!["inputs"]!["sigmas"]);
        Assert.Equal(2, (int)g["52"]!["inputs"]!["amount"]!);
        foreach (var (_, node) in g)
            foreach (var (_, input) in node!["inputs"]!.AsObject())
                if (input is System.Text.Json.Nodes.JsonArray link)
                    Assert.True(g.ContainsKey((string)link[0]!), $"missing {link[0]}");
    }

    [Theory]
    [InlineData("", "a.png", 1)]
    [InlineData("x", "", 1)]
    [InlineData("x", "a.png", 0)]
    [InlineData("x", "a.png", 5)]
    public void BuildEdit_RejectsBadInput(string instruction, string image, int count) =>
        Assert.ThrowsAny<ArgumentException>(() => Graph.BuildEdit(instruction, image, count, 1));
}

public class HdGraphTests
{
    [Fact]
    public void Build_Hd_FollowsOfficialRecipeAndStaysConnected()
    {
        var g = Graph.Build("x", Graph.Shapes[0], 1, 7, hd: true);
        Assert.Equal("x", (string?)g["24"]!["inputs"]!["text"]);
        var refine = g[Graph.RefineNode]!["inputs"]!;
        Assert.Equal(5, (int)refine["steps"]!);
        Assert.Equal(0.33, (double)refine["denoise"]!);
        Assert.Equal("dpmpp_2m_sde", (string?)refine["sampler_name"]);
        Assert.Equal("beta", (string?)refine["scheduler"]);
        Assert.Equal("27", (string?)g[Graph.OutputNode]!["inputs"]!["images"]![0]);
        foreach (var (_, node) in g)
            foreach (var (_, input) in node!["inputs"]!.AsObject())
                if (input is System.Text.Json.Nodes.JsonArray link)
                    Assert.True(g.ContainsKey((string)link[0]!), $"missing {link[0]}");
    }

    [Fact]
    public void Build_Default_MatchesOfficialTurboSettings()
    {
        var k = Graph.Build("x", Graph.Shapes[0], 1, 1)["8"]!["inputs"]!;
        Assert.Equal(8, (int)k["steps"]!);
        Assert.Equal(1, (int)k["cfg"]!);
        Assert.Equal("res_multistep", (string?)k["sampler_name"]);
        Assert.Equal("simple", (string?)k["scheduler"]);
    }
}

public class PromptingTests
{
    const string Prev = "Ada Lovelace and Alan Turing sitting together on a couch, playing chess, soft interior lighting, cinematic style.";

    [Theory]
    [InlineData("EDIT", false)]
    [InlineData("NEW", true)]
    [InlineData(" new.", true)]
    [InlineData("EDIT (not NEW)", false)]
    [InlineData("", false)]
    public void IsNew_ReadsTheOneWordDecision(string reply, bool isNew) => Assert.Equal(isNew, Prompting.IsNew(reply));

    [Fact]
    public void Combine_KeepsTheWholeSceneAndPutsTheChangeFirst()
    {
        var p = Prompting.Combine(Prev, "both holding beer bottles, night.");
        Assert.StartsWith("both holding beer bottles, night. ", p);
        Assert.EndsWith(Prev, p);
    }

    [Fact]
    public void Decide_CarriesBothTexts()
    {
        var q = Prompting.Decide(Prev, "gece olsun");
        Assert.Contains(Prev, q);
        Assert.Contains("gece olsun", q);
    }

    [Theory]
    [InlineData("柔和的室内灯光下，Ada Lovelace 和 Alan Turing")]
    [InlineData("ok")]
    [InlineData("")]
    public void Clean_RejectsUnusableReplies(string reply) => Assert.Equal("", Prompting.Clean(reply));

    [Fact]
    public void Clean_RemovesLoopsLabelsAndQuotes()
    {
        var p = Prompting.Clean("Prompt: \"red fox in snow, golden hour, golden hour, realistic, golden hour\"");
        Assert.Equal("red fox in snow, golden hour, realistic", p);
    }

    [Fact]
    public void Clean_KeepsTheFullestLine() =>
        Assert.Equal("Red fox sitting in snow, night, full moon", Prompting.Clean("EDIT\nRed fox sitting in snow, night, full moon\nRed fox, night."));

    [Fact]
    public void Same_IgnoresCaseSpacingAndPunctuation() =>
        Assert.True(Prompting.Same("Red fox, night.", "red  fox night"));

    [Fact]
    public void First_KeepsTheRequestVerbatim() => Assert.EndsWith("Request: kırmızı tilki", Prompting.First("  kırmızı tilki "));
}

public class TemporaryTests
{
    [Fact]
    public void WipeTemporary_EmptiesOnlyTheTemporaryFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "lumen-t-" + Guid.NewGuid().ToString("N"));
        var store = new SessionStore(root);
        Directory.CreateDirectory(store.Temporary);
        Directory.CreateDirectory(store.Gallery);
        File.WriteAllBytes(Path.Combine(store.Temporary, "a.png"), [1]);
        File.WriteAllBytes(Path.Combine(store.Gallery, "b.png"), [1]);
        store.WipeTemporary();
        Assert.False(Directory.Exists(store.Temporary));
        Assert.True(File.Exists(Path.Combine(store.Gallery, "b.png")));
        Directory.Delete(root, true);
    }
}

public class OptionTests
{
    [Fact]
    public void Shapes_AreAboutOneMegapixelAndMatchTheirRatio()
    {
        foreach (var s in Graph.Shapes)
        {
            var mp = s.Width * s.Height / 1e6;
            Assert.InRange(mp, 0.9, 1.1);
            var parts = s.Ratio.Split(':').Select(double.Parse).ToArray();
            Assert.InRange((double)s.Width / s.Height / (parts[0] / parts[1]), 0.93, 1.07);
        }
    }

    [Fact]
    public void WithStyle_AppendsOnlyWhenChosen()
    {
        Assert.Equal("a fox.", Prompting.WithStyle("a fox.", "Otomatik"));
        Assert.StartsWith("a fox, oil painting", Prompting.WithStyle("a fox.", "Yağlı boya"));
        Assert.Equal("a fox", Prompting.WithStyle("a fox", "bilinmeyen"));
    }

    [Theory]
    [InlineData("YES", null)]
    [InlineData("Yes, it does.", null)]
    [InlineData("NO, the fox has no scarf.", "the fox has no scarf.")]
    [InlineData("NO", "")]
    public void Missing_ReadsTheCheck(string reply, string? missing) => Assert.Equal(missing, Prompting.Missing(reply));

    [Fact]
    public void Upscale_IsPlainRealEsrganTwoX()
    {
        var g = Graph.BuildUpscale("lumen/a.png");
        Assert.Equal("ImageUpscaleWithModel", (string?)g["21"]!["class_type"]);
        Assert.Equal(0.5, (double)g["22"]!["inputs"]!["scale_by"]!);
        Assert.Null(g["40"]);
    }

    [Fact]
    public void EditRefs_BecomeExtraImages()
    {
        var g = Graph.BuildEdit("put her there", "lumen/a.png", 1, 1, ["lumen/b.png", "lumen/c.png"]);
        Assert.NotNull(g["45"]!["inputs"]!["images.image_2"]);
        Assert.NotNull(g["45"]!["inputs"]!["images.image_3"]);
        Assert.Null(g["45"]!["inputs"]!["images.image_4"]);
        Assert.StartsWith("Edit image 1. Image 2 is a reference. Image 3 is a reference.", Prompting.WithRefs("x", 2));
        Assert.Equal("x", Prompting.WithRefs("x", 0));
    }

    [Fact]
    public void Understood_IsForgottenWithItsChat()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lumen-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var c = new PromptCache(dir);
            c.Put("first", "Kırmızı  Tilki", "a red fox", "s1");
            c.Put("first", "kedi", "a cat", "s2");
            var again = new PromptCache(dir);
            Assert.True(again.TryGet("first", "kırmızı tilki", out var e) && e == "a red fox");
            again.Forget("s1");
            var third = new PromptCache(dir);
            Assert.False(third.TryGet("first", "kırmızı tilki", out _));
            Assert.True(third.TryGet("first", "kedi", out _));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void PreviewFrames_AreUnwrapped()
    {
        byte[] img = [0xFF, 0xD8, 1, 2];
        Assert.Equal(img, ComfyClient.PreviewImage([0, 0, 0, 1, 0, 0, 0, 1, .. img]));
        byte[] meta = [(byte)'{', (byte)'}'];
        Assert.Equal(img, ComfyClient.PreviewImage([0, 0, 0, 4, 0, 0, 0, 2, .. meta, .. img]));
        Assert.Null(ComfyClient.PreviewImage([0, 0, 0, 9, 0, 0, 0, 0, 1]));
    }

    [Fact]
    public void Cutout_KeepsTheSubjectOpaque()
    {
        var g = Graph.BuildCutout("lumen/a.png");
        Assert.Equal("RemoveBackground", (string?)g["71"]!["class_type"]);
        Assert.Equal("InvertMask", (string?)g["72"]!["class_type"]);
        Assert.Equal("72", (string?)g["73"]!["inputs"]!["alpha"]![0]);
    }

    [Fact]
    public void Keep_MatchesTheKindOfEdit()
    {
        Assert.Contains("pose, framing, lighting", Prompting.Keep(false));
        Assert.DoesNotContain("pose, framing, lighting", Prompting.Keep(true));
        Assert.Contains("relight", Prompting.Keep(true));
        Assert.True(Prompting.IsScene("SCENE")); Assert.False(Prompting.IsScene("LOCAL"));
    }

    [Fact]
    public void SceneEdit_DropsTheOldPose()
    {
        var t = Prompting.SceneEdit("he looks through a telescope at night.", "Taking a mirror selfie");
        Assert.Contains("no longer taking a mirror selfie", t);
        Assert.DoesNotContain("no longer", Prompting.SceneEdit("x", ""));
    }

    [Fact]
    public void PutInto_UsesTheSceneAsImageOne()
    {
        Assert.StartsWith("Edit image 1. Image 2 is a reference.", Prompting.PutInto("at night"));
        Assert.True(Prompting.IsInto("INTO")); Assert.False(Prompting.IsInto("EDIT")); Assert.False(Prompting.IsInto("INTO or EDIT"));
    }

    [Fact]
    public void TexturePass_IsALightRedrawOfTheEditedPicture()
    {
        var g = Graph.BuildTexture("lumen/a.png", Prompting.Texture("A man in a blue shirt."), 1, 0.35);
        Assert.Equal(0.35, (double)g["8"]!["inputs"]!["denoise"]!);
        Assert.Equal("VAEEncode", (string?)g["23"]!["class_type"]);
        Assert.Contains("visible pores", Prompting.Texture("x"));
    }
}

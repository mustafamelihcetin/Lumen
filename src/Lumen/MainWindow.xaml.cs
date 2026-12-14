using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Lumen.Core;

using static Lumen.Pictures;

namespace Lumen;

public partial class MainWindow : Window
{
    public static readonly RoutedUICommand ToggleSidebar = new("Kenar çubuğu", nameof(ToggleSidebar), typeof(MainWindow));

    static readonly string[] Suggestions =
    [
        "Gece kamp ateşi başında gitar çalan tilki kulaklı anime kız, samanyolu gökyüzü",
        "Yağmurlu İstanbul sokağı, neon tabelalar, sinematik ışık",
        "Sisli dağ gölü üzerinde gün doğumu, fotoğraf gerçekliğinde",
        "Minimal izometrik oda, pastel renkler, 3D render",
    ];
    static readonly int[] Counts = [1, 2, 4];
    static readonly string[] PhotoTypes = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".heic"];
    const double SidebarWidth = 272;

    readonly ComfyClient client = new();
    readonly Engine engine = new();
    readonly SessionStore store = new(SessionStore.DefaultRoot);
    readonly Prefs prefs;
    readonly ObservableCollection<Message> messages = [];
    readonly ObservableCollection<SessionItem> sessions = [];
    readonly CollectionViewSource sessionView;
    readonly CancellationTokenSource life = new();
    readonly DispatcherTimer idle = new() { Interval = TimeSpan.FromMinutes(30) };
    bool warm;
    readonly Dictionary<string, string> firstCache = new(), editCache = new();
    PromptCache? understood;
    PromptCache Understood => understood ??= new PromptCache(store.Root);

    bool Recall(string kind, string text, out string english)
    {
        if (temporary || current is null) return (kind == "first" ? firstCache : editCache).TryGetValue(text, out english!);
        return Understood.TryGet(kind, text, out english);
    }

    void Remember(string kind, string text, string english)
    {
        if (temporary || current is null) (kind == "first" ? firstCache : editCache)[text] = english;
        else Understood.Put(kind, text, english, current.Id);
    }
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(2.8) };

    CancellationTokenSource? run, setup;
    bool queued;
    List<ModelFile> setupFiles = [];
    bool setupForEdit;
    Session? current;
    SessionItem? pendingDelete;
    Photo? photo;
    bool photoOwned;
    string? mask;
    readonly List<string> refs = [];
    bool pendingUpscale, pendingCutout;
    Shape shape = Graph.Shapes[0];
    int count = 1;
    string style = "Otomatik";
    readonly List<Action> chipRefreshers = [];
    bool temporary, hd = true, ready, compact, narrow, sidebarOpen = true, stick = true, quiet;

    public MainWindow()
    {
        InitializeComponent();
        // Open at a size that suits the screen: 1180×820 on a laptop, roomier on 2K and larger.
        var work = SystemParameters.WorkArea;
        Width = Math.Min(work.Width, Math.Max(1180, Math.Round(work.Width * 0.62)));
        Height = Math.Min(work.Height, Math.Max(820, Math.Round(work.Height * 0.8)));
        prefs = Prefs.Load(store.Root);
        shape = Graph.Shapes.FirstOrDefault(s => s.Label == prefs.Shape) ?? Graph.Shapes[0];
        count = Counts.Contains(prefs.Count) ? prefs.Count : 1;
        style = Prompting.Styles.Any(x => x.Label == prefs.Style) ? prefs.Style : "Otomatik";
        hd = prefs.Hd;
        sidebarOpen = prefs.SidebarOpen;

        Feed.ItemsSource = messages;
        messages.CollectionChanged += (_, _) => Welcome.Visibility = messages.Count == 0 && SetupPanel.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

        sessionView = (CollectionViewSource)FindResource("SessionView");
        sessionView.Source = sessions;
        sessionView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SessionItem.Group)));
        sessionView.Filter += (_, e) => e.Accepted = Search.Text.Length == 0 ||
            ((SessionItem)e.Item).Title.Contains(Search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);

        BuildPickers();
        HdToggle.IsChecked = hd;
        foreach (var s in Suggestions)
        {
            var chip = new Button { Style = (Style)FindResource("Chip"), Content = new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center } };
            Label(chip, s);
            chip.Click += (_, _) => { Input.Text = s; Input.CaretIndex = s.Length; Input.Focus(); };
            Chips.Children.Add(chip);
        }

        CommandManager.AddPreviewExecutedHandler(Input, OnPreviewPaste);
        idle.Tick += async (_, _) => { idle.Stop(); if (run is null) { await client.FreeAsync(); warm = false; } };
        toastTimer.Tick += (_, _) => { toastTimer.Stop(); Fade(Toast, 0); };
        PreviewKeyDown += OnWindowKey;

        store.WipeTemporary(); // left over if Lumen was closed abruptly during a temporary chat
        LoadSessions();
        Loaded += async (_, _) =>
        {
            ApplyLayout(force: true);
            Input.Focus();
            await StartEngineAsync();
        };
    }

    static void Label(DependencyObject d, string name) => System.Windows.Automation.AutomationProperties.SetName(d, name);

    // ───────────── Pickers ─────────────

    sealed record Option(string Label, string? Detail, UIElement? Preview, Func<bool> IsOn, Action Pick);

    void BuildPickers()
    {
        ShapePanel.Children.Add(MakeChip("Boyut", "\uE740",
            () => compact ? shape.Ratio : $"{shape.Label} · {shape.Ratio}",
            () => Graph.Shapes.Select(s => new Option(s.Label, $"{s.Ratio} · {s.Width}×{s.Height}", RatioPreview(s), () => shape == s, () => shape = s))));
        StylePanel.Children.Add(MakeChip("Stil", "\uE790",
            () => compact ? style : $"Stil: {style}",
            () => Prompting.Styles.Select(x => new Option(x.Label, x.Label == "Otomatik" ? "Tarife göre karar verilir" : null, null, () => style == x.Label, () => style = x.Label))));
        CountPanel.Children.Add(MakeChip("Adet", "\uE91B",
            () => compact ? $"×{count}" : $"{count} görsel",
            () => Counts.Select(n => new Option(n == 1 ? "1 görsel" : $"{n} görsel", n == 1 ? "En hızlısı" : $"Aynı tariften {n} farklı sonuç", null, () => count == n, () => count = n))));
    }

    /// <summary>An option chip: shows the current value, opens a small menu of choices above it.</summary>
    Button MakeChip(string name, string glyph, Func<string> text, Func<IEnumerable<Option>> options)
    {
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) };
        var chip = new Button
        {
            Style = (Style)FindResource("OptionChip"),
            ToolTip = name,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 13, Text = glyph },
                    label,
                    new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 9, Text = "\uE70D", Foreground = (Brush)FindResource("TextFillColorSecondaryBrush") },
                },
            },
        };
        void Refresh() { label.Text = text(); Label(chip, $"{name}: {label.Text}"); }
        chipRefreshers.Add(Refresh);
        Refresh();

        var list = new StackPanel();
        var card = new Border
        {
            Background = (Brush)FindResource("SolidBackgroundFillColorBaseBrush"),
            BorderBrush = (Brush)FindResource("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = (CornerRadius)FindResource("RadiusMedium"),
            Padding = new Thickness(6),
            MinWidth = 240,
            Margin = new Thickness(12),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black },
            Child = list,
        };
        var popup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = chip, Placement = System.Windows.Controls.Primitives.PlacementMode.Top, VerticalOffset = 4, HorizontalOffset = -12,
            StaysOpen = false, AllowsTransparency = true, PopupAnimation = System.Windows.Controls.Primitives.PopupAnimation.Fade, Child = card,
        };
        popup.KeyDown += (_, e) => { if (e.Key == Key.Escape) { popup.IsOpen = false; chip.Focus(); } };

        chip.Click += (_, _) =>
        {
            list.Children.Clear();
            list.Children.Add(new TextBlock { Style = (Style)FindResource("Caption"), Text = name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 6, 10, 6) });
            foreach (var o in options())
            {
                var on = o.IsOn();
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                if (o.Preview is not null) { row.Children.Add(o.Preview); }
                var texts = new StackPanel { Margin = new Thickness(o.Preview is null ? 2 : 12, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
                texts.Children.Add(new TextBlock { Text = o.Label, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal });
                if (o.Detail is not null) texts.Children.Add(new TextBlock { Style = (Style)FindResource("Caption"), Text = o.Detail });
                Grid.SetColumn(texts, 1);
                row.Children.Add(texts);
                var check = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 12, Text = "\uE73E", Foreground = (Brush)FindResource("BrandSolid"), Visibility = on ? Visibility.Visible : Visibility.Hidden };
                Grid.SetColumn(check, 2);
                row.Children.Add(check);
                var button = new Button { Style = (Style)FindResource("MenuRow"), Content = row };
                Label(button, o.Label + (on ? ", seçili" : ""));
                button.Click += (_, _) => { o.Pick(); Refresh(); popup.IsOpen = false; Input.Focus(); };
                list.Children.Add(button);
            }
            popup.IsOpen = true;
            (list.Children.OfType<Button>().FirstOrDefault(b => b.Content is Grid g && g.Children.OfType<TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text == "\uE73E")) ?? list.Children.OfType<Button>().First()).Focus();
        };
        return chip;
    }

    /// <summary>A small frame drawn in the shape's own proportions.</summary>
    UIElement RatioPreview(Shape s)
    {
        var k = 22.0 / Math.Max(s.Width, s.Height);
        return new Grid
        {
            Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border
                {
                    Width = s.Width * k, Height = s.Height * k, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1.5),
                    BorderBrush = (Brush)FindResource("TextFillColorSecondaryBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };
    }

    void OnHdChanged(object sender, RoutedEventArgs e) => hd = HdToggle.IsChecked == true;

    // ───────────── Engine ─────────────

    enum State { Starting, Ready, Busy, Failed }

    async Task StartEngineAsync()
    {
        SetStatus(State.Starting);
        try
        {
            if (!Engine.IsInstalled && !await client.IsUpAsync(life.Token))
            {
                ShowSetupInstall();
                SetStatus(State.Failed);
                return;
            }
            try { await engine.EnsureRunningAsync(client, life.Token); }
            catch (ComfyException) { await engine.RestartAsync(client, life.Token); }
            ready = true;
            SetStatus(State.Ready);
            var missing = await Models.MissingAsync(client, Models.Draw, life.Token);
            if (missing.Count > 0) ShowSetup(missing, forEdit: false);
            await ChooseWriterAsync();
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is ComfyException or Win32Exception or IOException)
        {
            SetStatus(State.Failed);
            var empty = new Request("", shape, 1, null, false);
            messages.Add(new Message(false, empty, isSystem: true) { IsError = true, Status = e is ComfyException ? e.Message : "Motor başlatılamadı. Lumen'i kapatıp yeniden aç. (Ayrıntı: " + e.Message + ")" });
        }
        UpdateComposer();
    }

    void SetStatus(State state)
    {
        (StatusText.Text, Dot.Fill) = state switch
        {
            State.Ready => ("Hazır", (Brush)FindResource("Success")),
            State.Busy => ("Çiziyor", (Brush)FindResource("Brand")),
            State.Failed => ("Motor açılamadı", (Brush)FindResource("Critical")),
            _ => ("Motor başlatılıyor…", (Brush)FindResource("Caution")),
        };
    }

    // ───────────── Composer ─────────────

    void UpdateComposer()
    {
        var busy = run is not null;
        Send.IsEnabled = busy || (ready && (!string.IsNullOrWhiteSpace(Input.Text) || photo is not null));
        SendGlyph.Text = busy ? "" : "";
        Send.ToolTip = busy ? "Durdur (Esc)" : "Gönder (Enter)";
        Label(Send, busy ? "Durdur" : "Gönder");
        Sessions.IsEnabled = !busy;
        Placeholder.Text = photo is null ? (HasContext() ? "Bir düzeltme yaz ya da yeni bir şey iste…" : "Bir görsel tarif et…") : "Bu fotoğrafta neyi değiştireyim?";
        CommandManager.InvalidateRequerySuggested();
    }

    void OnInputChanged(object sender, TextChangedEventArgs e)
    {
        Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateComposer();
    }

    void OnInputKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            var at = Input.CaretIndex;
            Input.Text = Input.Text.Insert(at, Environment.NewLine);
            Input.CaretIndex = at + Environment.NewLine.Length;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (run is null) _ = SendAsync();
            else if (!string.IsNullOrWhiteSpace(Input.Text) || photo is not null) { queued = true; ShowToast("Sırada: bu görsel bitince gönderilecek."); }
        }
    }

    void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (PaintLayer.Visibility == Visibility.Visible) { OnPaintCancel(this, e); e.Handled = true; }
        else if (Confirm.Visibility == Visibility.Visible) { CloseConfirm(); e.Handled = true; }
        else if (narrow && sidebarOpen) { SetSidebar(false); e.Handled = true; }
        else if (run is not null) { queued = false; run.Cancel(); e.Handled = true; }
    }

    void OnSendOrStop(object sender, RoutedEventArgs e)
    {
        if (run is not null) { queued = false; run.Cancel(); }
        else _ = SendAsync();
    }

    async Task SendAsync()
    {
        var prompt = Input.Text.Trim();
        if (!ready || run is not null || (prompt.Length == 0 && photo is null)) return;

        if (photo is not null)
        {
            var missing = await Models.MissingAsync(client, Models.Edit, life.Token);
            if (missing.Count > 0) { ShowSetup(missing, forEdit: true); return; }
        }
        // With a photo attached, the picture on screen may be where the photo's person should go.
        var follow = LastAnswer();
        var single = (pendingUpscale || pendingCutout) && photo is not null;
        var request = new Request(prompt, shape, single ? 1 : count, photo, hd, style, photo is null ? null : mask,
            photo is null || refs.Count == 0 ? null : [.. refs], Upscale: pendingUpscale && photo is not null, Cutout: pendingCutout && photo is not null);
        pendingUpscale = pendingCutout = false;
        Input.Clear();
        photo = null;
        photoOwned = false;
        mask = null;
        refs.Clear();
        ShowPhoto();
        stick = true;

        EnsureSession(prompt);
        messages.Add(new Message(true, request) { Compact = compact });
        SaveCurrent();
        await DrawAsync(request, follow);
    }

    bool HasContext() => LastAnswer() is not null;

    /// <summary>The newest answer with pictures: what a follow-up such as "make it night" refers to.</summary>
    Message? LastAnswer() => messages.LastOrDefault(m => m.IsAnswer && !m.IsSystem && m.HasImages);

    async Task DrawAsync(Request request, Message? follow, int attempt = 0)
    {
        var answer = new Message(false, request) { IsBusy = true, Status = warm ? "Hazırlanıyor…" : "Modeller yükleniyor; ilk görsel 1 dakikayı bulabilir…", Compact = compact };
        messages.Add(answer);
        run = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        UpdateComposer();
        SetStatus(State.Busy);
        idle.Stop();
        var clock = Stopwatch.StartNew();
        NativeFocus.KeepAwake(true);
        if (await Task.Run(OtherGpuLoad) > 60) ShowToast("Ekran kartı başka bir programla meşgul; çizim biraz uzun sürebilir.");
        string? uploaded = null;
        var refNames = new List<string>();
        var restart = false;
        // Watchdog: if nothing moves for 6 minutes the engine is stuck; stop, restart it and try once more.
        var beat = DateTime.UtcNow;
        var stalled = false;
        var finished = false;
        var guard = run;
        _ = Task.Run(async () =>
        {
            while (!finished)
            {
                await Task.Delay(15000).ConfigureAwait(false);
                if (DateTime.UtcNow - beat > TimeSpan.FromMinutes(6)) { stalled = true; try { guard.Cancel(); } catch (ObjectDisposedException) { } return; }
            }
        });
        try
        {
            if (!await client.IsUpAsync(run.Token))
            {
                answer.Status = "Motor yeniden başlatılıyor…";
                await engine.EnsureRunningAsync(client, run.Token);
            }
            if (request.Photo is { } p)
            {
                if (!File.Exists(p.Path)) throw new ComfyException("Fotoğraf artık yerinde değil; yeniden ekleyebilirsin.");
                answer.Status = "Fotoğraf hazırlanıyor…";
                uploaded = await client.UploadAsync(await File.ReadAllBytesAsync(p.Path, run.Token), run.Token);
                foreach (var refPath in request.Refs ?? [])
                    if (File.Exists(refPath)) refNames.Add(await client.UploadAsync(await File.ReadAllBytesAsync(refPath, run.Token), run.Token));
            }

            System.Text.Json.Nodes.JsonObject graph;
            Func<string, long, System.Text.Json.Nodes.JsonObject> make;
            string? learnAs = null;
            var editScene = true; // only a known local edit gets the automatic keep-the-rest
            var seed = Random.Shared.NextInt64(1, 1L << 48);

            // Feedback on the last picture: like Nano Banana, edit that picture itself instead of
            // drawing a new one from words, so people, scene and light stay. A new subject starts fresh.
            if (uploaded is null && follow is not null)
            {
                answer.Status = "Önceki görsele göre düşünüyorum…";
                var previous = follow.English ?? follow.Prompt;
                var (isNew, rewritten) = await ReadFollowUpAsync(previous, request.Prompt, run.Token);
                if (!isNew && (await Models.MissingAsync(client, Models.Edit, run.Token)).Count == 0)
                {
                    answer.Status = "Önceki görseli düzenliyorum…";
                    uploaded = await client.UploadAsync(await File.ReadAllBytesAsync(follow.Images[0].Path, run.Token), run.Token);
                    answer.Source = follow.Images[0].Path;
                    (var instruction, editScene) = await WriteEditAsync(request.Prompt, uploaded, run.Token);
                    answer.English = instruction;
                    var image = uploaded;
                    make = (t, s) => Graph.BuildEdit(t, image, request.Count, s);
                }
                else
                {
                    answer.English = rewritten;
                    // Without the edit model, a change keeps the last seed so the scene drifts less; the prompt
                    // always carries the change, so the picture cannot come out the same.
                    if (!isNew && follow.Seed is { } kept) seed = kept;
                    make = (t, s) => Graph.Build(Prompting.WithStyle(t, request.Style), request.Shape, request.Count, s, request.Hd);
                }
            }
            else if (uploaded is not null && follow is not null && !request.Upscale && !request.Cutout && request.Prompt.Length > 0
                     && await PutsIntoAsync(follow, request.Prompt, run.Token))
            {
                // The scene on screen is what gets edited; the attached photo is the person to put in it.
                answer.Status = "Seni sahneye yerleştiriyorum…";
                var sceneName = await client.UploadAsync(await File.ReadAllBytesAsync(follow.Images[0].Path, run.Token), run.Token);
                refNames.Insert(0, uploaded);
                uploaded = sceneName;
                answer.Source = follow.Images[0].Path;
                string wish;
                try { wish = Prompting.Clean(await client.WriteAsync(Prompting.Edit(request.Prompt), run.Token)); }
                catch (ComfyException) { wish = ""; }
                answer.English = Prompting.PutInto(wish);
                editScene = false; // the scene stays; only the person changes
                var image = uploaded;
                var names = refNames.ToList();
                make = (t, s) => Graph.BuildEdit(t, image, request.Count, s, names);
            }
            else if (uploaded is not null && request.Cutout)
            {
                answer.Source = request.Photo?.Path;
                answer.English = "background removed";
                var image = uploaded;
                make = (_, _) => Graph.BuildCutout(image);
            }
            else if (uploaded is not null && request.Upscale)
            {
                answer.Source = request.Photo?.Path;
                answer.English = "2x upscale";
                var image = uploaded;
                make = (_, _) => Graph.BuildUpscale(image);
            }
            else if (uploaded is not null)
            {
                answer.Status = "İsteğini anlıyorum…";
                answer.Source = request.Photo?.Path;
                (var instruction, editScene) = await WriteEditAsync(request.Prompt, uploaded, run.Token);
                answer.English = instruction;
                learnAs = editScene ? "edit2S" : "edit2L";
                var image = uploaded;
                var names = refNames.ToList();
                make = (t, s) => Graph.BuildEdit(Prompting.WithRefs(t, names.Count), image, request.Count, s, names);
            }
            else
            {
                answer.Status = "Tarifini anlıyorum…";
                var english = await WriteFirstAsync(request.Prompt, run.Token);
                answer.English = english;
                learnAs = "first";
                make = (t, s) => Graph.Build(Prompting.WithStyle(t, request.Style), request.Shape, request.Count, s, request.Hd);
            }
            graph = make(answer.English!, seed);
            answer.Seed = seed;

            var refines = graph.ContainsKey(Graph.RefineNode);
            var drawClock = Stopwatch.StartNew();
            var progress = new Progress<double>(v =>
            {
                answer.Progress = v;
                beat = DateTime.UtcNow;
                Taskbar.ProgressState = System.Windows.Shell.TaskbarItemProgressState.Normal;
                Taskbar.ProgressValue = v;
                // Time left from this run's own pace; shown once there is enough to go on.
                var left = v is > 0.08 and < 0.99 ? drawClock.Elapsed.TotalSeconds * (1 - v) / v : 0;
                var eta = left >= 2 ? $" · ~{Math.Ceiling(left):0} sn" : "";
                answer.Status = (refines && v >= 0.6 ? $"Detaylandırılıyor · %{v * 100:0}" : $"Çiziliyor · %{v * 100:0}") + eta;
            });
            var softening = false;
            var preview = new Progress<byte[]>(async frame =>
            {
                if (softening) return; // a newer frame comes soon; never queue up work
                softening = true;
                try { answer.Preview = await Task.Run(() => Masking.Soften(frame)); }
                catch (Exception ex) when (ex is NotSupportedException or IOException or FileFormatException or ArgumentException) { }
                finally { softening = false; }
            });
            // A local edit keeps every untouched pixel of the original; any edit gets the original's grain back.
            var autoKeep = !editScene && !request.Upscale && !request.Cutout;
            // Edits come out smooth; a light Z-Image pass redraws real fine detail (pores, stubble, fabric) over them.
            var texturize = graph.ContainsKey("40") && client.CanSee;
            async Task<IReadOnlyList<byte[]>> Texture(IReadOnlyList<byte[]> ps)
            {
                if (!texturize) return ps;
                var outList = new List<byte[]>();
                foreach (var p in ps)
                {
                    string? name = null;
                    try
                    {
                        answer.Status = "Ten ve doku işleniyor…";
                        name = await client.UploadAsync(p, run.Token);
                        var description = Prompting.Clean(await client.WriteAsync(Prompting.Describe, run.Token, name));
                        var tex = await client.GenerateAsync(Graph.BuildTexture(name, Prompting.Texture(description), seed, 0.35), progress, run.Token);
                        outList.Add(tex.Count > 0 ? tex[0] : p);
                    }
                    catch (ComfyException) { outList.Add(p); }
                    finally { if (name is not null) Engine.Forget(name); }
                }
                return outList;
            }
            Task<IReadOnlyList<byte[]>> Limit(IReadOnlyList<byte[]> ps)
            {
                var src = request.Upscale || request.Cutout ? null : answer.Source; var m = request.Mask;
                return Task.Run(() => LimitTo(ps, src, m, autoKeep));
            }
            var pictures = await Limit(await Texture(await client.GenerateAsync(graph, progress, run.Token, preview)));

            // Control: the vision writer looks at the result. If it misses the request, say what is missing and draw once more.
            if (client.CanSee && !request.Upscale && !request.Cutout && request.Prompt.Length > 0 && pictures.Count > 0
                && await CheckAsync(pictures[0], answer.Source, request.Prompt, run.Token) is { } missing)
            {
                answer.Status = "Kontrol: isteğe tam uymadı, düzeltiyorum…";
                answer.Progress = 0;
                // The check answers with what the picture should show; it goes in front, where the model weighs it most.
                var fixedText = missing.Length > 0 ? missing.TrimEnd('.', ' ') + ". " + answer.English! : answer.English!;
                seed = Random.Shared.NextInt64(1, 1L << 48);
                answer.Preview = null;
                drawClock.Restart();
                var again = await Limit(await Texture(await client.GenerateAsync(make(fixedText, seed), progress, run.Token, preview)));
                if (again.Count > 0)
                {
                    pictures = again; answer.English = fixedText; answer.Seed = seed;
                    // Learn: next time these words go straight to the corrected wording.
                    if (learnAs is "first" && missing.Length > 0) Remember("first", request.Prompt, fixedText);
                    else if (learnAs is "edit2S" or "edit2L" && missing.Length > 0) Remember("edit2", request.Prompt, (learnAs == "edit2S" ? "S\n" : "L\n") + fixedText);
                }
            }

            answer.Status = "Kaydediliyor…";
            var when = DateTime.Now;
            for (var i = 0; i < pictures.Count; i++)
            {
                var path = Gallery.Save(temporary ? store.Temporary : store.Gallery, pictures[i], when, i);
                var bytes = pictures[i];
                var source = answer.Source;
                var (shown, before) = await Task.Run(() => (Decode(bytes, 2048), source is not null && File.Exists(source) ? DecodeFile(source, 2048) : null));
                answer.Images.Add(new Shot(path, shown, before));
            }
            answer.Status = $"{(pictures.Count == 1 ? "1 görsel" : $"{pictures.Count} görsel")} · {clock.Elapsed.TotalSeconds:0.0} sn";
        }
        catch (OperationCanceledException) when (!life.IsCancellationRequested && stalled)
        {
            restart = true;
        }
        catch (OperationCanceledException) when (!life.IsCancellationRequested)
        {
            answer.Status = "Durduruldu.";
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is ComfyException or HttpRequestException or System.Net.WebSockets.WebSocketException or IOException)
        {
            // Out of graphics memory: a fresh engine has all of it back, so recover instead of failing.
            if (e is ComfyException && !e.Message.Contains("memory", StringComparison.OrdinalIgnoreCase)) { answer.IsError = true; answer.Status = e.Message; }
            else restart = true;
        }
        finally
        {
            finished = true;
            NativeFocus.KeepAwake(false);
            answer.Preview = null;
            Taskbar.ProgressState = System.Windows.Shell.TaskbarItemProgressState.None;
            if (!IsActive && answer.HasImages) NativeFocus.Flash(this);
            if (uploaded is not null) Engine.Forget(uploaded);
            foreach (var n in refNames) Engine.Forget(n);
            if (!life.IsCancellationRequested)
            {
                answer.IsBusy = false;
                run?.Dispose();
                run = null;
                SetStatus(ready ? State.Ready : State.Failed);
                UpdateComposer();
                SaveCurrent();
                idle.Start();
                Input.Focus();
                if (restart && attempt == 0)
                {
                    messages.Remove(answer);
                    _ = RecoverAsync(request, follow);
                }
                else
                {
                    if (restart)
                    {
                        answer.IsError = true;
                        answer.Status = "Motor iki kez takıldı. Biraz sonra \"Yeniden çiz\" ile tekrar dene.";
                    }
                    else if (answer.HasImages) warm = true;
                    if (queued) { queued = false; _ = SendAsync(); }
                }
            }
        }
    }

    async Task<bool> PutsIntoAsync(Message follow, string text, CancellationToken ct)
    {
        try { return Prompting.IsInto(await client.WriteAsync(Prompting.Into(follow.English ?? follow.Prompt, text), ct)); }
        catch (ComfyException) { return false; }
    }

    /// <summary>The engine stalled or dropped: start it fresh and run the same request once more.</summary>
    async Task RecoverAsync(Request request, Message? follow)
    {
        SetStatus(State.Starting);
        try { await engine.RestartAsync(client, life.Token); }
        catch (Exception e) when (e is ComfyException or Win32Exception or IOException) { }
        warm = false;
        await DrawAsync(request, follow, attempt: 1);
    }

    /// <summary>Asks the vision writer whether the picture shows the request. Returns what is missing, or null when it passes or cannot be checked.</summary>
    async Task<string?> CheckAsync(byte[] png, string? source, string request, CancellationToken ct)
    {
        string? name = null;
        try
        {
            var pair = source is not null && File.Exists(source) ? await Task.Run(() => SideBySide(source, png)) : null;
            name = await client.UploadAsync(pair ?? png, ct);
            return Prompting.Missing(await client.WriteAsync(pair is null ? Prompting.Check(request) : Prompting.CheckEdit(request), ct, name));
        }
        catch (ComfyException) { return null; }
        finally { if (name is not null) Engine.Forget(name); }
    }

    /// <summary>Writes the English prompt for a fresh picture; the user's own words if the model fails.</summary>
    async Task<string> WriteFirstAsync(string text, CancellationToken ct)
    {
        try
        {
            if (Recall("first", text, out var known)) return known;
            var first = Prompting.Clean(await client.WriteAsync(Prompting.First(text), ct));
            if (first.Length > 0) Remember("first", text, first);
            return first.Length > 0 ? first : text;
        }
        catch (ComfyException) { return text; }
    }

    /// <summary>
    /// A follow-up in three simple steps, each one the small model does reliably: decide (one word), translate
    /// (one phrase), and put together in code. A new subject gets a fresh prompt; a change is added to the scene.
    /// </summary>
    async Task<(bool IsNew, string Prompt)> ReadFollowUpAsync(string previous, string text, CancellationToken ct)
    {
        bool isNew;
        try
        {
            isNew = Prompting.IsNew(await client.WriteAsync(Prompting.Decide(previous, text), ct))
                && Prompting.IsYes(await client.WriteAsync(Prompting.NamesSubject(text), ct));
        }
        catch (ComfyException) { isNew = false; }
        if (isNew) return (true, await WriteFirstAsync(text, ct));

        string change;
        try { change = Prompting.Clean(await client.WriteAsync(Prompting.Change(text), ct)); }
        catch (ComfyException) { change = ""; }
        return (false, Prompting.Combine(previous, change.Length > 0 ? change : text));
    }

    /// <summary>The edit instruction and its kind: a scene edit may move and relight the person, a local edit keeps everything else.</summary>
    async Task<(string Text, bool Scene)> WriteEditAsync(string text, string image, CancellationToken ct)
    {
        if (text.Length == 0)
            return ("Restore and enhance this photo: crisp natural detail, accurate colors, clean noise-free result." + Prompting.Keep(false), false);
        if (Recall("edit2", text, out var known) && known.Length > 2) return (known[2..], known[0] == 'S');
        bool scene;
        try { scene = Prompting.IsScene(await client.WriteAsync(Prompting.Scope(text), ct)); }
        catch (ComfyException) { scene = false; }
        string change;
        try { change = Prompting.Clean(await client.WriteAsync(Prompting.Edit(text), ct)); }
        catch (ComfyException) { change = ""; }
        change = change.Length > 0 ? change : text;
        if (scene && client.CanSee)
        {
            // Name the old pose so the model leaves it behind instead of pasting the person in as they were.
            string pose;
            try { pose = Prompting.Clean(await client.WriteAsync(Prompting.Pose, ct, image)); }
            catch (ComfyException) { pose = ""; }
            change = Prompting.SceneEdit(change, pose.Split(' ').Length <= 16 ? pose : "");
        }
        var instruction = change.TrimEnd('.', ' ') + "." + Prompting.Keep(scene);
        if (change.Length > 0) Remember("edit2", text, (scene ? "S\n" : "L\n") + instruction);
        return (instruction, scene);
    }

    // ───────────── Answer actions ─────────────

    void OnRepeat(object sender, RoutedEventArgs e)
    {
        if (run is not null || !ready || ((FrameworkElement)sender).Tag is not Message m) return;
        stick = true;
        _ = DrawAsync(m.Request, null);
    }

    void OnEditPrompt(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not Message m) return;
        Input.Text = m.Prompt;
        Input.CaretIndex = Input.Text.Length;
        if (m.Photo is not null) { DropPendingPhoto(); photo = m.Photo; photoOwned = false; ShowPhoto(); }
        Input.Focus();
    }

    void OnOpenImage(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is Shot s && File.Exists(s.Path))
            Process.Start(new ProcessStartInfo(s.Path) { UseShellExecute = true })?.Dispose();
    }

    async void OnCopyImage(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not Shot s) return;
        var path = s.Path;
        if (await Task.Run(() => DecodeFile(path, 0)) is not { } full) return;
        // Another program may hold the clipboard for a moment: try a few times, without freezing the window.
        for (var i = 0; i < 15; i++)
        {
            try { Clipboard.SetImage(full); ShowToast("Görsel panoya kopyalandı."); return; }
            catch (System.Runtime.InteropServices.COMException) { await Task.Delay(150); }
        }
        ShowToast("Pano şu an meşgul; birazdan tekrar dene.");
    }

    void OnSaveImage(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not Shot s || !File.Exists(s.Path)) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Görseli kaydet",
            FileName = "Lumen " + Path.GetFileNameWithoutExtension(s.Path),
            DefaultExt = ".png",
            Filter = "PNG görseli|*.png",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dlg.ShowDialog(this) != true) return;
        try { File.Copy(s.Path, dlg.FileName, overwrite: true); ShowToast("Kaydedildi."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowToast("Kaydedilemedi: " + ex.Message); }
    }

    async void OnUpscaleImage(object sender, RoutedEventArgs e)
    {
        if (run is not null || !ready || ((FrameworkElement)sender).Tag is not Shot s) return;
        await AttachFile(s.Path);
        if (photo is null) return;
        pendingUpscale = true;
        Input.Text = "2× büyüt";
        _ = SendAsync();
    }

    void OnEditImage(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is Shot s) _ = AttachFile(s.Path);
    }

    // ───────────── Photos ─────────────

    void OnAttach(object sender, ExecutedRoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Fotoğraf seç",
            Filter = "Görseller|" + string.Join(';', PhotoTypes.Select(t => "*" + t)),
        };
        if (dlg.ShowDialog(this) == true) _ = AttachFile(dlg.FileName);
    }

    async Task AttachFile(string path)
    {
        try
        {
            if (new FileInfo(path).Length > 50L * 1024 * 1024) { ShowToast("Bu fotoğraf çok büyük (en fazla 50 MB). Daha küçük bir kopyasını dene."); return; }
            var bytes = await Task.Run(() =>
            {
                using var fs = File.OpenRead(path);
                return Prepare(BitmapFrame.Create(fs, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad));
            });
            await Keep(bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException)
        {
            ShowToast("Bu dosya açılamadı. PNG, JPG ya da WEBP dene.");
        }
    }

    async Task AttachBitmap(BitmapSource source)
    {
        if (source.CanFreeze && !source.IsFrozen) source.Freeze();
        await Keep(await Task.Run(() => Prepare(source)));
    }

    async Task Keep(byte[] bytes)
    {
        var folder = temporary ? store.Temporary : store.Photos;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24] + ".png");
        await File.WriteAllBytesAsync(path, bytes);
        var thumb = await Task.Run(() => Decode(bytes, 256));

        DropPendingPhoto();
        photo = new Photo(path, thumb);
        photoOwned = true;
        ShowPhoto();
        Input.Focus();
    }

    void ShowPhoto()
    {
        if (photo is null)
        {
            AttachRow.Visibility = Visibility.Collapsed;
            AttachThumb.Background = null;
        }
        else
        {
            AttachThumb.Background = new ImageBrush(photo.Thumb) { Stretch = Stretch.UniformToFill };
            AttachRow.Visibility = Visibility.Visible;
            AttachExtras.Text = string.Join(" · ", new[] { mask is null ? null : "seçili bölge", refs.Count == 0 ? null : $"{refs.Count} referans" }.Where(x => x is not null));
        }
        var editing = photo is not null;
        ShapePanel.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        StylePanel.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        HdToggle.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        UpdateComposer();
    }

    /// <summary>Forgets a photo that was attached but never sent, and its copy if Lumen made one.</summary>
    void DropPendingPhoto()
    {
        if (photo is not null && photoOwned)
            try { File.Delete(photo.Path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        foreach (var f in refs.Append(mask))
            if (f is not null) try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        photo = null;
        photoOwned = false;
        mask = null;
        refs.Clear();
    }

    // ───────────── Quick actions, region, references ─────────────

    void OnQuick(object sender, RoutedEventArgs e)
    {
        if (photo is null || run is not null || ((FrameworkElement)sender).Tag is not string tag) return;
        if (tag == "upscale") { pendingUpscale = true; Input.Text = "2× büyüt"; }
        else if (tag == "cutout") { pendingCutout = true; Input.Text = "Arka planı kaldır"; }
        else Input.Text = tag;
        _ = SendAsync();
    }

    void OnPaintRegion(object sender, RoutedEventArgs e)
    {
        if (photo is null || DecodeFile(photo.Path, 0) is not { } full) return;
        PaintImage.Source = full;
        PaintArea.Width = full.PixelWidth;
        PaintArea.Height = full.PixelHeight;
        PaintInk.Strokes.Clear();
        OnBrushSize(BrushSize, new RoutedPropertyChangedEventArgs<double>(0, BrushSize.Value));
        PaintLayer.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => PaintDone.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    void OnBrushSize(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PaintInk is null) return;
        var size = Math.Max(PaintArea.Width is > 0 and var w ? w : 1024, PaintArea.Height is > 0 and var h ? h : 1024) * BrushSize.Value / 100;
        PaintInk.DefaultDrawingAttributes = new System.Windows.Ink.DrawingAttributes
        {
            Color = Color.FromArgb(150, 0xE0, 0xB4, 0x6E), Width = size, Height = size, FitToCurve = true, IgnorePressure = true,
        };
    }

    void OnPaintClear(object sender, RoutedEventArgs e) => PaintInk.Strokes.Clear();

    void OnPaintCancel(object sender, RoutedEventArgs e) { PaintLayer.Visibility = Visibility.Collapsed; Input.Focus(); }

    void OnPaintDone(object sender, RoutedEventArgs e)
    {
        PaintLayer.Visibility = Visibility.Collapsed;
        if (photo is null) return;
        if (mask is not null) { try { File.Delete(mask); } catch (IOException) { } mask = null; }
        if (PaintInk.Strokes.Count > 0)
        {
            var folder = temporary ? store.Temporary : store.Photos;
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"{DateTime.Now:yyyyMMdd-HHmmss}-mask-{Guid.NewGuid():N}"[..29] + ".png");
            Masking.SaveMask(PaintInk.Strokes, PaintArea.Width, PaintArea.Height, (int)PaintArea.Width, (int)PaintArea.Height, path);
            mask = path;
        }
        ShowPhoto();
        Input.Focus();
    }

    void OnAddRef(object sender, RoutedEventArgs e)
    {
        if (photo is null) return;
        if (refs.Count >= Graph.MaxRefs) { ShowToast($"En fazla {Graph.MaxRefs} referans eklenebilir."); return; }
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Referans fotoğraf seç",
            Filter = "Görseller|" + string.Join(';', PhotoTypes.Select(t => "*" + t)),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            using var fs = File.OpenRead(dlg.FileName);
            var frame = BitmapFrame.Create(fs, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            BitmapSource img = new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0);
            var longest = Math.Max(img.PixelWidth, img.PixelHeight);
            if (longest > 2048) img = new TransformedBitmap(img, new ScaleTransform(2048.0 / longest, 2048.0 / longest));
            var folder = temporary ? store.Temporary : store.Photos;
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"{DateTime.Now:yyyyMMdd-HHmmss}-ref-{Guid.NewGuid():N}"[..28] + ".png");
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            using (var outFs = File.Create(path)) enc.Save(outFs);
            refs.Add(path);
            ShowPhoto();
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException)
        {
            ShowToast("Bu dosya açılamadı.");
        }
    }

    void OnRemovePhoto(object sender, RoutedEventArgs e)
    {
        DropPendingPhoto();
        ShowPhoto();
        Input.Focus();
    }

    void OnPreviewPaste(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste) return;
        try { PastePhoto(e); }
        catch (System.Runtime.InteropServices.COMException) { ShowToast("Pano şu an meşgul; birazdan tekrar dene."); e.Handled = true; }
    }

    void PastePhoto(ExecutedRoutedEventArgs e)
    {
        if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } img)
        {
            _ = AttachBitmap(img);
            e.Handled = true;
        }
        else if (Clipboard.ContainsFileDropList() && FirstPhoto(Clipboard.GetFileDropList().Cast<string>()) is { } file)
        {
            _ = AttachFile(file);
            e.Handled = true;
        }
    }

    static string? FirstPhoto(IEnumerable<string> files) =>
        files.FirstOrDefault(f => PhotoTypes.Contains(Path.GetExtension(f).ToLowerInvariant()));

    void OnDragOver(object sender, DragEventArgs e)
    {
        var ok = e.Data.GetDataPresent(DataFormats.FileDrop) && FirstPhoto((string[])e.Data.GetData(DataFormats.FileDrop)) is not null;
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DropZone.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    void OnDragLeave(object sender, DragEventArgs e)
    {
        var p = e.GetPosition(this);
        if (p.X <= 0 || p.Y <= 0 || p.X >= ActualWidth || p.Y >= ActualHeight) DropZone.Visibility = Visibility.Collapsed;
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        DropZone.Visibility = Visibility.Collapsed;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && FirstPhoto((string[])e.Data.GetData(DataFormats.FileDrop)) is { } file)
            _ = AttachFile(file);
        e.Handled = true;
    }

    // ───────────── Sessions ─────────────

    void LoadSessions()
    {
        sessions.Clear();
        foreach (var s in store.List()) sessions.Add(new SessionItem(s));
        NoSessions.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void EnsureSession(string prompt)
    {
        if (current is not null || temporary) return;
        current = new Session { Title = SessionStore.TitleOf(prompt) };
        var item = new SessionItem(current);
        sessions.Insert(0, item);
        NoSessions.Visibility = Visibility.Collapsed;
        Select(item);
    }

    void Select(SessionItem? item)
    {
        quiet = true;
        Sessions.SelectedItem = item;
        quiet = false;
    }

    void SaveCurrent()
    {
        if (current is null || temporary) return;
        current.Entries = [.. messages.Where(m => !m.IsSystem).Select(ToEntry)];
        current.Updated = DateTime.Now;
        try { store.Save(current); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowToast("Sohbet kaydedilemedi."); return; }

        var item = sessions.FirstOrDefault(i => i.Session == current);
        if (item is null) return;
        if (sessions.IndexOf(item) != 0) sessions.Move(sessions.IndexOf(item), 0);
        item.Refresh();
        sessionView.View?.Refresh();
        Select(item);
    }

    static Entry ToEntry(Message m) => new()
    {
        IsUser = m.IsUser,
        Prompt = m.Prompt,
        Shape = m.Shape.Label,
        Count = m.Request.Count,
        Hd = m.Request.Hd,
        Style = m.Request.Style,
        Photo = m.Photo?.Path,
        Images = [.. m.Images.Select(i => i.Path)],
        Status = m.IsBusy ? "Yarıda kaldı (Lumen ya da bilgisayar kapandı). \"Yeniden çiz\" ile kaldığın yerden devam et." : m.Status,
        IsError = m.IsError || m.IsBusy,
        English = m.English,
        Seed = m.Seed,
        Source = m.Source,
        Mask = m.Request.Mask,
        Refs = [.. m.Request.Refs ?? []],
        Upscale = m.Request.Upscale,
        Cutout = m.Request.Cutout,
    };

    async void OnSessionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (quiet || run is not null || Sessions.SelectedItem is not SessionItem item || item.Session == current) return;
        if (narrow) SetSidebar(false);
        await OpenAsync(item.Session);
    }

    async Task OpenAsync(Session s)
    {
        if (temporary) { quiet = true; TempToggle.IsChecked = false; quiet = false; EndTemporary(); }
        current = s;
        DropPendingPhoto();
        ShowPhoto();
        messages.Clear();
        stick = true;
        var loads = new List<Task>();
        // Thumbnails decode off the UI thread, so a long chat opens without a freeze.
        var thumbs = await Task.Run(() => s.Entries.Select(e => e.Photo is { } p ? DecodeFile(p, 256) : null).ToList());
        if (current != s) return; // another chat was opened meanwhile
        for (var k = 0; k < s.Entries.Count; k++)
        {
            var e = s.Entries[k];
            var shapeOf = Graph.Shapes.FirstOrDefault(x => x.Label == e.Shape) ?? Graph.Shapes[0];
            var photoOf = e.Photo is not null && thumbs[k] is { } thumb ? new Photo(e.Photo, thumb) : null;
            var m = new Message(e.IsUser, new Request(e.Prompt, shapeOf, Math.Clamp(e.Count, 1, Graph.MaxCount), photoOf, e.Hd, e.Style, e.Mask, e.Refs.Count == 0 ? null : e.Refs, e.Upscale, e.Cutout))
            {
                Status = e.Status, IsError = e.IsError, English = e.English, Seed = e.Seed, Source = e.Source, Compact = compact,
            };
            messages.Add(m);
            if (e.Images.Count > 0) loads.Add(LoadImagesAsync(m, e.Images));
        }
        UpdateComposer();
        await Task.WhenAll(loads);
        Input.Focus();
    }

    static async Task LoadImagesAsync(Message m, List<string> paths)
    {
        foreach (var path in paths)
        {
            var img = await Task.Run(() => File.Exists(path) ? DecodeFile(path, 2048) : null);
            var before = m.Source is { } src ? await Task.Run(() => File.Exists(src) ? DecodeFile(src, 2048) : null) : null;
            if (img is not null) m.Images.Add(new Shot(path, img, before));
        }
        if (m.Images.Count == 0 && !m.IsError) m.Status = "Bu sohbetin görselleri silinmiş.";
    }

    void OnCanChangeChat(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = run is null;

    void OnNewChat(object sender, ExecutedRoutedEventArgs e)
    {
        if (temporary) { TempToggle.IsChecked = false; return; } // leaving a temporary chat forgets it
        current = null;
        messages.Clear();
        Select(null);
        if (narrow) SetSidebar(false);
        UpdateComposer();
        Input.Focus();
    }

    void OnSearch(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        sessionView.View?.Refresh();
    }

    void OnDeleteSession(object sender, RoutedEventArgs e)
    {
        if (run is not null || ((FrameworkElement)sender).Tag is not SessionItem item) return;
        pendingDelete = item;
        var pictures = item.Session.Entries.Sum(x => x.Images.Count);
        ConfirmText.Text = pictures == 0
            ? $"“{item.Title}” kalıcı olarak silinecek."
            : $"“{item.Title}” ve içindeki {pictures} görsel kalıcı olarak silinecek. Bu geri alınamaz.";
        Confirm.Visibility = Visibility.Visible;
        ConfirmCancel.Focus();
    }

    void OnConfirmCancel(object sender, RoutedEventArgs e) => CloseConfirm();

    void CloseConfirm()
    {
        Confirm.Visibility = Visibility.Collapsed;
        pendingDelete = null;
        Input.Focus();
    }

    void OnConfirmDelete(object sender, RoutedEventArgs e)
    {
        if (pendingDelete is { } item)
        {
            store.Delete(item.Session);
            Understood.Forget(item.Session.Id);
            sessions.Remove(item);
            NoSessions.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (item.Session == current) { current = null; messages.Clear(); UpdateComposer(); }
            ShowToast("Sohbet silindi.");
        }
        CloseConfirm();
    }

    /// <summary>Reads prompts with the stronger 8B model when the edit pack is on this computer.</summary>
    async Task ChooseWriterAsync()
    {
        var encoders = await client.ListModelsAsync("text_encoders", life.Token);
        client.Writer = encoders.Contains(Graph.EditEncoder, StringComparer.OrdinalIgnoreCase)
            ? (Graph.EditEncoder, "qwen_image")
            : ("qwen_3_4b.safetensors", "lumina2");
    }

    // ───────────── Setup ─────────────

    void ShowSetupInstall()
    {
        setupFiles = [];
        SetupTitle.Text = "Önce ComfyUI gerekiyor";
        SetupText.Text = "Lumen görselleri bilgisayarındaki ComfyUI ile, tamamen yerel olarak üretir. Comfy Desktop'ı kurup bir kez açtıktan sonra Lumen'i yeniden başlat.";
        SetupList.Text = "";
        SetupGo.Content = "İndirme sayfasını aç";
        SetupCancel.Visibility = Visibility.Collapsed;
        SetupPanel.Visibility = Visibility.Visible;
        Welcome.Visibility = Visibility.Collapsed;
    }

    void ShowSetup(List<ModelFile> files, bool forEdit)
    {
        setupFiles = files;
        setupForEdit = forEdit;
        var total = files.Sum(f => f.Size);
        SetupTitle.Text = forEdit ? "Fotoğraf düzenlemeyi hazırlayalım" : "Lumen'i hazırlayalım";
        SetupText.Text = forEdit
            ? "Fotoğrafları kaliteli ve doğal biçimde düzenlemek için bir kez, yaklaşık " + Gb(total) + " indirmek gerekiyor. Sonrası tamamen çevrimdışı çalışır."
            : "Görsel üretmek için bir kez, yaklaşık " + Gb(total) + " indirmek gerekiyor. Sonrası tamamen çevrimdışı çalışır.";
        SetupList.Text = string.Join("\n", files.Select(f => $"{f.File} · {f.Gb}"));
        SetupGo.Content = "İndir ve hazırla";
        SetupGo.IsEnabled = true;
        SetupCancel.Content = forEdit ? "Şimdi değil" : "Vazgeç";
        SetupCancel.Visibility = Visibility.Visible;
        SetupProgressArea.Visibility = Visibility.Collapsed;
        SetupPanel.Visibility = Visibility.Visible;
        Welcome.Visibility = Visibility.Collapsed;
        SetupGo.Focus();
    }

    static string Gb(long bytes) => $"{bytes / 1e9:0.0} GB";

    async void OnSetupGo(object sender, RoutedEventArgs e)
    {
        if (setupFiles.Count == 0)
        {
            Process.Start(new ProcessStartInfo(Engine.DownloadPage) { UseShellExecute = true })?.Dispose();
            return;
        }
        if (setup is not null) return;
        setup = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        SetupGo.IsEnabled = false;
        SetupCancel.Content = "Durdur";
        SetupProgressArea.Visibility = Visibility.Visible;
        var total = setupFiles.Sum(f => f.Size);
        var clock = Stopwatch.StartNew();
        long first = -1;
        var progress = new Progress<long>(done =>
        {
            if (first < 0) first = done;
            SetupProgress.Value = (double)done / total;
            var rate = (done - first) / Math.Max(1, clock.Elapsed.TotalSeconds);
            var left = rate > 0 ? TimeSpan.FromSeconds((total - done) / rate) : TimeSpan.Zero;
            SetupProgressText.Text = $"{Gb(done)} / {Gb(total)}" + (rate > 0 ? $" · {rate / 1e6:0.0} MB/sn · {Remaining(left)} kaldı" : "");
        });
        try
        {
            await new ModelDownloader(Engine.ModelsRoot).DownloadAsync(setupFiles, progress, setup.Token);
            SetupPanel.Visibility = Visibility.Collapsed;
            Welcome.Visibility = messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            await ChooseWriterAsync();
            ShowToast(setupForEdit ? "Fotoğraf düzenleme hazır. Göndermeyi yeniden dene." : "Lumen hazır.");
        }
        catch (OperationCanceledException)
        {
            SetupProgressText.Text = "Durduruldu. Kaldığın yerden devam edebilirsin.";
        }
        catch (Exception ex) when (ex is ComfyException or HttpRequestException or IOException)
        {
            SetupProgressText.Text = ex is ComfyException ? ex.Message : "İndirme kesildi. Yeniden deneyebilirsin; kaldığı yerden devam eder.";
        }
        finally
        {
            setup?.Dispose();
            setup = null;
            SetupGo.IsEnabled = true;
            SetupGo.Content = "Devam et";
            SetupCancel.Content = setupForEdit ? "Şimdi değil" : "Vazgeç";
        }
    }

    static string Remaining(TimeSpan t) => t.TotalHours >= 1 ? $"~{(int)t.TotalHours} sa {t.Minutes} dk" : $"~{Math.Max(1, (int)Math.Ceiling(t.TotalMinutes))} dk";

    void OnSetupCancel(object sender, RoutedEventArgs e)
    {
        if (setup is not null) { setup.Cancel(); return; }
        SetupPanel.Visibility = Visibility.Collapsed;
        Welcome.Visibility = messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Input.Focus();
    }

    // ───────────── Temporary chat ─────────────

    void OnTemporaryChanged(object sender, RoutedEventArgs e)
    {
        if (quiet) return;
        if (run is not null) { quiet = true; TempToggle.IsChecked = temporary; quiet = false; return; }
        if (TempToggle.IsChecked == true)
        {
            current = null;
            messages.Clear();
            DropPendingPhoto();
            ShowPhoto();
            Select(null);
            temporary = true;
            ShowToast("Geçici sohbet: kaydedilmez, kapattığında görselleriyle birlikte silinir.");
        }
        else
        {
            EndTemporary();
            messages.Clear();
            ShowToast("Geçici sohbet silindi.");
        }
        UpdateWelcome();
        UpdateComposer();
        Input.Focus();
    }

    /// <summary>Forgets everything of a temporary chat: its messages and every file it made.</summary>
    void EndTemporary()
    {
        if (!temporary) return;
        temporary = false;
        photo = null;
        photoOwned = false;
        ShowPhoto();
        store.WipeTemporary();
        UpdateWelcome();
    }

    void UpdateWelcome()
    {
        WelcomeTitle.Text = temporary ? "Geçici sohbet" : "Ne çizelim?";
        WelcomeText.Text = temporary
            ? "Bu sohbet kaydedilmez. Kapattığında görselleriyle birlikte silinir."
            : "Aklındakini anlat ya da bir fotoğraf ekle; Lumen saniyeler içinde çizsin.";
    }

    // ───────────── Layout ─────────────

    void OnToggleSidebar(object sender, ExecutedRoutedEventArgs e)
    {
        SetSidebar(!sidebarOpen);
        if (!narrow) prefs.SidebarOpen = sidebarOpen;
    }

    void OnScrimDown(object sender, MouseButtonEventArgs e) => SetSidebar(false);

    void SetSidebar(bool open, bool animate = true)
    {
        sidebarOpen = open;
        var to = open ? SidebarWidth : 0;
        if (animate && SystemParameters.ClientAreaAnimation)
            Sidebar.BeginAnimation(WidthProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else
        {
            Sidebar.BeginAnimation(WidthProperty, null);
            Sidebar.Width = to;
        }
        OpenSidebar.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        NewInHeader.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        Scrim.Visibility = narrow && open ? Visibility.Visible : Visibility.Collapsed;
        UpdateCompact();
    }

    void OnSizeChanged(object sender, SizeChangedEventArgs e) => ApplyLayout(force: false);

    void ApplyLayout(bool force)
    {
        // Content grows with big screens (2K/4K) so images get room, but lines never get too long to read.
        Resources["ContentWidth"] = ActualWidth >= 1900 ? 1240d : ActualWidth >= 1500 ? 1020d : 820d;
        var isNarrow = ActualWidth < 900;
        if (force || isNarrow != narrow)
        {
            narrow = isNarrow;
            // Narrow: the sidebar floats over the chat; wide: it sits beside it.
            Grid.SetColumn(Main, narrow ? 0 : 1);
            Grid.SetColumnSpan(Main, narrow ? 2 : 1);
            Main.CornerRadius = new CornerRadius(narrow ? 0 : 8, 0, 0, 0);
            Main.BorderThickness = new Thickness(narrow ? 0 : 1, 1, 0, 0);
            Sidebar.Background = narrow ? (Brush)FindResource("SolidBackgroundFillColorBaseBrush") : null;
            SetSidebar(!narrow && prefs.SidebarOpen, animate: false);
        }
        UpdateCompact();
    }

    void UpdateCompact()
    {
        var content = ActualWidth - (sidebarOpen && !narrow ? SidebarWidth : 0);
        var isCompact = content < 680;
        if (isCompact == compact) return;
        compact = isCompact;
        foreach (var m in messages) m.Compact = compact;
        TempLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        foreach (var refresh in chipRefreshers) refresh();
    }

    // Keep the newest message in view, unless the user has scrolled up to look at older ones.
    void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange == 0)
            stick = Scroller.VerticalOffset >= Scroller.ScrollableHeight - 24;
        else if (stick)
            Scroller.ScrollToEnd();
    }

    // ───────────── Toast ─────────────

    internal void ShowToast(string text)
    {
        ToastText.Text = text;
        Fade(Toast, 1);
        toastTimer.Stop();
        toastTimer.Start();
    }

    static void Fade(UIElement el, double to) =>
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 180 : 0)));

    // ───────────── Close ─────────────

    void OnClosing(object? sender, CancelEventArgs e)
    {
        var busy = run is not null;
        setup?.Cancel();
        SaveCurrent();
        EndTemporary();
        DropPendingPhoto();
        life.Cancel();
        prefs.Shape = shape.Label;
        prefs.Count = count;
        prefs.Hd = hd;
        prefs.Style = style;
        prefs.Save(store.Root);

        // A server Lumen did not start keeps running for Comfy Desktop: stop our work and give the memory back.
        if (!engine.OwnsServer)
            Task.Run(async () => { if (busy) await client.InterruptAsync(); await client.FreeAsync(); }).Wait(TimeSpan.FromSeconds(4));
        engine.Dispose();
        client.Dispose();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeFocus.HideSystemCaptionButtons(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        AutoUpdate.Start();
    }

    void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void OnMaximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this);
    }
    void OnCloseWindow(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        MaxGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }
}

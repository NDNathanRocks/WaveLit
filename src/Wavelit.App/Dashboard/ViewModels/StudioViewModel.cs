using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using Wavelit.Core.Create;
using Wavelit.Core.Create.Shaders;
using Wavelit.Core.Desktop;
using Wavelit.Core.Library;
using Wavelit.Core.Storage;

namespace Wavelit.App.Dashboard.ViewModels;

/// <summary>The Studio page's live preview and lab (implemented by the page's WebView2).</summary>
public interface IStudioSurface : IShaderLab
{
    Task ShowAsync(ShaderKind kind, string code, bool usesPointer, object? layout, ShaderProgram? background, IReadOnlyList<double>? parameters);
    void ClearPreview();
    void SetParams(IReadOnlyList<double> values);
    double BudgetMs { get; set; }
    /// <summary>What overlays are checked and thumbnailed over (null = the default calm built-in).</summary>
    ShaderProgram? Backdrop { get; set; }
}

/// <summary>One slider an AI shader offers (its "// @params" line).</summary>
public sealed partial class ParamSlider(ShaderParam param, double value, Action changed) : ObservableObject
{
    public ShaderParam Param { get; } = param;
    public string Label => Param.Label;
    public double Min => Param.Min;
    public double Max => Param.Max;
    public double Step => (Param.Max - Param.Min) / 100;

    [ObservableProperty] private double _value = value;

    partial void OnValueChanged(double value) => changed();
}

/// <summary>What the user is making. The Studio opens on the choice; each path shows only what it needs.</summary>
public enum StudioMode { Choose, Wallpaper, Overlay, Picture, Both, Remix }

/// <summary>Two ways to an overlay: build one from choices (no key needed), or describe it to an AI.</summary>
public enum OverlayWay { Design, Describe }

public sealed record StudioModeCard(StudioMode Mode, string Title, string Blurb, string Footnote, Wpf.Ui.Controls.SymbolRegular Icon);

public sealed record StudioAuthorOption(string Id, string Label, string Description)
{
    public override string ToString() => Label;
}

/// <summary>One version in a project's version strip.</summary>
public sealed class StudioHistoryItem(StudioEntry entry, bool isStar = false, bool isPublished = false, bool isShowing = false)
{
    public StudioEntry Entry { get; } = entry;
    /// <summary>The version the user marked as the one.</summary>
    public bool IsStar { get; } = isStar;
    /// <summary>The version that's in the Library or on the Overlays page.</summary>
    public bool IsPublished { get; } = isPublished;
    /// <summary>The version in the preview.</summary>
    public bool IsShowing { get; } = isShowing;
    public ImageSource? Thumbnail { get; } = Load(entry.ThumbnailPath);
    public string Tooltip => $"{Entry.Title}: {(Entry.IsDesigned ? Entry.Design?.Describe() ?? "Overlay Designer" : Entry.Prompt)}";
    public string KindLabel => Entry.Kind == ShaderKind.Overlay ? "Overlay" : "Wallpaper";
    public override string ToString() => Entry.Title;

    internal static ImageSource? Load(string? path)
    {
        if (path is null || !File.Exists(path)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 384;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException)
        {
            return null;
        }
    }
}

/// <summary>A project card on the Studio's first page.</summary>
public sealed class StudioProjectCard(StudioProject project, StudioEntry? cover, int wallpapers, int overlays)
{
    public StudioProject Project { get; } = project;
    public string Name => Project.Name;
    public ImageSource? Thumbnail { get; } = StudioHistoryItem.Load(cover?.ThumbnailPath);
    public bool InLibrary => Project.LibraryItemId is not null;
    public bool InOverlays => Project.OverlayId is not null;
    public bool IsDraft => !Project.IsPublished;
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (wallpapers > 0) parts.Add(wallpapers == 1 ? "1 wallpaper version" : $"{wallpapers} wallpaper versions");
            if (overlays > 0) parts.Add(overlays == 1 ? "1 overlay version" : $"{overlays} overlay versions");
            return parts.Count == 0 ? "Empty" : string.Join(" · ", parts);
        }
    }
    public string Edited => Ago(Project.UpdatedAt);
    public override string ToString() => Name;

    internal static string Ago(DateTimeOffset when)
    {
        var d = DateTimeOffset.UtcNow - when;
        return d.TotalMinutes < 1 ? "Edited just now"
            : d.TotalHours < 1 ? $"Edited {(int)d.TotalMinutes} min ago"
            : d.TotalDays < 1 ? $"Edited {(int)d.TotalHours} h ago"
            : d.TotalDays < 7 ? $"Edited {(int)d.TotalDays} d ago"
            : "Edited " + when.LocalDateTime.ToString("d MMM");
    }
}

/// <summary>
/// Studio (plan §19, reshaped in round 9; projects in round 14): choose what to make (a live wallpaper, an overlay or a picture), then
/// one focused path. Overlays can be built in the Designer from choices alone (no key), or described to an AI.
/// Music is an option on either shader path, not a separate place. Nothing is applied until the user says so.
/// </summary>
public sealed partial class StudioViewModel : ObservableObject, IDisposable
{
    public const string PasteAuthorId = "paste";

    private readonly ShaderStudioServices _services;
    private readonly Random _random = new();
    private readonly DispatcherTimer _designTimer;
    private IStudioSurface? _surface;
    private CancellationTokenSource? _cts;
    private bool _loadingEntry;
    private bool _disposed;

    [ObservableProperty] private StudioMode _mode = StudioMode.Choose;
    [ObservableProperty] private OverlayWay _overlayWay = OverlayWay.Design;
    [ObservableProperty] private bool _musicOn;
    [ObservableProperty] private string _prompt = "";
    [ObservableProperty] private Choice<Interactivity> _selectedInteractivity;
    [ObservableProperty] private Choice<string> _selectedPalette;
    [ObservableProperty] private Choice<MotionSpeed> _selectedSpeed;
    [ObservableProperty] private StudioAuthorOption _selectedAuthor;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _stage = "";
    [ObservableProperty] private string? _message;
    [ObservableProperty] private string? _sendBackText;
    [ObservableProperty] private StudioEntry? _current;
    [ObservableProperty] private string _refineNote = "";
    [ObservableProperty] private bool _showCode;
    [ObservableProperty] private bool _bothScreens;
    [ObservableProperty] private string _pastedReply = "";

    /// <summary>The clipboard holds shader code the user hasn't checked yet (seen when the window is activated).</summary>
    [ObservableProperty] private bool _clipboardHasShader;
    private string? _clipboardSeen;

    /// <summary>A pasted shader that runs but breaks a look rule; the user may keep it anyway.</summary>
    [ObservableProperty] private bool _canKeepAnyway;
    private (ShaderDraft Draft, LabReport Report, ShaderRequest Request, string Model, string? ParentId, double Scale)? _heldBack;
    [ObservableProperty] private bool _showOptions;
    // Recipe (plan §21.4): a fill-in sentence; free writing is the default.
    [ObservableProperty] private bool _useRecipe;
    [ObservableProperty] private string _recipeSubject = "";
    [ObservableProperty] private string _recipeMotion = "drifts";
    [ObservableProperty] private string _recipeMood = "calm";
    [ObservableProperty] private string _recipeLight = "";
    [ObservableProperty] private string _recipeDetail = "balanced";
    [ObservableProperty] private string _recipeAvoid = "";
    // Music (plan §20.4).
    [ObservableProperty] private Choice<string> _selectedReactsTo;
    [ObservableProperty] private Choice<string> _selectedReactsBy;
    // Overlay Designer.
    [ObservableProperty] private Choice<string> _designShape;
    [ObservableProperty] private Choice<string> _designMotion;
    [ObservableProperty] private Choice<string> _designCursor;
    [ObservableProperty] private double _designDensity = 50;
    [ObservableProperty] private double _designSize = 50;
    [ObservableProperty] private double _designSpeed = 50;
    [ObservableProperty] private double _designTwinkle = 30;
    [ObservableProperty] private double _designWind = 50;
    [ObservableProperty] private double _designGlow = 30;
    [ObservableProperty] private bool _isDesignLive;
    // Report (plan §21.6).
    [ObservableProperty] private bool _isReporting;
    [ObservableProperty] private Choice<string> _reportReason;
    [ObservableProperty] private string _reportNote = "";
    [ObservableProperty] private bool _reportIncludeDetails;
    [ObservableProperty] private string? _lastRunCost;
    // Projects (round 14).
    [ObservableProperty] private StudioProject? _project;
    [ObservableProperty] private string _projectName = "";
    [ObservableProperty] private bool _matchWallpaper = true;
    [ObservableProperty] private bool _withOverlay = true;

    public StudioViewModel(DashboardContext context, CreateViewModel picture, RemixViewModel remix, ShaderStudioServices services)
    {
        Context = context;
        Picture = picture;
        Remix = remix;
        _services = services;
        _selectedReactsTo = ReactsToChoices[3];
        _selectedReactsBy = ReactsByChoices[0];
        _reportReason = ReportReasons[0];
        _selectedInteractivity = Interactivities[1];
        _selectedPalette = Palettes[0];
        _selectedSpeed = Speeds[1];
        _designShape = DesignShapes[0];
        _designMotion = DesignMotions[0];
        _designCursor = DesignCursors[0];
        // Best available by default: Claude with a key, then Cloudflare, then any chat AI.
        _selectedAuthor = services.Claude.IsConfigured ? Authors[0] : services.Cloudflare.IsConfigured ? Authors[1] : Authors[2];
        // Badges for things published before projects existed.
        services.History.LinkPublished(context.Library.All, context.Settings.Current.CustomOverlays);
        RefreshProjects();
        context.StudioRequested += OnStudioRequested;
        _designTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(180), DispatcherPriority.Background, (sender, args) => { ((DispatcherTimer)sender!).Stop(); _ = ShowDesignAsync(); }, Dispatcher.CurrentDispatcher);
        _designTimer.Stop();
    }

    public DashboardContext Context { get; }
    public CreateViewModel Picture { get; }
    /// <summary>"Bring a picture to life" (round 15).</summary>
    public RemixViewModel Remix { get; }
    /// <summary>Projects on the Studio's first page, most recent first.</summary>
    public ObservableCollection<StudioProjectCard> Projects { get; } = [];
    /// <summary>The open project's versions on the current track, newest first.</summary>
    public ObservableCollection<StudioHistoryItem> Versions { get; } = [];
    /// <summary>The current result's sliders (empty when it declares none).</summary>
    public ObservableCollection<ParamSlider> Sliders { get; } = [];

    // ---------------------------------------------------------------- requests from other pages

    private StudioRequest? _pendingRequest;

    private void OnStudioRequested(object? sender, StudioRequest request)
    {
        if (IsBusy) { Context.Notify("The Studio is busy", "Wait for it to finish, then try again.", NoticeLevel.Warning); return; }
        if (request.Remix) { StartRemix(request.PicturePath); return; }   // no shader lab needed
        if (request.Describe is { } idea)
        {
            // Home's "Create with AI": a new live-wallpaper project with the idea already written in.
            Choose(StudioMode.Wallpaper);
            UseRecipe = false;
            Prompt = idea.Trim();
            return;
        }
        _pendingRequest = request;
        if (_surface is not null) _ = RunPendingAsync();   // otherwise when the page attaches
    }

    private async Task RunPendingAsync()
    {
        if (_pendingRequest is not { } request || _surface is null) return;
        _pendingRequest = null;
        if (request.Item is { } item) { OpenForLibraryItem(item); return; }
        if (request.Code is { } code) await ImportAsync(request.Title, code);
    }

    /// <summary>
    /// Pasted shader code from the Library: checked in the lab like any Studio result, kept as the first version of a
    /// new project, then added to the Library and set. If it fails, it stays here with the problem, ready to fix.
    /// </summary>
    private async Task ImportAsync(string? title, string code)
    {
        CloseProject();
        _loadingEntry = true;
        try
        {
            Mode = StudioMode.Wallpaper;
            OverlayWay = OverlayWay.Describe;
            UseRecipe = false;
            Prompt = "";
        }
        finally
        {
            _loadingEntry = false;
        }
        var project = _services.History.CreateProject(StudioProject.CleanName(title) ?? "Pasted shader");
        Project = project;
        ProjectName = project.Named ? project.Name : "";
        IsBusy = true;
        Stage = "Checking it runs smoothly…";
        try
        {
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            _surface!.BudgetMs = ShaderStudio.BudgetFor(Context.Settings.Current);
            string normalized = code.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
            var check = await new ShaderStudio(Gated(_surface), () => _surface?.BudgetMs ?? ShaderStudio.DefaultBudgetMs).CheckAsync(normalized, ShaderKind.Wallpaper, _cts.Token, strict: false);
            if (!check.Passed)
            {
                Message = (check.Failure == CheckFailure.Compile ? "That code has an error, so it wasn't added: " : "That shader didn't pass the check, so it wasn't added: ")
                    + check.Problem + " Paste a fixed version in the Library, or ask an AI chat to fix it.";
                SendBackText = ShaderPrompt.ChatFixMessage(check.Problem!) + "\n\n```glsl\n" + normalized + "\n```";
                return;
            }
            var draft = new ShaderDraft(project.Name, "", normalized, "abstract",
                normalized.Contains("iPointer", StringComparison.Ordinal) || normalized.Contains("iTrail", StringComparison.Ordinal) || normalized.Contains("iClick", StringComparison.Ordinal));
            Keep(draft, check.Report!, new ShaderRequest(ShaderKind.Wallpaper, ""), GeneratedShaders.Imported, parentId: null, design: null, check.RenderScale);
            if (CurrentWithParams is { } c)
            {
                var item = PublishWallpaper(c, asNew: false);
                Context.Actions.Assign(item.Id, Context.TargetMonitorId);
                Context.Notify("Shader added", $"“{item.Title}” passed the check and is now your wallpaper. It's in your Library, and here as a project you can refine.", NoticeLevel.Success);
                RefreshVersions();
            }
        }
        catch (OperationCanceledException)
        {
            Message = "Stopped.";
        }
        catch (Exception ex) when (IsPreviewFailure(ex))
        {
            Log.Warning(ex, "Studio: the preview couldn't check pasted code");
            Message = PreviewDown;
        }
        finally
        {
            IsBusy = false;
            Stage = "";
        }
    }

    /// <summary>
    /// Library shaders without any picture (pasted before round 14, or never shown) get one from the lab, one at a
    /// time, while the Studio is open and idle.
    /// </summary>
    private async Task FillMissingPicturesAsync()
    {
        if (_fillingPictures) return;
        _fillingPictures = true;
        try
        {
            var missing = Context.Library.All.Where(i => !i.IsBuiltIn && i.Kind == WallpaperKind.Shader && i.ShaderCode is { Length: > 0 }
                && Services.ItemPictures.FileFor(_services.Paths, i) is null).Take(12).ToList();
            foreach (var item in missing)
            {
                if (_surface is null || _disposed) return;
                while (IsBusy) { await Task.Delay(1000); if (_surface is null || _disposed) return; }
                LabReport report;
                try { report = await Gated(_surface).CheckAsync(item.ShaderCode!, ShaderKind.Wallpaper, CancellationToken.None); }
                catch (Exception ex) when (IsPreviewFailure(ex) || ex is OperationCanceledException) { return; }
                if (report.Thumbnail is not { Length: > 0 } png) continue;
                string path = Path.Combine(_services.Paths.Creations, "pic-" + MediaCache.FileNameFor(item.Id, ".png"));
                try { await File.WriteAllBytesAsync(path, png); }
                catch (IOException) { continue; }
                if (Context.Library.Find(item.Id) is { } fresh) Context.Library.Upsert(fresh with { ThumbnailPath = path });
                Log.Information("Studio: drew a picture for {Item}", item.Id);
            }
        }
        finally
        {
            _fillingPictures = false;
        }
    }

    private bool _fillingPictures;

    // One check at a time on the GPU: two at once would make each other look slow.
    private readonly SemaphoreSlim _labGate = new(1, 1);
    private IShaderLab Gated(IShaderLab lab) => new GatedLab(lab, _labGate);

    private sealed class GatedLab(IShaderLab inner, SemaphoreSlim gate) : IShaderLab
    {
        public async Task<LabReport> CheckAsync(string code, ShaderKind kind, CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            try { return await inner.CheckAsync(code, kind, ct); }
            finally { gate.Release(); }
        }
    }

    public IReadOnlyList<StudioModeCard> ModeCards { get; } =
    [
        new(StudioMode.Remix, "Bring a picture to life", "Start from a picture you love: Wavelit sharpens it to your screens, balances its light and adds the overlays that suit it.", "Runs on this PC. Free, no account.", Wpf.Ui.Controls.SymbolRegular.Wand24),
        new(StudioMode.Wallpaper, "Live wallpaper", "An animated scene written as a shader, for every monitor at once.", "Describe it, or let the AI surprise you.", Wpf.Ui.Controls.SymbolRegular.Sparkle24),
        new(StudioMode.Overlay, "Overlay", "Petals, snow, embers or anything else drifting over the wallpaper you already have.", "Build it from choices, no key needed, or describe it.", Wpf.Ui.Controls.SymbolRegular.Layer24),
        new(StudioMode.Both, "Wallpaper + overlay", "A live wallpaper and an overlay made to match it, kept together and used together.", "Start with the wallpaper, then add its overlay.", Wpf.Ui.Controls.SymbolRegular.LayerDiagonal24),
        new(StudioMode.Picture, "Picture", "A still image shaped exactly like your screens, made on this PC or in the cloud.", "Then bring it to life with a motion effect.", Wpf.Ui.Controls.SymbolRegular.Image24),
    ];

    public static IReadOnlyList<string> RecipeSubjects => ShaderRecipe.Subjects;
    public static IReadOnlyList<string> RecipeMotions => ShaderRecipe.Motions;
    public static IReadOnlyList<string> RecipeMoods => ShaderRecipe.Moods;
    public static IReadOnlyList<string> RecipeLights => ShaderRecipe.Lights;
    public static IReadOnlyList<string> RecipeDetails => ShaderRecipe.Details;
    public static IReadOnlyList<Choice<string>> ReactsToChoices { get; } =
        [new("the bass", "bass"), new("the beat", "beat"), new("the melody", "melody"), new("everything", "all")];
    public static IReadOnlyList<Choice<string>> ReactsByChoices { get; } =
        [new("pulsing", "pulsing"), new("shaking", "shaking"), new("glowing", "glowing"), new("gathering into patterns", "gathering into patterns")];
    public static IReadOnlyList<Choice<string>> ReportReasons { get; } = ContentReport.Reasons.Select(r => new Choice<string>(r.Label, r.Id)).ToList();

    public static IReadOnlyList<Choice<string>> DesignShapes { get; } = OverlayDesign.Shapes.Select(s => new Choice<string>(s.Label, s.Id)).ToList();
    public static IReadOnlyList<Choice<string>> DesignMotions { get; } = OverlayDesign.Motions.Select(m => new Choice<string>(m.Label, m.Id)).ToList();
    public static IReadOnlyList<Choice<string>> DesignCursors { get; } = OverlayDesign.Cursors.Select(c => new Choice<string>(c.Label, c.Id)).ToList();

    public static IReadOnlyList<Choice<Interactivity>> Interactivities { get; } =
    [
        new("No cursor", Interactivity.None),
        new("Reacts to the cursor", Interactivity.Reacts),
        new("Playful", Interactivity.Playful),
    ];

    public static IReadOnlyList<Choice<string>> Palettes { get; } = ShaderPalettes.All.Select(p => new Choice<string>(p.Label, p.Id)).ToList();

    public static IReadOnlyList<Choice<MotionSpeed>> Speeds { get; } =
    [
        new("Still", MotionSpeed.Still),
        new("Calm", MotionSpeed.Calm),
        new("Lively", MotionSpeed.Lively),
    ];

    public IReadOnlyList<StudioAuthorOption> Authors { get; } =
    [
        new(ClaudeShaderAuthor.AuthorId, "Claude (your key, best)", "Anthropic's Claude writes it with your own API key: the best results, about 5 to 25 US cents per creation."),
        new(CloudflareShaderAuthor.AuthorId, "Cloudflare (free, simpler)", "A free open model on your Cloudflare account's daily allowance. Simpler results."),
        new(PasteAuthorId, "Any AI chat (free)", "Copy a ready-made prompt into ChatGPT, Claude.ai, Gemini or any chat AI, then paste its answer back."),
    ];

    public static IReadOnlyList<string> RefineIdeas { get; } = ["slower", "calmer", "more colourful", "darker", "fewer particles", "bigger shapes"];

    private static readonly IReadOnlyList<string> WallpaperIdeas =
    [
        "slow ink blooming in deep teal water",
        "neon rain running down a city window at night",
        "a calm gradient that breathes like a sleeping ocean",
        "soft glass prisms catching warm light",
        "fireflies over tall grass at dusk",
        "silky aurora ribbons over dark mountains",
    ];

    private static readonly IReadOnlyList<string> AudioIdeas =
    [
        "stardust that buzzes with the treble and gathers into patterns on held notes",
        "a circular spectrum ring that glows magenta to cyan and pulses with the bass",
        "slow ink that blooms on every kick drum",
        "an aurora that sways with the melody and brightens on the beat",
        "a field of neon grass that ripples with the music",
        "soft bokeh lights that breathe with the volume",
    ];
    private static readonly IReadOnlyList<string> OverlayIdeas =
    [
        "petals that scatter from the cursor",
        "tiny glowing pollen drifting upward",
        "golden dust that swirls around the cursor",
        "soft snow with a few big flakes up close",
        "slow light rays sweeping across the screen",
        "bubbles that wobble up and pop near the cursor",
    ];
    private static readonly IReadOnlyList<string> OverlayAudioIdeas =
    [
        "sparks that burst upward on every kick",
        "petals that fall faster with the beat",
        "soft bokeh that breathes with the volume",
        "stardust that buzzes with the treble",
    ];

    // ---------------------------------------------------------------- mode

    public bool IsChoosing => Mode == StudioMode.Choose;
    public bool IsPicture => Mode == StudioMode.Picture;
    public bool IsRemix => Mode == StudioMode.Remix;
    /// <summary>The plain title (no project name box) for the picture paths.</summary>
    public bool HasPlainTitle => Mode is StudioMode.Picture or StudioMode.Remix;
    public bool IsShaderTab => Mode is StudioMode.Wallpaper or StudioMode.Overlay;
    public bool IsWallpaperMode => Mode == StudioMode.Wallpaper;
    public bool IsOverlayMode => Mode == StudioMode.Overlay;
    public bool IsDesigning => IsOverlayMode && OverlayWay == OverlayWay.Design;
    public bool IsDescribing => IsShaderTab && !IsDesigning;
    /// <summary>The shader reacts to music (an option on both shader paths; the old "Music" tab).</summary>
    public bool IsAudioTab => IsShaderTab && MusicOn;
    public ShaderKind Kind => Mode == StudioMode.Overlay ? ShaderKind.Overlay : ShaderKind.Wallpaper;
    public string ModeTitle => Mode switch
    {
        StudioMode.Wallpaper => "Live wallpaper",
        StudioMode.Overlay => "Overlay",
        StudioMode.Picture => "Picture",
        StudioMode.Remix => "Bring a picture to life",
        _ => "Studio",
    };
    public IReadOnlyList<string> Ideas => Kind == ShaderKind.Overlay ? MusicOn ? OverlayAudioIdeas : OverlayIdeas : MusicOn ? AudioIdeas : WallpaperIdeas;
    public string Placeholder => Kind == ShaderKind.Overlay
        ? MusicOn ? "Describe a layer that moves to the music, e.g. sparks that burst upward on every kick"
                  : "Describe a layer for over any wallpaper, e.g. warm embers drifting up, scattering from the cursor"
        : MusicOn ? "Describe a music visualizer, e.g. stardust that buzzes with the treble and ripples on every kick"
                  : "Describe a live wallpaper, e.g. a slow lava lamp in sunset colours that follows the cursor";

    /// <summary>The recipe as plain English (what the AI is asked for).</summary>
    public string RecipeSentence => Recipe.Sentence(SelectedPalette.Label, SelectedInteractivity.Value)
        + (MusicOn ? $" It reacts to {SelectedReactsTo.Label} by {SelectedReactsBy.Label}." : "");

    private ShaderRecipe Recipe => new(RecipeSubject, RecipeMotion, RecipeMood, RecipeLight, RecipeDetail, RecipeAvoid);

    /// <summary>Free writing: which of what / how it moves / mood the prompt still lacks (keywords, no AI).</summary>
    public string? PromptHint
    {
        get
        {
            if (UseRecipe || Prompt.Trim().Length < 3) return null;
            string p = " " + Prompt.ToLowerInvariant() + " ";
            bool moves = ShaderRecipe.Motions.Concat(["drift", "swirl", "flow", "pulse", "fall", "bloom", "move", "sway", "wave", "rise", "spin", "float", "ripple", "breath", "burst", "scatter"]).Any(w => p.Contains(w));
            bool mood = ShaderRecipe.Moods.Concat(["soft", "warm", "cold", "dark", "bright", "gentle", "slow", "neon", "dreamy", "cozy", "eerie", "serene", "golden", "glowing"]).Any(w => p.Contains(w));
            var missing = new List<string>();
            if (Prompt.Trim().Split(' ').Length < 3) missing.Add("what it is");
            if (!moves) missing.Add("how it moves");
            if (!mood) missing.Add("the mood");
            return missing.Count == 0 ? null : "Tip: good prompts name what it is, how it moves and the mood. Add " + string.Join(" and ", missing) + ".";
        }
    }

    public bool HasSliders => Sliders.Count > 0;
    /// <summary>An AI result: labelled "Made with AI" and reportable. Designer results are the user's own work.</summary>
    public bool IsAiResult => Current is { IsDesigned: false };
    public bool CanRefineResult => HasResult && Current is { IsDesigned: false };

    public bool IsPaste => SelectedAuthor.Id == PasteAuthorId;
    public bool NeedsSetup => SelectedAuthor.Id switch
    {
        ClaudeShaderAuthor.AuthorId => !_services.Claude.IsConfigured,
        CloudflareShaderAuthor.AuthorId => !_services.Cloudflare.IsConfigured,
        _ => false,
    };
    public string SetupText => SelectedAuthor.Id == ClaudeShaderAuthor.AuthorId
        ? "Add your Anthropic API key in Settings → Studio to use Claude."
        : "Add your free Cloudflare account ID and API token in Settings → Studio.";
    /// <summary>One line under the Create button: who writes it, so the choice is visible without opening Options.</summary>
    public string AuthorLine => IsPaste ? "Written by any AI chat (copy and paste, free)" : $"Written by {SelectedAuthor.Label}";

    public bool HasResult => Current is not null;
    public bool IsOverlayResult => Current?.Kind == ShaderKind.Overlay;
    public bool IsWallpaperResult => Current?.Kind == ShaderKind.Wallpaper;
    public bool HasSeveralScreens => Context.Snapshot.Monitors.Count > 1;
    public bool HasProjects => Projects.Count > 0;
    public bool HasVersions => Versions.Count > 0;
    public bool InProject => Project is not null;
    /// <summary>The project's newest wallpaper version (its starred one first), which its overlay matches and is previewed over.</summary>
    public StudioEntry? ProjectWallpaper => Project is { } p
        ? _services.History.Find(p.WallpaperStar) ?? _services.History.Versions(p.Id, ShaderKind.Wallpaper).FirstOrDefault()
        : null;
    public StudioEntry? ProjectOverlay => Project is { } p
        ? _services.History.Find(p.OverlayStar) ?? _services.History.Versions(p.Id, ShaderKind.Overlay).FirstOrDefault()
        : null;
    public bool HasProjectWallpaper => ProjectWallpaper is not null;
    /// <summary>On the overlay track with a wallpaper in the project: offer to match it.</summary>
    public bool CanMatchWallpaper => IsOverlayMode && HasProjectWallpaper;
    public bool HasProjectOverlay => ProjectOverlay is not null;
    public int WallpaperVersionCount => Project is { } p ? _services.History.Versions(p.Id, ShaderKind.Wallpaper).Count : 0;
    public int OverlayVersionCount => Project is { } p ? _services.History.Versions(p.Id, ShaderKind.Overlay).Count : 0;
    public string WallpaperTrackLabel => WallpaperVersionCount == 0 ? "Wallpaper" : $"Wallpaper ({WallpaperVersionCount})";
    public string OverlayTrackLabel => OverlayVersionCount == 0 ? "Overlay" : $"Overlay ({OverlayVersionCount})";
    public bool IsStarred => Current is { } c && Project?.StarFor(c.Kind) == c.Id;
    /// <summary>What the Library / Overlays button says for the version showing.</summary>
    public string PublishLabel => Current is not { } c || Project is not { } p ? ""
        : c.Kind == ShaderKind.Wallpaper
            ? p.LibraryItemId is null ? "Add to Library" : p.LibraryEntryId == c.Id ? "In your Library" : "Update in Library"
            : p.OverlayId is null ? "Add to Overlays" : p.OverlayEntryId == c.Id ? "On the Overlays page" : "Update in Overlays";
    public bool CanPublish => Current is { } c && (Project is not { } p || p.PublishedEntryFor(c.Kind) != c.Id
        || (c.Kind == ShaderKind.Wallpaper ? p.LibraryItemId is null : p.OverlayId is null));
    public string PublishHint => Current?.Kind == ShaderKind.Overlay
        ? "Adds this version to the Overlays page under the project's name. Until then it stays a draft here."
        : "Adds this version to your Library under the project's name. Updating later replaces it everywhere it's used.";
    /// <summary>"Use on desktop" can bring the project's other track along.</summary>
    public bool CanUseBoth => Current is { Kind: ShaderKind.Wallpaper } && HasProjectOverlay;
    public string SpeedBadge => Current is null ? "" : Current.RenderScale < 1
        ? $"Runs at {Current.RenderScale:0%} resolution to stay smooth"
        : Current.FrameMs switch
    {
        < 0.1 => "Very light · under 0.1 ms",
        < 1.0 => $"Very light · {Current.FrameMs:0.0} ms",
        < 2.5 => $"Light · {Current.FrameMs:0.0} ms",
        _ => $"Moderate · {Current.FrameMs:0.0} ms",
    };

    /// <summary>The paste-ready prompt for any chat AI (with the current result when refining).</summary>
    public string ChatPrompt => ShaderPrompt.ChatPrompt(BuildRequest(refine: Current is { IsDesigned: false } && RefineNote.Trim().Length > 0));

    private static readonly string[] ModeProperties =
    [
        nameof(IsChoosing), nameof(IsPicture), nameof(IsRemix), nameof(HasPlainTitle), nameof(IsShaderTab), nameof(IsWallpaperMode), nameof(IsOverlayMode), nameof(IsDesigning),
        nameof(IsDescribing), nameof(IsAudioTab), nameof(Kind), nameof(ModeTitle), nameof(Ideas), nameof(Placeholder), nameof(ChatPrompt), nameof(RecipeSentence),
        nameof(CanMatchWallpaper),
    ];

    partial void OnModeChanged(StudioMode value)
    {
        foreach (var name in ModeProperties) OnPropertyChanged(name);
        if (!_loadingEntry && IsShaderTab) RefreshVersions();
        SyncRecipePrompt();
        Message = null;
        if (value == StudioMode.Picture) Picture.Activate();
        if (value == StudioMode.Remix) Remix.Activate();
        if (IsDesigning) RequestDesign();
        else if (!_loadingEntry && IsShaderTab && Current is { } c && c.Kind != Kind) Current = null;   // a wallpaper result doesn't belong on the overlay path
        else _ = ShowCurrentAsync();
    }

    partial void OnOverlayWayChanged(OverlayWay value)
    {
        OnPropertyChanged(nameof(IsDesigning));
        OnPropertyChanged(nameof(IsDescribing));
        Message = null;
        if (IsDesigning) RequestDesign();
        else { IsDesignLive = false; _ = ShowCurrentAsync(); }
    }

    partial void OnMusicOnChanged(bool value)
    {
        foreach (var name in new[] { nameof(IsAudioTab), nameof(Ideas), nameof(Placeholder), nameof(ChatPrompt), nameof(RecipeSentence) }) OnPropertyChanged(name);
        SyncRecipePrompt();
        if (IsDesigning) RequestDesign();
    }

    // A held-back paste belongs to the message it came with: any other message (or none) drops it.
    partial void OnSendBackTextChanged(string? value)
    {
        _heldBack = null;
        CanKeepAnyway = false;
    }

    partial void OnSelectedAuthorChanged(StudioAuthorOption value)
    {
        foreach (var name in new[] { nameof(IsPaste), nameof(NeedsSetup), nameof(SetupText), nameof(AuthorLine) }) OnPropertyChanged(name);
        Message = null;
        SendBackText = null;
    }

    partial void OnPromptChanged(string value) { CreateCommand.NotifyCanExecuteChanged(); OnPropertyChanged(nameof(ChatPrompt)); OnPropertyChanged(nameof(PromptHint)); }
    partial void OnSelectedInteractivityChanged(Choice<Interactivity> value) { OnPropertyChanged(nameof(ChatPrompt)); SyncRecipePrompt(); }
    partial void OnSelectedPaletteChanged(Choice<string> value) { OnPropertyChanged(nameof(ChatPrompt)); SyncRecipePrompt(); }
    partial void OnUseRecipeChanged(bool value) { SyncRecipePrompt(); OnPropertyChanged(nameof(PromptHint)); }
    partial void OnRecipeSubjectChanged(string value) => SyncRecipePrompt();
    partial void OnRecipeMotionChanged(string value) => SyncRecipePrompt();
    partial void OnRecipeMoodChanged(string value) => SyncRecipePrompt();
    partial void OnRecipeLightChanged(string value) => SyncRecipePrompt();
    partial void OnRecipeDetailChanged(string value) => SyncRecipePrompt();
    partial void OnRecipeAvoidChanged(string value) => SyncRecipePrompt();
    partial void OnSelectedReactsToChanged(Choice<string> value) { SyncRecipePrompt(); OnPropertyChanged(nameof(ChatPrompt)); }
    partial void OnSelectedReactsByChanged(Choice<string> value) { SyncRecipePrompt(); OnPropertyChanged(nameof(ChatPrompt)); }

    // In recipe mode the sentence is the idea (the slots also go to the AI as labelled lines).
    private void SyncRecipePrompt()
    {
        OnPropertyChanged(nameof(RecipeSentence));
        if (UseRecipe) Prompt = Recipe.IsEmpty ? "" : RecipeSentence;
    }
    partial void OnSelectedSpeedChanged(Choice<MotionSpeed> value) => OnPropertyChanged(nameof(ChatPrompt));
    partial void OnRefineNoteChanged(string value) { RefineCommand.NotifyCanExecuteChanged(); OnPropertyChanged(nameof(ChatPrompt)); }
    partial void OnIsBusyChanged(bool value)
    {
        CreateCommand.NotifyCanExecuteChanged();
        RefineCommand.NotifyCanExecuteChanged();
        CheckPastedCommand.NotifyCanExecuteChanged();
        SaveDesignCommand.NotifyCanExecuteChanged();
        UseDesignCommand.NotifyCanExecuteChanged();
    }
    partial void OnBothScreensChanged(bool value) { if (IsDesignLive) RequestDesign(); else _ = ShowCurrentAsync(); }

    partial void OnCurrentChanged(StudioEntry? value)
    {
        Sliders.Clear();
        if (value is not null)
        {
            var declared = ShaderParams.Parse(value.Code);
            var values = ShaderParams.Clamp(declared, value.Params);
            for (int i = 0; i < declared.Count; i++) Sliders.Add(new ParamSlider(declared[i], values[i], OnSliderChanged));
        }
        IsReporting = false;
        foreach (var name in new[] { nameof(HasResult), nameof(IsOverlayResult), nameof(IsWallpaperResult), nameof(SpeedBadge), nameof(ChatPrompt), nameof(HasSliders), nameof(IsAiResult), nameof(CanRefineResult) })
            OnPropertyChanged(name);
        NotifyProjectState();
        if (!_loadingEntry) RefreshVersions();
        RefineCommand.NotifyCanExecuteChanged();
        if (value is not null) IsDesignLive = false;
        _ = ShowCurrentAsync();
    }

    public AppPaths Paths => _services.Paths;

    public void ShowPreviewProblem(string message) => Message = message;

    /// <summary>Called by the page when it appears.</summary>
    public void Activate()
    {
        if (!InProject && !IsBusy)
        {
            _services.History.LinkPublished(Context.Library.All, Context.Settings.Current.CustomOverlays);
            RefreshProjects();
        }
        OnPropertyChanged(nameof(NeedsSetup));
        OnPropertyChanged(nameof(HasSeveralScreens));
        if (IsPicture) Picture.Activate();
    }

    /// <summary>The page's WebView2 (null when the page is not shown).</summary>
    public void Attach(IStudioSurface? surface)
    {
        // The window disposes view models before its pages unload.
        if (_disposed) return;
        _surface = surface;
        if (surface is not null && _pendingRequest is not null) { _ = RunPendingAsync(); _ = FillMissingPicturesAsync(); return; }
        if (surface is not null) _ = FillMissingPicturesAsync();
        if (surface is null) _cts?.Cancel();   // the lab is gone; nothing can be checked
        else if (IsDesigning && Current is null) RequestDesign();
        else _ = ShowCurrentAsync();
    }

    private async Task ShowCurrentAsync()
    {
        if (_surface is not { } surface || IsDesignLive) return;
        try
        {
            if (Current is not { } c)
            {
                surface.ClearPreview();
                return;
            }
            surface.BudgetMs = ShaderStudio.BudgetFor(Context.Settings.Current);
            surface.Backdrop = Backdrop();
            await surface.ShowAsync(c.Kind, c.Code, c.UsesPointer, BothScreens && HasSeveralScreens ? ExtendLayout() : null,
                c.Kind == ShaderKind.Overlay ? surface.Backdrop : null, SliderValues());
        }
        catch (Exception ex) when (IsPreviewFailure(ex) || ex is OperationCanceledException)
        {
            Log.Warning(ex, "Studio preview failed to start");
            Message = "The preview couldn't start. Set it as your wallpaper to see it, or restart Wavelit.";
        }
    }

    /// <summary>What an overlay is previewed (and thumbnailed) over: the project's own wallpaper, else a calm built-in.</summary>
    private ShaderProgram? Backdrop()
    {
        if (ProjectWallpaper is { } w && PastedShader.Validate(w.Code) is null)
            return new ShaderProgram(w.Title, [new ShaderPass("image", w.Code, null, [])], w.Params);
        return Controls.StudioPreview.OverlayBackground;
    }

    /// <summary>The user's real Extend canvas, for the two-screen preview (canvas units, as the wallpaper uses).</summary>
    private object? ExtendLayout()
    {
        var monitors = Context.Snapshot.Monitors;
        if (monitors.Count < 2) return null;
        var canvas = CanvasLayout.Extend(monitors, Context.Settings.Current.Canvas);
        var whole = canvas.Whole;
        return new
        {
            canvas = new { width = whole.CanvasWidth, height = whole.CanvasHeight },
            slices = canvas.Slices.Values.Select(v => new { x = v.Viewport.Left, y = v.Viewport.Top, width = v.Viewport.Width, height = v.Viewport.Height }).ToList(),
            focus = new { x = whole.FocusX, y = whole.FocusY, size = whole.FocusSize },
        };
    }

    // ---------------------------------------------------------------- Overlay Designer

    /// <summary>The design as chosen right now.</summary>
    public OverlayDesign Design => new(DesignShape.Value, DesignMotion.Value, DesignCursor.Value,
        DesignDensity / 100, DesignSize / 100, DesignSpeed / 100, DesignTwinkle / 100, DesignWind / 100, DesignGlow / 100, MusicOn);

    public string DesignTitle => Design.Title;
    public string DesignDescription => Design.Describe();

    partial void OnDesignShapeChanged(Choice<string> value) => RequestDesign();
    partial void OnDesignMotionChanged(Choice<string> value) => RequestDesign();
    partial void OnDesignCursorChanged(Choice<string> value) => RequestDesign();
    partial void OnDesignDensityChanged(double value) => RequestDesign();
    partial void OnDesignSizeChanged(double value) => RequestDesign();
    partial void OnDesignSpeedChanged(double value) => RequestDesign();
    partial void OnDesignTwinkleChanged(double value) => RequestDesign();
    partial void OnDesignWindChanged(double value) => RequestDesign();
    partial void OnDesignGlowChanged(double value) => RequestDesign();

    // Slider drags arrive many times a second; the preview is rebuilt once they settle.
    private void RequestDesign()
    {
        if (!IsDesigning || _disposed || _loadingEntry) return;
        OnPropertyChanged(nameof(DesignTitle));
        OnPropertyChanged(nameof(DesignDescription));
        _designTimer.Stop();
        _designTimer.Start();
    }

    private async Task ShowDesignAsync()
    {
        if (_surface is not { } surface || !IsDesigning || _disposed) return;
        var design = Design;
        try
        {
            // A new design replaces whatever result was showing; the design is the preview now.
            if (Current is not null) { Current = null; }
            IsDesignLive = true;
            surface.Backdrop = Backdrop();
            await surface.ShowAsync(ShaderKind.Overlay, design.ToGlsl(), design.UsesPointer, BothScreens && HasSeveralScreens ? ExtendLayout() : null,
                surface.Backdrop, null);
        }
        catch (Exception ex) when (IsPreviewFailure(ex) || ex is OperationCanceledException)
        {
            Log.Warning(ex, "Studio designer preview failed");
            Message = "The preview couldn't start. Keep the overlay to see it on your desktop, or restart Wavelit.";
        }
    }

    [RelayCommand]
    private void SurpriseDesign()
    {
        DesignShape = DesignShapes[_random.Next(DesignShapes.Count)];
        DesignMotion = DesignMotions[_random.Next(DesignMotions.Count)];
        DesignCursor = DesignCursors[_random.Next(DesignCursors.Count - 1)];
        DesignDensity = _random.Next(25, 80);
        DesignSize = _random.Next(25, 80);
        DesignSpeed = _random.Next(20, 80);
        DesignTwinkle = _random.Next(0, 70);
        DesignWind = _random.Next(10, 90);
        DesignGlow = _random.Next(0, 70);
    }

    private bool CanKeepDesign() => !IsBusy;

    /// <summary>Saves the design as a version of the project, without changing the desktop (Ctrl+S).</summary>
    [RelayCommand(CanExecute = nameof(CanKeepDesign))]
    private Task SaveDesign() => IsDesigning ? KeepDesign(turnOn: false) : Task.CompletedTask;

    /// <summary>Saves the design and tries it over the wallpaper (a draft until it's added to Overlays).</summary>
    [RelayCommand(CanExecute = nameof(CanKeepDesign))]
    private Task UseDesign() => KeepDesign(turnOn: true);

    /// <summary>Checks the design in the lab like any shader (compile, time, blank test, thumbnail) and keeps it as a version.</summary>
    private async Task KeepDesign(bool turnOn)
    {
        if (IsBusy) return;
        if (_surface is null) { Message = "The Studio preview isn't ready yet. Try again in a moment."; return; }
        var design = Design;
        string code = design.ToGlsl();
        IsBusy = true;
        Stage = "Checking it runs smoothly…";
        Message = null;
        try
        {
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            _surface.BudgetMs = ShaderStudio.BudgetFor(Context.Settings.Current);
            _surface.Backdrop = Backdrop();
            var check = await new ShaderStudio(Gated(_surface), () => _surface?.BudgetMs ?? ShaderStudio.DefaultBudgetMs).CheckAsync(code, ShaderKind.Overlay, _cts.Token, strict: false);
            if (!check.Passed)
            {
                Message = check.Failure == CheckFailure.TooSlow
                    ? "That's too heavy for this PC's graphics card. Try fewer particles or less glow."
                    : "That design couldn't be shown: " + check.Problem;
                return;
            }
            var request = new ShaderRequest(ShaderKind.Overlay, design.Describe(), design.UsesPointer ? Interactivity.Reacts : Interactivity.None);
            var draft = new ShaderDraft(design.Title, design.Describe(), code, "nature", design.UsesPointer);
            // Saving the same design again (Save, then Use it now) keeps one version.
            if (Current is not { Design: not null } same || same.Code != code)
                Keep(draft, check.Report!, request, OverlayDesign.Author, parentId: null, design);
            if (turnOn) TryOverlayOnDesktop();
            else Message = $"Saved as a version of “{Project?.Name}”. Add it to Overlays when you're happy with it.";
        }
        catch (OperationCanceledException)
        {
            Message = "Stopped.";
        }
        catch (Exception ex) when (IsPreviewFailure(ex))
        {
            Log.Warning(ex, "Studio: the preview couldn't check the design");
            Message = PreviewDown;
        }
        finally
        {
            IsBusy = false;
            Stage = "";
        }
    }

    private void LoadDesign(OverlayDesign d)
    {
        d = d.Normalize();
        DesignShape = DesignShapes.First(c => c.Value == d.Shape);
        DesignMotion = DesignMotions.First(c => c.Value == d.Motion);
        DesignCursor = DesignCursors.First(c => c.Value == d.Cursor);
        (DesignDensity, DesignSize, DesignSpeed, DesignTwinkle, DesignWind, DesignGlow) =
            (d.Density * 100, d.Size * 100, d.Speed * 100, d.Twinkle * 100, d.Wind * 100, d.Glow * 100);
        MusicOn = d.Music;
    }

    // ---------------------------------------------------------------- describe (AI)

    private ShaderRequest BuildRequest(bool refine) => new(
        Kind, Prompt.Trim(), SelectedInteractivity.Value, SelectedPalette.Value, SelectedSpeed.Value,
        refine ? Current?.Code : null, refine ? RefineNote.Trim() : null,
        UseRecipe && !Recipe.IsEmpty ? Recipe : null,
        MusicOn ? new MusicReaction(SelectedReactsTo.Value, SelectedReactsBy.Value) : null,
        Complements: Kind == ShaderKind.Overlay && MatchWallpaper && ProjectWallpaper is { } w ? WallpaperBrief.Of(w) : null);

    private double[]? SliderValues() => Sliders.Count == 0 ? null : Sliders.Select(s => s.Value).ToArray();

    // A slider moved: the preview follows at once; anything already applied from this result follows too.
    private void OnSliderChanged()
    {
        if (Current is not { } c || SliderValues() is not { } values) return;
        _surface?.SetParams(values);
        // Only the version that's published (or being tried) follows the sliders live.
        var p = Project;
        string itemId = p?.LibraryEntryId == c.Id && p.LibraryItemId is { } li ? li : "";
        var settings = Context.Settings.Current;
        bool isWallpaper = itemId.Length > 0 && Context.Library.Find(itemId) is not null;
        string overlayId = p is null ? "" : p.OverlayEntryId == c.Id && p.OverlayId is { } oi ? oi : GeneratedShaders.ProjectDraftOverlayId(p.Id);
        bool isOverlay = c.Kind == ShaderKind.Overlay
            && settings.CustomOverlays.TryGetValue(overlayId, out var existing) && existing.Code == c.Code;
        if (!isWallpaper && !isOverlay) return;
        Context.Settings.Update(s => s with
        {
            ParamsFor = isWallpaper ? new Dictionary<string, double[]>(s.ParamsFor) { [itemId] = values } : s.ParamsFor,
            CustomOverlays = isOverlay && s.CustomOverlays.TryGetValue(overlayId, out var o)
                ? new Dictionary<string, CustomOverlay>(s.CustomOverlays) { [overlayId] = o with { Params = values } }
                : s.CustomOverlays,
        });
    }

    /// <summary>The current result with the sliders as they are now.</summary>
    private StudioEntry? CurrentWithParams => Current is { } c ? c with { Params = SliderValues() } : null;

    private IShaderAuthor? Author => SelectedAuthor.Id switch
    {
        ClaudeShaderAuthor.AuthorId => _services.Claude,
        CloudflareShaderAuthor.AuthorId => _services.Cloudflare,
        _ => null,
    };

    /// <summary>Starts a new project on one path (Both starts on the wallpaper, with the overlay track ready).</summary>
    [RelayCommand]
    private void Choose(StudioMode mode)
    {
        CloseProject();
        if (mode == StudioMode.Both)
        {
            Mode = StudioMode.Wallpaper;
            Message = "Make the wallpaper first. Then switch to Overlay above to make one that matches it.";
            return;
        }
        Mode = mode;
    }

    /// <summary>Opens "Bring a picture to life" with a picture (Library card, Home, a drop).</summary>
    public void StartRemix(string? path)
    {
        Choose(StudioMode.Remix);
        if (path is not null) _ = Remix.LoadAsync(path);
    }

    [RelayCommand]
    private void Back()
    {
        _cts?.Cancel();
        Mode = StudioMode.Choose;
        CloseProject();
        RefreshProjects();
    }

    private void CloseProject()
    {
        _loadingEntry = true;
        try
        {
            Project = null;
            ProjectName = "";
            Current = null;
            Versions.Clear();
            Message = null;
        }
        finally
        {
            _loadingEntry = false;
        }
        NotifyProjectState();
    }

    [RelayCommand]
    private void ChooseOverlayWay(OverlayWay way) => OverlayWay = way;

    [RelayCommand]
    private void UseIdea(string idea) => Prompt = idea;

    [RelayCommand]
    private void SurpriseMe()
    {
        if (UseRecipe)
        {
            var r = ShaderRecipe.Surprise(_random);
            (RecipeSubject, RecipeMotion, RecipeMood, RecipeLight, RecipeDetail) = (r.Subject!, r.Motion!, r.Mood!, r.Light!, r.Detail!);
        }
        else Prompt = Ideas[_random.Next(Ideas.Count)];
        SelectedPalette = Palettes[_random.Next(Palettes.Count)];
        SelectedInteractivity = Interactivities[_random.Next(1, Interactivities.Count)];
        SelectedSpeed = Speeds[_random.Next(1, Speeds.Count)];
    }

    [RelayCommand]
    private void UseRefineIdea(string idea) => RefineNote = idea;

    [RelayCommand]
    private void OpenSettings() => Context.RequestNavigation("Settings");

    private bool CanCreate() => !IsBusy && Prompt.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private Task Create() => RunAsync(BuildRequest(refine: false), parentId: null);

    private bool CanRefine() => !IsBusy && Current is { IsDesigned: false } && RefineNote.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanRefine))]
    private Task Refine()
    {
        var c = Current!;
        // Refine what's showing, with its own options and idea.
        var request = c.Request with { Previous = c.Code, RefineNote = RefineNote.Trim() };
        return RunAsync(request, c.Id);
    }

    private async Task RunAsync(ShaderRequest request, string? parentId)
    {
        if (IsPaste)
        {
            Message = "Copy the prompt below into your AI chat, then paste its answer underneath.";
            return;
        }
        if (NeedsSetup || Author is not { } author) return;
        if (_surface is null)
        {
            Message = "The Studio preview isn't ready yet. Try again in a moment.";
            return;
        }
        if (_services.Guard.IsBlocked(request.Prompt) || _services.Guard.IsBlocked(request.RefineNote))
        {
            Message = "That prompt isn't allowed. Wavelit only makes wallpapers that are safe for work.";
            return;
        }

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        IsBusy = true;
        Message = null;
        SendBackText = null;
        Stage = "Starting…";
        var progress = new Progress<StudioProgress>(p => Stage = p.Stage);
        try
        {
            _surface.BudgetMs = ShaderStudio.BudgetFor(Context.Settings.Current);
            var outcome = await new ShaderStudio(Gated(_surface), () => _surface?.BudgetMs ?? ShaderStudio.DefaultBudgetMs).CreateAsync(author, request, progress, _cts.Token);
            if (outcome.Usage is { } u)
            {
                Log.Information("Studio: {Model}, {Rounds} fix round(s), tokens in {In} (cache read {Read}, write {Write}), out {Out}",
                    author.Model, outcome.FixRounds, u.InputTokens, u.CacheReadTokens, u.CacheWriteTokens, u.OutputTokens);
                LastRunCost = $"Last run: {(u.InputTokens + u.CacheReadTokens + u.CacheWriteTokens) / 1000.0:0.#}k tokens in, {u.OutputTokens / 1000.0:0.#}k out"
                    + (outcome.FixRounds > 0 ? $", {outcome.FixRounds} fix round{(outcome.FixRounds == 1 ? "" : "s")}" : "") + ". Your Anthropic console shows the exact cost.";
            }
            if (!outcome.Succeeded)
            {
                Message = outcome.Problem;
                // It runs but broke a look rule even after the fixes: the user may still keep what they paid for.
                if (outcome is { Failure: CheckFailure.Looks, Draft: { } d, Report: { } r })
                {
                    SendBackText = null;
                    _heldBack = (d, r, request, author.Model, parentId, outcome.RenderScale);
                    CanKeepAnyway = true;
                }
                return;
            }
            Keep(outcome.Draft!, outcome.Report!, request, author.Model, parentId, design: null, outcome.RenderScale);
        }
        catch (OperationCanceledException)
        {
            Message = "Stopped.";
        }
        catch (GenerationException ex)
        {
            Message = ex.Message;
        }
        catch (ShaderAnswerException ex)
        {
            Message = "The AI's answer couldn't be used: " + ex.Message;
        }
        catch (Exception ex) when (IsPreviewFailure(ex))
        {
            Log.Warning(ex, "Studio: the preview couldn't check the shader");
            Message = PreviewDown;
        }
        finally
        {
            IsBusy = false;
            Stage = "";
        }
    }

    private bool CanCheckPasted() => !IsBusy;

    /// <summary>Paste the AI chat's answer straight from the clipboard and check it.</summary>
    [RelayCommand(CanExecute = nameof(CanCheckPasted))]
    private async Task PasteAndCheck()
    {
        string? text = ReadClipboard();
        if (string.IsNullOrWhiteSpace(text))
        {
            Message = "The clipboard is empty. Copy the AI's whole answer first.";
            return;
        }
        _clipboardSeen = text;
        ClipboardHasShader = false;
        PastedReply = text.Length > 200_000 ? text[..200_000] : text;
        await CheckPasted();
    }

    /// <summary>Keeps a pasted shader that only failed a look rule (the user's call).</summary>
    [RelayCommand]
    private void KeepAnyway()
    {
        if (_heldBack is not { } h) return;
        _heldBack = null;
        CanKeepAnyway = false;
        Keep(h.Draft, h.Report, h.Request, h.Model, h.ParentId, design: null, h.Scale);
        SendBackText = null;
        Message = null;
        PastedReply = "";
    }

    /// <summary>
    /// The dashboard came back to the front: if the user copied a new shader answer from their AI chat, offer to check it
    /// (only on the AI-chat route, never reading the clipboard anywhere else).
    /// </summary>
    public void OnWindowActivated()
    {
        if (!IsPaste || IsBusy) return;
        string? text = ReadClipboard();
        if (text is null || text == _clipboardSeen) return;
        _clipboardSeen = text;
        ClipboardHasShader = text.Length < 200_000 && text.Contains("mainImage", StringComparison.Ordinal);
    }

    private static string? ReadClipboard()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
        catch (System.Runtime.InteropServices.COMException) { return null; }   // another app holds the clipboard
    }

    [RelayCommand(CanExecute = nameof(CanCheckPasted))]
    private async Task CheckPasted()
    {
        if (_surface is null) return;
        Message = null;
        SendBackText = null;
        _heldBack = null;
        CanKeepAnyway = false;
        ClipboardHasShader = false;
        ShaderDraft draft;
        try
        {
            draft = ShaderResult.ParseText(PastedReply);
        }
        catch (ShaderAnswerException ex)
        {
            Message = ex.Message;
            return;
        }
        bool refine = Current is { IsDesigned: false } && RefineNote.Trim().Length > 0;
        var request = BuildRequest(refine);
        IsBusy = true;
        Stage = "Checking it runs smoothly…";
        try
        {
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            _surface.BudgetMs = ShaderStudio.BudgetFor(Context.Settings.Current);
            var check = await new ShaderStudio(Gated(_surface), () => _surface?.BudgetMs ?? ShaderStudio.DefaultBudgetMs).CheckAsync(draft.Code, request.Kind, _cts.Token);
            string title = draft.Title == "Untitled" ? TitleFrom(request.Prompt) : draft.Title;
            if (!check.Passed)
            {
                Message = check.Failure switch
                {
                    CheckFailure.Compile => "That code has an error. Send this back to your AI chat:",
                    CheckFailure.Looks => "It runs, but it won't sit well on a desktop. Send this back to your AI chat, or use it anyway:",
                    _ => "That shader didn't pass the check. Send this back to your AI chat:",
                };
                SendBackText = ShaderPrompt.ChatFixMessage(check.Problem!);
                if (check.Failure == CheckFailure.Looks && check.Report is { } report)
                {
                    _heldBack = (draft with { Title = title }, report, request, "pasted", refine ? Current!.Id : null, check.RenderScale);
                    CanKeepAnyway = true;
                }
                return;
            }
            Keep(draft with { Title = title }, check.Report!, request, "pasted", refine ? Current!.Id : null, design: null, check.RenderScale);
            PastedReply = "";
        }
        catch (OperationCanceledException)
        {
            Message = "Stopped.";
        }
        catch (Exception ex) when (IsPreviewFailure(ex))
        {
            Log.Warning(ex, "Studio: the preview couldn't check the shader");
            Message = PreviewDown;
        }
        finally
        {
            IsBusy = false;
            Stage = "";
        }
    }

    private const string PreviewDown = "The Studio preview couldn't start, so the shader can't be checked yet. Try again in a moment.";

    private static bool IsPreviewFailure(Exception ex) => ex is TimeoutException or InvalidOperationException
        or System.Runtime.InteropServices.COMException or Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException;

    private static string TitleFrom(string prompt)
    {
        var words = prompt.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(4).ToArray();
        if (words.Length == 0) return "My shader";
        string t = string.Join(' ', words);
        return char.ToUpperInvariant(t[0]) + t[1..];
    }

    private void Keep(ShaderDraft draft, LabReport report, ShaderRequest request, string model, string? parentId, OverlayDesign? design, double renderScale = 1)
    {
        var project = EnsureProject();
        var entry = _services.History.Add(new StudioEntry
        {
            Id = StudioHistory.NewId(),
            ProjectId = project.Id,
            Kind = request.Kind,
            Prompt = request.Prompt,
            Interactivity = request.Interactivity,
            Palette = request.Palette,
            Speed = request.Speed,
            Title = draft.Title,
            Description = draft.Description,
            Code = draft.Code,
            Mood = draft.Mood,
            UsesPointer = draft.UsesPointer,
            Model = model,
            FrameMs = report.FrameMs,
            RenderScale = renderScale,
            ParentId = parentId,
            Recipe = request.Recipe,
            Music = request.Music,
            Design = design,
        }, report.Thumbnail);
        Project = _services.History.Project(project.Id);
        if (Project is { Named: false } p) ProjectName = p.Name;
        RefineNote = "";
        ShowCode = false;
        IsDesignLive = false;
        Current = entry;
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    /// <summary>Shows a version (its options and idea are loaded too, so Refine builds on it).</summary>
    [RelayCommand]
    private void OpenVersion(StudioHistoryItem? item)
    {
        if (item is null || IsBusy) return;
        ShowVersion(item.Entry);
    }

    private void ShowVersion(StudioEntry e)
    {
        _loadingEntry = true;
        try
        {
            Mode = e.Kind == ShaderKind.Overlay ? StudioMode.Overlay : StudioMode.Wallpaper;
            if (e.Design is { } d) { OverlayWay = OverlayWay.Design; LoadDesign(d); }
            else
            {
                OverlayWay = OverlayWay.Describe;
                LoadRecipe(e);
                Prompt = e.Prompt;
                SelectedInteractivity = Interactivities.FirstOrDefault(i => i.Value == e.Interactivity) ?? Interactivities[0];
                SelectedPalette = Palettes.FirstOrDefault(p => p.Value == e.Palette) ?? Palettes[0];
                SelectedSpeed = Speeds.FirstOrDefault(s => s.Value == e.Speed) ?? Speeds[1];
            }
        }
        finally
        {
            _loadingEntry = false;
        }
        _designTimer.Stop();
        Message = null;
        ShowCode = false;
        IsDesignLive = false;
        Current = e;
    }

    [RelayCommand]
    private void RemoveVersion(StudioHistoryItem? item)
    {
        if (item is null || Project is not { } p) return;
        if (p.PublishedEntryFor(item.Entry.Kind) == item.Entry.Id)
        {
            Message = "That version is the one in your Library or on the Overlays page, so it stays. Publish another version first to remove it.";
            return;
        }
        _services.History.Remove(item.Entry.Id);
        Project = _services.History.Project(p.Id);
        if (Current?.Id == item.Entry.Id) Current = null;
        RefreshVersions();
    }

    /// <summary>Marks the version showing as "the one" (or unmarks it).</summary>
    [RelayCommand]
    private void StarVersion(StudioHistoryItem? item)
    {
        var entry = item?.Entry ?? Current;
        if (entry is null || Project is not { } p) return;
        Project = _services.History.Star(p.Id, entry);
        RefreshVersions();
    }

    /// <summary>Switches between the project's wallpaper and overlay tracks, showing that track's starred or newest version.</summary>
    [RelayCommand]
    private void SwitchTrack(ShaderKind kind)
    {
        if (IsBusy || Kind == kind && IsShaderTab) return;
        var target = Project is { } p ? _services.History.Find(p.StarFor(kind)) ?? _services.History.Versions(p.Id, kind).FirstOrDefault() : null;
        if (target is not null) { ShowVersion(target); return; }
        _loadingEntry = true;
        try
        {
            Current = null;
            Mode = kind == ShaderKind.Overlay ? StudioMode.Overlay : StudioMode.Wallpaper;
            if (kind == ShaderKind.Overlay && HasProjectWallpaper)
            {
                OverlayWay = OverlayWay.Describe;
                MatchWallpaper = true;
                Prompt = "";
            }
        }
        finally
        {
            _loadingEntry = false;
        }
        RefreshVersions();
        Message = kind == ShaderKind.Overlay && HasProjectWallpaper
            ? "Describe an overlay for this wallpaper. It's matched to its colours and mood, and previewed on top of it."
            : null;
        if (IsDesigning) RequestDesign(); else _ = ShowCurrentAsync();
    }

    [RelayCommand]
    private void OpenProject(StudioProjectCard? card)
    {
        if (card is null || IsBusy) return;
        var p = _services.History.Project(card.Project.Id);
        if (p is null) { RefreshProjects(); return; }
        Project = p;
        ProjectName = p.Name;
        Message = null;
        SendBackText = null;
        var first = _services.History.Find(p.WallpaperStar) ?? _services.History.Find(p.OverlayStar)
            ?? _services.History.Versions(p.Id).FirstOrDefault();
        if (first is not null) ShowVersion(first);
        else { Mode = StudioMode.Wallpaper; RefreshVersions(); }
    }

    /// <summary>Opens a project by id (from the Library's "Open in Studio").</summary>
    public void OpenProjectById(string projectId)
    {
        if (_services.History.Project(projectId) is { } p)
            OpenProject(new StudioProjectCard(p, null, 0, 0));
    }

    /// <summary>
    /// The Library's "Open in Studio": the project that published this item, or a new project holding the item's
    /// code as its first version (pasted and older shaders).
    /// </summary>
    public void OpenForLibraryItem(WallpaperItem item)
    {
        var existing = _services.History.Projects.FirstOrDefault(p => p.LibraryItemId == item.Id);
        if (existing is null)
        {
            if (item.ShaderCode is not { Length: > 0 } code) return;
            var project = _services.History.CreateProject(item.Title);
            byte[]? thumb = null;
            string? picture = item.ThumbnailPath ?? (File.Exists(Wallpaper.WallpaperService.CapturedThumbnailPath(_services.Paths, item.Id))
                ? Wallpaper.WallpaperService.CapturedThumbnailPath(_services.Paths, item.Id) : null);
            try { if (picture is not null && File.Exists(picture)) thumb = File.ReadAllBytes(picture); }
            catch (IOException) { }
            var entry = _services.History.Add(new StudioEntry
            {
                Id = StudioHistory.NewId(),
                ProjectId = project.Id,
                Kind = ShaderKind.Wallpaper,
                Prompt = item.Prompt ?? "",
                Title = item.Title,
                Code = code,
                UsesPointer = code.Contains("iPointer", StringComparison.Ordinal) || code.Contains("iTrail", StringComparison.Ordinal)
                    || code.Contains("iClick", StringComparison.Ordinal),
                Model = item.Source == WallpaperSources.GeneratedShader ? item.MadeWith ?? "pasted" : GeneratedShaders.Imported,
            }, thumb);
            // Linked only to a real library item (an included shader opens as an unlinked copy).
            existing = Context.Library.Find(item.Id) is { IsBuiltIn: false }
                ? _services.History.Update(project.Id, p => p with { LibraryItemId = item.Id, LibraryEntryId = entry.Id, Named = true })
                : _services.History.Update(project.Id, p => p with { Named = true });
        }
        if (existing is not null) OpenProjectById(existing.Id);
    }

    [RelayCommand]
    private void RenameProject()
    {
        string? clean = StudioProject.CleanName(ProjectName);
        if (clean is null) { ProjectName = Project?.Name ?? ""; return; }
        ProjectName = clean;
        if (Project is not { } p || p.Name == clean && p.Named) return;
        Project = _services.History.Rename(p.Id, clean);
        // The published items carry the project's name.
        if (Project is { } now) SyncPublishedNames(now);
    }

    partial void OnProjectNameChanged(string value) => OnPropertyChanged(nameof(ProjectTitle));
    public string ProjectTitle => ProjectName.Length > 0 ? ProjectName : "New project";

    [RelayCommand]
    private void DeleteProject(StudioProjectCard? card)
    {
        if (card is null) return;
        var p = card.Project;
        string kept = p.IsPublished ? " What you added to your Library or Overlays stays there." : "";
        var answer = System.Windows.MessageBox.Show($"Delete the project “{p.Name}” and all its versions?{kept}", "Delete project",
            System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.Cancel);
        if (answer != System.Windows.MessageBoxResult.OK) return;
        _services.History.DeleteProject(p.Id);
        if (Project?.Id == p.Id) CloseProject();
        // A draft overlay being tried from this project goes with it (published ones stay).
        string draftId = GeneratedShaders.ProjectDraftOverlayId(p.Id);
        if (Context.Settings.Current.CustomOverlays.TryGetValue(draftId, out var o) && o.IsDraft)
            Context.Settings.Update(s => TurnOffOverlay(s with { CustomOverlays = s.CustomOverlays.Where(kv => kv.Key != draftId).ToDictionary(kv => kv.Key, kv => kv.Value) }, draftId));
        RefreshProjects();
    }

    private static AppSettings TurnOffOverlay(AppSettings s, string id) => s with
    {
        Interactive = s.Interactive.Style == id ? s.Interactive with { Style = InteractiveSettings.Off } : s.Interactive,
        OverlayLayers = s.OverlayLayers.Where(l => l.Style != id).ToList(),
        OverlayFor = s.OverlayFor.Where(kv => kv.Value != id).ToDictionary(kv => kv.Key, kv => kv.Value),
    };

    [RelayCommand]
    private void RenameProjectCard(StudioProjectCard? card)
    {
        if (card is null) return;
        OpenProject(card);
        RenameRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The page focuses the project name box.</summary>
    public event EventHandler? RenameRequested;

    private StudioProject EnsureProject()
    {
        if (Project is { } open && _services.History.Project(open.Id) is { } fresh) return fresh;
        var created = _services.History.CreateProject(StudioProject.CleanName(ProjectName));
        Project = created;
        if (ProjectName.Length == 0) ProjectName = created.Named ? created.Name : "";
        return created;
    }

    partial void OnProjectChanged(StudioProject? value) => NotifyProjectState();

    private void NotifyProjectState()
    {
        foreach (var name in new[]
        {
            nameof(InProject), nameof(ProjectWallpaper), nameof(ProjectOverlay), nameof(HasProjectWallpaper), nameof(HasProjectOverlay),
            nameof(CanMatchWallpaper), nameof(WallpaperVersionCount), nameof(OverlayVersionCount), nameof(WallpaperTrackLabel),
            nameof(OverlayTrackLabel), nameof(IsStarred), nameof(PublishLabel), nameof(CanPublish), nameof(PublishHint), nameof(CanUseBoth),
        })
            OnPropertyChanged(name);
        PublishCommand.NotifyCanExecuteChanged();
    }

    private void RefreshVersions()
    {
        Versions.Clear();
        if (Project is { } p)
            foreach (var v in _services.History.Versions(p.Id, Kind))
                Versions.Add(new StudioHistoryItem(v, p.StarFor(v.Kind) == v.Id, p.PublishedEntryFor(v.Kind) == v.Id, Current?.Id == v.Id));
        OnPropertyChanged(nameof(HasVersions));
        NotifyProjectState();
    }

    private void RefreshProjects()
    {
        Projects.Clear();
        foreach (var p in _services.History.Projects)
        {
            var versions = _services.History.Versions(p.Id);
            if (versions.Count == 0 && !p.IsPublished && Project?.Id != p.Id) continue;   // nothing in it yet
            var cover = _services.History.Find(p.WallpaperStar) ?? versions.FirstOrDefault(v => v.Kind == ShaderKind.Wallpaper)
                ?? _services.History.Find(p.OverlayStar) ?? versions.FirstOrDefault();
            Projects.Add(new StudioProjectCard(p, cover, versions.Count(v => v.Kind == ShaderKind.Wallpaper), versions.Count(v => v.Kind == ShaderKind.Overlay)));
        }
        OnPropertyChanged(nameof(HasProjects));
    }

    private void LoadRecipe(StudioEntry e)
    {
        MusicOn = e.Music is not null;
        if (e.Music is { } m)
        {
            SelectedReactsTo = ReactsToChoices.FirstOrDefault(c => c.Value == m.ReactsTo) ?? ReactsToChoices[3];
            SelectedReactsBy = ReactsByChoices.FirstOrDefault(c => c.Value == m.ReactsBy) ?? ReactsByChoices[0];
        }
        if (e.Recipe is { } r)
        {
            UseRecipe = true;
            (RecipeSubject, RecipeMotion, RecipeMood, RecipeLight, RecipeDetail, RecipeAvoid) =
                (r.Subject ?? "", r.Motion ?? "", r.Mood ?? "", r.Light ?? "", r.Detail ?? "", r.Avoid ?? "");
        }
        else
        {
            UseRecipe = false;
            Prompt = e.Prompt;
        }
    }

    [RelayCommand]
    private void StartReport()
    {
        ReportNote = "";
        ReportIncludeDetails = false;
        ReportReason = ReportReasons[0];
        IsReporting = Current is { IsDesigned: false };
    }

    /// <summary>Opens a pre-filled GitHub issue in the browser; Wavelit itself sends nothing.</summary>
    [RelayCommand]
    private void SendReport()
    {
        if (Current is not { } c) return;
        string? details = ReportIncludeDetails ? $"Prompt: {c.Prompt}\n\n{c.Code}" : null;
        string url = ContentReport.IssueUrl(ReportReason.Value, ReportNote, c.Title, GeneratedShaders.MadeWith(c.Model) ?? "ai-chat", details,
            typeof(StudioViewModel).Assembly.GetName().Version?.ToString() ?? "dev");
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            Context.Notify("Report opened", "Your browser shows the report. Nothing is sent until you submit it there. Thank you.", NoticeLevel.Success);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warning(ex, "Couldn't open the report page");
            Context.Notify("Couldn't open your browser", ContentReport.IssuesUrl, NoticeLevel.Warning);
        }
        IsReporting = false;
    }

    [RelayCommand]
    private void CancelReport() => IsReporting = false;

    /// <summary>Adds the version showing to the Library or the Overlays page, or updates what the project published there.</summary>
    [RelayCommand(CanExecute = nameof(CanPublish))]
    private void Publish()
    {
        if (CurrentWithParams is not { } c) return;
        if (c.Kind == ShaderKind.Wallpaper)
        {
            bool update = Project?.LibraryItemId is not null;
            var item = PublishWallpaper(c, asNew: false);
            Context.Notify(update ? "Updated in your Library" : "Added to your Library",
                update ? $"“{item.Title}” now shows this version everywhere it's used." : $"“{item.Title}” is in your Library, under Made by you.", NoticeLevel.Success);
        }
        else
        {
            bool update = Project?.OverlayId is not null;
            var id = PublishOverlay(c, draft: false);
            Context.Notify(update ? "Overlay updated" : "Added to Overlays",
                $"“{Context.Settings.Current.CustomOverlays[id].Title}” is on the Overlays page, ready to turn on or stack.", NoticeLevel.Success);
        }
        RefreshVersions();
    }

    /// <summary>Adds this wallpaper version as a separate Library item (the project's own item is left as it is).</summary>
    [RelayCommand]
    private void SaveAsNewWallpaper()
    {
        if (CurrentWithParams is not { Kind: ShaderKind.Wallpaper } c) return;
        var item = PublishWallpaper(c, asNew: true);
        Context.Notify("Saved as a new wallpaper", $"“{item.Title}” is in your Library.", NoticeLevel.Success);
    }

    /// <summary>
    /// Puts the version showing on the desktop: a wallpaper goes into the Library (as Add to Library would) and is set;
    /// with "and its overlay", the project's overlay becomes that wallpaper's own overlay. An overlay is tried as a draft
    /// until it's added to Overlays.
    /// </summary>
    [RelayCommand]
    private void UseOnDesktop()
    {
        if (CurrentWithParams is not { } c) return;
        if (c.Kind == ShaderKind.Overlay) { TryOverlayOnDesktop(); return; }
        var item = PublishWallpaper(c, asNew: false);
        Context.Actions.Assign(item.Id, Context.TargetMonitorId);
        if (WithOverlay && CanUseBoth && ProjectOverlay is { } overlay)
        {
            string id = Project is { OverlayId: { } published } pp && pp.OverlayEntryId == overlay.Id ? published : PublishOverlay(overlay, draft: true);
            Context.Settings.Update(s => s with { OverlayFor = new Dictionary<string, string>(s.OverlayFor) { [item.Id] = id } });
            Context.Notify("Wallpaper and overlay on", $"“{item.Title}” is your wallpaper, with its own overlay on top. They stay together.", NoticeLevel.Success);
        }
        else
        {
            Context.Notify("Wallpaper set", $"“{item.Title}” is now your wallpaper. It's in your Library too.", NoticeLevel.Success);
        }
        RefreshVersions();
    }

    /// <summary>Turns the overlay version showing on over the wallpaper: published if the project published one, else a draft.</summary>
    private void TryOverlayOnDesktop()
    {
        if (CurrentWithParams is not { Kind: ShaderKind.Overlay } c) return;
        bool published = Project?.OverlayId is not null && Project.OverlayEntryId == c.Id;
        string id = published ? Project!.OverlayId! : PublishOverlay(c, draft: true);
        Context.Settings.Update(s => s with { Interactive = s.Interactive with { Style = id } });
        string title = Context.Settings.Current.CustomOverlays.TryGetValue(id, out var o) ? o.Title : c.Title;
        Context.Notify("Overlay on", o?.IsDraft == true
            ? $"Trying “{title}” over your wallpaper. It's a draft: add it to Overlays to keep it on the Overlays page."
            : $"“{title}” is over your wallpaper.", NoticeLevel.Success);
        RefreshVersions();
    }

    private WallpaperItem PublishWallpaper(StudioEntry c, bool asNew)
    {
        var p = EnsureProject();
        WallpaperItem item;
        if (asNew)
        {
            item = GeneratedShaders.CreateItem(_services.Paths, c);
            item = Context.Library.Upsert(item with { Title = p.Name });
        }
        else
        {
            string id = p.LibraryItemId ?? GeneratedShaders.ProjectItemId(p.Id);
            item = Context.Library.Upsert(GeneratedShaders.CreateItem(_services.Paths, c, id, p.Name));
            Project = _services.History.Update(p.Id, x => x with { LibraryItemId = id, LibraryEntryId = c.Id, UpdatedAt = DateTimeOffset.UtcNow });
            if (p.LibraryItemId is not null)
            {
                // A frame captured from the old version would hide the new picture.
                try { File.Delete(Wallpaper.WallpaperService.CapturedThumbnailPath(_services.Paths, id)); } catch (IOException) { }
                Context.Wallpapers.Reload(id);   // it may be on the desktop with the old code
            }
        }
        Context.Settings.Update(s => c.Params is { } chosen
            ? s with { ParamsFor = new Dictionary<string, double[]>(s.ParamsFor) { [item.Id] = chosen } }
            : s with { ParamsFor = s.ParamsFor.Where(kv => kv.Key != item.Id).ToDictionary(kv => kv.Key, kv => kv.Value) });
        return item;
    }

    /// <summary>
    /// Writes the project's overlay and returns its id: a draft under the project's draft id (never touching what was
    /// published), or kept on the Overlays page under its own id. Keeping the version being tried moves the desktop
    /// over to the kept one, so the draft goes away by itself.
    /// </summary>
    private string PublishOverlay(StudioEntry c, bool draft)
    {
        var p = EnsureProject();
        string draftId = GeneratedShaders.ProjectDraftOverlayId(p.Id);
        string id = draft ? draftId : p.OverlayId ?? GeneratedShaders.ProjectOverlayId(p.Id);
        var overlay = GeneratedShaders.CreateOverlay(_services.Paths, c, id, p.Name, draft);
        Context.Settings.Update(s =>
        {
            var next = s with { CustomOverlays = new Dictionary<string, CustomOverlay>(s.CustomOverlays) { [id] = overlay } };
            if (!draft && s.CustomOverlays.TryGetValue(draftId, out var tried) && tried.Code == c.Code) next = Swap(next, draftId, id);
            return next;
        });
        if (!draft) Project = _services.History.Update(p.Id, x => x with { OverlayId = id, OverlayEntryId = c.Id, UpdatedAt = DateTimeOffset.UtcNow });
        return id;
    }

    private static AppSettings Swap(AppSettings s, string from, string to) => s with
    {
        Interactive = s.Interactive.Style == from ? s.Interactive with { Style = to } : s.Interactive,
        OverlayLayers = s.OverlayLayers.Select(l => l.Style == from ? l with { Style = to } : l).ToList(),
        OverlayFor = s.OverlayFor.ToDictionary(kv => kv.Key, kv => kv.Value == from ? to : kv.Value),
    };

    /// <summary>After a rename, the Library item and the overlay carry the new name.</summary>
    private void SyncPublishedNames(StudioProject p)
    {
        if (p.LibraryItemId is { } li && Context.Library.Find(li) is { } item && item.Title != p.Name)
            Context.Library.Upsert(item with { Title = p.Name });
        foreach (string oid in new[] { p.OverlayId ?? GeneratedShaders.ProjectOverlayId(p.Id), GeneratedShaders.ProjectDraftOverlayId(p.Id) })
            if (Context.Settings.Current.CustomOverlays.TryGetValue(oid, out var o) && o.Title != p.Name)
                Context.Settings.Update(s => s with { CustomOverlays = new Dictionary<string, CustomOverlay>(s.CustomOverlays) { [oid] = o with { Title = p.Name } } });
    }

    [RelayCommand]
    private void CopyChatPrompt() => CopyText(ChatPrompt, "Prompt copied", "Paste it into your AI chat, then paste the answer below.");

    [RelayCommand]
    private void CopySendBack()
    {
        if (SendBackText is { } t) CopyText(t, "Copied", "Paste it into your AI chat, then paste its new answer below.");
    }

    [RelayCommand]
    private void CopyCode()
    {
        if (Current is { } c) CopyText(c.Code, "Code copied", "The shader's GLSL is on the clipboard.");
    }

    private void CopyText(string text, string title, string message)
    {
        try
        {
            Clipboard.SetText(text);
            Context.Notify(title, message, NoticeLevel.Success);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Context.Notify("Couldn't copy", "Another app is using the clipboard. Try again.", NoticeLevel.Warning);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Context.StudioRequested -= OnStudioRequested;
        _designTimer.Stop();
        _surface = null;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        Picture.Dispose();
    }
}

/// <summary>What the Studio needs from the app (one per process).</summary>
public sealed class ShaderStudioServices(ClaudeShaderAuthor claude, CloudflareShaderAuthor cloudflare, StudioHistory history, ContentGuard guard, AppPaths paths)
{
    public ClaudeShaderAuthor Claude { get; } = claude;
    public CloudflareShaderAuthor Cloudflare { get; } = cloudflare;
    public StudioHistory History { get; } = history;
    public ContentGuard Guard { get; } = guard;
    public AppPaths Paths { get; } = paths;
}

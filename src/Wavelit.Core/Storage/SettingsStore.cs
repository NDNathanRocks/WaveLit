using System.Text.Json.Serialization;
using Wavelit.Core.Desktop;
using Wavelit.Core.Library;
using Wavelit.Core.Playback;

namespace Wavelit.Core.Storage;

[JsonConverter(typeof(JsonStringEnumConverter<VideoScaling>))]
public enum VideoScaling { Fill, Fit, Stretch }

/// <summary>The dashboard's look. System follows Windows' app mode (Settings → Personalization → Colors).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AppTheme>))]
public enum AppTheme { Dark, Light, System }

public sealed record AppSettings
{
    public const int CurrentSchema = 3;
    public int SchemaVersion { get; init; } = CurrentSchema;
    public bool FirstRunCompleted { get; init; }

    public DisplayAssignments Displays { get; init; } = new();
    /// <summary>Framing-editor choices, keyed by <see cref="MediaFraming.Key"/>.</summary>
    public Dictionary<string, MediaFraming> Framings { get; init; } = new();
    /// <summary>Extend fine-tuning: physical-size matching and bezel gap.</summary>
    public CanvasOptions Canvas { get; init; } = new();
    /// <summary>Arrangement remembered per monitor setup (<see cref="SetupMemory.Signature"/>).</summary>
    public Dictionary<string, DisplayAssignments> Setups { get; init; } = new();
    public DayNightSchedule DayNight { get; init; } = new();
    /// <summary>The interactive layer over every wallpaper (off by default).</summary>
    public InteractiveSettings Interactive { get; init; } = new();
    /// <summary>More overlays stacked above <see cref="Interactive"/>, bottom first (at most <see cref="MaxOverlayLayers"/>).</summary>
    public IReadOnlyList<InteractiveSettings> OverlayLayers { get; init; } = [];
    public const int MaxOverlayLayers = 3;
    public AudioSettings Audio { get; init; } = new();
    /// <summary>Desktop page: widgets on the wallpaper and the taskbar (plan §22).</summary>
    public Wavelit.Core.Desktop.DesktopSettings Desktop { get; init; } = new();
    /// <summary>Overlay styles chosen for single wallpapers (item id → style), overriding <see cref="Interactive"/>.</summary>
    public Dictionary<string, string> OverlayFor { get; init; } = new();
    public PlaybackRules Rules { get; init; } = new();
    /// <summary>Overlays made in the Studio (id with <see cref="InteractiveSettings.CustomPrefix"/> → overlay).</summary>
    public Dictionary<string, CustomOverlay> CustomOverlays { get; init; } = new();
    /// <summary>Slider values chosen for Studio wallpapers (item id → values; plan §21.5).</summary>
    public Dictionary<string, double[]> ParamsFor { get; init; } = new();
    /// <summary>Looks the user saved by name (round 13; at most <see cref="Preset.Max"/>).</summary>
    public IReadOnlyList<Preset> Presets { get; init; } = [];
    /// <summary>Library folders the user made (round 14; at most <see cref="LibraryFolder.Max"/>).</summary>
    public IReadOnlyList<LibraryFolder> LibraryFolders { get; init; } = [];
    /// <summary>Library items marked as favourites (item ids).</summary>
    public IReadOnlyList<string> Favourites { get; init; } = [];
    /// <summary>Included shaders the user hid from the Library (they can't be deleted).</summary>
    public IReadOnlyList<string> HiddenBuiltIns { get; init; } = [];
    public LibrarySort LibrarySort { get; init; } = LibrarySort.Recent;
    /// <summary>The Claude model the Studio uses (see <c>ClaudeShaderAuthor.Models</c>).</summary>
    public string StudioModel { get; init; } = "claude-opus-5-5";

    /// <summary>Motion: 60 = Pristine (default), 30 = Balanced, 15 = Saver. Paced to the display's refresh.</summary>
    public int ShaderFpsCap { get; init; } = 60;
    public double ShaderRenderScale { get; init; } = 0.75;
    public VideoScaling VideoScaling { get; init; } = VideoScaling.Fill;
    public bool SmoothLoop { get; init; } = true;
    public bool Muted { get; init; } = true;
    public int Volume { get; init; } = 40;

    public bool StartWithWindows { get; init; }
    /// <summary>The dashboard's theme (the wallpaper and its widgets are never themed).</summary>
    public AppTheme Theme { get; init; } = AppTheme.Dark;
    /// <summary>The user asked for the Local AI pack; an interrupted download resumes at the next start.</summary>
    public bool LocalAiWanted { get; init; }
    public int CacheLimitGb { get; init; } = 5;

    public AppSettings Normalize()
    {
        var s = Migrate();
        // Draft overlays (tried from a Studio project) live only while something uses them.
        var used = UsedOverlayIds(s);
        var custom = (s.CustomOverlays ?? new())
            .Where(kv => InteractiveSettings.IsCustom(kv.Key) && kv.Value is { Code.Length: > 0 } && (!kv.Value.IsDraft || used.Contains(kv.Key)))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        return LibraryOrganizer.Normalize(s) with
        {
            CustomOverlays = custom,
            StudioModel = string.IsNullOrWhiteSpace(s.StudioModel) ? "claude-opus-5-5" : s.StudioModel,
            ShaderFpsCap = Math.Clamp(s.ShaderFpsCap, 10, 144),
            ShaderRenderScale = Math.Clamp(s.ShaderRenderScale, 0.25, 1.0),
            Volume = Math.Clamp(s.Volume, 0, 100),
            CacheLimitGb = Math.Clamp(s.CacheLimitGb, 1, 200),
            Theme = Enum.IsDefined(s.Theme) ? s.Theme : AppTheme.Dark,
            Displays = s.Displays ?? new(),
            Rules = s.Rules ?? new(),
            Framings = s.Framings ?? new(),
            Canvas = (s.Canvas ?? new()).Normalize(),
            Setups = s.Setups ?? new(),
            DayNight = s.DayNight ?? new(),
            Interactive = (s.Interactive ?? new()).Normalize(custom.Keys),
            OverlayLayers = (s.OverlayLayers ?? []).Where(l => l is not null).Select(l => l.Normalize(custom.Keys))
                .Where(l => l.IsOn).Take(MaxOverlayLayers).ToList(),
            Audio = (s.Audio ?? new()).Normalize(),
            Desktop = (s.Desktop ?? new()).Normalize(),
            ParamsFor = (s.ParamsFor ?? new()).Where(kv => kv.Value is { Length: <= 4 } v && v.All(double.IsFinite)).ToDictionary(kv => kv.Key, kv => kv.Value),
            OverlayFor = (s.OverlayFor ?? new()).Where(kv => InteractiveSettings.IsKnown(kv.Value, custom.Keys)).ToDictionary(kv => kv.Key, kv => kv.Value),
            Presets = (s.Presets ?? [])
                .Where(p => p is not null && Preset.IsValidId(p.Id) && Preset.CleanName(p.Name) is not null && p.Look is not null)
                .DistinctBy(p => p.Id)
                .Take(Preset.Max)
                .Select(p => p with { Name = Preset.CleanName(p.Name)!, Look = p.Look.Normalize(custom.Keys) })
                .ToList(),
        };
    }

    /// <summary>Every overlay id the desktop, a layer, a single wallpaper or a preset uses.</summary>
    public static HashSet<string> UsedOverlayIds(AppSettings s)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        void Add(InteractiveSettings? i) { if (i?.Style is { } st) used.Add(st); }
        Add(s.Interactive);
        foreach (var l in s.OverlayLayers ?? []) Add(l);
        foreach (var v in (s.OverlayFor ?? new()).Values) used.Add(v);
        foreach (var p in s.Presets ?? [])
        {
            if (p?.Look is not { } look) continue;
            Add(look.Interactive);
            foreach (var l in look.OverlayLayers ?? []) Add(l);
            foreach (var v in (look.OverlayFor ?? new()).Values) used.Add(v);
        }
        return used;
    }

    private AppSettings Migrate()
    {
        var s = this;
        // v2: "Extend" became the default arrangement; v1 only defaulted to Duplicate.
        if (s.SchemaVersion < 2 && s.Displays is { Layout: DisplayLayout.Duplicate } d)
            s = s with { Displays = d with { Layout = DisplayLayout.Span } };
        // v3: smooth (Pristine) motion became the default; the old 30 fps default moves up with it.
        if (s.SchemaVersion < 3 && s.ShaderFpsCap == 30)
            s = s with { ShaderFpsCap = 60 };
        return s with { SchemaVersion = Math.Max(s.SchemaVersion, CurrentSchema) };
    }
}

/// <summary>An overlay written in the Studio. Its GLSL runs after the shared overlay helpers (Web/interact.js).</summary>
/// <param name="Params">Its slider values (null = the defaults it declares).</param>
/// <param name="Model">The AI that wrote it (provenance; "Made with AI").</param>
/// <param name="IsDraft">Being tried from a Studio project (round 14): hidden from the Overlays page and its pickers,
/// and dropped as soon as nothing uses it. "Add to Overlays" clears it.</param>
public sealed record CustomOverlay(string Title, string Code, bool UsesPointer, string? ThumbnailPath = null, string? Prompt = null,
    IReadOnlyList<double>? Params = null, string? Model = null, bool IsDraft = false);

/// <summary>Thread-safe settings holder. Every update is persisted immediately (atomic write).</summary>
public sealed class SettingsStore
{
    private readonly string _path;
    private readonly Lock _gate = new();
    private AppSettings _current;

    public SettingsStore(AppPaths paths)
    {
        _path = paths.SettingsFile;
        _current = (JsonFile.Read<AppSettings>(_path) ?? new AppSettings()).Normalize();
    }

    public event EventHandler<AppSettings>? Changed;

    public AppSettings Current
    {
        get { lock (_gate) return _current; }
    }

    public AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        AppSettings next;
        lock (_gate)
        {
            next = change(_current).Normalize();
            if (next == _current) return next;
            _current = next;
            JsonFile.Write(_path, next);
        }
        Changed?.Invoke(this, next);
        return next;
    }
}

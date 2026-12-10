using System.Text.Json;
using System.Text.RegularExpressions;
using Wavelit.Core.Desktop;
using Wavelit.Core.Library;

namespace Wavelit.Core.Storage;

/// <summary>
/// The whole look of the desktop (round 13): the wallpaper on each display, the overlays (main, layers and
/// per-wallpaper choices) and the widgets. Presets store one; "Undo setup" restores one. Keeping both on this one
/// type means they can never disagree about what "the look" is.
/// </summary>
public sealed record LookSnapshot
{
    public DisplayAssignments Displays { get; init; } = new();
    public InteractiveSettings Interactive { get; init; } = new();
    public IReadOnlyList<InteractiveSettings> OverlayLayers { get; init; } = [];
    public Dictionary<string, string> OverlayFor { get; init; } = new();
    public bool WidgetsOn { get; init; }
    public IReadOnlyList<DesktopWidget>? Widgets { get; init; }
    public string WidgetTheme { get; init; } = "halo";
    public bool FollowCursor { get; init; }
    public bool PulseWithMusic { get; init; }

    public static LookSnapshot Of(AppSettings s) => new()
    {
        Displays = s.Displays,
        Interactive = s.Interactive,
        OverlayLayers = s.OverlayLayers,
        OverlayFor = new Dictionary<string, string>(s.OverlayFor),
        WidgetsOn = s.Desktop.WidgetsOn,
        Widgets = s.Desktop.Widgets,
        WidgetTheme = s.Desktop.Theme,
        FollowCursor = s.Desktop.FollowCursor,
        PulseWithMusic = s.Desktop.PulseWithMusic,
    };

    /// <summary>The settings with this look; everything else (theme, taskbar, weather city, timer…) stays.</summary>
    public AppSettings ApplyTo(AppSettings s, bool wallpapers = true) => s with
    {
        Displays = wallpapers ? Displays : s.Displays,
        Interactive = Interactive,
        OverlayLayers = OverlayLayers,
        OverlayFor = new Dictionary<string, string>(OverlayFor),
        Desktop = s.Desktop with
        {
            WidgetsOn = WidgetsOn, Widgets = Widgets, Theme = WidgetTheme, FollowCursor = FollowCursor, PulseWithMusic = PulseWithMusic,
        },
    };

    /// <summary>The library items this look shows (shared and per display).</summary>
    public IEnumerable<string> ItemIds => new[] { Displays.SharedItemId }.Concat(Displays.PerDisplay.Values).OfType<string>().Distinct();

    /// <summary>Same look as <paramref name="s"/> (compared by value; lists and maps included). Both sides are
    /// normalized already (settings and stored presets are).</summary>
    public bool Matches(AppSettings s) => KeyOf(s) == Key;

    /// <summary>A value key for the look of <paramref name="s"/>: compute once, compare with many presets' <see cref="Key"/>.</summary>
    public static string KeyOf(AppSettings s) => Json(Of(s));

    // Cached outside the record: a field would be copied by `with` and go stale.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LookSnapshot, string> Keys = new();
    /// <summary>This look's value key (cached per instance; records are immutable).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Key => Keys.GetValue(this, l => Json(l));

    private static string Json(LookSnapshot l) => JsonSerializer.Serialize(l with
    {
        // Maps compare by content, not insertion order.
        OverlayFor = l.OverlayFor.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value),
        Displays = l.Displays with { PerDisplay = l.Displays.PerDisplay.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value) },
    });

    public LookSnapshot Normalize(IEnumerable<string> customIds)
    {
        var custom = customIds.ToList();
        return this with
        {
            Displays = Displays ?? new(),
            Interactive = (Interactive ?? new()).Normalize(custom),
            OverlayLayers = (OverlayLayers ?? []).Where(l => l is not null).Select(l => l.Normalize(custom))
                .Where(l => l.IsOn).Take(AppSettings.MaxOverlayLayers).ToList(),
            OverlayFor = (OverlayFor ?? new()).Where(kv => InteractiveSettings.IsKnown(kv.Value, custom)).ToDictionary(kv => kv.Key, kv => kv.Value),
            Widgets = Widgets?.Where(w => w is not null).Select(w => w.Normalize()).Take(DesktopSettings.MaxWidgets).ToList(),
            WidgetTheme = string.IsNullOrWhiteSpace(WidgetTheme) ? "custom" : WidgetTheme,
        };
    }
}

/// <summary>A look the user saved by name, to switch to by mood (Home page and the tray menu).</summary>
/// <param name="Id">Stable id; also names its preview picture (presets/&lt;id&gt;.jpg).</param>
public sealed partial record Preset(string Id, string Name, DateTime CreatedUtc, LookSnapshot Look)
{
    public const int Max = 24, MaxName = 40;

    public static string NewId() => "p" + Guid.NewGuid().ToString("N")[..10];

    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    /// <summary>Trims the name to one line of at most <see cref="MaxName"/> characters; null when nothing is left.</summary>
    public static string? CleanName(string? name)
    {
        string n = Regex.Replace(name ?? "", @"\s+", " ").Trim();
        if (n.Length > MaxName) n = n[..MaxName].TrimEnd();
        return n.Length == 0 ? null : n;
    }

    [GeneratedRegex("^p[0-9a-f]{10}$")]
    private static partial Regex IdPattern();
}

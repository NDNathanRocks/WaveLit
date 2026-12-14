using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wavelit.Core.Storage;

namespace Wavelit.App.Dashboard.ViewModels;

/// <summary>One card in the overlay gallery (a built-in style, or one made in the Studio).</summary>
public sealed partial class OverlayCard(string id, string name, string description, string? thumbnailPath = null) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Description { get; } = description;
    public bool IsCustom => InteractiveSettings.IsCustom(Id);
    /// <summary>A Studio draft that's on right now; not offered as a layer.</summary>
    public bool IsDraft { get; init; }
    public ImageSource? Thumbnail { get; } = LoadThumbnail(id, thumbnailPath);
    [ObservableProperty] private bool _isSelected;

    public override string ToString() => Name; // what screen readers announce

    private static ImageSource? LoadThumbnail(string id, string? path)
    {
        if (InteractiveSettings.IsCustom(id) && (path is null || !System.IO.File.Exists(path))) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = path is not null ? new Uri(path) : new Uri($"pack://application:,,,/Assets/Overlays/{id}.jpg");
            image.CacheOption = BitmapCacheOption.OnLoad;
            // A project republishes its overlay under the same id (and picture path): never show a stale picture.
            if (path is not null) image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is System.IO.IOException or NotSupportedException or UriFormatException)
        {
            return null;
        }
    }
}

/// <summary>
/// Overlays: a gallery of subtle layers that go over any wallpaper (plan §17.4). "None" is the default.
/// The style can apply to every wallpaper or only to the one showing now; the other controls are shared.
/// Changes apply live, so the desktop itself is the preview.
/// </summary>
public sealed partial class OverlaysViewModel : ObservableObject, IDisposable
{
    private bool _syncing;

    private readonly AppPaths _paths;

    public OverlaysViewModel(DashboardContext context, AppPaths paths)
    {
        _paths = paths;
        Context = context;
        _builtIn = BuiltInCards();
        foreach (var c in _builtIn) Cards.Add(c);
        context.Settings.Changed += OnSettingsChanged;
        Sync();
    }

    /// <summary>The built-in overlay styles as gallery cards (also used by the Studio's "Bring a picture to life").</summary>
    public static IReadOnlyList<OverlayCard> BuiltInCards() =>
    [
        new(InteractiveSettings.Off, "None", "Just your wallpaper."),
        new("stardust", "Stardust", "Drifting dust in three depths, with a rare glint; it parts around your cursor."),
        new("fireflies", "Fireflies", "Warm glows that breathe, gather and circle the cursor."),
        new("constellation", "Constellation", "Faint stars that link up as you pass."),
        new("ripples", "Ripples", "Lenses of water spread from where the cursor passes."),
        new("petals", "Petals", "Sakura tumbling on a breeze; the cursor makes a gust."),
        new("snowfall", "Snowfall", "Snow in three depths on a gusting wind; it eddies around the cursor."),
        new("embers", "Embers", "Sparks that rise, cool from gold to red and swirl as you move."),
        new("bokeh", "Bokeh", "Out-of-focus lights in three depths that drift out of your way."),
        new("halo", "Halo", "A lantern light with a lens ring that follows the cursor."),
        new("silk", "Silk trail", "The cursor draws a fading ribbon of light."),
        new("aurora", "Aurora veil", "Two faint curtains of light that sway away from the cursor."),
        new("cinematic", "Cinematic", "Film grain, a gentle vignette and a warm light leak."),
        new("resonance", "Resonant Stardust", "Music: dust that buzzes, ripples on the beat and gathers into patterns."),
        new("lightrays", "Light rays", "Soft shafts of light with dust drifting in them; they lean towards the cursor."),
        new("droplets", "Droplets", "Water on misted glass; the cursor wipes a clear streak that fogs back."),
        new("velocity", "Velocity", "Speed streaks rushing to the edges; they bend around the cursor."),
        new("sparks", "Arc sparks", "Electric arcs that crackle and reach for the cursor; a click discharges."),
        ];

    private readonly IReadOnlyList<OverlayCard> _builtIn;

    public DashboardContext Context { get; }
    /// <summary>The built-in styles, then the user's Studio overlays (newest last).</summary>
    public ObservableCollection<OverlayCard> Cards { get; } = [];

    private readonly Dictionary<string, CustomOverlay> _shownCustom = [];

    /// <summary>
    /// Keeps the Studio overlays in the gallery in step with settings. Drafts (tried from a Studio project) appear
    /// only while they're on, labelled as drafts; a project that updates its overlay replaces its card.
    /// </summary>
    private void SyncCustomCards()
    {
        var custom = Context.Settings.Current.CustomOverlays;
        foreach (var card in Cards.Where(c => c.IsCustom).ToList())
        {
            if (custom.TryGetValue(card.Id, out var now) && _shownCustom.TryGetValue(card.Id, out var shown) && shown == now) continue;
            Cards.Remove(card);
            _shownCustom.Remove(card.Id);
        }
        foreach (var (id, overlay) in custom)
        {
            if (_shownCustom.ContainsKey(id)) continue;
            string description = overlay.IsDraft
                ? "Draft from the Studio. Add it to Overlays from its project to keep it."
                : "Made in Studio" + (overlay.Prompt is { Length: > 0 } p ? ": " + p : ".");
            Cards.Add(new OverlayCard(id, overlay.IsDraft ? overlay.Title + " (draft)" : overlay.Title, description, overlay.ThumbnailPath) { IsDraft = overlay.IsDraft });
            _shownCustom[id] = overlay;
        }
    }

    [RelayCommand]
    private void RemoveCustom(OverlayCard? card)
    {
        if (card is not { IsCustom: true }) return;
        string? thumb = Context.Settings.Current.CustomOverlays.TryGetValue(card.Id, out var o) ? o.ThumbnailPath : null;
        // Normalize turns any use of a missing overlay off (globally and per wallpaper).
        Context.Settings.Update(s => s with { CustomOverlays = s.CustomOverlays.Where(kv => kv.Key != card.Id).ToDictionary(kv => kv.Key, kv => kv.Value) });
        if (thumb is not null && System.IO.Path.GetFullPath(thumb).StartsWith(_paths.Creations + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            try { System.IO.File.Delete(thumb); } catch (System.IO.IOException) { }
        }
    }

    public static IReadOnlyList<Choice> Colors { get; } =
    [
        new("auto", "Natural"),
        new("#FFFFFF", "White"),
        new("#FFD27A", "Warm gold"),
        new("#9FD8FF", "Ice blue"),
        new("#FF9EC4", "Rose"),
        new("#9DF5C9", "Mint"),
        new("#C7A6FF", "Violet"),
    ];

    public static IReadOnlyList<Choice> Responses { get; } =
    [
        new(InteractiveSettings.None, "Still: ignores the cursor"),
        new(InteractiveSettings.Gentle, "Gentle"),
        new(InteractiveSettings.Playful, "Playful"),
    ];

    [ObservableProperty] private OverlayCard? _selectedCard;
    /// <summary>True: the selected style applies only to the wallpaper showing now.</summary>
    [ObservableProperty] private bool _onlyThisWallpaper;

    private InteractiveSettings S => Context.Settings.Current.Interactive;
    private void Update(Func<InteractiveSettings, InteractiveSettings> change)
        => Context.Settings.Update(s => s with { Interactive = change(s.Interactive).Normalize() });

    /// <summary>The wallpaper shown on every display (Extend / Same everywhere), or the primary display's.</summary>
    private string? CurrentItemId
    {
        get
        {
            var settings = Context.Settings.Current;
            if (settings.Displays.SharedItemId is { } shared && settings.Displays.Layout != Core.Library.DisplayLayout.PerDisplay) return shared;
            var primary = Context.Snapshot.Monitors.FirstOrDefault(m => m.IsPrimary);
            return Context.Snapshot.Hosts.FirstOrDefault(h => primary is not null && h.MonitorIds.Contains(primary.Id))?.ItemId;
        }
    }

    public string CurrentWallpaperName => Context.Library.Find(CurrentItemId)?.Title ?? "the current wallpaper";
    public bool HasOverlay => (SelectedCard?.Id ?? InteractiveSettings.Off) != InteractiveSettings.Off;

    partial void OnSelectedCardChanged(OverlayCard? value)
    {
        foreach (var c in Cards) c.IsSelected = c == value;
        OnPropertyChanged(nameof(HasOverlay));
        if (_syncing || value is null) return;
        Apply(value.Id, OnlyThisWallpaper);
    }

    partial void OnOnlyThisWallpaperChanged(bool value)
    {
        if (_syncing || SelectedCard is null) return;
        Apply(SelectedCard.Id, value);
    }

    private void Apply(string style, bool onlyThis)
    {
        string? itemId = CurrentItemId;
        Context.Settings.Update(s =>
        {
            var map = new Dictionary<string, string>(s.OverlayFor);
            if (onlyThis && itemId is not null)
            {
                map[itemId] = style;
                return s with { OverlayFor = map };
            }
            if (itemId is not null) map.Remove(itemId);
            return s with { OverlayFor = map, Interactive = (s.Interactive with { Style = style }).Normalize() };
        });
    }

    public double Amount { get => Math.Round(S.Amount * 100); set => Update(i => i with { Amount = value / 100.0 }); }
    public double Size { get => Math.Round(S.Size * 100); set => Update(i => i with { Size = value / 100.0 }); }
    public double Speed { get => Math.Round(S.Speed * 100); set => Update(i => i with { Speed = value / 100.0 }); }
    public double Opacity { get => Math.Round(S.Opacity * 100); set => Update(i => i with { Opacity = value / 100.0 }); }

    public Choice SelectedColor
    {
        get => Colors.FirstOrDefault(c => string.Equals(c.Value, S.Color, StringComparison.OrdinalIgnoreCase)) ?? Colors[0];
        set { if (value is not null) Update(i => i with { Color = value.Value }); }
    }

    public Choice SelectedResponse
    {
        get => Responses.FirstOrDefault(c => c.Value == S.Response) ?? Responses[1];
        set { if (value is not null) Update(i => i with { Response = value.Value }); }
    }

    public bool ClickBursts { get => S.ClickBursts; set => Update(i => i with { ClickBursts = value }); }

    // ---------------------------------------------------------------- layers (round 11)

    /// <summary>Overlays stacked on top of the main one (bottom first): Snowfall over Fireflies, Sparks over Velocity...</summary>
    public ObservableCollection<OverlayLayerViewModel> Layers { get; } = [];

    /// <summary>Styles a layer can use (every overlay except "None").</summary>
    public IEnumerable<OverlayCard> LayerChoices => Cards.Where(c => c.Id != InteractiveSettings.Off && !c.IsDraft);

    public bool CanAddLayer => HasOverlay && Layers.Count < AppSettings.MaxOverlayLayers;
    public bool HasLayers => Layers.Count > 0;

    [RelayCommand]
    private void AddLayer()
    {
        if (!CanAddLayer) return;
        // A sensible partner for whatever is on: something that looks different from the layers already there.
        var used = new HashSet<string>(Layers.Select(l => l.Style?.Id ?? "").Append(S.Style));
        string style = new[] { "snowfall", "stardust", "lightrays", "fireflies", "bokeh", "cinematic" }.FirstOrDefault(x => !used.Contains(x)) ?? "stardust";
        Context.Settings.Update(s => s with { OverlayLayers = [.. s.OverlayLayers, new InteractiveSettings(style, Amount: 0.3)] });
    }

    internal void UpdateLayer(int index, Func<InteractiveSettings, InteractiveSettings> change)
        => Context.Settings.Update(s => s with
        {
            OverlayLayers = s.OverlayLayers.Select((l, i) => i == index ? change(l) : l).ToList(),
        });

    internal void RemoveLayer(int index)
        => Context.Settings.Update(s => s with { OverlayLayers = s.OverlayLayers.Where((_, i) => i != index).ToList() });

    private void SyncLayers()
    {
        var layers = Context.Settings.Current.OverlayLayers;
        if (layers.Count == Layers.Count)
        {
            // Same rows: update them in place, so a slider being dragged isn't replaced under the mouse.
            for (int i = 0; i < layers.Count; i++) Layers[i].Reset(layers[i]);
            return;
        }
        Layers.Clear();
        for (int i = 0; i < layers.Count; i++) Layers.Add(new OverlayLayerViewModel(this, i, layers[i]));
        OnPropertyChanged(nameof(HasLayers));
        OnPropertyChanged(nameof(CanAddLayer));
    }
    /// <summary>The overlay swells gently with the music playing (audio overlays always do).</summary>
    public bool Music { get => S.Music; set => Update(i => i with { Music = value }); }

    private void OnSettingsChanged(object? sender, AppSettings e)
        => System.Windows.Application.Current?.Dispatcher.BeginInvoke(Sync);

    /// <summary>Re-reads settings (also called when the page is shown, as the wallpaper may have changed).</summary>
    public void Sync()
    {
        _syncing = true;
        try
        {
            SyncCustomCards();
            string? itemId = CurrentItemId;
            var settings = Context.Settings.Current;
            bool own = itemId is not null && settings.OverlayFor.ContainsKey(itemId);
            string style = own ? settings.OverlayFor[itemId!] : settings.Interactive.Style;
            OnlyThisWallpaper = own;
            SelectedCard = Cards.FirstOrDefault(c => c.Id == style) ?? Cards[0];
            foreach (var c in Cards) c.IsSelected = c == SelectedCard;
            SyncLayers();
        }
        finally
        {
            _syncing = false;
        }
        foreach (var name in new[] { nameof(Amount), nameof(Size), nameof(Speed), nameof(Opacity), nameof(SelectedColor),
                     nameof(SelectedResponse), nameof(ClickBursts), nameof(Music), nameof(CurrentWallpaperName), nameof(HasOverlay),
                     nameof(CanAddLayer), nameof(HasLayers), nameof(LayerChoices) })
            OnPropertyChanged(name);
    }

    public void Dispose() => Context.Settings.Changed -= OnSettingsChanged;
}

/// <summary>One stacked overlay layer on the Overlays page: its style, amount and colour.</summary>
public sealed partial class OverlayLayerViewModel(OverlaysViewModel owner, int index, InteractiveSettings settings) : ObservableObject
{
    private InteractiveSettings _s = settings;

    internal void Reset(InteractiveSettings s)
    {
        if (s == _s) return;
        _s = s;
        OnPropertyChanged(nameof(Style));
        OnPropertyChanged(nameof(Amount));
        OnPropertyChanged(nameof(Color));
        OnPropertyChanged(nameof(Music));
    }

    public int Number => index + 2;   // the main overlay is layer 1
    public string Title => $"Layer {Number}";

    public OverlayCard? Style
    {
        get => owner.LayerChoices.FirstOrDefault(c => c.Id == _s.Style);
        set { if (value is not null && value.Id != _s.Style) owner.UpdateLayer(index, l => l with { Style = value.Id }); }
    }

    public double Amount
    {
        get => Math.Round(_s.Amount * 100);
        set => owner.UpdateLayer(index, l => l with { Amount = value / 100.0 });
    }

    public Choice Color
    {
        get => OverlaysViewModel.Colors.FirstOrDefault(c => string.Equals(c.Value, _s.Color, StringComparison.OrdinalIgnoreCase)) ?? OverlaysViewModel.Colors[0];
        set { if (value is not null) owner.UpdateLayer(index, l => l with { Color = value.Value }); }
    }

    public bool Music
    {
        get => _s.Music;
        set => owner.UpdateLayer(index, l => l with { Music = value });
    }

    [RelayCommand]
    private void Remove() => owner.RemoveLayer(index);
}

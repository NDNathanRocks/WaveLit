using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wavelit.App.Wallpaper;
using Wavelit.Core.Library;

namespace Wavelit.App.Dashboard.ViewModels;

/// <summary>
/// Home (round 11): what's on the desktop now, a few setups to try in one click, and the next steps (overlays,
/// widgets, Studio, sharing). Everything else is one click away, so a new user is never more than two clicks from a
/// finished desktop.
/// </summary>
public sealed partial class HomeViewModel : ObservableObject, IDisposable
{
    private readonly DashboardContext _context;
    private readonly WallpaperService _wallpapers;
    private string? _shownItemId;
    private CancellationTokenSource? _thumbCts;

    public HomeViewModel(DashboardContext context, CommunityViewModel community, WallpaperService wallpapers, PresetsViewModel presets)
    {
        Presets = presets;
        _context = context;
        _wallpapers = wallpapers;
        Community = community;
        context.PropertyChanged += OnContextChanged;
        context.Settings.Changed += OnSettingsChanged;
    }

    public CommunityViewModel Community { get; }
    /// <summary>"Your presets": saved looks to switch between by mood (round 13).</summary>
    public PresetsViewModel Presets { get; }
    public SetupActions Setups => Community.Setups;
    /// <summary>The first few community setups ("Try a setup").</summary>
    public ObservableCollection<SetupCard> Featured { get; } = [];

    [ObservableProperty] private ImageSource? _currentThumbnail;

    public string Greeting => DateTime.Now.Hour switch { < 5 => "Good evening", < 12 => "Good morning", < 18 => "Good afternoon", _ => "Good evening" };
    public WallpaperItem? Current => _context.Library.Find(CurrentItemId);
    public string CurrentTitle => Current?.Title ?? "No wallpaper yet";
    public string CurrentDetail
    {
        get
        {
            var snap = _context.Snapshot;
            if (Current is null) return "Pick one below, or explore thousands in Discover.";
            string kind = Current.Kind switch { WallpaperKind.Shader => "Live shader", WallpaperKind.Video => "Video", WallpaperKind.Image => "Picture", WallpaperKind.Web => "Web page", _ => "Wallpaper" };
            string state = snap.UserPaused ? "Paused" : !snap.DesktopAvailable ? "Waiting for the desktop" : "Playing";
            int screens = snap.Monitors.Count;
            return screens == 0 ? $"{kind} · {state}" : $"{kind} · {state} · {screens} display{(screens == 1 ? "" : "s")}";
        }
    }
    public int OverlayCount
    {
        get
        {
            var s = _context.Settings.Current;
            int main = s.Interactive.Style == Core.Storage.InteractiveSettings.Off ? 0 : 1;
            return main == 0 ? 0 : main + s.OverlayLayers.Count;
        }
    }
    public int WidgetCount => _context.Settings.Current.Desktop is { WidgetsOn: true } d ? d.Widgets?.Count ?? 0 : 0;
    public string OverlaySummary => OverlayCount switch { 0 => "None yet", 1 => "1 overlay", var n => $"{n} overlays stacked" };
    public string WidgetSummary => WidgetCount switch { 0 => "None yet", 1 => "1 widget", var n => $"{n} widgets" };
    public bool IsPaused => _context.Snapshot.UserPaused;

    private string? CurrentItemId
    {
        get
        {
            var s = _context.Settings.Current;
            if (s.Displays.SharedItemId is { } shared && s.Displays.Layout != DisplayLayout.PerDisplay) return shared;
            var primary = _context.Snapshot.Monitors.FirstOrDefault(m => m.IsPrimary);
            return _context.Snapshot.Hosts.FirstOrDefault(h => primary is not null && h.MonitorIds.Contains(primary.Id))?.ItemId
                ?? _context.Snapshot.Hosts.FirstOrDefault()?.ItemId;
        }
    }

    /// <summary>Called when Home is shown.</summary>
    public async void Activate()
    {
        try
        {
            Refresh();
            await Community.EnsureLoadedAsync();
            if (Featured.Count == 0)
                foreach (var card in Community.All.Take(4)) Featured.Add(card);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Home still works without the "Try a setup" row.
            Serilog.Log.Warning(ex, "Home couldn't load the community setups");
        }
    }

    [RelayCommand] private void Go(string page) => _context.RequestNavigation(page);
    [RelayCommand] private void TogglePause() => _wallpapers.SetUserPaused(!_context.Snapshot.UserPaused);

    private void Refresh()
    {
        foreach (var n in new[] { nameof(Greeting), nameof(Current), nameof(CurrentTitle), nameof(CurrentDetail), nameof(OverlayCount),
                     nameof(WidgetCount), nameof(OverlaySummary), nameof(WidgetSummary), nameof(IsPaused) })
            OnPropertyChanged(n);
        var item = Current;
        if (item?.Id == _shownItemId) return;
        _shownItemId = item?.Id;
        _thumbCts?.Cancel();
        CurrentThumbnail = null;
        if (item is null) return;
        _thumbCts = new CancellationTokenSource();
        _ = LoadThumbAsync(item, _thumbCts.Token);
    }

    private async Task LoadThumbAsync(WallpaperItem item, CancellationToken ct)
    {
        var image = await _context.Thumbnails.LoadAsync(item, ct);
        if (!ct.IsCancellationRequested) CurrentThumbnail = image;
    }

    private void OnContextChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DashboardContext.Snapshot)) Refresh();
    }

    private void OnSettingsChanged(object? sender, Core.Storage.AppSettings e)
        => System.Windows.Application.Current?.Dispatcher.BeginInvoke(Refresh);

    public void Dispose()
    {
        _thumbCts?.Cancel();
        Presets.Dispose();
        _context.PropertyChanged -= OnContextChanged;
        _context.Settings.Changed -= OnSettingsChanged;
    }
}

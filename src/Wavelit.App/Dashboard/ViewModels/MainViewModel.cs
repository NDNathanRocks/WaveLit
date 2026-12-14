using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wavelit.App.Wallpaper;
using Wpf.Ui.Controls;

namespace Wavelit.App.Dashboard.ViewModels;

/// <summary>A page in the navigation rail; <paramref name="Group"/> starts a new labelled group.</summary>
public sealed record NavItem(string Key, string Label, SymbolRegular Icon, object Page, string? Group = null)
{
    public bool HasGroup => Group is not null;
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly WallpaperService _wallpapers;
    private bool _disposed;

    [ObservableProperty] private NavItem _selectedNav;

    public MainViewModel(DashboardContext context, HomeViewModel home, CommunityViewModel community, DiscoverViewModel discover, StudioViewModel studio, LibraryViewModel library,
        DisplaysViewModel displays, OverlaysViewModel overlays, DesktopViewModel desktop, SettingsViewModel settings, AboutViewModel about, WallpaperService wallpapers)
    {
        Context = context;
        Home = home;
        Community = community;
        Discover = discover;
        Studio = studio;
        Library = library;
        Displays = displays;
        Overlays = overlays;
        Desktop = desktop;
        Settings = settings;
        About = about;
        _wallpapers = wallpapers;
        NavItems =
        [
            // Round 15: grouped around the core: wallpapers, making things (AI, overlays, widgets), then the PC.
            new("Home", "Home", SymbolRegular.Home24, home),
            new("Library", "Library", SymbolRegular.ImageMultiple24, library, "Wallpapers"),
            new("Discover", "Discover", SymbolRegular.CompassNorthwest24, discover),
            new("Community", "Community", SymbolRegular.PeopleCommunity24, community),
            new("Studio", "Studio", SymbolRegular.Sparkle24, studio, "Make"),
            new("Overlays", "Overlays", SymbolRegular.Layer24, overlays),
            new("Desktop", "Widgets", SymbolRegular.Apps24, desktop),
            new("Displays", "Displays", SymbolRegular.Desktop24, displays, "This PC"),
            new("Settings", "Settings", SymbolRegular.Settings24, settings),
            new("About", "About", SymbolRegular.Info24, about),
        ];
        _selectedNav = NavItems[0];
        context.NavigationRequested += OnNavigationRequested;
        context.PropertyChanged += OnContextChanged;
        home.Activate();
    }

    public DashboardContext Context { get; }
    public HomeViewModel Home { get; }
    public CommunityViewModel Community { get; }
    public DiscoverViewModel Discover { get; }
    public StudioViewModel Studio { get; }
    public LibraryViewModel Library { get; }
    public DisplaysViewModel Displays { get; }
    public OverlaysViewModel Overlays { get; }
    public DesktopViewModel Desktop { get; }
    public SettingsViewModel Settings { get; }
    public AboutViewModel About { get; }
    public IReadOnlyList<NavItem> NavItems { get; }

    public bool IsPaused => Context.Snapshot.UserPaused;
    public string PauseLabel => IsPaused ? "Resume wallpapers" : "Pause wallpapers";
    public SymbolRegular PauseIcon => IsPaused ? SymbolRegular.Play24 : SymbolRegular.Pause24;

    partial void OnSelectedNavChanged(NavItem value)
    {
        if (value.Page is HomeViewModel h) h.Activate();
        if (value.Page is CommunityViewModel cm) _ = cm.EnsureLoadedAsync();
        if (value.Page is DiscoverViewModel d) d.Activate();
        if (value.Page is AboutViewModel a) a.Activate();
        if (value.Page is StudioViewModel c) c.Activate();
    }

    [RelayCommand]
    private void TogglePause() => _wallpapers.SetUserPaused(!Context.Snapshot.UserPaused);

    private void OnNavigationRequested(object? sender, string key)
        => SelectedNav = NavItems.FirstOrDefault(n => n.Key == key) ?? SelectedNav;

    private void OnContextChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DashboardContext.Snapshot)) return;
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(PauseLabel));
        OnPropertyChanged(nameof(PauseIcon));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Context.NavigationRequested -= OnNavigationRequested;
        Context.PropertyChanged -= OnContextChanged;
        Home.Dispose();
        Community.Dispose();
        Discover.Dispose();
        Studio.Dispose();
        Library.Dispose();
        Displays.Dispose();
        Overlays.Dispose();
        Desktop.Dispose();
        Settings.Dispose();
        Context.Dispose();
    }
}

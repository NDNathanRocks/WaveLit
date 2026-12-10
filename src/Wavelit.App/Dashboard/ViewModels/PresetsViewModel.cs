using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wavelit.App.Services;
using Wavelit.Core.Sharing;
using Wavelit.Core.Storage;

namespace Wavelit.App.Dashboard.ViewModels;

/// <summary>A preset on the Home page: its picture, its name, and whether it's the look on the desktop now.</summary>
public sealed record PresetCard(string Id, string Name, ImageSource? Picture, bool IsCurrent);

/// <summary>The "Save current look" tile, always last in the row of presets.</summary>
public sealed record SavePresetTile
{
    public static SavePresetTile Instance { get; } = new();
}

/// <summary>
/// "Your presets" on Home (round 13): save the current look by name, switch with one click (Undo is on Home), and
/// rename, update, share or delete from the card's menu.
/// </summary>
public sealed partial class PresetsViewModel : ObservableObject, IDisposable
{
    private readonly DashboardContext _context;
    private readonly PresetService _presets;
    private readonly SetupActions _setups;
    private readonly Dictionary<string, (DateTime Stamp, ImageSource? Image)> _pictures = new();

    public PresetsViewModel(DashboardContext context, PresetService presets, SetupActions setups)
    {
        _context = context;
        _presets = presets;
        _setups = setups;
        context.Settings.Changed += OnSettingsChanged;
        // Presets saved while the wallpaper was paused have no picture: give them their wallpaper's.
        try { presets.FillMissingPictures(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Serilog.Log.Debug(ex, "Preset pictures not filled"); }
        Rebuild();
    }

    public ObservableCollection<PresetCard> Cards { get; } = [];
    /// <summary>What the Home row shows: the presets, then the "Save current look" tile (so it wraps with them).</summary>
    public ObservableCollection<object> Tiles { get; } = [SavePresetTile.Instance];
    public bool HasPresets => Cards.Count > 0;
    public bool CanSave => !_presets.IsFull;
    public string SaveSubtitle => _presets.IsFull ? "Delete one to save another" : Cards.Count == 0 ? "Make your first preset" : "Add another mood";
    public string SaveHint => _presets.IsFull ? $"You have {Preset.Max} presets. Delete one to save another." : "Your wallpaper, overlays and widgets, as they are now";

    [RelayCommand]
    private void Apply(PresetCard? card)
    {
        if (card is null || card.IsCurrent) return;
        if (_presets.Apply(card.Id) is not { } result) return;
        _setups.RememberForUndo(result.Before, result.Preset.Name);
        if (result.MissingWallpaper is { } missing)
            _context.Notify($"“{result.Preset.Name}” is on, almost", $"Its wallpaper, {missing}, isn't there any more, so your current wallpaper stays. Pick a new one and choose Update on the preset.", NoticeLevel.Info);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_presets.IsFull)
        {
            _context.Notify("That's a lot of moods", $"Up to {Preset.Max} presets fit. Delete one to save another.", NoticeLevel.Info);
            return;
        }
        string? name = await AskNameAsync("Save this look", "Name it after a mood or a moment, like “Rainy focus” or “Late night”.", SuggestName(), "Save");
        if (name is null) return;
        var preset = await _presets.SaveAsync(name);
        if (preset is not null)
            _context.Notify("Preset saved", $"“{preset.Name}” is on Home and in the tray menu. Click it any time to switch back.", NoticeLevel.Success);
    }

    [RelayCommand]
    private async Task RenameAsync(PresetCard? card)
    {
        if (card is null) return;
        string? name = await AskNameAsync("Rename preset", null, card.Name, "Rename");
        if (name is not null) _presets.Rename(card.Id, name);
    }

    [RelayCommand]
    private async Task UpdateAsync(PresetCard? card)
    {
        if (card is null) return;
        if (!await ConfirmAsync($"Update “{card.Name}”?", "It will hold your wallpaper, overlays and widgets as they are now.", "Update")) return;
        await _presets.UpdateToCurrentAsync(card.Id);
        _pictures.Remove(card.Id);
        Rebuild();
        _context.Notify("Preset updated", $"“{card.Name}” now matches your desktop.", NoticeLevel.Success);
    }

    [RelayCommand]
    private async Task RetakePictureAsync(PresetCard? card)
    {
        if (card is null) return;
        bool ok = await _presets.RetakePictureAsync(card.Id);
        _pictures.Remove(card.Id);
        Rebuild();
        if (!ok) _context.Notify("No picture yet", "Wavelit couldn't take a picture of your desktop or the preset's wallpaper. Try again with the wallpaper showing.", NoticeLevel.Warning);
    }

    [RelayCommand]
    private void ChoosePicture(PresetCard? card)
    {
        if (card is null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"Choose a picture for “{card.Name}”",
            Filter = "Pictures|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.gif",
        };
        if (dialog.ShowDialog() != true) return;
        if (!_presets.ChoosePicture(card.Id, dialog.FileName))
        {
            _context.Notify("Couldn't use that picture", "Pick a JPEG, PNG, WebP, BMP or GIF under 50 MB.", NoticeLevel.Warning);
            return;
        }
        _pictures.Remove(card.Id);
        Rebuild();
    }

    [RelayCommand]
    private async Task ShareAsync(PresetCard? card)
    {
        if (card is null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Share this preset",
            FileName = Safe(card.Name) + SetupFile.Extension,
            Filter = "Wavelit setup (*.wavelit)|*.wavelit",
            DefaultExt = SetupFile.Extension,
            AddExtension = true,
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var result = await _presets.ExportAsync(card.Id, dialog.FileName);
            _context.Notify("Preset shared", (result.Note is { } note ? note + " " : "") + "Send the file to a friend, or share it in Community.",
                result.Note is null ? NoticeLevel.Success : NoticeLevel.Info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SetupException)
        {
            _context.Notify("Couldn't share the preset", ex is SetupException ? ex.Message : "Wavelit couldn't write that file. Try another folder.", NoticeLevel.Error);
        }
    }

    [RelayCommand]
    private async Task DeleteAsync(PresetCard? card)
    {
        if (card is null) return;
        if (!await ConfirmAsync($"Delete “{card.Name}”?", "Only the preset goes; your wallpapers, overlays and widgets stay as they are.", "Delete")) return;
        _presets.Delete(card.Id);
        _pictures.Remove(card.Id);
    }

    // ---------------------------------------------------------------- cards

    private int _rebuildQueued;

    // Settings change many times a second while a widget is dragged: one rebuild per burst, at background priority.
    private void OnSettingsChanged(object? sender, AppSettings e)
    {
        if (Interlocked.Exchange(ref _rebuildQueued, 1) == 1) return;
        Application.Current?.Dispatcher.BeginInvoke(() => { _rebuildQueued = 0; Rebuild(); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void Rebuild()
    {
        var current = _presets.Current?.Id;
        var next = _presets.All.Select(p => new PresetCard(p.Id, p.Name, PictureOf(p.Id), p.Id == current)).ToList();
        if (next.SequenceEqual(Cards)) return;
        Cards.Clear();
        foreach (var c in next) Cards.Add(c);
        Tiles.Clear();
        foreach (var c in next) Tiles.Add(c);
        Tiles.Add(SavePresetTile.Instance);
        OnPropertyChanged(nameof(HasPresets));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(SaveHint));
        OnPropertyChanged(nameof(SaveSubtitle));
    }

    /// <summary>The preset's picture, reloaded only when the file changed (Update retakes it).</summary>
    private ImageSource? PictureOf(string id)
    {
        string path = _presets.PreviewPath(id);
        DateTime stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
        if (_pictures.TryGetValue(id, out var cached) && cached.Stamp == stamp) return cached.Image;
        ImageSource? image = null;
        if (stamp != default)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(path);
                bmp.DecodePixelWidth = 440;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bmp.EndInit();
                bmp.Freeze();
                image = bmp;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException) { }
        }
        _pictures[id] = (stamp, image);
        return image;
    }

    private string SuggestName()
    {
        var existing = _presets.All.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string hour = DateTime.Now.Hour switch { < 5 => "Late night", < 12 => "Morning", < 18 => "Afternoon", < 22 => "Evening", _ => "Late night" };
        if (!existing.Contains(hour)) return hour;
        for (int i = 2; ; i++) if (!existing.Contains($"{hour} {i}")) return $"{hour} {i}";
    }

    // ---------------------------------------------------------------- dialogs

    private static async Task<string?> AskNameAsync(string title, string? hint, string initial, string action)
    {
        var box = new Wpf.Ui.Controls.TextBox { Text = initial, MaxLength = Preset.MaxName, PlaceholderText = "Name" };
        var panel = new StackPanel { MinWidth = 340 };
        if (hint is not null) panel.Children.Add(new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(box);
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        var dialog = new Wpf.Ui.Controls.MessageBox { Title = title, Content = panel, PrimaryButtonText = action, CloseButtonText = "Cancel" };
        if (await dialog.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return null;
        return Preset.CleanName(box.Text);
    }

    private static async Task<bool> ConfirmAsync(string title, string body, string action)
    {
        var dialog = new Wpf.Ui.Controls.MessageBox { Title = title, Content = body, PrimaryButtonText = action, CloseButtonText = "Cancel" };
        return await dialog.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }

    private static string Safe(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, ' ');
        return name.Trim();
    }

    public void Dispose() => _context.Settings.Changed -= OnSettingsChanged;
}

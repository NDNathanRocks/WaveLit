using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wavelit.App.Services;
using Wavelit.Core.Create;
using Wavelit.Core.Library;
using Wavelit.Core.Storage;

namespace Wavelit.App.Dashboard.ViewModels;

/// <summary>
/// Studio → "Bring a picture to life" (round 15). The user brings a picture they like; Wavelit balances its light,
/// sharpens it to the screens with the bundled Real-ESRGAN (on this PC, free), suggests the overlays that suit its
/// colours, and puts it on the desktop with a slow drift. After that every change (overlay, motion) applies live.
/// </summary>
public sealed partial class RemixViewModel : ObservableObject
{
    public static readonly string[] PictureExtensions = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".avif"];
    private readonly CreateService _create;
    private CancellationTokenSource? _cts;
    private WallpaperItem? _kept;
    private string? _pendingPath;
    private bool _syncing;

    [ObservableProperty] private string? _sourcePath;
    [ObservableProperty] private ImageSource? _original;
    [ObservableProperty] private ImageSource? _result;
    [ObservableProperty] private bool _showOriginal;
    [ObservableProperty] private bool _enhance = true;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _stage = "";
    [ObservableProperty] private string? _message;
    [ObservableProperty] private string? _resultInfo;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private EffectOption _selectedMotion;
    [ObservableProperty] private OverlayCard? _selectedOverlay;

    public RemixViewModel(DashboardContext context, CreateService create)
    {
        Context = context;
        _create = create;
        _selectedMotion = Motions[1];
        foreach (var card in OverlaysViewModel.BuiltInCards()) AllOverlays.Add(card);
    }

    public DashboardContext Context { get; }

    public IReadOnlyList<EffectOption> Motions { get; } =
    [
        new(ImageEffects.None, "Still"),
        new(ImageEffects.Drift, "Slow drift"),
    ];

    /// <summary>The three overlays that suit this picture, then "None".</summary>
    public ObservableCollection<OverlayCard> Suggested { get; } = [];
    /// <summary>Every other built-in overlay.</summary>
    public ObservableCollection<OverlayCard> AllOverlays { get; } = [];

    public bool HasPicture => Original is not null;
    public bool HasResult => Result is not null;
    public bool IsEmpty => !HasPicture && !IsBusy;
    public bool IsLive => _kept is not null;
    public ImageSource? Shown => ShowOriginal ? Original : Result ?? Original;
    public string UseLabel => IsLive ? "It's on your desktop" : "Use as my wallpaper";

    partial void OnOriginalChanged(ImageSource? value) => Refresh();
    partial void OnResultChanged(ImageSource? value) => Refresh();
    partial void OnShowOriginalChanged(bool value) => OnPropertyChanged(nameof(Shown));
    partial void OnIsBusyChanged(bool value) => Refresh();

    private void Refresh()
    {
        OnPropertyChanged(nameof(HasPicture));
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Shown));
        OnPropertyChanged(nameof(IsLive));
        OnPropertyChanged(nameof(UseLabel));
        UseCommand.NotifyCanExecuteChanged();
    }

    public static bool IsPicture(string path) => PictureExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    [RelayCommand]
    private Task ChoosePicture()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a picture to bring to life",
            Filter = "Pictures|" + string.Join(';', PictureExtensions.Select(e => "*" + e)),
        };
        return dialog.ShowDialog() == true ? LoadAsync(dialog.FileName) : Task.CompletedTask;
    }

    /// <summary>Starts over with a new picture (Choose, drop, or "Bring to life" on a Library card).</summary>
    public async Task LoadAsync(string path)
    {
        if (!File.Exists(path) || !IsPicture(path))
        {
            Message = "That isn't a picture Wavelit can open. Try a JPG, PNG or WebP.";
            return;
        }
        Discard();
        SourcePath = path;
        Title = Path.GetFileNameWithoutExtension(path);
        Original = Thumbnail(path, 1600);
        Message = null;
        await ProcessAsync();
    }

    partial void OnEnhanceChanged(bool value)
    {
        if (SourcePath is not null && !IsBusy && !IsLive) _ = ProcessAsync();
    }

    private async Task ProcessAsync()
    {
        if (SourcePath is null) return;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsBusy = true;
        Progress = 0;
        Result = null;
        DeletePending();
        var progress = new Progress<(double Value, string Stage)>(p => { Progress = p.Value * 100; Stage = p.Stage; });
        try
        {
            var r = await _create.RemixPictureAsync(SourcePath, Enhance, Context.TargetMonitorId, progress, ct);
            if (ct.IsCancellationRequested) { TryDelete(r.Path); return; }
            _pendingPath = r.Path;
            Result = Thumbnail(r.Path, 1600);
            ResultInfo = $"{r.Width} × {r.Height}" + (r.Sharpened ? " · sharpened on this PC" : Enhance ? " · light and colour balanced" : "");
            Suggest(r.Traits);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException or FileFormatException or ArgumentException or UnauthorizedAccessException)
        {
            Message = ex is NotSupportedException { Message.Length: > 0 } ns && ns.Message.Contains("megapixels", StringComparison.Ordinal)
                ? ns.Message
                : "Wavelit couldn't read that picture. Try saving it as a JPG or PNG first.";
            Original = null;
        }
        finally
        {
            if (!ct.IsCancellationRequested) IsBusy = false;
        }
    }

    private void Suggest(PictureTraits traits)
    {
        _syncing = true;
        try
        {
            foreach (var card in Suggested) AllOverlays.Add(card);
            Suggested.Clear();
            var ids = PictureLook.SuggestOverlays(traits).Append(InteractiveSettings.Off);
            foreach (var id in ids)
            {
                var card = AllOverlays.FirstOrDefault(c => c.Id == id);
                if (card is null) continue;
                AllOverlays.Remove(card);
                Suggested.Add(card);
            }
            // Keep the gallery order for the rest.
            var order = OverlaysViewModel.BuiltInCards().Select(c => c.Id).ToList();
            var rest = AllOverlays.OrderBy(c => order.IndexOf(c.Id)).ToList();
            AllOverlays.Clear();
            foreach (var c in rest) AllOverlays.Add(c);
            SelectOverlay(Suggested.FirstOrDefault());
        }
        finally
        {
            _syncing = false;
        }
    }

    [RelayCommand]
    private void SelectOverlay(OverlayCard? card)
    {
        if (card is null) return;
        foreach (var c in Suggested.Concat(AllOverlays)) c.IsSelected = c == card;
        SelectedOverlay = card;
    }

    partial void OnSelectedOverlayChanged(OverlayCard? value)
    {
        if (!_syncing && IsLive && value is not null) ApplyOverlay(_kept!.Id, value.Id);
    }

    partial void OnSelectedMotionChanged(EffectOption value)
    {
        if (_kept is null) return;
        _kept = Context.Library.Upsert(_kept with { Effect = ImageEffects.Normalize(value.Key) });
    }

    private bool CanUse() => HasResult && !IsBusy && !IsLive;

    [RelayCommand(CanExecute = nameof(CanUse))]
    private void Use()
    {
        if (_pendingPath is null) return;
        try
        {
            _kept = _create.KeepRemix(_pendingPath, Title, SelectedMotion.Key);
            _pendingPath = null;
            ApplyOverlay(_kept.Id, SelectedOverlay?.Id ?? InteractiveSettings.Off);
            Context.Actions.Assign(_kept.Id, Context.TargetMonitorId);
            Context.Notify("Your picture is alive", $"“{_kept.Title}” is on your desktop and saved in your Library. Try other overlays here; they change it live.", NoticeLevel.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Context.Notify("Couldn't save the picture", "Check that there's free disk space and try again.", NoticeLevel.Error);
        }
        Refresh();
    }

    /// <summary>This picture's own overlay; "None" turns the overlay off for it only.</summary>
    private void ApplyOverlay(string itemId, string style)
        => Context.Settings.Update(s => s with { OverlayFor = new Dictionary<string, string>(s.OverlayFor) { [itemId] = style } });

    [RelayCommand]
    private void StartOver()
    {
        Discard();
        SourcePath = null;
        Original = null;
        Title = "";
        Message = null;
    }

    /// <summary>Called when the Studio opens this path; nothing to do until a picture arrives.</summary>
    public void Activate() => Refresh();

    private void Discard()
    {
        _cts?.Cancel();
        IsBusy = false;
        DeletePending();
        _kept = null;
        Result = null;
        ResultInfo = null;
        ShowOriginal = false;
        Refresh();
    }

    private void DeletePending()
    {
        if (_pendingPath is null) return;
        TryDelete(_pendingPath);
        _pendingPath = null;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static BitmapImage? Thumbnail(string path, int width)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(path);
            image.DecodePixelWidth = width;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or UriFormatException or ArgumentException)
        {
            return null;
        }
    }
}

using System.IO;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.Logging;
using Wavelit.App.Wallpaper;
using Wavelit.Core.Library;
using Wavelit.Core.Sharing;
using Wavelit.Core.Storage;

namespace Wavelit.App.Services;

/// <summary>
/// Saves the current setup as a .wavelit file and applies setups from files or the community (round 11). Every
/// setup goes through <see cref="SetupFile.Validate"/> before anything is changed.
/// </summary>
public sealed class SetupSharing(SettingsStore settings, LibraryStore library, LibraryActions actions, WallpaperService wallpapers,
    AppPaths paths, ILogger<SetupSharing> logger)
{
    public sealed record ExportResult(string Path, string? Note);

    /// <summary>The wallpaper on the primary display (or the first one showing anything).</summary>
    public WallpaperItem? CurrentWallpaper()
    {
        var snap = wallpapers.Snapshot;
        var primary = snap.Monitors.FirstOrDefault(m => m.IsPrimary);
        var host = snap.Hosts.FirstOrDefault(h => primary is not null && h.MonitorIds.Contains(primary.Id)) ?? snap.Hosts.FirstOrDefault(h => h.ItemId is not null);
        return library.Find(host?.ItemId) ?? (host?.ItemId is { } id ? Wavelit.Core.Library.BuiltIn.BuiltInShaders.Find(id) : null);
    }

    /// <summary>The wallpaper a look shows on the primary display (null = the one showing now).</summary>
    private WallpaperItem? WallpaperOf(AppSettings? look)
    {
        if (look is null) return CurrentWallpaper();
        var primary = wallpapers.Snapshot.Monitors.FirstOrDefault(m => m.IsPrimary) ?? wallpapers.Snapshot.Monitors.FirstOrDefault();
        string? id = primary is not null ? look.Displays.ItemFor(primary.Id) : look.Displays.SharedItemId;
        return library.Find(id) ?? (id is not null ? Wavelit.Core.Library.BuiltIn.BuiltInShaders.Find(id) : null);
    }

    /// <summary>What would be shared, for the export dialog: the current setup, or <paramref name="look"/> (a preset).</summary>
    public (WavelitSetup Setup, string? Note) Build(string name, string? author, AppSettings? look = null)
    {
        var s = look ?? settings.Current;
        var item = WallpaperOf(look);
        SetupWallpaper? wallpaper = null;
        string? note = null;
        if (item is not null) (wallpaper, note) = SetupFile.Describe(item);
        var layers = new[] { s.Interactive.For(item is not null && s.OverlayFor.TryGetValue(item.Id, out var style) ? style : null) }
            .Concat(s.OverlayLayers).Where(l => l.IsOn).ToList();
        var custom = layers.Where(l => InteractiveSettings.IsCustom(l.Style) && s.CustomOverlays.ContainsKey(l.Style))
            .DistinctBy(l => l.Style)
            .ToDictionary(l => l.Style, l => new SetupOverlay(s.CustomOverlays[l.Style].Title, s.CustomOverlays[l.Style].Code, s.CustomOverlays[l.Style].UsesPointer));
        var widgets = new SetupWidgets(s.Desktop.WidgetsOn, s.Desktop.Items.Select(w => w with { MonitorId = null }).ToList(),
            s.Desktop.FollowCursor, s.Desktop.PulseWithMusic);
        var setup = new WavelitSetup(SetupFile.CurrentFormat, name, author, null, wallpaper, layers, custom, widgets);
        return (setup, note);
    }

    /// <param name="look">Share this look (a preset) instead of the current one.</param>
    /// <param name="preview">The card picture to use (a preset's); null = capture the desktop now.</param>
    public async Task<ExportResult> ExportAsync(string path, string name, string? author, string? description, AppSettings? look = null, byte[]? preview = null)
    {
        var (setup, note) = Build(name, author, look);
        setup = SetupFile.Validate(setup with { Description = description });
        byte[]? image = null;
        string? ext = null;
        if (setup.Wallpaper is { Kind: WallpaperKind.Image } && WallpaperOf(look) is { IsLocalFile: true, FilePath: { } file } && File.Exists(file))
        {
            var info = new FileInfo(file);
            if (info.Length > SetupFile.MaxImageBytes)
            {
                note = "Your picture is over 30 MB, so it isn't included. The overlays and widgets are.";
                setup = setup with { Wallpaper = null };
            }
            else
            {
                image = await File.ReadAllBytesAsync(file);
                ext = SetupFile.ImageType(image);
                if (ext is null) { image = null; setup = setup with { Wallpaper = null }; note = "Your picture's format can't be shared. The overlays and widgets are."; }
            }
        }
        else if (setup.Wallpaper is { Kind: WallpaperKind.Image, ImageEntry: null, RemoteUrl: null })
        {
            setup = setup with { Wallpaper = null };
        }
        preview ??= look is null ? await PreviewAsync() : null;
        string tmp = path + ".part";
        await using (var fs = File.Create(tmp))
            SetupFile.Write(fs, setup, preview, image, ext);
        File.Move(tmp, path, overwrite: true);
        logger.LogInformation("Exported setup {Name} to {Path}", setup.Name, path);
        return new ExportResult(path, note);
    }

    /// <summary>The primary display as it looks now (wallpaper, overlays and widgets), 960 px wide, for the setup's card.</summary>
    public async Task<byte[]?> PreviewAsync()
    {
        var primary = wallpapers.Snapshot.Monitors.FirstOrDefault(m => m.IsPrimary) ?? wallpapers.Snapshot.Monitors.FirstOrDefault();
        if (primary is null) return null;
        try
        {
            var frame = await wallpapers.CaptureMonitorAsync(primary.Id);
            if (frame is null) return null;
            double k = 960.0 / Math.Max(1, frame.PixelWidth);
            BitmapSource small = k < 1 ? new TransformedBitmap(frame, new System.Windows.Media.ScaleTransform(k, k)) : frame;
            var encoder = new JpegBitmapEncoder { QualityLevel = 86 };
            encoder.Frames.Add(BitmapFrame.Create(small));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Setup preview failed");
            return null;
        }
    }

    public SetupFile.Contents Read(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return SetupFile.Read(fs);
        }
        catch (IOException ex)
        {
            throw new SetupException("Couldn't open that file.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new SetupException("Wavelit isn't allowed to open that file.", ex);
        }
    }

    /// <summary>Applies a validated setup: its overlays, widgets and wallpaper (on every display).</summary>
    public async Task ApplyAsync(SetupFile.Contents contents, IProgress<double>? progress, CancellationToken ct)
    {
        var setup = SetupFile.Validate(contents.Setup);
        // The wallpaper first: if it can't be fetched, nothing else changes.
        WallpaperItem? item = null;
        if (setup.Wallpaper is { } w)
        {
            string? imagePath = null;
            if (contents.Image is { } bytes && contents.ImageExtension is { } ext)
            {
                Directory.CreateDirectory(paths.Creations);
                imagePath = Path.Combine(paths.Creations, "shared-" + SetupFile.Hash(Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(bytes))) + ext);
                if (!File.Exists(imagePath)) await File.WriteAllBytesAsync(imagePath, bytes, ct);
            }
            item = SetupFile.ToItem(w, imagePath);
            item = await actions.SetWallpaperAsync(new SearchResult(item), null, progress, ct);
        }

        settings.Update(s =>
        {
            // Studio overlays from the setup get ids of their own content, so the same overlay shared twice is stored once.
            var custom = new Dictionary<string, CustomOverlay>(s.CustomOverlays);
            var rename = new Dictionary<string, string>();
            foreach (var (id, o) in setup.CustomOverlays ?? new Dictionary<string, SetupOverlay>())
            {
                string newId = InteractiveSettings.CustomPrefix + SetupFile.Hash(o.Code);
                rename[id] = newId;
                custom.TryAdd(newId, new CustomOverlay(o.Title, o.Code, o.UsesPointer));
            }
            var layers = (setup.Overlays ?? []).Select(l => rename.TryGetValue(l.Style, out var n) ? l with { Style = n } : l).ToList();
            var overlayFor = new Dictionary<string, string>(s.OverlayFor);
            if (item is not null) overlayFor.Remove(item.Id);   // the setup's overlays, not an older per-wallpaper choice
            var desktop = s.Desktop;
            if (setup.Widgets is { } wg)
                desktop = desktop with { WidgetsOn = wg.On, Widgets = wg.Items, Theme = "custom", FollowCursor = wg.FollowCursor, PulseWithMusic = wg.PulseWithMusic };
            return s with
            {
                CustomOverlays = custom,
                OverlayFor = overlayFor,
                Interactive = layers.Count > 0 ? layers[0] : s.Interactive with { Style = InteractiveSettings.Off },
                OverlayLayers = layers.Skip(1).ToList(),
                Desktop = desktop,
            };
        });
        logger.LogInformation("Applied setup {Name}", setup.Name);
    }
}

using System.IO;
using Microsoft.Extensions.Logging;
using Wavelit.Core.Library;
using Wavelit.Core.Library.BuiltIn;
using Wavelit.Core.Sharing;
using Wavelit.Core.Storage;

namespace Wavelit.App.Services;

/// <summary>
/// Presets (round 13): looks saved by name — wallpaper on each display, overlays and widgets — to switch between by
/// mood, from the Home page or the tray. Stored in <see cref="AppSettings.Presets"/>; each has a preview picture
/// captured from the wallpaper window (never the screen) in &lt;root&gt;/presets/&lt;id&gt;.jpg.
/// </summary>
public sealed class PresetService(SettingsStore settings, LibraryStore library, SetupSharing sharing, AppPaths paths, ILogger<PresetService> logger)
{
    /// <summary>What applying did: the settings it replaced (for Undo) and the wallpaper it couldn't find, if any.</summary>
    public sealed record ApplyResult(Preset Preset, AppSettings Before, string? MissingWallpaper);

    public string Folder => Path.Combine(paths.Root, "presets");

    public string PreviewPath(string id) => Path.Combine(Folder, (Preset.IsValidId(id) ? id : "invalid") + ".jpg");

    public IReadOnlyList<Preset> All => settings.Current.Presets;

    public bool IsFull => All.Count >= Preset.Max;

    /// <summary>The preset that matches the desktop right now, if any.</summary>
    public Preset? Current
    {
        get
        {
            var s = settings.Current;
            if (s.Presets.Count == 0) return null;
            string key = LookSnapshot.KeyOf(s);
            return s.Presets.FirstOrDefault(p => p.Look.Key == key);
        }
    }

    /// <summary>Saves the current look under <paramref name="name"/>; null when the list is full or the name is empty.</summary>
    public async Task<Preset?> SaveAsync(string name)
    {
        string? clean = Preset.CleanName(name);
        if (clean is null || IsFull) return null;
        var preset = new Preset(Preset.NewId(), clean, DateTime.UtcNow, LookSnapshot.Of(settings.Current));
        await CapturePreviewAsync(preset.Id, preset.Look);
        settings.Update(s => s with { Presets = [.. s.Presets, preset] });
        logger.LogInformation("Saved preset {Name}", clean);
        return preset;
    }

    /// <summary>Switches to a preset. If its wallpaper was deleted or moved, the current wallpaper stays and the rest applies.</summary>
    public ApplyResult? Apply(string id)
    {
        var before = settings.Current;
        if (before.Presets.FirstOrDefault(p => p.Id == id) is not { } preset) return null;
        string? missing = MissingWallpaper(preset.Look);
        settings.Update(s => preset.Look.ApplyTo(s, wallpapers: missing is null));
        logger.LogInformation("Applied preset {Name}{Missing}", preset.Name, missing is null ? "" : " (wallpaper missing)");
        return new ApplyResult(preset, before, missing);
    }

    public void Rename(string id, string name)
    {
        if (Preset.CleanName(name) is not { } clean) return;
        settings.Update(s => s with { Presets = s.Presets.Select(p => p.Id == id ? p with { Name = clean } : p).ToList() });
    }

    /// <summary>Replaces a preset's look with the desktop as it is now (and retakes its picture).</summary>
    public async Task UpdateToCurrentAsync(string id)
    {
        if (!All.Any(p => p.Id == id)) return;
        var look = LookSnapshot.Of(settings.Current);
        await CapturePreviewAsync(id, look);
        settings.Update(s => s with { Presets = s.Presets.Select(p => p.Id == id ? p with { Look = look } : p).ToList() });
    }

    /// <summary>Takes the preset's picture again from the desktop as it is now (it doesn't change the preset's look).</summary>
    public async Task<bool> RetakePictureAsync(string id)
    {
        if (All.FirstOrDefault(p => p.Id == id) is not { } preset) return false;
        return await CapturePreviewAsync(id, preset.Look);
    }

    /// <summary>Uses a picture file the user chose as the preset's cover (copied and resized). False if it can't be read.</summary>
    public bool ChoosePicture(string id, string file)
    {
        if (!All.Any(p => p.Id == id)) return false;
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > 50 * 1024 * 1024) return false;
            return ItemPictures.Reencode(File.ReadAllBytes(file), 960) is { } jpg && Write(id, jpg);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            logger.LogWarning(ex, "Couldn't use that picture for the preset");
            return false;
        }
    }

    /// <summary>Gives presets saved without a picture (the wallpaper was paused) one from their wallpaper. Returns how many.</summary>
    public int FillMissingPictures()
    {
        int filled = 0;
        foreach (var p in All)
            if (!File.Exists(PreviewPath(p.Id)) && Fallback(p.Look) is { } jpg && Write(p.Id, jpg)) filled++;
        return filled;
    }

    public void Delete(string id)
    {
        settings.Update(s => s with { Presets = s.Presets.Where(p => p.Id != id).ToList() });
        try { File.Delete(PreviewPath(id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogDebug(ex, "Preset preview not deleted"); }
    }

    /// <summary>Shares a preset as a .wavelit file (the same rules as sharing the current setup).</summary>
    public Task<SetupSharing.ExportResult> ExportAsync(string id, string path)
    {
        var preset = All.FirstOrDefault(p => p.Id == id) ?? throw new SetupException("That preset no longer exists.");
        byte[]? preview = null;
        try { if (File.Exists(PreviewPath(id))) preview = File.ReadAllBytes(PreviewPath(id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogDebug(ex, "Preset preview not read"); }
        return sharing.ExportAsync(path, preset.Name, null, null, preset.Look.ApplyTo(settings.Current), preview);
    }

    /// <summary>The title (or a description) of a wallpaper the look shows that no longer exists; null when all are there.</summary>
    private string? MissingWallpaper(LookSnapshot look)
    {
        foreach (string itemId in look.ItemIds)
        {
            var item = library.Find(itemId) ?? BuiltInShaders.Find(itemId);
            if (item is null) return "a wallpaper that was removed from your library";
            if (item.IsLocalFile && (item.FilePath is null || !File.Exists(item.FilePath))) return $"“{item.Title}” (its file was moved or deleted)";
        }
        return null;
    }

    /// <summary>
    /// The live desktop (wallpaper, overlays and widgets) when it can be captured; otherwise, for example while the
    /// wallpaper is paused behind a maximised window, the wallpaper's own picture, so a preset always has a cover.
    /// </summary>
    private async Task<bool> CapturePreviewAsync(string id, LookSnapshot look)
    {
        byte[]? jpg = await sharing.PreviewAsync();
        if (jpg is null)
        {
            logger.LogInformation("Preset picture: the desktop couldn't be captured, using the wallpaper's own picture");
            jpg = Fallback(look);
        }
        return jpg is not null && Write(id, jpg);
    }

    private byte[]? Fallback(LookSnapshot look)
    {
        foreach (string itemId in look.ItemIds)
            if ((library.Find(itemId) ?? BuiltInShaders.Find(itemId)) is { } item && ItemPictures.Jpeg(paths, item) is { } jpg)
                return jpg;
        return null;
    }

    private bool Write(string id, byte[] jpg)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string path = PreviewPath(id), tmp = path + ".part";
            File.WriteAllBytes(tmp, jpg);
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Couldn't save the preset's picture");
            return false;
        }
    }
}

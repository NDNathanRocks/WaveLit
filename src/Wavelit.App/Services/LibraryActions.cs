using System.IO;
using Microsoft.Extensions.Logging;
using Wavelit.App.Wallpaper;
using Wavelit.Core.Desktop;
using Wavelit.Core.Library;
using Wavelit.Core.Library.BuiltIn;
using Wavelit.Core.Storage;

namespace Wavelit.App.Services;

/// <summary>User-level operations shared by the dashboard pages and the tray.</summary>
public sealed class LibraryActions(
    LibraryStore library,
    SettingsStore settings,
    WallpaperResolver resolver,
    MediaCache cache,
    WallpaperService wallpapers,
    AppPaths paths,
    IEnumerable<Wavelit.Core.Library.Sources.IWallpaperSource> sources,
    ILogger<LibraryActions> logger)
{
    /// <summary>
    /// Makes <paramref name="result"/> the wallpaper for <paramref name="monitorId"/> (null = all displays):
    /// downloads/validates it, saves it to the library and updates display assignments.
    /// </summary>
    public async Task<WallpaperItem> SetWallpaperAsync(SearchResult result, string? monitorId, IProgress<double>? progress, CancellationToken ct)
    {
        var item = library.Find(result.Item.Id) ?? result.Item;

        if (item.IsCachedMedia && (item.FilePath is null || !cache.TryGet(item.FilePath, out _)))
        {
            var prepared = result with { Item = item };
            if (sources.FirstOrDefault(s => s.Id == item.Source) is { } source)
                prepared = await source.PrepareAsync(prepared, ct);
            item = await resolver.AcquireAsync(prepared, TargetHeight(monitorId), progress, ct);
        }

        library.Upsert(item);
        Assign(item.Id, monitorId);
        _ = TrimCacheAsync();
        return item;
    }

    public void Assign(string itemId, string? monitorId)
    {
        var monitorIds = wallpapers.Snapshot.Monitors.Select(m => m.Id).ToList();
        settings.Update(s => s with { Displays = s.Displays.Assign(itemId, monitorId, monitorIds) });
    }

    public void SetLayout(DisplayLayout layout)
    {
        var monitorIds = wallpapers.Snapshot.Monitors.Select(m => m.Id).ToList();
        settings.Update(s => s with { Displays = s.Displays.WithLayout(layout, monitorIds) });
    }

    public IReadOnlyList<WallpaperItem> AddLocalFiles(IEnumerable<string> paths)
    {
        var added = new List<WallpaperItem>();
        foreach (var path in paths.Where(File.Exists).Where(LocalFiles.IsSupported))
            added.Add(library.Upsert(LocalFiles.CreateItem(path)));
        return added;
    }

    /// <summary>Most files one folder import adds (a guard against pointing it at a whole drive).</summary>
    public const int MaxFolderFiles = 500;

    /// <summary>
    /// Adds every video and picture in a folder (and its direct subfolders) to the library, inside a Library folder
    /// with the same name. Returns what was added and that folder's id.
    /// </summary>
    public (IReadOnlyList<WallpaperItem> Added, string? FolderId) AddFolder(string folder)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true };
        var files = Directory.EnumerateFiles(folder, "*", options)
            .Where(f => LocalFiles.IsVideo(f) || LocalFiles.IsImage(f))
            .Take(MaxFolderFiles).ToList();
        var added = AddLocalFiles(files);
        string? folderId = null;
        if (added.Count > 0)
        {
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
            settings.Update(s =>
            {
                var next = LibraryOrganizer.AddFolder(s, string.IsNullOrWhiteSpace(name) ? "Imported" : name, out var created);
                if (created is null) return next;
                folderId = created.Id;
                return LibraryOrganizer.AddToFolder(next, created.Id, added.Select(a => a.Id));
            });
        }
        return (added, folderId);
    }

    /// <summary>
    /// Copies the picture Windows is showing as the desktop background into Wavelit and adds it. Read-only towards
    /// Windows: its wallpaper setting is never changed. Null when there is no picture (a solid colour, or none found).
    /// </summary>
    public WallpaperItem? AddWindowsWallpaper()
    {
        var buffer = new char[1024];
        string? source = null;
        if (Wavelit.Core.Interop.NativeMethods.SystemParametersInfo(Wavelit.Core.Interop.NativeMethods.SPI_GETDESKWALLPAPER, (uint)buffer.Length, buffer, 0))
        {
            string path = new string(buffer).Split('\0')[0];
            if (path.Length > 0 && File.Exists(path)) source = path;
        }
        // Slideshows and Spotlight show a converted copy instead.
        string transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
        if (source is null && File.Exists(transcoded)) source = transcoded;
        if (source is null) return null;

        byte[] bytes = File.ReadAllBytes(source);
        string ext = bytes.Length > 4 && bytes[0] == 0x89 && bytes[1] == (byte)'P' ? ".png"
            : bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? ".jpg"
            : LocalFiles.IsImage(source) ? Path.GetExtension(source).ToLowerInvariant() : ".jpg";
        string folder = Path.Combine(paths.Root, "imported");
        Directory.CreateDirectory(folder);
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..12].ToLowerInvariant();
        string target = Path.Combine(folder, $"windows-wallpaper-{hash}{ext}");
        if (!File.Exists(target)) File.WriteAllBytes(target, bytes);
        var item = LocalFiles.CreateItem(target) with { Title = "My Windows wallpaper" };
        return library.Upsert(item);
    }

    public WallpaperItem? AddUrl(string text)
    {
        var item = LocalFiles.CreateUrlItem(text);
        return item is null ? null : library.Upsert(item);
    }

    /// <summary>The picture file behind an image item (your file, a creation or a cached download), or null.</summary>
    public string? PictureFile(WallpaperItem item)
    {
        if (item.Kind != WallpaperKind.Image || item.FilePath is null) return null;
        if (item.IsLocalFile) return File.Exists(item.FilePath) ? item.FilePath : null;
        if (item.IsCachedMedia) { string p = cache.PathFor(item.FilePath); return File.Exists(p) ? p : null; }
        return null;
    }

    public void Remove(WallpaperItem item)
    {
        if (item.IsBuiltIn) return;
        settings.Update(s => LibraryOrganizer.Forget(s with
        {
            Displays = s.Displays.WithoutItem(item.Id, BuiltInShaders.DefaultItemId),
            OverlayFor = s.OverlayFor.Where(kv => kv.Key != item.Id).ToDictionary(kv => kv.Key, kv => kv.Value),
            ParamsFor = s.ParamsFor.Where(kv => kv.Key != item.Id).ToDictionary(kv => kv.Key, kv => kv.Value),
        }, item.Id));
        library.Remove(item.Id);
        if (item.IsCachedMedia && item.FilePath is not null)
        {
            try { File.Delete(cache.PathFor(item.FilePath)); }
            catch (IOException ex) { logger.LogDebug(ex, "Could not delete cached file"); }
        }
        if (item.Source == WallpaperSources.Generated && item.FilePath is not null
            && Path.GetFullPath(item.FilePath).StartsWith(paths.Creations + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(item.FilePath); }
            catch (IOException ex) { logger.LogDebug(ex, "Could not delete creation"); }
        }
        if (item.Source == WallpaperSources.GeneratedShader && item.ThumbnailPath is not null
            && Path.GetFullPath(item.ThumbnailPath).StartsWith(paths.Creations + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(item.ThumbnailPath); }
            catch (IOException ex) { logger.LogDebug(ex, "Could not delete creation thumbnail"); }
        }
        // A picture the user chose (pictures/) or the Studio drew for it (creations/pic-*) goes with it.
        if (item.ThumbnailPath is { } pic && (pic.StartsWith(ItemPictures.Folder(paths) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(pic).StartsWith("pic-", StringComparison.Ordinal) && ItemPictures.IsOurs(paths, pic)))
        {
            try { File.Delete(pic); } catch (IOException) { }
        }
        try { File.Delete(WallpaperService.CapturedThumbnailPath(paths, item.Id)); }
        catch (IOException) { }
    }

    /// <summary>
    /// Removes library items whose source Wavelit no longer supports (Shadertoy, round 15), with everything that
    /// points at them, plus that source's key and cache. Returns how many items went; 0 after the first run.
    /// </summary>
    public int RetireUnsupportedSources(SecretStore secrets)
    {
        var retired = library.All.Where(i => WallpaperSources.RetiredSources.Contains(i.Source)).ToList();
        foreach (var item in retired) Remove(item);
        if (secrets.Has(SecretNames.RetiredShadertoyApiKey)) secrets.Set(SecretNames.RetiredShadertoyApiKey, null);
        try
        {
            if (Directory.Exists(paths.RetiredShadertoyCache)) Directory.Delete(paths.RetiredShadertoyCache, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Could not delete the retired shader cache");
        }
        if (retired.Count > 0) logger.LogInformation("Removed {Count} wallpapers from a retired source", retired.Count);
        return retired.Count;
    }

    public async Task TrimCacheAsync()
    {
        try
        {
            long limit = settings.Current.CacheLimitGb * 1024L * 1024 * 1024;
            await cache.EvictAsync(limit, InUseCacheFiles());
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Cache trim failed");
        }
    }

    public void ClearCache() => cache.Clear(InUseCacheFiles());

    private HashSet<string> InUseCacheFiles()
        => settings.Current.Displays.ReferencedItemIds()
            .Select(library.Find)
            .Where(i => i is { IsCachedMedia: true, FilePath: not null })
            .Select(i => Path.GetFileName(i!.FilePath!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private int TargetHeight(string? monitorId)
    {
        IEnumerable<MonitorInfo> monitors = wallpapers.Snapshot.Monitors;
        if (monitorId is not null) monitors = monitors.Where(m => m.Id == monitorId);
        var list = monitors.ToList();
        return list.Count == 0 ? 1080 : list.Max(m => m.Bounds.Height);
    }
}

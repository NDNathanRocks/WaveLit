using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Wavelit.Core.Create.Shaders;
using Wavelit.Core.Desktop;
using Wavelit.Core.Library;
using Wavelit.Core.Library.BuiltIn;
using Wavelit.Core.Storage;

namespace Wavelit.Core.Sharing;

/// <summary>
/// A shareable "setup" (round 11): a wallpaper, its overlay layers and the desktop widgets, saved as a
/// <c>.wavelit</c> file (a zip holding <c>setup.json</c>, <c>preview.jpg</c> and, for a picture of your own, the
/// picture). Nothing personal travels: no weather location, timer state, taskbar settings, keys or file paths.
/// </summary>
/// <param name="Format">File format version (<see cref="SetupFile.CurrentFormat"/>).</param>
/// <param name="Overlays">Overlay layers, bottom first (empty = no overlay).</param>
/// <param name="CustomOverlays">GLSL of Studio overlays the layers use, by their id in <paramref name="Overlays"/>.</param>
public sealed record WavelitSetup(
    int Format,
    string Name,
    string? Author = null,
    string? Description = null,
    SetupWallpaper? Wallpaper = null,
    IReadOnlyList<InteractiveSettings>? Overlays = null,
    IReadOnlyDictionary<string, SetupOverlay>? CustomOverlays = null,
    SetupWidgets? Widgets = null);

/// <summary>The wallpaper of a setup, by reference (built-ins, online sources), by content (shader code) or as a picture in the file.</summary>
public sealed record SetupWallpaper(
    WallpaperKind Kind,
    string Source,
    string Title,
    string? Author = null,
    string? AuthorUrl = null,
    string? PageUrl = null,
    string? License = null,
    string? ThumbnailUrl = null,
    string? RemoteUrl = null,
    int? Width = null,
    int? Height = null,
    double? DurationSeconds = null,
    string? SourceRef = null,
    string? ShaderId = null,
    string? ShaderCode = null,
    string? Effect = null,
    string? MadeWith = null,
    /// <summary>A picture inside the .wavelit file (its entry name).</summary>
    string? ImageEntry = null);

public sealed record SetupOverlay(string Title, string Code, bool UsesPointer);

public sealed record SetupWidgets(bool On, IReadOnlyList<DesktopWidget> Items, bool FollowCursor = false, bool PulseWithMusic = false);

/// <summary>Thrown when a setup file can't be used; the message is shown to the user.</summary>
public sealed class SetupException(string message, Exception? inner = null) : Exception(message, inner);

public static partial class SetupFile
{
    public const int CurrentFormat = 1;
    public const string Extension = ".wavelit";
    public const string SetupEntry = "setup.json";
    public const string PreviewEntry = "preview.jpg";
    public const long MaxFileBytes = 40L * 1024 * 1024;
    public const long MaxImageBytes = 30L * 1024 * 1024;
    public const long MaxPreviewBytes = 3L * 1024 * 1024;
    public const int MaxShaderChars = 64 * 1024;
    private const long MaxJsonBytes = 512 * 1024;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Picture formats a setup may carry (checked by their first bytes, not their name).</summary>
    public static readonly IReadOnlyList<string> ImageExtensions = [".jpg", ".png", ".webp"];

    /// <summary>Sources whose wallpapers are shared by reference (re-downloaded from the original site).</summary>
    public static readonly IReadOnlyList<string> RemoteSources =
    [
        WallpaperSources.Wallhaven, WallpaperSources.Nasa, WallpaperSources.Openverse, WallpaperSources.Commons,
        WallpaperSources.Pixabay, WallpaperSources.Pexels,
    ];

    // ---------------------------------------------------------------- reading

    /// <summary>The contents of a .wavelit file: the validated setup, its preview and its picture (if any).</summary>
    public sealed record Contents(WavelitSetup Setup, byte[]? Preview, byte[]? Image, string? ImageExtension);

    public static Contents Read(Stream stream)
    {
        if (stream.CanSeek && stream.Length > MaxFileBytes) throw new SetupException("This setup file is too large (over 40 MB).");
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var setupEntry = zip.GetEntry(SetupEntry) ?? throw new SetupException("This isn't a Wavelit setup (setup.json is missing).");
            var setup = JsonSerializer.Deserialize<WavelitSetup>(ReadEntry(setupEntry, MaxJsonBytes), Json)
                ?? throw new SetupException("This setup file is empty.");
            setup = Validate(setup);
            byte[]? preview = zip.GetEntry(PreviewEntry) is { } p ? ReadEntry(p, MaxPreviewBytes) : null;
            if (preview is not null && ImageType(preview) is null) preview = null;
            byte[]? image = null;
            string? ext = null;
            if (setup.Wallpaper?.ImageEntry is { } name)
            {
                // Only the exact entry the setup names; zip paths are never used as file paths.
                var entry = zip.GetEntry(name) ?? throw new SetupException("The setup's picture is missing from the file.");
                image = ReadEntry(entry, MaxImageBytes);
                ext = ImageType(image) ?? throw new SetupException("The setup's picture isn't a JPEG, PNG or WebP image.");
            }
            return new Contents(setup, preview, image, ext);
        }
        catch (InvalidDataException ex)
        {
            throw new SetupException("This setup file is damaged.", ex);
        }
        catch (JsonException ex)
        {
            throw new SetupException("This setup file is damaged or from a newer Wavelit.", ex);
        }
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, long max)
    {
        if (entry.Length > max) throw new SetupException("Part of this setup file is too large.");
        using var s = entry.Open();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        // The declared size can lie (zip bombs): stop at the limit whatever the header says.
        while ((n = s.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (buffer.Length + n > max) throw new SetupException("Part of this setup file is too large.");
            buffer.Write(chunk, 0, n);
        }
        return buffer.ToArray();
    }

    /// <summary>".jpg", ".png" or ".webp" from the file's first bytes; null for anything else.</summary>
    public static string? ImageType(byte[] b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return ".jpg";
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return ".png";
        if (b.Length >= 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 && b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50) return ".webp";
        return null;
    }

    // ---------------------------------------------------------------- validation

    /// <summary>
    /// Checks and cleans a setup from anywhere (a file, the community). Anything unknown is dropped or rejected;
    /// shader code must pass <see cref="ShaderLint"/>; URLs must be https; web pages are never accepted (a shared
    /// setup must not be able to put a third-party site on someone's desktop).
    /// </summary>
    public static WavelitSetup Validate(WavelitSetup s)
    {
        if (s.Format is < 1 or > CurrentFormat) throw new SetupException("This setup was made with a newer Wavelit. Update Wavelit to use it.");
        var custom = new Dictionary<string, SetupOverlay>();
        foreach (var (id, o) in s.CustomOverlays ?? new Dictionary<string, SetupOverlay>())
        {
            if (!InteractiveSettings.IsCustom(id) || !CustomId().IsMatch(id) || o is null || string.IsNullOrWhiteSpace(o.Code)) continue;
            if (o.Code.Length > MaxShaderChars) throw new SetupException("An overlay in this setup is too large.");
            if (ShaderLint.Check(o.Code, ShaderKind.Overlay).Count > 0) throw new SetupException("An overlay in this setup didn't pass Wavelit's safety checks.");
            custom[id] = new SetupOverlay(Text(o.Title, 60) ?? "Shared overlay", o.Code, o.UsesPointer);
            if (custom.Count >= 4) break;
        }
        var overlays = (s.Overlays ?? []).Where(o => o is not null)
            .Select(o => o.Normalize(custom.Keys)).Where(o => o.IsOn).Take(AppSettings.MaxOverlayLayers + 1).ToList();
        foreach (var key in custom.Keys.Where(k => overlays.All(o => o.Style != k)).ToList()) custom.Remove(key);

        SetupWidgets? widgets = null;
        if (s.Widgets is { } w)
        {
            var desk = new DesktopSettings(w.On, "custom", (w.Items ?? []).Where(x => x is not null).Take(DesktopSettings.MaxWidgets).ToList()).Normalize();
            widgets = new SetupWidgets(w.On, desk.Items.Select(x => x with { MonitorId = null }).ToList(), w.FollowCursor, w.PulseWithMusic);
        }

        return s with
        {
            Name = Text(s.Name, 60) ?? "Shared setup",
            Author = Text(s.Author, 40),
            Description = Text(s.Description, 280),
            Wallpaper = s.Wallpaper is null ? null : ValidateWallpaper(s.Wallpaper),
            Overlays = overlays,
            CustomOverlays = custom,
            Widgets = widgets,
        };
    }

    private static SetupWallpaper ValidateWallpaper(SetupWallpaper w)
    {
        var clean = w with
        {
            Title = Text(w.Title, 120) ?? "Shared wallpaper",
            Author = Text(w.Author, 80),
            AuthorUrl = Https(w.AuthorUrl),
            PageUrl = Https(w.PageUrl),
            License = Text(w.License, 200),
            ThumbnailUrl = Https(w.ThumbnailUrl),
            Effect = w.Kind == WallpaperKind.Image ? ImageEffects.Normalize(w.Effect) : null,
            MadeWith = Text(w.MadeWith, 60),
            SourceRef = Text(w.SourceRef, 200),
            Width = w.Width is > 0 and <= 32768 ? w.Width : null,
            Height = w.Height is > 0 and <= 32768 ? w.Height : null,
            DurationSeconds = w.DurationSeconds is > 0 and < 86400 ? w.DurationSeconds : null,
        };
        switch (w.Kind)
        {
            case WallpaperKind.Shader when w.Source == WallpaperSources.BuiltIn:
                if (BuiltInShaders.Find("builtin-" + w.ShaderId) is null) throw new SetupException("This setup uses a built-in wallpaper this version of Wavelit doesn't have. Update Wavelit to use it.");
                return clean with { ShaderCode = null, RemoteUrl = null, ImageEntry = null };
            case WallpaperKind.Shader when w.Source == WallpaperSources.Shadertoy:
                if (w.ShaderId is null || !ShadertoyId().IsMatch(w.ShaderId)) throw new SetupException("This setup's Shadertoy wallpaper isn't valid.");
                return clean with { ShaderCode = null, RemoteUrl = null, ImageEntry = null };
            case WallpaperKind.Shader:
                if (string.IsNullOrWhiteSpace(w.ShaderCode) || w.ShaderCode.Length > MaxShaderChars) throw new SetupException("This setup's live wallpaper is missing or too large.");
                if (ShaderLint.Check(w.ShaderCode, ShaderKind.Wallpaper).Count > 0) throw new SetupException("This setup's live wallpaper didn't pass Wavelit's safety checks.");
                return clean with { Source = w.Source == WallpaperSources.GeneratedShader ? WallpaperSources.GeneratedShader : WallpaperSources.Pasted, ShaderId = null, RemoteUrl = null, ImageEntry = null };
            case WallpaperKind.Image when w.ImageEntry is not null:
                if (!ImageEntryName().IsMatch(w.ImageEntry)) throw new SetupException("This setup's picture isn't valid.");
                return clean with { Source = WallpaperSources.Local, RemoteUrl = null, ShaderId = null, ShaderCode = null };
            case WallpaperKind.Image or WallpaperKind.Video when RemoteSources.Contains(w.Source):
                if (Https(w.RemoteUrl) is not { } url) throw new SetupException("This setup's wallpaper has no valid download link.");
                return clean with { RemoteUrl = url, ShaderId = null, ShaderCode = null, ImageEntry = null };
            default:
                throw new SetupException(w.Kind == WallpaperKind.Web
                    ? "Setups can't include web pages, so this one can't be used."
                    : "This setup's wallpaper can't be shared (it's a file on someone else's PC).");
        }
    }

    // ---------------------------------------------------------------- writing

    public static void Write(Stream output, WavelitSetup setup, byte[]? preview, byte[]? image, string? imageExtension)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        if (image is not null && setup.Wallpaper is { } w)
        {
            string name = "wallpaper" + (imageExtension ?? ".jpg");
            setup = setup with { Wallpaper = w with { ImageEntry = name } };
            using var s = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
            s.Write(image);
        }
        using (var s = zip.CreateEntry(SetupEntry, CompressionLevel.Optimal).Open())
            JsonSerializer.Serialize(s, setup, Json);
        if (preview is not null)
        {
            using var s = zip.CreateEntry(PreviewEntry, CompressionLevel.NoCompression).Open();
            s.Write(preview);
        }
    }

    /// <summary>The wallpaper part of a setup for a library item; null with a reason when it can't be shared.</summary>
    public static (SetupWallpaper? Wallpaper, string? Reason) Describe(WallpaperItem item)
    {
        var w = new SetupWallpaper(item.Kind, item.Source, item.Title, item.Author, item.AuthorUrl, item.PageUrl, item.License,
            item.ThumbnailUrl, item.RemoteUrl, item.Width, item.Height, item.DurationSeconds, item.SourceRef, item.ShaderId,
            null, item.Kind == WallpaperKind.Image ? item.Effect : null, item.MadeWith);
        return item switch
        {
            { IsBuiltIn: true } => (w, null),
            { Source: WallpaperSources.Shadertoy } => (w, null),
            { Kind: WallpaperKind.Shader, ShaderCode: { Length: > 0 } code } => (w with { ShaderCode = code, ShaderId = null }, null),
            { Kind: WallpaperKind.Image, IsLocalFile: true } => (w with { RemoteUrl = null }, null),   // the picture goes in the file
            { Kind: WallpaperKind.Image or WallpaperKind.Video } when RemoteSources.Contains(item.Source) && item.RemoteUrl is not null => (w, null),
            { Kind: WallpaperKind.Video, IsLocalFile: true } => (null, "Videos from your PC aren't included (they're too large to share). The overlays and widgets are."),
            { Kind: WallpaperKind.Web } => (null, "Web pages aren't included in setups. The overlays and widgets are."),
            _ => (null, "This wallpaper can't be shared. The overlays and widgets are."),
        };
    }

    /// <summary>The library item for a setup's wallpaper. Ids are derived from the content, so importing twice reuses it.</summary>
    public static WallpaperItem ToItem(SetupWallpaper w, string? imagePath)
    {
        if (w.Source == WallpaperSources.BuiltIn) return BuiltInShaders.Find("builtin-" + w.ShaderId)!;
        string id = w.Source == WallpaperSources.Shadertoy ? "shadertoy-" + w.ShaderId
            : "shared-" + Hash(w.Kind + "|" + w.Source + "|" + (w.ShaderCode ?? w.RemoteUrl ?? imagePath ?? w.Title));
        return new WallpaperItem
        {
            Id = id,
            Kind = w.Kind,
            Source = w.Source,
            Title = w.Title,
            Author = w.Author,
            AuthorUrl = w.AuthorUrl,
            PageUrl = w.PageUrl,
            License = w.License,
            ThumbnailUrl = w.ThumbnailUrl,
            RemoteUrl = w.RemoteUrl,
            FilePath = imagePath,
            Width = w.Width,
            Height = w.Height,
            DurationSeconds = w.DurationSeconds,
            SourceRef = w.SourceRef,
            ShaderId = w.ShaderId,
            ShaderCode = w.ShaderCode,
            Effect = w.Effect,
            MadeWith = w.MadeWith,
        };
    }

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();

    private static string? Text(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = new string(s.Where(c => !char.IsControl(c) || c == '\n').ToArray()).Trim();
        return s.Length > max ? s[..max] : s;
    }

    private static string? Https(string? url)
        => url is not null && url.Length <= 2048 && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? u.AbsoluteUri : null;

    [GeneratedRegex("^custom-[A-Za-z0-9_-]{1,40}$")]
    private static partial Regex CustomId();

    [GeneratedRegex("^[A-Za-z0-9]{4,12}$")]
    private static partial Regex ShadertoyId();

    [GeneratedRegex(@"^wallpaper\.(jpg|png|webp)$")]
    private static partial Regex ImageEntryName();
}

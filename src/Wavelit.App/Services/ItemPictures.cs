using System.IO;
using System.Windows.Media.Imaging;
using Wavelit.App.Wallpaper;
using Wavelit.Core.Library;
using Wavelit.Core.Storage;

namespace Wavelit.App.Services;

/// <summary>
/// Where a wallpaper's picture lives on this PC (round 14): the picture the user chose or the Studio rendered, then
/// the frame captured while it played, the image itself, its downloaded thumbnail, or the built-in's own picture.
/// Used by library cards and as the fallback cover for presets.
/// </summary>
public static class ItemPictures
{
    /// <summary>The folder pictures the user picked for library items are copied to.</summary>
    public static string Folder(AppPaths paths) => Path.Combine(paths.Root, "pictures");

    /// <summary>The best local picture file for <paramref name="item"/>, or null (built-ins use <see cref="BuiltInBytes"/>).</summary>
    public static string? FileFor(AppPaths paths, WallpaperItem item)
    {
        if (item.ThumbnailPath is { } own && IsOurs(paths, own) && File.Exists(own)) return own;
        string captured = WallpaperService.CapturedThumbnailPath(paths, item.Id);
        if (File.Exists(captured)) return captured;
        if (item is { Kind: WallpaperKind.Image, FilePath: { } file })
        {
            string full = item.IsLocalFile ? file : Path.Combine(paths.MediaCache, Path.GetFileName(file));
            if (File.Exists(full)) return full;
        }
        if (item.ThumbnailUrl is { } url && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            string cached = Path.Combine(paths.ThumbnailCache, MediaCache.FileNameFor(url, ".img"));
            if (File.Exists(cached)) return cached;
        }
        return null;
    }

    /// <summary>A path stored in library.json is only trusted inside Wavelit's own folder.</summary>
    public static bool IsOurs(AppPaths paths, string path)
    {
        try { return Path.GetFullPath(path).StartsWith(Path.GetFullPath(paths.Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    public static byte[]? BuiltInBytes(string? key)
    {
        if (key is null || !System.Text.RegularExpressions.Regex.IsMatch(key, "^[a-z0-9]{1,30}$")) return null;
        try
        {
            var info = System.Windows.Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/BuiltIn/{key}.jpg"));
            if (info is null) return null;
            using var stream = info.Stream;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
        catch (IOException) { return null; }
    }

    /// <summary>The item's picture as a JPEG at most <paramref name="width"/> wide, or null when it has none.</summary>
    public static byte[]? Jpeg(AppPaths paths, WallpaperItem item, int width = 960)
    {
        byte[]? source = item.IsBuiltIn ? BuiltInBytes(item.ShaderId) : null;
        try
        {
            if (source is null && FileFor(paths, item) is { } file) source = File.ReadAllBytes(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return source is null ? null : Reencode(source, width);
    }

    /// <summary>Decodes any picture Windows can read and writes it as a JPEG at most <paramref name="width"/> wide; null if it can't be read.</summary>
    public static byte[]? Reencode(byte[] source, int width)
    {
        try
        {
            using var input = new MemoryStream(source);
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            BitmapSource frame = decoder.Frames[0];
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 || frame.PixelWidth > 20000 || frame.PixelHeight > 20000) return null;
            if (frame.PixelWidth > width)
            {
                double k = (double)width / frame.PixelWidth;
                frame = new TransformedBitmap(frame, new System.Windows.Media.ScaleTransform(k, k));
            }
            var encoder = new JpegBitmapEncoder { QualityLevel = 86 };
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}

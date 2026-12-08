using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.Logging;
using Wavelit.Core.Sharing;
using Wavelit.Core.Storage;

namespace Wavelit.App.Services;

/// <summary>One setup in the community gallery.</summary>
public sealed record CommunityEntry(string Id, string Name, string? Author, string? Description, IReadOnlyList<string> Tags, string Preview, string File);

/// <summary>
/// The Community tab's gallery (round 11). Setups live in the project's GitHub repository under <c>community/</c>
/// (<c>index.json</c>, <c>setups/</c>, <c>previews/</c>), added by the maintainer after reviewing submissions, so
/// everything shown is moderated. A copy of that folder ships with the app: the gallery works offline and before the
/// online index exists. Every downloaded setup is validated like any other setup file.
/// </summary>
public sealed partial class CommunityService(IHttpClientFactory http, AppPaths paths, ILogger<CommunityService> logger)
{
    public const string HttpClientName = "community";
    public const string Repository = "https://github.com/NDNathanRocks/WaveLit";
    public const string RemoteBase = "https://raw.githubusercontent.com/NDNathanRocks/WaveLit/main/community/";
    /// <summary>The issue form people use to submit a setup (the maintainer reviews it and adds it to community/).</summary>
    public const string SubmitUrl = Repository + "/issues/new?template=share-setup.yml";
    private static readonly TimeSpan IndexMaxAge = TimeSpan.FromHours(12);
    private const long MaxIndexBytes = 1024 * 1024;
    private const long MaxPreviewBytes = 3 * 1024 * 1024;

    private string Bundled => Path.Combine(AppContext.BaseDirectory, "community");
    private string CacheDir => Path.Combine(paths.CacheRoot, "community");

    /// <summary>The gallery: the online index when it can be read (cached for 12 hours), else the copy shipped with the app.</summary>
    public async Task<(IReadOnlyList<CommunityEntry> Entries, bool Online)> LoadAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(CacheDir);
        string cached = Path.Combine(CacheDir, "index.json");
        string? json = null;
        bool online = false;
        if (File.Exists(cached) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cached) < IndexMaxAge)
        {
            json = await File.ReadAllTextAsync(cached, ct);
            online = true;
        }
        else
        {
            try
            {
                var bytes = await DownloadAsync(RemoteBase + "index.json", MaxIndexBytes, ct);
                json = System.Text.Encoding.UTF8.GetString(bytes);
                if (Parse(json).Count > 0)
                {
                    await File.WriteAllTextAsync(cached, json, ct);
                    online = true;
                }
                else json = null;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogInformation("Community index unavailable ({Error}); using the copy shipped with Wavelit", ex.Message);
                if (File.Exists(cached)) { json = await File.ReadAllTextAsync(cached, ct); online = true; }
            }
        }
        if (json is null)
        {
            string local = Path.Combine(Bundled, "index.json");
            json = File.Exists(local) ? await File.ReadAllTextAsync(local, ct) : "{}";
            online = false;
        }
        var entries = Parse(json);
        // Online entries must resolve under the repository; bundled ones under the app folder.
        return (entries, online);
    }

    /// <summary>The index's entries, keeping only well-formed ones (relative paths inside community/, no "..").</summary>
    internal static IReadOnlyList<CommunityEntry> Parse(string json)
    {
        var list = new List<CommunityEntry>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("setups", out var setups) || setups.ValueKind != JsonValueKind.Array) return list;
            foreach (var e in setups.EnumerateArray())
            {
                string? id = Str(e, "id"), name = Str(e, "name"), preview = Str(e, "preview"), file = Str(e, "file");
                if (id is null || !IdPattern().IsMatch(id) || name is null || preview is null || file is null) continue;
                if (!PathPattern().IsMatch(preview) || !PathPattern().IsMatch(file)) continue;
                if (!(file.EndsWith(".json", StringComparison.Ordinal) || file.EndsWith(SetupFile.Extension, StringComparison.Ordinal))) continue;
                var tags = e.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array
                    ? t.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(x => x.Length <= 20).Take(4).ToList()
                    : [];
                list.Add(new CommunityEntry(id, Cap(name, 60), Str(e, "author") is { } a ? Cap(a, 40) : null,
                    Str(e, "description") is { } d ? Cap(d, 200) : null, tags, preview, file));
                if (list.Count >= 200) break;
            }
        }
        catch (JsonException) { }
        return list;
    }

    public async Task<ImageSource?> LoadPreviewAsync(CommunityEntry entry, bool online, CancellationToken ct)
    {
        try
        {
            byte[]? bytes;
            string local = Path.Combine(Bundled, entry.Preview.Replace('/', Path.DirectorySeparatorChar));
            string cached = Path.Combine(CacheDir, "previews", entry.Id + ".jpg");
            if (!online && File.Exists(local)) bytes = await File.ReadAllBytesAsync(local, ct);
            else if (File.Exists(cached)) bytes = await File.ReadAllBytesAsync(cached, ct);
            else
            {
                try
                {
                    bytes = await DownloadAsync(RemoteBase + entry.Preview, MaxPreviewBytes, ct);
                    if (SetupFile.ImageType(bytes) is null) return null;
                    Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
                    await File.WriteAllBytesAsync(cached, bytes, ct);
                }
                catch (HttpRequestException) when (File.Exists(local))
                {
                    bytes = await File.ReadAllBytesAsync(local, ct);
                }
            }
            if (SetupFile.ImageType(bytes) is null) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 640;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or NotSupportedException or FormatException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Community preview {Id} unavailable", entry.Id);
            return null;
        }
    }

    /// <summary>Fetches and validates a setup (from the repository, or the bundled copy when offline).</summary>
    public async Task<SetupFile.Contents> GetAsync(CommunityEntry entry, bool online, CancellationToken ct)
    {
        byte[] bytes;
        string local = Path.Combine(Bundled, entry.File.Replace('/', Path.DirectorySeparatorChar));
        if (!online && File.Exists(local)) bytes = await File.ReadAllBytesAsync(local, ct);
        else
        {
            try { bytes = await DownloadAsync(RemoteBase + entry.File, SetupFile.MaxFileBytes, ct); }
            catch (HttpRequestException) when (File.Exists(local)) { bytes = await File.ReadAllBytesAsync(local, ct); }
            catch (HttpRequestException ex) { throw new SetupException("Couldn't download this setup. Check your connection and try again.", ex); }
        }
        if (entry.File.EndsWith(".json", StringComparison.Ordinal))
        {
            try
            {
                var setup = JsonSerializer.Deserialize<WavelitSetup>(bytes, SetupFile.Json) ?? throw new SetupException("This setup is empty.");
                return new SetupFile.Contents(SetupFile.Validate(setup), null, null, null);
            }
            catch (JsonException ex) { throw new SetupException("This setup is damaged.", ex); }
        }
        using var ms = new MemoryStream(bytes);
        return SetupFile.Read(ms);
    }

    private async Task<byte[]> DownloadAsync(string url, long max, CancellationToken ct)
    {
        using var response = await http.CreateClient(HttpClientName).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > max) throw new HttpRequestException("Too large");
        await using var s = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = await s.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + n > max) throw new HttpRequestException("Too large");
            buffer.Write(chunk, 0, n);
        }
        return buffer.ToArray();
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    private static string Cap(string s, int max) => s.Length > max ? s[..max] : s;

    [GeneratedRegex("^[a-z0-9-]{1,40}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^(setups|previews)/[a-z0-9-]{1,40}\.(json|wavelit|jpg)$")]
    private static partial Regex PathPattern();
}

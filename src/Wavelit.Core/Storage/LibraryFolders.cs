using System.Text.RegularExpressions;
using Wavelit.Core.Library;

namespace Wavelit.Core.Storage;

/// <summary>A folder the user made in the Library (round 14). An item can be in several folders.</summary>
public sealed record LibraryFolder(string Id, string Name, IReadOnlyList<string> ItemIds)
{
    public const int Max = 50, MaxName = 40, MaxItems = 2000;
}

/// <summary>How the Library sorts.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<LibrarySort>))]
public enum LibrarySort { Recent, Name, Kind }

/// <summary>
/// The Library's sections and folders (round 14): the built-in sections (All, Favourites, Made by you, Included,
/// Downloaded, Your files), the user's folders, favourites and hidden built-ins. Pure functions over settings.
/// </summary>
public static partial class LibraryOrganizer
{
    public const string All = "all", Favourites = "fav", Mine = "mine", Included = "included", Downloaded = "downloaded", Files = "files";
    public const int MaxFavourites = 5000;

    public static readonly IReadOnlyList<(string Id, string Name)> Sections =
    [
        (All, "All"), (Favourites, "Favourites"), (Mine, "Made by you"), (Included, "Included"), (Downloaded, "Downloaded"), (Files, "Your files"),
    ];

    private static readonly HashSet<string> MadeSources = [WallpaperSources.Pasted, WallpaperSources.GeneratedShader, WallpaperSources.Generated];
    private static readonly HashSet<string> DownloadSources =
    [
        WallpaperSources.Pexels, WallpaperSources.Shadertoy, WallpaperSources.Pixabay, WallpaperSources.Wallhaven,
        WallpaperSources.Nasa, WallpaperSources.Openverse, WallpaperSources.Commons,
    ];

    public static string NewFolderId() => "f" + Guid.NewGuid().ToString("N")[..10];

    public static bool IsFolderId(string? id) => id is not null && FolderId().IsMatch(id);

    /// <summary>One line of at most <see cref="LibraryFolder.MaxName"/> characters; null when nothing is left.</summary>
    public static string? CleanName(string? name)
    {
        string n = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (n.Length > LibraryFolder.MaxName) n = n[..LibraryFolder.MaxName].TrimEnd();
        return n.Length == 0 ? null : n;
    }

    /// <summary>Is <paramref name="item"/> in the section or folder <paramref name="section"/>? Hidden built-ins only show when asked.</summary>
    public static bool InSection(string section, WallpaperItem item, AppSettings s, bool showHidden = false)
    {
        if (item.IsBuiltIn && !showHidden && s.HiddenBuiltIns.Contains(item.Id)) return false;
        return section switch
        {
            All => true,
            Favourites => s.Favourites.Contains(item.Id),
            Mine => MadeSources.Contains(item.Source),
            Included => item.IsBuiltIn,
            Downloaded => DownloadSources.Contains(item.Source),
            Files => item.Source is WallpaperSources.Local or WallpaperSources.Url,
            _ => s.LibraryFolders.FirstOrDefault(f => f.Id == section) is { } folder && folder.ItemIds.Contains(item.Id),
        };
    }

    /// <summary>The items to show: in the section, matching the search (title, author, prompt), sorted.</summary>
    public static IReadOnlyList<WallpaperItem> Filter(IEnumerable<WallpaperItem> items, AppSettings s, string section, string? search, LibrarySort sort, bool showHidden = false)
    {
        string q = (search ?? "").Trim();
        var list = items.Where(i => InSection(section, i, s, showHidden))
            .Where(i => q.Length == 0 || Has(i.Title, q) || Has(i.Author, q) || Has(i.Prompt, q));
        return (sort switch
        {
            LibrarySort.Name => list.OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase),
            LibrarySort.Kind => list.OrderBy(i => i.Kind).ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase),
            // Newest first, the included shaders after the user's own things.
            _ => list.OrderBy(i => i.IsBuiltIn).ThenByDescending(i => i.IsBuiltIn ? DateTimeOffset.MinValue : i.AddedAt),
        }).ToList();
    }

    private static bool Has(string? text, string q) => text?.Contains(q, StringComparison.CurrentCultureIgnoreCase) == true;

    // ---------------------------------------------------------------- changes (pure: settings in, settings out)

    public static AppSettings AddFolder(AppSettings s, string name, out LibraryFolder? folder)
    {
        folder = null;
        if (CleanName(name) is not { } clean || s.LibraryFolders.Count >= LibraryFolder.Max) return s;
        folder = new LibraryFolder(NewFolderId(), clean, []);
        return s with { LibraryFolders = [.. s.LibraryFolders, folder] };
    }

    public static AppSettings RenameFolder(AppSettings s, string id, string name)
        => CleanName(name) is { } clean ? s with { LibraryFolders = s.LibraryFolders.Select(f => f.Id == id ? f with { Name = clean } : f).ToList() } : s;

    public static AppSettings DeleteFolder(AppSettings s, string id) => s with { LibraryFolders = s.LibraryFolders.Where(f => f.Id != id).ToList() };

    public static AppSettings AddToFolder(AppSettings s, string folderId, IEnumerable<string> itemIds)
    {
        var ids = itemIds.ToList();
        return s with
        {
            LibraryFolders = s.LibraryFolders.Select(f => f.Id == folderId
                ? f with { ItemIds = f.ItemIds.Concat(ids).Distinct().Take(LibraryFolder.MaxItems).ToList() } : f).ToList(),
        };
    }

    public static AppSettings RemoveFromFolder(AppSettings s, string folderId, IEnumerable<string> itemIds)
    {
        var ids = itemIds.ToHashSet();
        return s with { LibraryFolders = s.LibraryFolders.Select(f => f.Id == folderId ? f with { ItemIds = f.ItemIds.Where(i => !ids.Contains(i)).ToList() } : f).ToList() };
    }

    public static AppSettings SetFavourite(AppSettings s, IEnumerable<string> itemIds, bool on)
    {
        var ids = itemIds.ToList();
        return s with
        {
            Favourites = on ? s.Favourites.Concat(ids).Distinct().Take(MaxFavourites).ToList() : s.Favourites.Where(i => !ids.Contains(i)).ToList(),
        };
    }

    public static AppSettings SetHidden(AppSettings s, IEnumerable<string> builtInIds, bool hidden)
    {
        var ids = builtInIds.ToList();
        return s with { HiddenBuiltIns = hidden ? s.HiddenBuiltIns.Concat(ids).Distinct().ToList() : s.HiddenBuiltIns.Where(i => !ids.Contains(i)).ToList() };
    }

    /// <summary>An item left the Library: forget it in folders and favourites.</summary>
    public static AppSettings Forget(AppSettings s, string itemId) => s with
    {
        Favourites = s.Favourites.Where(i => i != itemId).ToList(),
        LibraryFolders = s.LibraryFolders.Select(f => f.ItemIds.Contains(itemId) ? f with { ItemIds = f.ItemIds.Where(i => i != itemId).ToList() } : f).ToList(),
    };

    /// <summary>Where an item is used, in words ("on your desktop", "in the preset “Rainy focus”"…), for a warning before it's removed.</summary>
    public static IReadOnlyList<string> UsesOf(AppSettings s, string itemId)
    {
        var uses = new List<string>();
        if (s.Displays.SharedItemId == itemId || s.Displays.PerDisplay.Values.Contains(itemId)) uses.Add("on your desktop");
        foreach (var p in s.Presets.Where(p => p.Look.ItemIds.Contains(itemId))) uses.Add($"in the preset “{p.Name}”");
        if (s.DayNight is { } dn && (dn.DayItemId == itemId || dn.NightItemId == itemId)) uses.Add("in your day and night schedule");
        return uses;
    }

    /// <summary>Folders and lists with valid ids and names, within the limits.</summary>
    public static AppSettings Normalize(AppSettings s) => s with
    {
        LibraryFolders = (s.LibraryFolders ?? [])
            .Where(f => f is not null && IsFolderId(f.Id) && CleanName(f.Name) is not null)
            .DistinctBy(f => f.Id)
            .Take(LibraryFolder.Max)
            .Select(f => f with { Name = CleanName(f.Name)!, ItemIds = (f.ItemIds ?? []).Where(i => !string.IsNullOrEmpty(i)).Distinct().Take(LibraryFolder.MaxItems).ToList() })
            .ToList(),
        Favourites = (s.Favourites ?? []).Where(i => !string.IsNullOrEmpty(i)).Distinct().Take(MaxFavourites).ToList(),
        HiddenBuiltIns = (s.HiddenBuiltIns ?? []).Where(i => !string.IsNullOrEmpty(i)).Distinct().Take(200).ToList(),
        LibrarySort = Enum.IsDefined(s.LibrarySort) ? s.LibrarySort : LibrarySort.Recent,
    };

    [GeneratedRegex("^f[0-9a-f]{10}$")]
    private static partial Regex FolderId();
}

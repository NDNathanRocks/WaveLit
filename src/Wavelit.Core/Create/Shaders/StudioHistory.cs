using Wavelit.Core.Library;
using Wavelit.Core.Storage;

namespace Wavelit.Core.Create.Shaders;

/// <summary>One Studio creation, kept so the user can go back to it or branch from it.</summary>
public sealed record StudioEntry
{
    public required string Id { get; init; }
    public required ShaderKind Kind { get; init; }
    public required string Prompt { get; init; }
    public Interactivity Interactivity { get; init; }
    public string Palette { get; init; } = ShaderPalettes.Auto;
    public MotionSpeed Speed { get; init; } = MotionSpeed.Calm;
    public required string Title { get; init; }
    public string Description { get; init; } = "";
    public required string Code { get; init; }
    public string Mood { get; init; } = "abstract";
    public bool UsesPointer { get; init; }
    /// <summary>Model that wrote it (or "pasted").</summary>
    public string Model { get; init; } = "";
    public double FrameMs { get; init; }
    public string? ThumbnailPath { get; init; }
    /// <summary>The entry this one refined, if any.</summary>
    public string? ParentId { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    /// <summary>The recipe it was made from (Remix loads it back), if any.</summary>
    public ShaderRecipe? Recipe { get; init; }
    /// <summary>How it reacts to music (Audio tab), if it does.</summary>
    public MusicReaction? Music { get; init; }
    /// <summary>The Overlay Designer choices it was built from (opening it restores the designer), if any.</summary>
    public OverlayDesign? Design { get; init; }
    /// <summary>Made by the Overlay Designer (choices, no AI): never labelled "Made with AI".</summary>
    public bool IsDesigned => Model == OverlayDesign.Author;
    /// <summary>Slider values the user chose (null = the shader's defaults).</summary>
    public double[]? Params { get; init; }

    /// <summary>The resolution it passed the check at (1, or 0.75 / 0.5 when it's only light enough there).</summary>
    public double RenderScale { get; init; } = 1;

    /// <summary>The project this version belongs to (round 14).</summary>
    public string? ProjectId { get; init; }

    public ShaderRequest Request => new(Kind, Prompt, Interactivity, Palette, Speed, Recipe: Recipe, Music: Music);
}

/// <summary>
/// A Studio project (round 14): a name, and versions on two tracks, a live wallpaper and an overlay that goes
/// with it. Every Create, Refine, pasted answer or Designer save adds a version; nothing becomes a separate
/// "creation". Publishing (Add to Library / Add to Overlays) is explicit and links one item per track.
/// </summary>
public sealed record StudioProject
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>The user chose the name; AI titles no longer replace it.</summary>
    public bool Named { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    /// <summary>The version the user marked as "the one", per track (entry ids).</summary>
    public string? WallpaperStar { get; init; }
    public string? OverlayStar { get; init; }
    /// <summary>The library item this project's wallpaper was added as, and the version it holds.</summary>
    public string? LibraryItemId { get; init; }
    public string? LibraryEntryId { get; init; }
    /// <summary>The Overlays-page overlay this project's overlay was added as, and the version it holds.</summary>
    public string? OverlayId { get; init; }
    public string? OverlayEntryId { get; init; }

    public string? StarFor(ShaderKind kind) => kind == ShaderKind.Overlay ? OverlayStar : WallpaperStar;
    public string? PublishedEntryFor(ShaderKind kind) => kind == ShaderKind.Overlay ? OverlayEntryId : LibraryEntryId;
    public bool IsPublished => LibraryItemId is not null || OverlayId is not null;

    public const int MaxName = 40;

    /// <summary>One line, at most <see cref="MaxName"/> characters; null when nothing is left.</summary>
    public static string? CleanName(string? name)
    {
        string n = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (n.Length > MaxName) n = n[..MaxName].TrimEnd();
        return n.Length == 0 ? null : n;
    }
}

/// <summary>
/// The Studio's projects and their versions: studio/projects.json and studio/history.json (versions, newest
/// first), with each version's thumbnail in the same folder. Thread-safe.
/// </summary>
public sealed class StudioHistory
{
    /// <summary>Versions kept per track; starred and published versions are never pruned.</summary>
    public const int MaxVersions = 30;
    /// <summary>Projects kept; past this the oldest project with nothing published or starred is dropped.</summary>
    public const int MaxProjects = 60;

    private readonly string _folder;
    private readonly string _file;
    private readonly string _projectsFile;
    private readonly Lock _gate = new();
    private List<StudioEntry> _entries;
    private List<StudioProject> _projects;

    public StudioHistory(AppPaths paths)
    {
        _folder = Path.Combine(paths.Creations, "studio");
        Directory.CreateDirectory(_folder);
        _file = Path.Combine(_folder, "history.json");
        _projectsFile = Path.Combine(_folder, "projects.json");
        _entries = JsonFile.Read<List<StudioEntry>>(_file)?.Where(e => e is { Id: not null, Code: not null }).ToList() ?? [];
        _projects = JsonFile.Read<List<StudioProject>>(_projectsFile)?.Where(p => p is { Id: not null, Name: not null }).DistinctBy(p => p.Id).ToList() ?? [];
        if (Migrate())
        {
            // The pre-project history is kept once, untouched, next to the new files.
            string backup = _file + ".bak";
            try { if (File.Exists(_file) && !File.Exists(backup)) File.Copy(_file, backup); } catch (IOException) { }
            Save();
        }
    }

    public event EventHandler? Changed;

    /// <summary>Every version, newest first.</summary>
    public IReadOnlyList<StudioEntry> All
    {
        get { lock (_gate) return _entries.ToList(); }
    }

    /// <summary>Projects, most recently changed first.</summary>
    public IReadOnlyList<StudioProject> Projects
    {
        get { lock (_gate) return _projects.OrderByDescending(p => p.UpdatedAt).ToList(); }
    }

    public StudioProject? Project(string? id)
    {
        if (id is null) return null;
        lock (_gate) return _projects.FirstOrDefault(p => p.Id == id);
    }

    /// <summary>A project's versions on one track (or both), newest first.</summary>
    public IReadOnlyList<StudioEntry> Versions(string projectId, ShaderKind? kind = null)
    {
        lock (_gate) return _entries.Where(e => e.ProjectId == projectId && (kind is null || e.Kind == kind)).ToList();
    }

    public StudioEntry? Find(string? entryId)
    {
        if (entryId is null) return null;
        lock (_gate) return _entries.FirstOrDefault(e => e.Id == entryId);
    }

    public static string NewId() => "st-" + Guid.NewGuid().ToString("N")[..12];
    public static string NewProjectId() => "pj-" + Guid.NewGuid().ToString("N")[..12];

    /// <summary>Starts an empty project.</summary>
    public StudioProject CreateProject(string? name)
    {
        string? clean = StudioProject.CleanName(name);
        var project = new StudioProject { Id = NewProjectId(), Name = clean ?? "Untitled project", Named = clean is not null };
        lock (_gate)
        {
            _projects.Add(project);
            PruneProjects();
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return project;
    }

    /// <summary>
    /// Adds a version (and its PNG thumbnail) to its project; an entry without a project starts one. An unnamed
    /// project takes the version's title.
    /// </summary>
    public StudioEntry Add(StudioEntry entry, byte[]? thumbnailPng)
    {
        string? thumb = null;
        if (thumbnailPng is { Length: > 0 })
        {
            thumb = Path.Combine(_folder, entry.Id + ".png");
            File.WriteAllBytes(thumb, thumbnailPng);
        }
        List<StudioEntry> dropped;
        StudioEntry stored;
        lock (_gate)
        {
            var project = entry.ProjectId is { } pid ? _projects.FirstOrDefault(p => p.Id == pid) : null;
            if (project is null)
            {
                project = new StudioProject { Id = NewProjectId(), Name = StudioProject.CleanName(entry.Title) ?? "Untitled project" };
                _projects.Add(project);
            }
            stored = entry with { ThumbnailPath = thumb, ProjectId = project.Id };
            var updated = project with
            {
                UpdatedAt = DateTimeOffset.UtcNow,
                Name = project.Named ? project.Name : StudioProject.CleanName(stored.Title) ?? project.Name,
            };
            Replace(updated);
            _entries.RemoveAll(e => e.Id == stored.Id);
            _entries.Insert(0, stored);
            dropped = PruneVersions(updated);
            dropped.AddRange(PruneProjects());
            Save();
        }
        foreach (var old in dropped) TryDelete(old.ThumbnailPath);
        Changed?.Invoke(this, EventArgs.Empty);
        return stored;
    }

    /// <summary>Changes a project (rename, star, publish links). Returns the new project, or null if it's gone.</summary>
    public StudioProject? Update(string projectId, Func<StudioProject, StudioProject> change)
    {
        StudioProject? next;
        lock (_gate)
        {
            var project = _projects.FirstOrDefault(p => p.Id == projectId);
            if (project is null) return null;
            next = change(project) with { Id = project.Id };
            Replace(next);
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return next;
    }

    public StudioProject? Rename(string projectId, string name)
        => StudioProject.CleanName(name) is { } clean ? Update(projectId, p => p with { Name = clean, Named = true, UpdatedAt = DateTimeOffset.UtcNow }) : null;

    /// <summary>Marks (or, when it's already starred, unmarks) a version as the one.</summary>
    public StudioProject? Star(string projectId, StudioEntry version) => Update(projectId, p => version.Kind == ShaderKind.Overlay
        ? p with { OverlayStar = p.OverlayStar == version.Id ? null : version.Id }
        : p with { WallpaperStar = p.WallpaperStar == version.Id ? null : version.Id });

    /// <summary>Deletes a project with all its versions and their thumbnails. Returns what was removed.</summary>
    public StudioProject? DeleteProject(string projectId)
    {
        StudioProject? removed;
        List<StudioEntry> versions;
        lock (_gate)
        {
            removed = _projects.FirstOrDefault(p => p.Id == projectId);
            if (removed is null) return null;
            _projects.Remove(removed);
            versions = _entries.Where(e => e.ProjectId == projectId).ToList();
            _entries.RemoveAll(e => e.ProjectId == projectId);
            Save();
        }
        foreach (var v in versions) TryDelete(v.ThumbnailPath);
        Changed?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    /// <summary>Removes one version. The project stays (it may be empty for a moment).</summary>
    public void Remove(string id)
    {
        StudioEntry? removed;
        lock (_gate)
        {
            removed = _entries.FirstOrDefault(e => e.Id == id);
            if (removed is null) return;
            _entries.Remove(removed);
            if (removed.ProjectId is { } pid && _projects.FirstOrDefault(p => p.Id == pid) is { } p)
                Replace(p with
                {
                    WallpaperStar = p.WallpaperStar == id ? null : p.WallpaperStar,
                    OverlayStar = p.OverlayStar == id ? null : p.OverlayStar,
                });
            Save();
        }
        TryDelete(removed.ThumbnailPath);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Links projects to what was published before projects existed (library shaders and Studio overlays whose
    /// code matches a version), so their badges are right. Returns true if anything changed.
    /// </summary>
    public bool LinkPublished(IEnumerable<WallpaperItem> library, IReadOnlyDictionary<string, CustomOverlay> overlays)
    {
        var shaders = library.Where(i => i.Source == WallpaperSources.GeneratedShader && i.ShaderCode is not null)
            .GroupBy(i => i.ShaderCode!).ToDictionary(g => g.Key, g => g.First().Id);
        var overlayByCode = overlays.Where(kv => !kv.Value.IsDraft).GroupBy(kv => kv.Value.Code).ToDictionary(g => g.Key, g => g.First().Key);
        bool changed = false;
        lock (_gate)
        {
            foreach (var project in _projects.ToList())
            {
                var p = project;
                foreach (var e in _entries.Where(e => e.ProjectId == p.Id))
                {
                    if (p.LibraryItemId is null && e.Kind == ShaderKind.Wallpaper && shaders.TryGetValue(e.Code, out var itemId))
                        p = p with { LibraryItemId = itemId, LibraryEntryId = e.Id };
                    if (p.OverlayId is null && e.Kind == ShaderKind.Overlay && overlayByCode.TryGetValue(e.Code, out var overlayId))
                        p = p with { OverlayId = overlayId, OverlayEntryId = e.Id };
                }
                // A published item that no longer exists isn't published any more.
                if (p.LibraryItemId is { } li && !library.Any(i => i.Id == li)) p = p with { LibraryItemId = null, LibraryEntryId = null };
                if (p.OverlayId is { } oi && (!overlays.TryGetValue(oi, out var o) || o.IsDraft)) p = p with { OverlayId = null, OverlayEntryId = null };
                if (p != project) { Replace(p); changed = true; }
            }
            if (changed) Save();
        }
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    // ---------------------------------------------------------------- internals (call under _gate)

    private void Replace(StudioProject p)
    {
        int i = _projects.FindIndex(x => x.Id == p.Id);
        if (i >= 0) _projects[i] = p; else _projects.Add(p);
    }

    /// <summary>History from before projects: one project per refine chain (a version and the ones refined from it).</summary>
    private bool Migrate()
    {
        var known = _projects.Select(p => p.Id).ToHashSet();
        var orphans = _entries.Where(e => e.ProjectId is null || !known.Contains(e.ProjectId)).ToList();
        if (orphans.Count == 0) return false;
        var byId = _entries.ToDictionary(e => e.Id);
        string Root(StudioEntry e)
        {
            var seen = new HashSet<string>();
            while (e.ParentId is { } parent && byId.TryGetValue(parent, out var up) && seen.Add(e.Id)) e = up;
            return e.Id;
        }
        var assigned = new Dictionary<string, string>();   // entry id → project id
        foreach (var group in orphans.GroupBy(Root))
        {
            var versions = group.OrderBy(e => e.CreatedAt).ToList();
            var newest = versions[^1];
            var project = new StudioProject
            {
                Id = NewProjectId(),
                Name = StudioProject.CleanName(newest.Title) ?? "Untitled project",
                CreatedAt = versions[0].CreatedAt,
                UpdatedAt = newest.CreatedAt,
            };
            _projects.Add(project);
            foreach (var v in versions) assigned[v.Id] = project.Id;
        }
        _entries = _entries.Select(e => assigned.TryGetValue(e.Id, out var pid) ? e with { ProjectId = pid } : e).ToList();
        return true;
    }

    private List<StudioEntry> PruneVersions(StudioProject p)
    {
        var dropped = new List<StudioEntry>();
        foreach (var kind in new[] { ShaderKind.Wallpaper, ShaderKind.Overlay })
        {
            var keep = new HashSet<string?> { p.StarFor(kind), p.PublishedEntryFor(kind) };
            var versions = _entries.Where(e => e.ProjectId == p.Id && e.Kind == kind).ToList();   // newest first
            dropped.AddRange(versions.Skip(MaxVersions).Where(e => !keep.Contains(e.Id)));
        }
        _entries.RemoveAll(dropped.Contains);
        return dropped;
    }

    private List<StudioEntry> PruneProjects()
    {
        var dropped = new List<StudioEntry>();
        while (_projects.Count > MaxProjects)
        {
            var victim = _projects.Where(p => !p.IsPublished && p.WallpaperStar is null && p.OverlayStar is null)
                .OrderBy(p => p.UpdatedAt).FirstOrDefault();
            if (victim is null) break;   // everything left is published or starred: keep it all
            _projects.Remove(victim);
            dropped.AddRange(_entries.Where(e => e.ProjectId == victim.Id));
            _entries.RemoveAll(e => e.ProjectId == victim.Id);
        }
        return dropped;
    }

    private void Save()
    {
        JsonFile.Write(_file, _entries);
        JsonFile.Write(_projectsFile, _projects);
    }

    private void TryDelete(string? path)
    {
        if (path is null || !Path.GetFullPath(path).StartsWith(_folder, StringComparison.OrdinalIgnoreCase)) return;
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Turns Studio creations into things Wavelit can show.</summary>
public static class GeneratedShaders
{
    /// <summary>A live wallpaper for the library. The thumbnail is copied next to the creations so history trimming can't remove it.</summary>
    public static WallpaperItem CreateItem(AppPaths paths, StudioEntry entry) => CreateItem(paths, entry, copyThumbnail: true);

    /// <summary>The custom-overlay id a Studio overlay is kept under.</summary>
    public static string OverlayId(StudioEntry entry) => InteractiveSettings.CustomPrefix + MediaCache.FileNameFor(entry.Code, "")[..12];

    public static WallpaperItem CreateItem(AppPaths paths, StudioEntry entry, bool copyThumbnail)
    {
        string id = "gshader-" + MediaCache.FileNameFor(entry.Code, "");
        return new WallpaperItem
        {
            Id = id,
            Kind = WallpaperKind.Shader,
            Source = WallpaperSources.GeneratedShader,
            Title = entry.Title,
            Author = AuthorLine(entry.Model),
            ShaderCode = entry.Code,
            Prompt = entry.Prompt,
            MadeWith = MadeWith(entry.Model),
            ThumbnailPath = copyThumbnail ? CopyThumbnail(paths, entry.ThumbnailPath, id) : null,
            MaxRenderScale = entry.RenderScale < 1 ? ShaderProgram.ClampScale(entry.RenderScale) : null,
        };
    }

    /// <summary>The library item id a project's wallpaper is published under: stable, so "Update in Library" keeps
    /// every place that uses it (displays, presets, per-wallpaper overlays) pointing at the new version.</summary>
    public static string ProjectItemId(string projectId) => "gshader-" + projectId;

    /// <summary>The overlay id a project's overlay is published under; stable for the same reason.</summary>
    public static string ProjectOverlayId(string projectId) => InteractiveSettings.CustomPrefix + projectId;

    /// <summary>The id a project's overlay is tried under (a draft), so trying never changes what was published.</summary>
    public static string ProjectDraftOverlayId(string projectId) => ProjectOverlayId(projectId) + "-draft";

    /// <summary>A project's wallpaper version as a library item named after the project.</summary>
    public static WallpaperItem CreateItem(AppPaths paths, StudioEntry entry, string id, string title)
    {
        var item = CreateItem(paths, entry, copyThumbnail: false);
        return item with { Id = id, Title = title, ThumbnailPath = CopyThumbnail(paths, entry.ThumbnailPath, id) };
    }

    /// <summary>A project's overlay version under a fixed id and name; a draft is hidden from the Overlays page.</summary>
    public static CustomOverlay CreateOverlay(AppPaths paths, StudioEntry entry, string id, string title, bool draft)
        => new(title, entry.Code, entry.UsesPointer, CopyThumbnail(paths, entry.ThumbnailPath, id), entry.Prompt, entry.Params, MadeWith(entry.Model), draft);

    /// <summary>An overlay for the Overlays gallery, keyed by a stable id from its code.</summary>
    public static (string Id, CustomOverlay Overlay) CreateOverlay(AppPaths paths, StudioEntry entry)
    {
        string id = OverlayId(entry);
        return (id, new CustomOverlay(entry.Title, entry.Code, entry.UsesPointer, CopyThumbnail(paths, entry.ThumbnailPath, id), entry.Prompt,
            entry.Params, MadeWith(entry.Model)));
    }

    /// <summary>Provenance for the "Made with AI" label: null for the Overlay Designer (no AI involved).</summary>
    public static string? MadeWith(string model) => model switch
    {
        OverlayDesign.Author or Imported => null,
        "" or "pasted" => "ai-chat",
        _ => model,
    };

    /// <summary>Code the user pasted from elsewhere (the Library's "Paste a shader"): not labelled as AI.</summary>
    public const string Imported = "imported";

    public static string AuthorLine(string model) => model switch
    {
        OverlayDesign.Author => "You, in the Overlay Designer",
        Imported => "You (pasted code)",
        "" or "pasted" => "You, with an AI chat",
        _ when model.StartsWith("claude-", StringComparison.Ordinal) => "You, with Claude",
        _ => "You, with " + model,
    };

    private static string? CopyThumbnail(AppPaths paths, string? source, string id)
    {
        if (source is null || !File.Exists(source)) return null;
        string target = Path.Combine(paths.Creations, id + ".png");
        try
        {
            File.Copy(source, target, overwrite: true);
            return target;
        }
        catch (IOException)
        {
            return null;
        }
    }
}

using System.Text.Json;
using Wavelit.Core.Create.Shaders;
using Wavelit.Core.Library;
using Wavelit.Core.Storage;

namespace Wavelit.Core.Tests;

/// <summary>Round 14: Studio projects, drafts, publishing, the Library you organise, better AI shaders.</summary>
public class Round14Tests : IDisposable
{
    private const string Code = "void mainImage(out vec4 o, in vec2 f) { o = vec4(0.2, 0.3, 0.4, 1.0); }";
    private readonly AppPaths _paths = new(Path.Combine(Path.GetTempPath(), "wavelit-r14-" + Guid.NewGuid().ToString("N")[..8]));

    public void Dispose()
    {
        try { Directory.Delete(_paths.Root, true); } catch (IOException) { }
    }

    private static StudioEntry Entry(string id, string? project, ShaderKind kind = ShaderKind.Wallpaper, string? parent = null, string code = Code, int minutes = 0)
        => new()
        {
            Id = id, Kind = kind, Prompt = "idea " + id, Title = "Title " + id, Code = code + "// " + id, ProjectId = project, ParentId = parent,
            CreatedAt = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero).AddMinutes(minutes),
        };

    // ---------------------------------------------------------------- projects

    [Fact]
    public void Versions_go_into_their_project_not_into_new_ones()
    {
        var h = new StudioHistory(_paths);
        var p = h.CreateProject("Rainy focus");
        h.Add(Entry("a", p.Id), null);
        h.Add(Entry("b", p.Id, parent: "a"), null);
        h.Add(Entry("c", p.Id, ShaderKind.Overlay), null);
        Assert.Single(h.Projects);
        Assert.Equal(2, h.Versions(p.Id, ShaderKind.Wallpaper).Count);
        Assert.Single(h.Versions(p.Id, ShaderKind.Overlay));
        Assert.Equal("Rainy focus", h.Project(p.Id)!.Name);   // a name the user chose stays
    }

    [Fact]
    public void An_unnamed_project_takes_the_title_and_a_rename_sticks()
    {
        var h = new StudioHistory(_paths);
        var p = h.CreateProject(null);
        Assert.False(p.Named);
        h.Add(Entry("a", p.Id), null);
        Assert.Equal("Title a", h.Project(p.Id)!.Name);
        h.Rename(p.Id, "  Deep   space ");
        h.Add(Entry("b", p.Id), null);
        Assert.Equal("Deep space", h.Project(p.Id)!.Name);
        Assert.Null(h.Rename(p.Id, "   "));
        Assert.Equal(StudioProject.MaxName, StudioProject.CleanName(new string('x', 99))!.Length);
    }

    [Fact]
    public void Pruning_keeps_starred_and_published_versions()
    {
        var h = new StudioHistory(_paths);
        var p = h.CreateProject("Keep");
        var first = h.Add(Entry("v0", p.Id), [1]);
        var second = h.Add(Entry("v1", p.Id), [1]);
        h.Star(p.Id, first);
        h.Update(p.Id, x => x with { LibraryItemId = "gshader-" + p.Id, LibraryEntryId = second.Id });
        for (int i = 2; i < StudioHistory.MaxVersions + 10; i++) h.Add(Entry("v" + i, p.Id), null);
        var ids = h.Versions(p.Id).Select(v => v.Id).ToList();
        Assert.Contains("v0", ids);
        Assert.Contains("v1", ids);
        Assert.Equal(StudioHistory.MaxVersions + 2, ids.Count);
        Assert.True(File.Exists(first.ThumbnailPath));
        // Starring again un-stars.
        Assert.Null(h.Star(p.Id, first)!.WallpaperStar);
    }

    [Fact]
    public void Too_many_projects_drops_the_oldest_unpublished_one_only()
    {
        var h = new StudioHistory(_paths);
        var published = h.CreateProject("Published");
        h.Add(Entry("pub", published.Id), null);
        h.Update(published.Id, x => x with { OverlayId = "custom-x", UpdatedAt = DateTimeOffset.UnixEpoch });
        var old = h.CreateProject("Old draft");
        h.Update(old.Id, x => x with { UpdatedAt = DateTimeOffset.UnixEpoch.AddDays(1) });
        for (int i = 0; i < StudioHistory.MaxProjects - 1; i++) h.CreateProject("P" + i);
        Assert.Equal(StudioHistory.MaxProjects, h.Projects.Count);
        Assert.Null(h.Project(old.Id));
        Assert.NotNull(h.Project(published.Id));
    }

    [Fact]
    public void Deleting_a_project_removes_its_versions_and_pictures()
    {
        var h = new StudioHistory(_paths);
        var p = h.CreateProject("Gone");
        var v = h.Add(Entry("a", p.Id), [1, 2]);
        var other = h.CreateProject("Stays");
        h.Add(Entry("b", other.Id), null);
        Assert.NotNull(h.DeleteProject(p.Id));
        Assert.False(File.Exists(v.ThumbnailPath));
        Assert.Single(h.All);
        Assert.Single(new StudioHistory(_paths).Projects);
    }

    [Fact]
    public void Old_history_becomes_one_project_per_refine_chain_and_is_backed_up()
    {
        string folder = Path.Combine(_paths.Creations, "studio");
        Directory.CreateDirectory(folder);
        var old = new List<StudioEntry>
        {
            // newest first, as history.json stores it
            Entry("c2", null, parent: "c1", minutes: 5),
            Entry("x", null, ShaderKind.Overlay, minutes: 4),
            Entry("c1", null, parent: "c0", minutes: 3),
            Entry("lost-parent", null, parent: "missing", minutes: 2),
            Entry("c0", null, minutes: 1),
        };
        JsonFile.Write(Path.Combine(folder, "history.json"), old);
        var h = new StudioHistory(_paths);
        Assert.Equal(3, h.Projects.Count);
        Assert.Equal(5, h.All.Count);   // nothing lost
        var chain = h.Projects.Single(p => h.Versions(p.Id).Any(v => v.Id == "c0"));
        Assert.Equal(["c2", "c1", "c0"], h.Versions(chain.Id).Select(v => v.Id));
        Assert.Equal("Title c2", chain.Name);   // the newest title
        Assert.True(File.Exists(Path.Combine(folder, "history.json.bak")));
        // A second start changes nothing.
        Assert.Equal(h.Projects.Select(p => p.Id).Order(), new StudioHistory(_paths).Projects.Select(p => p.Id).Order());
    }

    [Fact]
    public void Earlier_publishing_is_linked_by_code()
    {
        var h = new StudioHistory(_paths);
        var p = h.CreateProject("Linked");
        var wall = h.Add(Entry("w", p.Id), null);
        var over = h.Add(Entry("o", p.Id, ShaderKind.Overlay), null);
        var item = GeneratedShaders.CreateItem(_paths, wall);
        var (overlayId, overlay) = GeneratedShaders.CreateOverlay(_paths, over);
        Assert.True(h.LinkPublished([item], new Dictionary<string, CustomOverlay> { [overlayId] = overlay }));
        var linked = h.Project(p.Id)!;
        Assert.Equal(item.Id, linked.LibraryItemId);
        Assert.Equal(overlayId, linked.OverlayId);
        // Removed from the library later: no longer published.
        Assert.True(h.LinkPublished([], new Dictionary<string, CustomOverlay>()));
        Assert.False(h.Project(p.Id)!.IsPublished);
    }

    [Fact]
    public void Project_items_keep_one_id_so_an_update_replaces_in_place()
    {
        var a = Entry("a", "pj-1");
        var b = Entry("b", "pj-1", code: "void mainImage(out vec4 o, in vec2 f) { o = vec4(1.0); }");
        string id = GeneratedShaders.ProjectItemId("pj-1");
        Assert.Equal(GeneratedShaders.CreateItem(_paths, a, id, "Sea").Id, GeneratedShaders.CreateItem(_paths, b, id, "Sea").Id);
        Assert.Equal("Sea", GeneratedShaders.CreateItem(_paths, b, id, "Sea").Title);
        string pid = StudioHistory.NewProjectId();
        Assert.Matches("^custom-[A-Za-z0-9_-]{1,40}$", GeneratedShaders.ProjectOverlayId(pid));
        Assert.Matches("^custom-[A-Za-z0-9_-]{1,40}$", GeneratedShaders.ProjectDraftOverlayId(pid));   // drafts can be shared in setups too
        Assert.NotEqual(GeneratedShaders.ProjectOverlayId(pid), GeneratedShaders.ProjectDraftOverlayId(pid));
    }

    // ---------------------------------------------------------------- draft overlays

    [Fact]
    public void Draft_overlays_live_only_while_something_uses_them()
    {
        var draft = new CustomOverlay("Try", "void mainImage(out vec4 o, in vec2 f) { o = vec4(0.0); }", false, IsDraft: true);
        var kept = draft with { IsDraft = false };
        var s = new AppSettings
        {
            CustomOverlays = new() { ["custom-a"] = draft, ["custom-b"] = draft, ["custom-c"] = kept, ["custom-d"] = draft },
            Interactive = new InteractiveSettings() with { Style = "custom-a" },
            OverlayFor = new() { ["item"] = "custom-d" },
        }.Normalize();
        Assert.True(s.CustomOverlays.ContainsKey("custom-a"));    // on the desktop
        Assert.True(s.CustomOverlays.ContainsKey("custom-d"));    // on one wallpaper
        Assert.False(s.CustomOverlays.ContainsKey("custom-b"));   // a draft nobody uses
        Assert.True(s.CustomOverlays.ContainsKey("custom-c"));    // kept overlays stay
        var off = s with { Interactive = s.Interactive with { Style = InteractiveSettings.Off } };
        Assert.False(off.Normalize().CustomOverlays.ContainsKey("custom-a"));
    }

    [Fact]
    public void Custom_overlays_without_the_draft_field_load_as_kept()
    {
        var o = JsonSerializer.Deserialize<CustomOverlay>("""{"title":"Old","code":"x","usesPointer":false}""", JsonFile.Options)!;
        Assert.False(o.IsDraft);
    }
}

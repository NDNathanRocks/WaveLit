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

    // ---------------------------------------------------------------- library

    private static WallpaperItem Item(string id, string source, string title, int day = 1, WallpaperKind kind = WallpaperKind.Image)
        => new() { Id = id, Kind = kind, Source = source, Title = title, AddedAt = new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.Zero) };

    [Fact]
    public void Library_sections_sort_and_search()
    {
        var builtIn = Wavelit.Core.Library.BuiltIn.BuiltInShaders.Items[0];
        var items = new List<WallpaperItem>
        {
            builtIn,
            Item("w1", WallpaperSources.Wallhaven, "Zebra dunes", 2),
            Item("g1", WallpaperSources.GeneratedShader, "Aurora mine", 5, WallpaperKind.Shader),
            Item("l1", WallpaperSources.Local, "beach video", 3, WallpaperKind.Video),
            Item("u1", WallpaperSources.Url, "Clock page", 4, WallpaperKind.Web),
        };
        var s = LibraryOrganizer.SetFavourite(new AppSettings(), ["w1"], true);
        Assert.Equal(["g1", "u1", "l1", "w1", builtIn.Id], LibraryOrganizer.Filter(items, s, LibraryOrganizer.All, null, LibrarySort.Recent).Select(i => i.Id));
        Assert.Equal(["g1"], LibraryOrganizer.Filter(items, s, LibraryOrganizer.Mine, null, LibrarySort.Recent).Select(i => i.Id));
        Assert.Equal(["w1"], LibraryOrganizer.Filter(items, s, LibraryOrganizer.Favourites, null, LibrarySort.Recent).Select(i => i.Id));
        Assert.Equal(["w1"], LibraryOrganizer.Filter(items, s, LibraryOrganizer.Downloaded, null, LibrarySort.Recent).Select(i => i.Id));
        Assert.Equal(["u1", "l1"], LibraryOrganizer.Filter(items, s, LibraryOrganizer.Files, null, LibrarySort.Recent).Select(i => i.Id));
        Assert.Equal(["l1", "u1"], LibraryOrganizer.Filter(items, s, LibraryOrganizer.Files, null, LibrarySort.Name).Select(i => i.Id));
        Assert.Equal(["g1"], LibraryOrganizer.Filter(items, s, LibraryOrganizer.All, "MINE", LibrarySort.Recent).Select(i => i.Id));
        // Hidden built-ins only show when asked.
        var hidden = LibraryOrganizer.SetHidden(s, [builtIn.Id], true);
        Assert.DoesNotContain(builtIn, LibraryOrganizer.Filter(items, hidden, LibraryOrganizer.All, null, LibrarySort.Recent));
        Assert.Contains(builtIn, LibraryOrganizer.Filter(items, hidden, LibraryOrganizer.All, null, LibrarySort.Recent, showHidden: true));
    }

    [Fact]
    public void Folders_hold_items_and_survive_a_restart()
    {
        var s = LibraryOrganizer.AddFolder(new AppSettings(), "  Cozy   nights ", out var folder);
        Assert.NotNull(folder);
        Assert.Equal("Cozy nights", folder!.Name);
        s = LibraryOrganizer.AddToFolder(s, folder.Id, ["a", "b", "a"]);
        s = LibraryOrganizer.AddFolder(s, "Work", out var work);
        s = LibraryOrganizer.AddToFolder(s, work!.Id, ["a"]);   // in several folders
        Assert.True(LibraryOrganizer.InSection(folder.Id, Item("a", WallpaperSources.Local, "A"), s));
        Assert.True(LibraryOrganizer.InSection(work.Id, Item("a", WallpaperSources.Local, "A"), s));
        s = LibraryOrganizer.RemoveFromFolder(s, folder.Id, ["b"]);
        s = LibraryOrganizer.RenameFolder(s, work.Id, "Focus");
        var back = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(s, JsonFile.Options), JsonFile.Options)!.Normalize();
        Assert.Equal(["a"], back.LibraryFolders.Single(f => f.Id == folder.Id).ItemIds);
        Assert.Equal("Focus", back.LibraryFolders.Single(f => f.Id == work.Id).Name);
        // Removing an item from the Library forgets it everywhere.
        var forgotten = LibraryOrganizer.Forget(LibraryOrganizer.SetFavourite(back, ["a"], true), "a");
        Assert.Empty(forgotten.Favourites);
        Assert.All(forgotten.LibraryFolders, f => Assert.DoesNotContain("a", f.ItemIds));
        Assert.Single(LibraryOrganizer.DeleteFolder(back, folder.Id).LibraryFolders);
    }

    [Fact]
    public void Folder_limits_and_bad_data_are_cleaned()
    {
        var s = new AppSettings();
        for (int i = 0; i < LibraryFolder.Max + 5; i++) s = LibraryOrganizer.AddFolder(s, "F" + i, out _);
        Assert.Equal(LibraryFolder.Max, s.LibraryFolders.Count);
        Assert.Same(s, LibraryOrganizer.AddFolder(s, "   ", out var none));
        Assert.Null(none);
        var bad = new AppSettings
        {
            LibraryFolders = [new LibraryFolder("../evil", "x", []), new LibraryFolder("f0123456789", "", []), new LibraryFolder("fabcdefabcd", "Ok", ["a", "a", ""])],
            Favourites = ["a", "a"],
        }.Normalize();
        Assert.Equal("fabcdefabcd", bad.LibraryFolders.Single().Id);
        Assert.Equal(["a"], bad.LibraryFolders.Single().ItemIds);
        Assert.Equal(["a"], bad.Favourites);
    }

    [Fact]
    public void Uses_are_reported_before_removing()
    {
        var s = new AppSettings
        {
            Displays = new DisplayAssignments { SharedItemId = "x" },
            Presets = [new Preset("p0123456789", "Rainy focus", DateTime.UtcNow, new LookSnapshot { Displays = new DisplayAssignments { SharedItemId = "x" } })],
        };
        var uses = LibraryOrganizer.UsesOf(s, "x");
        Assert.Contains("on your desktop", uses);
        Assert.Contains("in the preset “Rainy focus”", uses);
        Assert.Empty(LibraryOrganizer.UsesOf(s, "y"));
    }

    [Fact]
    public void A_matching_overlay_request_describes_the_wallpaper()
    {
        var wall = new StudioEntry
        {
            Id = "w", Kind = ShaderKind.Wallpaper, Prompt = "slow ink\nin water", Title = "Ink", Description = "Ink blooms.", Palette = "night",
            Code = "vec3 a = vec3(0.1, 0.2, 0.6); vec3 g = vec3(0.5, 0.5, 0.5); vec3 b = vec3(2.0, 0.1, 0.1);",
        };
        string brief = WallpaperBrief.Of(wall);
        Assert.Contains("“Ink”", brief);
        Assert.Contains("0.1 0.2 0.6", brief);
        Assert.DoesNotContain("0.5 0.5 0.5", brief);   // grey isn't a colour hint
        Assert.DoesNotContain("\n", brief);
        Assert.True(brief.Length <= WallpaperBrief.MaxLength);
        var request = new ShaderRequest(ShaderKind.Overlay, "embers", Complements: brief);
        Assert.Contains("matching pair", ShaderPrompt.UserMessage(request));
        Assert.DoesNotContain("matching pair", ShaderPrompt.UserMessage(request with { Kind = ShaderKind.Wallpaper }));
    }

    [Fact]
    public void Imported_code_is_not_labelled_as_ai()
    {
        Assert.Null(GeneratedShaders.MadeWith(GeneratedShaders.Imported));
        Assert.Equal("ai-chat", GeneratedShaders.MadeWith("pasted"));
    }

    // ---------------------------------------------------------------- AI: building blocks, prompt, checks

    private static string Repo(params string[] parts)
        => Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", .. parts]));

    [Fact]
    public void Building_blocks_match_the_runtime()
    {
        string js = File.ReadAllText(Repo("src", "Wavelit.App", "Web", "shader-runtime.js"));
        var names = System.Text.RegularExpressions.Regex.Matches(js, @"\{ name: '(wl\w+)'").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(ShaderBlocks.Names, names);
        foreach (string n in ShaderBlocks.Names) Assert.Contains(n + "(", ShaderBlocks.Reference);
    }

    [Fact]
    public void The_prompt_only_mentions_helpers_that_exist()
    {
        string prompt = ShaderPrompt.System;
        string js = File.ReadAllText(Repo("src", "Wavelit.App", "Web", "interact.js"));
        foreach (var name in System.Text.RegularExpressions.Regex.Matches(prompt, @"\b(il[A-Z]\w*)\(").Select(m => m.Groups[1].Value).Distinct())
            Assert.Matches(@"\b(float|vec2|vec3|vec4|mat2|bool)\s+" + name + @"\s*\(", js);
        foreach (var name in System.Text.RegularExpressions.Regex.Matches(prompt, @"\b(wl[A-Z]\w*)\(").Select(m => m.Groups[1].Value).Distinct())
            Assert.Contains(name, ShaderBlocks.Names);
        Assert.Contains("ilOut(light)", prompt);
        Assert.Contains("Before you answer, check", prompt);
        Assert.DoesNotContain("\r", prompt);
        Assert.DoesNotContain("redefine them.    float", prompt);   // the blocks start on their own line
        // The overlay example follows the contract it teaches.
        Assert.Empty(ShaderLint.Check(ShaderPrompt.OverlayExampleCode, ShaderKind.Overlay));
        Assert.Contains("vec4 light", ShaderPrompt.OverlayExampleCode);
    }

    [Fact]
    public void A_wallpaper_that_only_fits_at_lower_resolution_is_kept_there()
    {
        Assert.Equal(1, ShaderStudio.FitScale(2.9, 3));
        Assert.Equal(0.75, ShaderStudio.FitScale(5, 3));
        Assert.Equal(0.5, ShaderStudio.FitScale(11.9, 3));
        Assert.Equal(0, ShaderStudio.FitScale(12.1, 3));
        Assert.Equal(0.5, ShaderProgram.ClampScale(0.1));
        Assert.Null(ShaderProgram.ClampScale(double.NaN));
        var entry = Entry("a", "pj-1") with { RenderScale = 0.75 };
        Assert.Equal(0.75, GeneratedShaders.CreateItem(_paths, entry, "gshader-x", "X").MaxRenderScale);
        Assert.Null(GeneratedShaders.CreateItem(_paths, Entry("b", "pj-1"), "gshader-y", "Y").MaxRenderScale);
    }

    private sealed class FakeLab(LabReport report) : IShaderLab
    {
        public Task<LabReport> CheckAsync(string code, ShaderKind kind, CancellationToken ct) => Task.FromResult(report);
    }

    [Fact]
    public async Task Slow_wallpapers_fall_back_overlays_do_not()
    {
        var slow = new LabReport(true, null, 5, 5, false, null);
        var wall = await new ShaderStudio(new FakeLab(slow)).CheckAsync(Code, ShaderKind.Wallpaper, default);
        Assert.True(wall.Passed);
        Assert.Equal(0.75, wall.RenderScale);
        const string overlay = "void mainImage(out vec4 o, in vec2 f) { o = ilOut(vec4(0.0)); }";
        var over = await new ShaderStudio(new FakeLab(slow)).CheckAsync(overlay, ShaderKind.Overlay, default);
        Assert.Equal(CheckFailure.TooSlow, over.Failure);
        var tooSlow = await new ShaderStudio(new FakeLab(slow with { P95Ms = 20 })).CheckAsync(Code, ShaderKind.Wallpaper, default);
        Assert.Equal(CheckFailure.TooSlow, tooSlow.Failure);
        Assert.Contains("half resolution", tooSlow.Problem);
    }

    [Fact]
    public async Task Look_checks_apply_to_ai_results_only()
    {
        var flashing = new LabReport(true, null, 1, 1, false, null, new LabLook(0.3, 0, 1, 0.3, 50));
        var ai = await new ShaderStudio(new FakeLab(flashing)).CheckAsync(Code, ShaderKind.Wallpaper, default);
        Assert.Equal(CheckFailure.Looks, ai.Failure);
        Assert.Contains("flashes", ai.Problem);
        var pasted = await new ShaderStudio(new FakeLab(flashing)).CheckAsync(Code, ShaderKind.Wallpaper, default, strict: false);
        Assert.True(pasted.Passed);
        Assert.Contains("too bright", new LabLook(0.9, 0.5, 1, 0, 50).Problem(ShaderKind.Wallpaper));
        Assert.Contains("covers", new LabLook(0.5, 0, 0.8, 0, 50).Problem(ShaderKind.Overlay));
        Assert.Null(new LabLook(0.1, 0, 0.01, 0, 0).Problem(ShaderKind.Overlay));   // cursor-only overlays may stand still
        Assert.Contains("Nothing moves", new LabLook(0.3, 0, 1, 0, 0).Problem(ShaderKind.Wallpaper));
    }
}

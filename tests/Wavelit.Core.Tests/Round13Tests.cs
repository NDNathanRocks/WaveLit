using System.Text.Json;
using System.Text.RegularExpressions;
using Wavelit.Core.Desktop;
using Wavelit.Core.Library;
using Wavelit.Core.Storage;

namespace Wavelit.Core.Tests;

/// <summary>Round 13: moving overlay previews, clock types inside the clock widget, presets.</summary>
public class Round13Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wavelit-r13-" + Guid.NewGuid().ToString("N")[..8]);

    private static string Repo(params string[] parts)
        => Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", .. parts]));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    // ---------------------------------------------------------------- overlay loops

    [Fact]
    public void Every_built_in_overlay_has_a_loop_strip_of_the_right_shape()
    {
        const int frames = 36;   // LoopingThumbnail.Frames and FRAMES in render-overlay-loops.mjs
        foreach (string style in InteractiveSettings.Styles.Where(s => s != InteractiveSettings.Off))
        {
            string path = Repo("src", "Wavelit.App", "Assets", "Overlays", "Loops", style + ".jpg");
            Assert.True(File.Exists(path), $"missing loop for {style}");
            var (w, h) = JpegSize(File.ReadAllBytes(path));
            Assert.Equal(0, h % frames);
            Assert.Equal(w * 10, h / frames * 16);   // each frame is 16:10, like the still thumbnails
        }
        long total = Directory.EnumerateFiles(Repo("src", "Wavelit.App", "Assets", "Overlays", "Loops")).Sum(f => new FileInfo(f).Length);
        Assert.True(total < 8 * 1024 * 1024, $"loops are {total / 1024} KB (budget 8 MB)");
    }

    [Fact]
    public void Loop_strip_constants_match_the_renderer()
    {
        string mjs = File.ReadAllText(Repo("tools", "headless", "render-overlay-loops.mjs"));
        string cs = File.ReadAllText(Repo("src", "Wavelit.App", "Dashboard", "Controls", "LoopingThumbnail.cs"));
        string fps = Regex.Match(mjs, @"FPS = (\d+)").Groups[1].Value, frames = Regex.Match(mjs, @"FRAMES = (\d+)").Groups[1].Value;
        Assert.Matches($@"Frames = {frames}, Fps = {fps};", cs);
    }

    /// <summary>Width and height from a baseline or progressive JPEG's SOF marker.</summary>
    private static (int W, int H) JpegSize(byte[] b)
    {
        int i = 2;
        while (i + 9 < b.Length)
        {
            if (b[i] != 0xFF) { i++; continue; }
            byte m = b[i + 1];
            int len = (b[i + 2] << 8) | b[i + 3];
            if (m is >= 0xC0 and <= 0xC3) return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
            i += 2 + len;
        }
        throw new InvalidDataException("no SOF marker");
    }

    // ---------------------------------------------------------------- clocks

    [Fact]
    public void Clock_formats_match_widgets_js()
    {
        string js = File.ReadAllText(Repo("src", "Wavelit.App", "Web", "widgets.js"));
        static IEnumerable<string> List(string js, string name)
            => Regex.Match(js, $@"const {name} = \[([^\]]*)\]").Groups[1].Value.Split(',').Select(s => s.Trim().Trim('\''));
        Assert.Equal(DesktopWidget.ClockFormats, List(js, "CLOCK_FORMATS"));
        Assert.Equal(DesktopWidget.SecondsFormats, List(js, "SECONDS_FORMATS"));
    }

    [Theory]
    [InlineData("analog", true, false)]
    [InlineData("analog-m", true, false)]
    [InlineData("analog-s", true, true)]
    [InlineData("analog-ms", true, true)]
    [InlineData("words", false, false)]
    [InlineData("24s", false, true)]
    [InlineData("stack", false, false)]
    public void Clock_types_normalize_and_know_when_they_tick(string format, bool analog, bool seconds)
    {
        var w = new DesktopWidget("c", DesktopWidget.Clock, Format: format).Normalize();
        Assert.Equal(format, w.Format);
        Assert.Equal(analog, w.IsAnalog);
        Assert.Equal(seconds, w.ShowsSeconds);
        var back = JsonSerializer.Deserialize<DesktopWidget>(JsonSerializer.Serialize(w))!;
        Assert.Equal(w, back);
    }

    [Fact]
    public void Unknown_clock_formats_fall_back_to_24_hour()
        => Assert.Equal("24", new DesktopWidget("c", DesktopWidget.Clock, Format: "analog-x").Normalize().Format);

    [Fact]
    public void Every_ready_made_set_and_clock_type_has_a_picture()
    {
        foreach (var (id, _, _) in WidgetThemes.All)
            Assert.True(File.Exists(Repo("src", "Wavelit.App", "Assets", "Widgets", $"set-{id}.png")), $"set-{id}.png");
        foreach (string name in new[] { "clock", "clock-analog", "clock-words" })
            Assert.True(File.Exists(Repo("src", "Wavelit.App", "Assets", "Widgets", name + ".png")), name);
    }

    // ---------------------------------------------------------------- presets

    private static AppSettings Sample() => new AppSettings
    {
        Displays = new DisplayAssignments { Layout = DisplayLayout.PerDisplay, SharedItemId = "a", PerDisplay = new() { ["m1"] = "a", ["m2"] = "b" } },
        Interactive = new InteractiveSettings(Style: "fireflies"),
        OverlayLayers = [new InteractiveSettings(Style: "snowfall")],
        OverlayFor = new() { ["a"] = "embers" },
        Desktop = new DesktopSettings(true, "neon", WidgetThemes.Build("neon"), FollowCursor: true),
    }.Normalize();

    [Fact]
    public void A_look_restores_exactly_what_it_captured_and_nothing_else()
    {
        var before = Sample();
        var look = LookSnapshot.Of(before);
        var changed = new AppSettings { Theme = AppTheme.Light, Volume = 7 }.Normalize();
        var after = look.ApplyTo(changed).Normalize();
        Assert.True(look.Matches(after));
        Assert.Equal(AppTheme.Light, after.Theme);              // not part of a look
        Assert.Equal(7, after.Volume);
        Assert.Equal("b", after.Displays.ItemFor("m2"));
        Assert.Equal("snowfall", Assert.Single(after.OverlayLayers).Style);
        Assert.Equal("embers", after.OverlayFor["a"]);
        Assert.True(after.Desktop is { WidgetsOn: true, Theme: "neon", FollowCursor: true });
        Assert.False(look.Matches(changed));
    }

    [Fact]
    public void Applying_without_wallpapers_keeps_the_current_ones()
    {
        var current = new AppSettings { Displays = new DisplayAssignments { SharedItemId = "keep" } }.Normalize();
        var after = LookSnapshot.Of(Sample()).ApplyTo(current, wallpapers: false);
        Assert.Equal("keep", after.Displays.SharedItemId);
        Assert.Equal("fireflies", after.Interactive.Style);
    }

    [Fact]
    public void Look_lists_the_wallpapers_it_needs()
        => Assert.Equal(["a", "b"], LookSnapshot.Of(Sample()).ItemIds.Order());

    [Fact]
    public void Matching_ignores_map_order()
    {
        var s = Sample() with { OverlayFor = new() { ["x"] = "embers", ["y"] = "snowfall" } };
        var look = LookSnapshot.Of(s with { OverlayFor = new() { ["y"] = "snowfall", ["x"] = "embers" } });
        Assert.True(look.Matches(s));
    }

    [Fact]
    public void Presets_round_trip_through_the_settings_file()
    {
        Directory.CreateDirectory(_root);
        var paths = new AppPaths(_root);
        var store = new SettingsStore(paths);
        var preset = new Preset(Preset.NewId(), "  Rainy   focus ", DateTime.UtcNow, LookSnapshot.Of(Sample()));
        store.Update(s => s with { Presets = [preset] });
        var loaded = Assert.Single(new SettingsStore(paths).Current.Presets);
        Assert.Equal("Rainy focus", loaded.Name);
        Assert.Equal(preset.Id, loaded.Id);
        Assert.True(loaded.Look.Matches(LookSnapshot.Of(Sample()).ApplyTo(new AppSettings()).Normalize()));
    }

    [Fact]
    public void Presets_are_cleaned_and_capped()
    {
        var look = LookSnapshot.Of(Sample());
        var many = Enumerable.Range(0, Preset.Max + 5).Select(i => new Preset(Preset.NewId(), $"Mood {i}", DateTime.UtcNow, look)).ToList();
        var bad = new[]
        {
            new Preset("../evil", "Bad id", DateTime.UtcNow, look),
            new Preset(Preset.NewId(), "   ", DateTime.UtcNow, look),
            many[0] with { Name = "Duplicate id" },
        };
        var s = new AppSettings { Presets = [.. bad, .. many] }.Normalize();
        Assert.Equal(Preset.Max, s.Presets.Count);
        Assert.All(s.Presets, p => Assert.True(Preset.IsValidId(p.Id)));
        Assert.DoesNotContain(s.Presets, p => p.Name.Trim().Length == 0);
        Assert.Equal(s.Presets.Count, s.Presets.Select(p => p.Id).Distinct().Count());
        Assert.Equal(Preset.MaxName, Preset.CleanName(new string('x', 100))!.Length);
    }

    [Fact]
    public void A_preset_drops_a_Studio_overlay_that_no_longer_exists()
    {
        var look = LookSnapshot.Of(Sample() with { }) with { Interactive = new InteractiveSettings(Style: "custom-0123456789abcdef") };
        var s = new AppSettings { Presets = [new Preset(Preset.NewId(), "Gone", DateTime.UtcNow, look)] }.Normalize();
        Assert.NotEqual("custom-0123456789abcdef", Assert.Single(s.Presets).Look.Interactive.Style);
    }

    [Fact]
    public void A_changed_copy_of_a_look_gets_its_own_key()
    {
        var look = LookSnapshot.Of(Sample());
        string key = look.Key;
        var other = look with { WidgetsOn = false };
        Assert.NotEqual(key, other.Key);
        Assert.Equal(key, look.Key);
    }

    [Fact]
    public void Undo_restores_through_the_same_look_type()
    {
        // SetupActions.Undo must restore via LookSnapshot, so Undo and presets agree on what "the look" is.
        string code = File.ReadAllText(Repo("src", "Wavelit.App", "Dashboard", "ViewModels", "SetupActions.cs"));
        Assert.Contains("LookSnapshot.Of(b)", code);
    }
}

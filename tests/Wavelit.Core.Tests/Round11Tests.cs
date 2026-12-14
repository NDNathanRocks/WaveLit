using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Wavelit.Core.Desktop;
using Wavelit.Core.Library;
using Wavelit.Core.Library.BuiltIn;
using Wavelit.Core.Library.Sources;
using Wavelit.Core.Sharing;
using Wavelit.Core.Storage;

namespace Wavelit.Core.Tests;

/// <summary>Round 11: overlay layers, card widgets (notes, focus timer, weather), shared setups, Discover fixes.</summary>
public class Round11Tests
{
    private static string Repo(params string[] parts)
        => Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", .. parts]));

    private static readonly FocusPreset Classic = FocusTimer.Presets[0];
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    // ---------------------------------------------------------------- focus timer

    [Fact]
    public void Timer_starts_pauses_and_resumes_where_it_was()
    {
        var s = FocusTimer.Toggle(new FocusState(), T0, Classic);
        Assert.True(s.Running);
        Assert.Equal(25 * 60, FocusTimer.SecondsLeft(s, T0, Classic));
        s = FocusTimer.Toggle(s, T0.AddMinutes(10), Classic);
        Assert.False(s.Running);
        Assert.Equal(15 * 60, FocusTimer.SecondsLeft(s, T0.AddHours(3), Classic));   // paused: time doesn't pass
        s = FocusTimer.Toggle(s, T0.AddHours(3), Classic);
        Assert.Equal(15 * 60, FocusTimer.SecondsLeft(s, T0.AddHours(3), Classic));
    }

    [Fact]
    public void Timer_goes_focus_break_and_long_break_after_four_rounds()
    {
        var s = FocusTimer.Toggle(new FocusState(), T0, Classic);
        var now = T0;
        var phases = new List<string>();
        for (int i = 0; i < 8; i++)
        {
            now = s.EndsAt!.Value;
            (s, bool ended) = FocusTimer.Advance(s, now, Classic);
            Assert.True(ended);
            phases.Add(s.Phase);
        }
        Assert.Equal(["break", "focus", "break", "focus", "break", "focus", "long", "focus"], phases);
        Assert.Equal(4, s.Today);
        Assert.Equal(0, s.Round);
    }

    [Fact]
    public void Timer_after_a_long_sleep_moves_one_phase_and_starts_from_now()
    {
        var s = FocusTimer.Toggle(new FocusState(), T0, Classic);
        var later = T0.AddHours(9);
        (s, bool ended) = FocusTimer.Advance(s, later, Classic);
        Assert.True(ended);
        Assert.Equal(FocusTimer.Break, s.Phase);
        Assert.Equal(later.AddMinutes(5), s.EndsAt);
        (_, ended) = FocusTimer.Advance(s, later.AddSeconds(1), Classic);
        Assert.False(ended);
    }

    [Fact]
    public void Timer_skip_does_not_count_and_reset_goes_back_to_focus()
    {
        var s = FocusTimer.Skip(new FocusState(), T0, Classic);
        Assert.Equal(FocusTimer.Break, s.Phase);
        Assert.Equal(0, s.Today);
        Assert.False(s.Running);
        s = FocusTimer.Reset(s);
        Assert.Equal(FocusTimer.Focus, s.Phase);
        Assert.Equal(25 * 60, FocusTimer.SecondsLeft(s, T0, Classic));
    }

    [Fact]
    public void Timer_normalize_repairs_bad_state()
    {
        var s = FocusTimer.Normalize(new FocusState("nap", Running: true, EndsAt: null, RemainingSeconds: -5, Round: 99, Today: -1));
        Assert.Equal(FocusTimer.Focus, s.Phase);
        Assert.False(s.Running);
        Assert.Equal(0, s.RemainingSeconds);
        Assert.Equal(FocusTimer.RoundsPerLongBreak, s.Round);
        Assert.Equal(0, s.Today);
        Assert.Equal(Classic, FocusTimer.PresetOf("nope"));
    }

    // ---------------------------------------------------------------- checklist

    [Fact]
    public void Checklist_toggles_only_box_lines()
    {
        string note = "Today\n[ ] Plan\n  [x] Inbox\nPlain line";
        Assert.Equal("Today\n[x] Plan\n  [x] Inbox\nPlain line", Checklist.Toggle(note, 1));
        Assert.Equal("Today\n[ ] Plan\n  [ ] Inbox\nPlain line", Checklist.Toggle(note, 2));
        Assert.Equal(note, Checklist.Toggle(note, 0));
        Assert.Equal(note, Checklist.Toggle(note, 3));
        Assert.Equal(note, Checklist.Toggle(note, 99));
        Assert.Equal(note, Checklist.Toggle(note, -1));
        Assert.Equal("[x] a\n[ ] b", Checklist.Toggle("[ ] a\r\n[ ] b", 0));
    }

    // ---------------------------------------------------------------- weather

    [Fact]
    public void Weather_places_are_parsed_shortened_and_rounded()
    {
        using var doc = JsonDocument.Parse("""
            [
              {"lat":"59.9133301","lon":"10.7389701","display_name":"Oslo, Norway"},
              {"lat":"51.5073219","lon":"-0.1276474","display_name":"London, Greater London, England, United Kingdom"},
              {"lat":"bad","lon":"1","display_name":"Nowhere"},
              {"lat":"91","lon":"0","display_name":"Off the map"}
            ]
            """);
        var places = WeatherClient.ParsePlaces(doc.RootElement);
        Assert.Equal(2, places.Count);
        Assert.Equal(new WeatherPlace("Oslo, Norway", 59.91, 10.74), places[0]);
        Assert.Equal("London, England, United Kingdom", places[1].Name);
        Assert.Equal(-0.13, places[1].Longitude);
    }

    [Fact]
    public void Weather_forecast_gives_now_and_the_next_24_hours_range()
    {
        var now = new DateTimeOffset(2026, 12, 8, 12, 10, 0, TimeSpan.Zero);
        string Step(int hour, double t, string? sym = null)
        {
            string time = now.Date.AddHours(hour).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
            string temp = t.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string next = sym is null ? "" : ",\"next_1_hours\":{\"summary\":{\"symbol_code\":\"" + sym + "\"}}";
            return "{\"time\":\"" + time + "\",\"data\":{\"instant\":{\"details\":{\"air_temperature\":" + temp + "}}" + next + "}}";
        }
        string json = "{\"properties\":{\"timeseries\":[" + string.Join(",", Step(9, 30), Step(12, 4.2, "partlycloudy_day"), Step(20, -1.5), Step(30, 7), Step(40, 50)) + "]}}";
        using var doc = JsonDocument.Parse(json);
        var w = WeatherClient.ParseForecast(doc.RootElement, "Oslo", now);
        Assert.NotNull(w);
        Assert.Equal(4.2, w!.Temperature);
        Assert.Equal("partlycloudy_day", w.Symbol);
        Assert.Equal(7, w.High);
        Assert.Equal(-1.5, w.Low);
        Assert.Null(WeatherClient.ParseForecast(JsonDocument.Parse("{}").RootElement, "x", now));
    }

    // ---------------------------------------------------------------- widgets

    [Fact]
    public void Widget_kinds_match_widgets_js()
    {
        string js = File.ReadAllText(Repo("src", "Wavelit.App", "Web", "widgets.js"));
        static IEnumerable<string> List(string js, string name)
            => Regex.Match(js, $@"const {name} = \[([^\]]*)\]").Groups[1].Value.Split(',').Select(s => s.Trim().Trim('\''));
        Assert.Equal(DesktopWidget.Kinds.Order(), List(js, "KINDS").Order());
        Assert.Equal(DesktopWidget.CardKinds.Order(), List(js, "CARD_KINDS").Order());
    }

    [Fact]
    public void Note_widgets_keep_long_multi_line_text_and_want_clicks()
    {
        string text = "Today\n" + string.Join("\n", Enumerable.Range(0, 40).Select(i => $"[ ] item {i}"));
        var w = new DesktopWidget("n", DesktopWidget.Note, Text: text).Normalize();
        Assert.Contains('\n', w.Text!);
        Assert.True(w.Text!.Length > 80);
        Assert.True(w.Text.Length <= DesktopWidget.MaxNote);
        var d = new DesktopSettings(true, "custom", [w]).Normalize();
        Assert.True(d.WantsClicks);
        Assert.True(d.UsesPointer);
        Assert.False(new DesktopSettings(true, "custom", [new DesktopWidget("c", DesktopWidget.Clock)]).Normalize().WantsClicks);
        Assert.False(new DesktopSettings(false, "custom", [w]).Normalize().WantsClicks);
    }

    [Fact]
    public void Focus_desk_theme_builds_every_card()
    {
        var kinds = WidgetThemes.Build("focus").Select(w => w.Kind).ToHashSet();
        Assert.Superset(new HashSet<string> { DesktopWidget.Note, DesktopWidget.Timer, DesktopWidget.Weather, DesktopWidget.Music }, kinds);
        Assert.Contains("focus", WidgetThemes.Ids);
    }

    // ---------------------------------------------------------------- overlay layers

    [Fact]
    public void Overlay_layers_keep_at_most_three_valid_layers()
    {
        var s = new AppSettings
        {
            OverlayLayers =
            [
                new InteractiveSettings("snowfall"), new InteractiveSettings(InteractiveSettings.Off), new InteractiveSettings("no-such-style"),
                new InteractiveSettings("stardust"), new InteractiveSettings("custom-gone"), new InteractiveSettings("bokeh"), new InteractiveSettings("embers"),
            ],
        }.Normalize();
        Assert.Equal(["snowfall", "stardust", "bokeh"], s.OverlayLayers.Select(l => l.Style));
    }

    // ---------------------------------------------------------------- Discover

    [Fact]
    public void Nasa_thumbnails_prefer_large_and_never_the_original()
    {
        Assert.Equal("https://x/a~large.jpg", NasaSource.NasaThumb(["https://x/a~orig.jpg", "https://x/a~thumb.jpg", "https://x/a~large.jpg", "https://x/a~medium.jpg"]));
        Assert.Equal("https://x/a~small.jpg", NasaSource.NasaThumb(["https://x/a~orig.jpg", "https://x/a~small.jpg", null]));
        Assert.Null(NasaSource.NasaThumb(["https://x/a~orig.jpg", "https://x/a.mp4"]));
    }

    // ---------------------------------------------------------------- setups

    private static WavelitSetup Sample(SetupWallpaper? wallpaper = null) => new(SetupFile.CurrentFormat, "Test", "Me", "A test",
        wallpaper ?? SetupFile.Describe(BuiltInShaders.Find("builtin-moonlake")!).Wallpaper,
        [new InteractiveSettings("fireflies"), new InteractiveSettings("snowfall")], null,
        new SetupWidgets(true, WidgetThemes.Build("focus")));

    private static byte[] Zip(Action<ZipArchive> fill)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true)) fill(zip);
        return ms.ToArray();
    }

    private static void Entry(ZipArchive zip, string name, byte[] data)
    {
        using var s = zip.CreateEntry(name).Open();
        s.Write(data);
    }

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1];

    [Fact]
    public void Setup_round_trips_through_a_file()
    {
        using var ms = new MemoryStream();
        SetupFile.Write(ms, Sample(), Jpeg, null, null);
        ms.Position = 0;
        var c = SetupFile.Read(ms);
        Assert.Equal("Test", c.Setup.Name);
        Assert.Equal("moonlake", c.Setup.Wallpaper!.ShaderId);
        Assert.Equal(["fireflies", "snowfall"], c.Setup.Overlays!.Select(o => o.Style));
        Assert.True(c.Setup.Widgets!.On);
        Assert.All(c.Setup.Widgets.Items, w => Assert.Null(w.MonitorId));
        Assert.NotNull(c.Preview);
        Assert.Null(c.Image);
    }

    [Fact]
    public void Setup_with_a_picture_carries_it_inside_the_file()
    {
        var w = new SetupWallpaper(WallpaperKind.Image, WallpaperSources.Local, "Mine");
        using var ms = new MemoryStream();
        SetupFile.Write(ms, Sample(w), null, Jpeg, ".jpg");
        ms.Position = 0;
        var c = SetupFile.Read(ms);
        Assert.Equal("wallpaper.jpg", c.Setup.Wallpaper!.ImageEntry);
        Assert.Equal(Jpeg, c.Image);
        Assert.Equal(".jpg", c.ImageExtension);
        var item = SetupFile.ToItem(c.Setup.Wallpaper, @"C:\x\shared.jpg");
        Assert.StartsWith("shared-", item.Id);
        Assert.Equal(item.Id, SetupFile.ToItem(c.Setup.Wallpaper, @"C:\x\shared.jpg").Id);
    }

    [Fact]
    public void Setup_rejects_web_pages_local_videos_and_plain_http()
    {
        Assert.Throws<SetupException>(() => SetupFile.Validate(Sample(new SetupWallpaper(WallpaperKind.Web, WallpaperSources.Url, "Site", RemoteUrl: "https://example.com"))));
        Assert.Throws<SetupException>(() => SetupFile.Validate(Sample(new SetupWallpaper(WallpaperKind.Video, WallpaperSources.Local, "Clip"))));
        Assert.Throws<SetupException>(() => SetupFile.Validate(Sample(new SetupWallpaper(WallpaperKind.Image, WallpaperSources.Wallhaven, "Pic", RemoteUrl: "http://w.cc/a.jpg"))));
        Assert.Throws<SetupException>(() => SetupFile.Validate(Sample(new SetupWallpaper(WallpaperKind.Shader, WallpaperSources.BuiltIn, "Gone", ShaderId: "does-not-exist"))));
        Assert.Throws<SetupException>(() => SetupFile.Validate(Sample() with { Format = SetupFile.CurrentFormat + 1 }));
        var ok = SetupFile.Validate(Sample(new SetupWallpaper(WallpaperKind.Image, WallpaperSources.Wallhaven, "Pic", RemoteUrl: "https://w.cc/a.jpg", AuthorUrl: "javascript:alert(1)")));
        Assert.Null(ok.Wallpaper!.AuthorUrl);
    }

    [Fact]
    public void Setup_rejects_unsafe_shader_code_and_caps_overlays()
    {
        var bad = Sample(new SetupWallpaper(WallpaperKind.Shader, WallpaperSources.Pasted, "Bad", ShaderCode: "void mainImage(out vec4 c, in vec2 p) { while (true) { c = vec4(1); } }"));
        Assert.Throws<SetupException>(() => SetupFile.Validate(bad));
        var many = Sample() with { Overlays = Enumerable.Repeat(new InteractiveSettings("stardust"), 10).ToList() };
        Assert.Equal(AppSettings.MaxOverlayLayers + 1, SetupFile.Validate(many).Overlays!.Count);
        var unknownCustom = Sample() with { Overlays = [new InteractiveSettings("custom-abc")] };
        Assert.Empty(SetupFile.Validate(unknownCustom).Overlays!);
    }

    [Fact]
    public void Setup_reader_survives_damaged_and_hostile_files()
    {
        Assert.Throws<SetupException>(() => SetupFile.Read(new MemoryStream(Encoding.UTF8.GetBytes("not a zip"))));
        Assert.Throws<SetupException>(() => SetupFile.Read(new MemoryStream(Zip(z => Entry(z, "other.txt", [1])))));
        Assert.Throws<SetupException>(() => SetupFile.Read(new MemoryStream(Zip(z => Entry(z, SetupFile.SetupEntry, Encoding.UTF8.GetBytes("{ nope"))))));
        // A setup that names a picture outside the allowed name (zip-slip style) is refused.
        var sneaky = JsonSerializer.SerializeToUtf8Bytes(Sample(new SetupWallpaper(WallpaperKind.Image, WallpaperSources.Local, "x", ImageEntry: "../../evil.jpg")), SetupFile.Json);
        Assert.Throws<SetupException>(() => SetupFile.Read(new MemoryStream(Zip(z => { Entry(z, SetupFile.SetupEntry, sneaky); Entry(z, "../../evil.jpg", Jpeg); }))));
        // A picture that isn't an image is refused.
        var named = JsonSerializer.SerializeToUtf8Bytes(Sample(new SetupWallpaper(WallpaperKind.Image, WallpaperSources.Local, "x", ImageEntry: "wallpaper.jpg")), SetupFile.Json);
        Assert.Throws<SetupException>(() => SetupFile.Read(new MemoryStream(Zip(z => { Entry(z, SetupFile.SetupEntry, named); Entry(z, "wallpaper.jpg", Encoding.UTF8.GetBytes("MZ not an image")); }))));
        // A zip bomb: a tiny compressed entry that inflates past the limit.
        var bomb = Zip(z =>
        {
            Entry(z, SetupFile.SetupEntry, named);
            var e = z.CreateEntry("wallpaper.jpg", CompressionLevel.SmallestSize);
            using var s = e.Open();
            s.Write(Jpeg);
            var zeros = new byte[1024 * 1024];
            for (int i = 0; i < 32; i++) s.Write(zeros);
        });
        Assert.True(bomb.Length < 1024 * 1024);
        Assert.Throws<SetupException>(() => SetupFile.Read(new MemoryStream(bomb)));
    }

    [Fact]
    public void Community_seed_setups_are_valid_and_indexed()
    {
        string dir = Repo("community");
        using var index = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "index.json")));
        var setups = index.RootElement.GetProperty("setups").EnumerateArray().ToList();
        Assert.True(setups.Count >= 6);
        foreach (var e in setups)
        {
            string id = e.GetProperty("id").GetString()!;
            Assert.Matches("^[a-z0-9-]{1,40}$", id);
            Assert.True(File.Exists(Path.Combine(dir, e.GetProperty("preview").GetString()!)), id + " preview");
            var setup = JsonSerializer.Deserialize<WavelitSetup>(File.ReadAllText(Path.Combine(dir, e.GetProperty("file").GetString()!)), SetupFile.Json)!;
            var valid = SetupFile.Validate(setup);
            Assert.NotNull(valid.Wallpaper);
            Assert.NotEmpty(valid.Overlays!);
            Assert.All(valid.Overlays!, o => Assert.Contains(o.Style, InteractiveSettings.Styles));
        }
    }
}

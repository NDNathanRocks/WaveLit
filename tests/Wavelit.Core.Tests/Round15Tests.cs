using System.Text.RegularExpressions;
using Wavelit.Core.Desktop;
using Wavelit.Core.Create;
using Wavelit.Core.Library;
using Wavelit.Core.Library.Sources;
using Wavelit.Core.Storage;
using Wavelit.Core.Sharing;

namespace Wavelit.Core.Tests;

public class Round15Tests
{
    private static string Repo(params string[] parts)
        => Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", .. parts]));

    /// <summary>
    /// Shadertoy left the product in round 15 (its default licence is non-commercial). The word may stay only where it
    /// names the retired source for clean-up, in the AI prompt as a technical hint, and in runtime comments about
    /// compatibility; no address of the site and no client may come back.
    /// </summary>
    [Fact]
    public void Shadertoy_is_gone_from_the_app()
    {
        char sep = Path.DirectorySeparatorChar;
        var site = new Regex(@"shadertoy\.com", RegexOptions.IgnoreCase);
        var word = new Regex("shadertoy", RegexOptions.IgnoreCase);
        string[] allowWord = ["WallpaperItem.cs", "SecretStore.cs", "AppPaths.cs", "WavelitSetup.cs", "ShaderPrompt.cs", "App.xaml.cs", "LibraryActions.cs",
            "shader-runtime.js", "pointer.js"];
        var bad = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Repo("src"), "*.*", SearchOption.AllDirectories))
        {
            if (file.Contains($"{sep}bin{sep}") || file.Contains($"{sep}obj{sep}")) continue;
            if (Path.GetExtension(file) is not (".cs" or ".js" or ".xaml" or ".html" or ".json")) continue;
            string text = File.ReadAllText(file);
            if (site.IsMatch(text) || (word.IsMatch(text) && !allowWord.Contains(Path.GetFileName(file))))
                bad.Add(Path.GetRelativePath(Repo(), file));
        }
        Assert.True(bad.Count == 0, "Shadertoy still referenced in: " + string.Join(", ", bad));
        Assert.False(Directory.Exists(Repo("src", "Wavelit.Core", "Library", "Shadertoy")));
    }

    [Fact]
    public void Setups_with_a_Shadertoy_wallpaper_are_rejected()
    {
        var w = new SetupWallpaper(WallpaperKind.Shader, WallpaperSources.RetiredShadertoy, "Seascape", ShaderId: "Ms2SD1");
        var setup = new WavelitSetup(SetupFile.CurrentFormat, "Old", "Me", null, w, [], null, null);
        var ex = Assert.Throws<SetupException>(() => SetupFile.Validate(setup));
        Assert.Contains("no longer supports", ex.Message);
    }

    [Fact]
    public void The_retired_source_is_listed()
        => Assert.Contains("shadertoy", WallpaperSources.RetiredSources);

    private static byte[] Solid(int w, int h, byte r, byte g, byte b)
    {
        var px = new byte[w * h * 3];
        for (int i = 0; i < w * h; i++) { px[i * 3] = r; px[i * 3 + 1] = g; px[i * 3 + 2] = b; }
        return px;
    }

    [Fact]
    public void Picture_traits_read_light_and_colour()
    {
        var night = PictureLook.Analyze(Solid(64, 36, 10, 14, 40), 64, 36);
        Assert.True(night.IsNight);
        var pink = PictureLook.Analyze(Solid(64, 36, 240, 140, 200), 64, 36);
        Assert.True(pink.Pink > 0.3, $"pink {pink.Pink}");
        var grey = PictureLook.Analyze(Solid(64, 36, 128, 128, 128), 64, 36);
        Assert.True(grey.IsMuted);
    }

    [Fact]
    public void Suggestions_suit_the_picture_and_are_real_overlays()
    {
        Assert.Equal("petals", PictureLook.SuggestOverlays(PictureLook.Analyze(Solid(32, 18, 240, 140, 200), 32, 18))[0]);
        Assert.Equal("embers", PictureLook.SuggestOverlays(PictureLook.Analyze(Solid(32, 18, 200, 70, 20), 32, 18))[0]);
        var nightBlue = PictureLook.SuggestOverlays(PictureLook.Analyze(Solid(32, 18, 12, 20, 60), 32, 18));
        Assert.Contains(nightBlue, id => id is "stardust" or "constellation" or "snowfall");
        foreach (var (r, g, b) in new (byte, byte, byte)[] { (0, 0, 0), (255, 255, 255), (30, 160, 60), (240, 220, 90), (90, 40, 160), (128, 128, 128) })
        {
            var ids = PictureLook.SuggestOverlays(PictureLook.Analyze(Solid(16, 9, r, g, b), 16, 9));
            Assert.Equal(3, ids.Distinct().Count());
            Assert.All(ids, id => Assert.Contains(id, InteractiveSettings.Styles));
        }
    }

    [Fact]
    public void Auto_tone_lifts_a_flat_picture_and_leaves_a_full_range_one_alone()
    {
        int w = 64, h = 4;
        var flat = new byte[w * h * 3];
        for (int i = 0; i < w * h; i++) { byte v = (byte)(90 + i % 64); flat[i * 3] = flat[i * 3 + 1] = flat[i * 3 + 2] = v; }
        double meanBefore = flat.Average(v => (double)v);
        PictureLook.AutoTone(flat, w, h);
        Assert.True(flat.Max() - flat.Min() >= 63 * 1.4, $"range {flat.Min()}..{flat.Max()}");
        Assert.InRange(flat.Average(v => (double)v), meanBefore - 4, meanBefore + 4);

        var full = new byte[256 * 3];
        for (int i = 0; i < 256; i++) full[i * 3] = full[i * 3 + 1] = full[i * 3 + 2] = (byte)i;
        var before = (byte[])full.Clone();
        PictureLook.AutoTone(full, 256, 1);
        Assert.True(full.Zip(before).Max(p => Math.Abs(p.First - p.Second)) <= 2);
    }

    [Theory]
    [InlineData(3840, 2160, 1920, 1080, true)]   // 4K on Full HD
    [InlineData(1920, 1080, 1920, 1080, true)]
    [InlineData(1600, 900, 1920, 1080, true)]    // 1.2x: still sharp
    [InlineData(1280, 720, 1920, 1080, false)]   // 1.5x upscale
    [InlineData(1080, 1920, 1920, 1080, false)]  // portrait on landscape: crops too much
    [InlineData(null, null, 1920, 1080, false)]  // unknown size
    [InlineData(5760, 1080, 3000, 1920, false)]  // too short for the tall display
    public void HD_only_keeps_sharp_screen_shaped_media(int? w, int? h, int cw, int ch, bool expected)
        => Assert.Equal(expected, Fit.IsHighQuality(w, h, cw, ch));

    [Fact]
    public void New_widgets_normalize_their_settings()
    {
        var world = new DesktopWidget("w1", DesktopWidget.WorldClock, Format: "x", Text: "Asia/Tokyo, bad zone ,Europe/London,../../etc,America/New_York,Asia/Seoul").Normalize();
        Assert.Equal("24", world.Format);
        Assert.Equal("Asia/Tokyo,Europe/London,America/New_York", world.Text);
        Assert.Null(new DesktopWidget("w2", DesktopWidget.WorldClock, Text: "<script>").Normalize().Text);

        Assert.Equal("2027-07-24", new DesktopWidget("c1", DesktopWidget.Countdown, Format: "2027-07-24").Normalize().Format);
        Assert.Equal("", new DesktopWidget("c2", DesktopWidget.Countdown, Format: "2027-13-40").Normalize().Format);
        Assert.Equal("sun", new DesktopWidget("k1", DesktopWidget.Calendar, Format: "sun").Normalize().Format);
        Assert.Equal("mon", new DesktopWidget("k2", DesktopWidget.Calendar, Format: "tue").Normalize().Format);
        Assert.True(new DesktopWidget("b", DesktopWidget.Battery).Normalize().IsCard);
    }

    [Theory]
    [InlineData("planner")]
    [InlineData("traveller")]
    public void New_widget_sets_build_valid_widgets(string id)
    {
        Assert.Contains(id, WidgetThemes.Ids);
        var set = WidgetThemes.Build(id);
        Assert.NotEmpty(set);
        Assert.All(set, w => Assert.Equal(w, w.Normalize()));
    }
}

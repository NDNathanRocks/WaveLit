using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Wavelit.Core.Desktop;
using Wavelit.Core.Storage;

namespace Wavelit.Core.Tests;

/// <summary>Round 12: light mode, readable custom templates, the widget gallery pictures, the .wavelit file icon.</summary>
public class Round12Tests
{
    private static string Repo(params string[] parts)
        => Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", .. parts]));

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static Dictionary<string, string> Tokens(string theme)
        => XDocument.Load(Repo("src", "Wavelit.App", "Dashboard", "Themes", theme + ".xaml")).Root!.Elements()
            .ToDictionary(e => (string)e.Attribute(X + "Key")!, e => (string?)e.Attribute("Color") ?? e.Value.Trim());

    private static IEnumerable<string> AppXaml()
        => Directory.EnumerateFiles(Repo("src", "Wavelit.App"), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    [Fact]
    public void Light_and_dark_themes_define_the_same_tokens()
    {
        var dark = Tokens("Dark");
        var light = Tokens("Light");
        Assert.NotEmpty(dark);
        Assert.Equal(dark.Keys.Order(), light.Keys.Order());
    }

    private static (double R, double G, double B, double A) Parse(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 6) hex = "FF" + hex;
        int v(int i) => int.Parse(hex.Substring(i, 2), NumberStyles.HexNumber);
        return (v(2) / 255.0, v(4) / 255.0, v(6) / 255.0, v(0) / 255.0);
    }

    private static double Luminance((double R, double G, double B, double A) c)
    {
        static double lin(double u) => u <= 0.04045 ? u / 12.92 : Math.Pow((u + 0.055) / 1.055, 2.4);
        return 0.2126 * lin(c.R) + 0.7152 * lin(c.G) + 0.0722 * lin(c.B);
    }

    private static double Contrast(string fg, string bg)
    {
        double a = Luminance(Parse(fg)), b = Luminance(Parse(bg));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Secondary_and_muted_text_meet_WCAG_AA_on_every_surface(string theme)
    {
        var t = Tokens(theme);
        foreach (var surface in new[] { "WlBase", "WlSurface", "WlRaised", "WlRaisedHover" })
            foreach (var text in new[] { "TextFillColorSecondaryBrush", "TextFillColorTertiaryBrush", "WlMutedBrush" })
            {
                double ratio = Contrast(t[text], t[surface]);
                Assert.True(ratio >= 4.5, $"{theme}: {text} on {surface} is {ratio:0.00}:1");
            }
    }

    [Fact]
    public void Every_custom_template_presenter_sets_its_text_colour()
    {
        // A ContentPresenter in a custom template inherits black text unless it's given a Foreground (the round 11
        // Home tiles and the round 12 Studio cards both shipped black text on a dark card).
        foreach (var file in AppXaml())
        {
            string xaml = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(xaml, "<ContentPresenter\\b[^>]*>"))
                Assert.True(m.Value.Contains("TextElement.Foreground"), $"{Path.GetFileName(file)}: {m.Value}");
        }
    }

    [Fact]
    public void Focus_rings_use_the_focus_visual_not_keyboard_focus_triggers()
    {
        // IsKeyboardFocused is also true after a mouse click, so those triggers drew a ring on every click.
        foreach (var file in AppXaml())
            Assert.DoesNotContain("Property=\"IsKeyboardFocused\"", File.ReadAllText(file));
    }

    [Fact]
    public void Token_brushes_are_dynamic_so_the_theme_can_change_live()
    {
        // Theme tokens (colours) must be dynamic; layout tokens in Styles.xaml (spacing, radius) never change and may be static.
        var themed = Tokens("Dark").Keys.ToHashSet();
        foreach (var file in AppXaml().Where(f => !f.Contains("Themes")))
        {
            var bad = Regex.Matches(File.ReadAllText(file), "StaticResource (Wl\\w+)").Select(m => m.Groups[1].Value)
                .Where(themed.Contains).ToList();
            Assert.True(bad.Count == 0, $"{Path.GetFileName(file)}: {string.Join(", ", bad)}");
        }
    }

    /// <summary>Round 15: the brand accent keeps WCAG AA (4.5:1) for white text on fills and for accent text on cards.</summary>
    [Theory]
    [InlineData("Dark", "#17181F")]
    [InlineData("Light", "#FFFFFF")]
    public void Brand_accent_has_readable_contrast(string theme, string card)
    {
        var t = Tokens(theme);
        Assert.True(Contrast("#FFFFFF", t["WlAccentFill"]) >= 4.5, $"{theme}: white on accent fill");
        Assert.True(Contrast(t["WlAccentTextColor"], card) >= 4.5, $"{theme}: accent text on cards");
        Assert.True(Contrast(t["WlAccentTextColor"], t["WlBase"]) >= 4.5, $"{theme}: accent text on the page");
    }

    [Fact]
    public void Every_widget_kind_has_a_gallery_picture()
    {
        foreach (var kind in DesktopWidget.Kinds)
        {
            string file = Repo("src", "Wavelit.App", "Assets", "Widgets", kind + ".png");
            Assert.True(File.Exists(file), kind);
            Assert.True(new FileInfo(file).Length > 2000, kind + " looks empty");
        }
    }

    [Fact]
    public void Theme_setting_round_trips_and_defaults_to_dark()
    {
        Assert.Equal(AppTheme.Dark, new AppSettings().Theme);
        var json = JsonSerializer.Serialize(new AppSettings { Theme = AppTheme.Light });
        Assert.Contains("\"Light\"", json);
        Assert.Equal(AppTheme.Light, JsonSerializer.Deserialize<AppSettings>(json)!.Normalize().Theme);
        Assert.Equal(AppTheme.Dark, new AppSettings { Theme = (AppTheme)42 }.Normalize().Theme);
    }

    [Fact]
    public void Setup_files_have_an_icon_in_the_package()
    {
        var manifest = XDocument.Load(Repo("packaging", "Package.appxmanifest"));
        var logo = manifest.Descendants().Single(e => e.Name.LocalName == "FileTypeAssociation")
            .Elements().Single(e => e.Name.LocalName == "Logo").Value;
        Assert.Equal(@"Images\SetupFile.png", logo);
        foreach (var size in new[] { 16, 24, 32, 48, 256 })
            Assert.True(File.Exists(Repo("packaging", "Images", $"SetupFile.targetsize-{size}.png")), size.ToString());
        Assert.True(File.Exists(Repo("packaging", "Images", "SetupFile.scale-100.png")));
    }
}

using System.Text.RegularExpressions;
using Wavelit.Core.Library;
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
}

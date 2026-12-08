using System.Text.RegularExpressions;

namespace Wavelit.Core.Tests;

public class Round10Tests
{
    private static string Repo(params string[] parts)
        => Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", .. parts]));

    /// <summary>
    /// UTF-8 text read as Windows-1252 and saved again (U+2026 became U+00E2 U+20AC U+00A6) showed up on the
    /// Displays page as a garbled "Loading" label for weeks. No source file may contain that pattern.
    /// </summary>
    [Fact]
    public void Source_files_have_no_double_encoded_text()
    {
        // Built from code points so this file can never contain the pattern it looks for.
        static string C(int code) => ((char)code).ToString();
        string range(int from, int to) => "[" + C(from) + "-" + C(to) + "]";
        var mojibake = new Regex(C(0xE2) + C(0x20AC) + "|" + C(0xE2) + C(0x2020) + "|" + C(0xC3) + range(0x80, 0xBF) + "|" + C(0xC2) + range(0xA0, 0xBF));
        var bad = new List<string>();
        char sep = Path.DirectorySeparatorChar;
        foreach (var dir in new[] { Repo("src"), Repo("tests"), Repo("tools") })
            foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
            {
                if (file.Contains($"{sep}bin{sep}") || file.Contains($"{sep}obj{sep}") || file.Contains($"{sep}Samples{sep}")) continue;
                if (Path.GetExtension(file) is not (".cs" or ".js" or ".xaml" or ".html" or ".json" or ".mjs" or ".ps1")) continue;
                if (mojibake.IsMatch(File.ReadAllText(file))) bad.Add(Path.GetRelativePath(Repo(), file));
            }
        Assert.True(bad.Count == 0, "Double-encoded text in: " + string.Join(", ", bad));
    }

    /// <summary>Only built-ins measured as calm may render at the calm rate; every other shader runs at full rate.</summary>
    [Fact]
    public void Calm_built_ins_exist_and_others_are_full_rate()
    {
        foreach (var key in Library.BuiltIn.BuiltInShaders.CalmKeys)
            Assert.True(Library.BuiltIn.BuiltInShaders.Program(key)?.Calm, key);
        foreach (var key in new[] { "warp", "synthdrive", "circuit", "arcane" })
            Assert.False(Library.BuiltIn.BuiltInShaders.Program(key)!.Calm, key);
        Assert.False(new Library.ShaderProgram("pasted", []).Calm);
    }
}

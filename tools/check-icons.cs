#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishTrimmed=false
#:property PublishAot=false
#:package WPF-UI@4.3.0
// Every WPF-UI icon the dashboard names must exist and sit inside U+FFFF: WPF-UI draws a symbol as one UTF-16 char,
// so icons above it (e.g. ImageSparkle24 = U+F01F2, LayerDiagonal24) render as stray letters like "Dz" or "H".
//   dotnet run tools/check-icons.cs -- src/Wavelit.App
using System.IO;
using System.Text.RegularExpressions;

string root = args.Length > 0 ? args[0] : "src/Wavelit.App";
var names = new SortedSet<string>();
var pattern = new Regex(@"SymbolRegular\.([A-Za-z0-9]+)|Symbol=""([A-Za-z0-9]+)""|\{ui:SymbolIcon ([A-Za-z0-9]+)\}");
foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
             .Where(f => (f.EndsWith(".xaml") || f.EndsWith(".cs")) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
    foreach (Match m in pattern.Matches(File.ReadAllText(file)))
        names.Add(m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value);

int bad = 0;
foreach (var n in names)
{
    if (!Enum.TryParse<Wpf.Ui.Controls.SymbolRegular>(n, out var v)) { Console.WriteLine($"MISSING  {n}"); bad++; }
    else if ((int)v > 0xFFFF) { Console.WriteLine($"BROKEN   {n} (U+{(int)v:X})"); bad++; }
}
Console.WriteLine(bad == 0 ? $"icons ok ({names.Count})" : $"{bad} icon problem(s)");
return bad == 0 ? 0 : 1;

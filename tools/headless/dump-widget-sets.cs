// Writes every ready-made widget set (WidgetThemes) as JSON, for tools/headless/render-widgets.mjs --sets to draw
// the "Ready-made sets" pictures in the Add widget gallery (Assets/Widgets/set-<id>.png).
//   dotnet run tools/headless/dump-widget-sets.cs -- <out.json>
#:project ../../src/Wavelit.Core/Wavelit.Core.csproj
#:property TargetFramework=net10.0-windows
#:property PublishAot=false
#:property TreatWarningsAsErrors=false
#:property NuGetAudit=false

using System.Text.Json;
using Wavelit.Core.Desktop;

string output = args.Length > 0 ? args[0] : "sets.json";
var sets = WidgetThemes.All.ToDictionary(t => t.Id, t => WidgetThemes.Build(t.Id).Select(w => w.Normalize()).ToList());
File.WriteAllText(output, JsonSerializer.Serialize(sets, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
Console.WriteLine($"wrote {sets.Count} sets to {output}");

// Writes the community gallery's starter setups (community/setups/*.json and community/index.json) from Wavelit's own
// built-in wallpapers, overlays and widget themes. Previews are rendered afterwards by render-community.mjs.
//   dotnet run tools/community/seed.cs -- <repo>/community
#:project ../../src/Wavelit.Core/Wavelit.Core.csproj
#:property TargetFramework=net10.0-windows
#:property PublishAot=false
#:property TreatWarningsAsErrors=false
#:property NuGetAudit=false

using System.Text.Json;
using Wavelit.Core.Desktop;
using Wavelit.Core.Library;
using Wavelit.Core.Library.BuiltIn;
using Wavelit.Core.Sharing;
using Wavelit.Core.Storage;

string root = args.Length > 0 ? args[0] : "community";
Directory.CreateDirectory(Path.Combine(root, "setups"));
Directory.CreateDirectory(Path.Combine(root, "previews"));

static InteractiveSettings O(string style, double amount = 0.45, string color = "auto", double size = 0.5, bool music = false)
    => new(style, amount, color, true, size, 0.5, InteractiveSettings.Gentle, 1.0, music);

var seeds = new (string Id, string Name, string Description, string[] Tags, string Shader, InteractiveSettings[] Overlays, string Theme, Func<IReadOnlyList<DesktopWidget>, IReadOnlyList<DesktopWidget>>? Tweak)[]
{
    ("midnight-focus", "Midnight Focus", "Moonlit lake, drifting fireflies and a calm focus desk: timer, to-do list, weather and music.",
        ["focus", "calm"], "moonlake", [O("fireflies", 0.5)], "focus", null),
    ("northern-lights", "Northern Lights", "Aurora curtains over a snowy night with a huge thin clock.",
        ["nature", "winter"], "aurora", [O("snowfall", 0.35)], "halo", null),
    ("race-night", "Race Night", "A street circuit at night: light trails, speed streaks and sparks on the beat.",
        ["racing", "neon"], "circuit", [O("velocity", 0.5, music: true), O("sparks", 0.35)], "stack", null),
    ("arcane-surge", "Arcane Surge", "Swirling magic with embers rising and arc sparks around your cursor.",
        ["anime", "magic"], "arcane", [O("embers", 0.45), O("sparks", 0.3)], "editorial", null),
    ("rainy-study", "Rainy Study", "Rain on glass with droplets you can wipe away, plus a focus timer and notes.",
        ["focus", "cozy"], "rainglass", [O("droplets", 0.5)], "focus", list => list.Where(w => w.Kind != DesktopWidget.Weather).ToList()),
    ("deep-space", "Deep Space", "A slow nebula with stardust that parts around the cursor and soft light rays.",
        ["space", "calm"], "nebula", [O("stardust", 0.5), O("lightrays", 0.3)], "minimal", null),
    ("synthwave-drive", "Synthwave Drive", "Neon highway that pulses with your music, with a glowing clock.",
        ["neon", "music"], "synthdrive", [O("bokeh", 0.35, music: true)], "neon", null),
    ("lava-lounge", "Lava Lounge", "Warm lava-lamp blobs, soft bokeh and a terminal clock.",
        ["abstract", "cozy"], "lava", [O("bokeh", 0.4)], "mono", null),
};

var index = new List<object>();
foreach (var s in seeds)
{
    var item = BuiltInShaders.Find("builtin-" + s.Shader) ?? throw new InvalidOperationException("No built-in " + s.Shader);
    var (wallpaper, _) = SetupFile.Describe(item);
    var widgets = WidgetThemes.Build(s.Theme);
    if (s.Tweak is not null) widgets = s.Tweak(widgets);
    var setup = SetupFile.Validate(new WavelitSetup(SetupFile.CurrentFormat, s.Name, "Wavelit", s.Description, wallpaper, s.Overlays,
        new Dictionary<string, SetupOverlay>(), new SetupWidgets(true, widgets)));
    File.WriteAllText(Path.Combine(root, "setups", s.Id + ".json"), JsonSerializer.Serialize(setup, SetupFile.Json));
    index.Add(new { id = s.Id, name = s.Name, author = "Wavelit", description = s.Description, tags = s.Tags, preview = $"previews/{s.Id}.jpg", file = $"setups/{s.Id}.json" });
}
File.WriteAllText(Path.Combine(root, "index.json"), JsonSerializer.Serialize(new { format = 1, setups = index }, SetupFile.Json));
Console.WriteLine($"{index.Count} setups → {Path.GetFullPath(root)}");

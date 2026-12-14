using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wavelit.App.Services;
using Wavelit.Core.Desktop;
using Wavelit.Core.Storage;

namespace Wavelit.App.Dashboard.ViewModels;

public sealed record ThemeCard(string Id, string Name, string Blurb, FontFamily Font, FontWeight Weight, string Sample, SolidColorBrush Ink, bool Glow)
{
    /// <summary>Glowing themes glow on their card; the others get a soft shadow.</summary>
    public double GlowRadius => Glow ? 22 : 8;
}
public sealed record FontChoice(string Id, string Name, FontFamily Family);
public sealed record MonitorChoice(string? Id, string Label);
public sealed record Swatch(string Hex, string Name, Brush Brush);

/// <summary>A tile in the "Add widget" gallery: a picture of the widget drawn by the real widgets.js (Assets/Widgets).</summary>
public sealed record WidgetKindCard(string Kind, string Name, string Blurb, Wpf.Ui.Controls.SymbolRegular Icon)
{
    public ImageSource Picture { get; } = Load(Kind);

    internal static ImageSource Load(string kind)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri($"pack://application:,,,/Assets/Widgets/{kind}.png");
        image.DecodePixelWidth = 360;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }
}

/// <summary>A clock type in the Clock widget's editor (digital, analog, in words), with its picture.</summary>
public sealed record ClockTypeCard(string Type, string Name, ImageSource Picture, bool IsCurrent);

/// <summary>A ready-made set in the Add widget gallery: a picture of the whole set (Assets/Widgets/set-&lt;id&gt;.png).</summary>
public sealed record SetCard(string Id, string Name, string Blurb)
{
    public ImageSource Picture { get; } = WidgetKindCard.Load("set-" + Id);
}

/// <summary>One of your widgets on the display being edited, shown as a picture tile.</summary>
public sealed record WidgetTile(string Id, string Name, string Detail, ImageSource Picture, bool IsSelected);

/// <summary>A square of the 3 × 3 position picker (row, column 0–2).</summary>
public sealed record PositionCell(int Row, int Column, string Name, bool IsCurrent);

/// <summary>
/// The Desktop page (plan §22): Rainmeter-style widgets on the wallpaper and TranslucentTB-style taskbar options,
/// with a live WYSIWYG editor. Settings are the single source of truth; the editor and the desktop both follow
/// them, so every change shows up on the real desktop as you make it.
/// </summary>
public sealed partial class DesktopViewModel : ObservableObject, IDisposable
{
    private const int MaxUndo = 40;
    private readonly TaskbarService _taskbar;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _sceneTimer;
    private readonly DispatcherTimer _ttbTimer;   // notices TranslucentTB being installed or started while the page is open
    private readonly Stack<IReadOnlyList<DesktopWidget>> _undo = new();
    private readonly Dictionary<string, string?> _backgrounds = new();
    private DateTime _lastUndoPush;
    private bool _active;
    private bool _disposed;

    [ObservableProperty] private string? _selectedId;
    [ObservableProperty] private MonitorChoice? _editMonitor;

    private readonly WeatherClient _weather;
    private CancellationTokenSource? _placeCts;

    public DesktopViewModel(DashboardContext context, TaskbarService taskbar, AppPaths paths, WeatherClient weather)
    {
        _weather = weather;
        Context = context;
        Paths = paths;
        _taskbar = taskbar;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _sceneTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Background, (_, _) => PushScene(), _dispatcher);
        _sceneTimer.Stop();
        _ttbTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => RefreshTranslucentTb(), _dispatcher);
        _ttbTimer.Stop();

        foreach (var (id, name, blurb) in WidgetThemes.All)
        {
            Sets.Add(new SetCard(id, name, blurb));
            // Clock styles come from the sets' clocks; sets whose clock looks the same as an earlier one are skipped.
            var card = MakeThemeCard(id, name, blurb);
            if (!ClockStyles.Any(c => c.Font.Source == card.Font.Source && c.Weight == card.Weight && c.Ink.Color == card.Ink.Color && c.Glow == card.Glow))
                ClockStyles.Add(card);
        }
        foreach (var (id, (name, _)) in WidgetFonts.All) Fonts.Add(new FontChoice(id, name, new FontFamily(WpfFont(id))));
        foreach (var (hex, name) in new[]
        {
            ("#FFFFFF", "White"), ("#FFE9CC", "Warm"), ("#FFC2D4", "Rose"), ("#DCC8FF", "Lilac"), ("#AEDBFF", "Sky"),
            ("#BDF7DA", "Mint"), ("#FFD27A", "Gold"), ("#FF5AD9", "Neon pink"), ("#6DF3FF", "Neon cyan"), ("#16161D", "Ink"),
        })
            Swatches.Add(new Swatch(hex, name, (Brush)new BrushConverter().ConvertFromString(hex)!));

        RebuildMonitors();
        context.Settings.Changed += OnSettingsChanged;
        context.PropertyChanged += OnContextChanged;
        _taskbar.StatusChanged += OnTaskbarStatus;
    }

    public DashboardContext Context { get; }
    public AppPaths Paths { get; }
    /// <summary>Looks for a clock (font, weight, colour, glow), taken from the ready-made sets' clocks.</summary>
    public ObservableCollection<ThemeCard> ClockStyles { get; } = [];
    /// <summary>Ready-made sets, in the Add widget gallery.</summary>
    public ObservableCollection<SetCard> Sets { get; } = [];
    public ObservableCollection<ClockTypeCard> ClockTypes { get; } = [];
    public ObservableCollection<FontChoice> Fonts { get; } = [];
    public ObservableCollection<Swatch> Swatches { get; } = [];
    public ObservableCollection<MonitorChoice> Monitors { get; } = [];
    public ObservableCollection<MonitorChoice> WidgetMonitors { get; } = [];

    public IReadOnlyList<Choice> Aligns { get; } = [new("left", "Left"), new("center", "Centre"), new("right", "Right")];
    public IReadOnlyList<Choice> Effects { get; } = [new("none", "None"), new("shadow", "Soft shadow"), new("glow", "Glow")];
    /// <summary>The digital clock's formats (analog and word clocks are chosen with the type tiles).</summary>
    public IReadOnlyList<Choice> ClockFormats { get; } =
        [new("24", "24-hour  (21:47)"), new("24s", "24-hour with seconds"), new("12", "12-hour  (9:47)"), new("12s", "12-hour with seconds"), new("stack", "Stacked hours over minutes")];
    public IReadOnlyList<Choice> DateFormats { get; } =
        [new("long", "Monday, 26 October"), new("short", "26 Oct 2026"), new("compact", "Mon 26"), new("iso", "2026-10-26"), new("weekday", "Monday")];
    public IReadOnlyList<Choice> TaskbarAligns { get; } =
        [new(TaskbarSettings.Unchanged, "Leave as it is"), new(TaskbarSettings.Center, "Centred"), new(TaskbarSettings.Left, "Left")];
    public IReadOnlyList<WidgetKindCard> AddKinds { get; } =
    [
        new(DesktopWidget.Clock, "Clock", "The time, big and calm", Wpf.Ui.Controls.SymbolRegular.Clock24),
        new(DesktopWidget.Date, "Date", "Today's date", Wpf.Ui.Controls.SymbolRegular.CalendarLtr24),
        new(DesktopWidget.Note, "To-do list", "Tick things off on the desktop", Wpf.Ui.Controls.SymbolRegular.TaskListLtr24),
        new(DesktopWidget.Timer, "Focus timer", "Pomodoro: focus, then a break", Wpf.Ui.Controls.SymbolRegular.Timer24),
        new(DesktopWidget.Weather, "Weather", "Now and today, for your city", Wpf.Ui.Controls.SymbolRegular.WeatherPartlyCloudyDay24),
        new(DesktopWidget.Music, "Now playing", "What's playing, with controls", Wpf.Ui.Controls.SymbolRegular.MusicNote224),
        new(DesktopWidget.Calendar, "Calendar", "This month, today circled", Wpf.Ui.Controls.SymbolRegular.CalendarMonth24),
        new(DesktopWidget.Countdown, "Countdown", "Days to go until a big day", Wpf.Ui.Controls.SymbolRegular.HourglassHalf24),
        new(DesktopWidget.WorldClock, "World clock", "The time in up to three cities", Wpf.Ui.Controls.SymbolRegular.GlobeClock24),
        new(DesktopWidget.Battery, "Battery", "Charge left, for laptops", Wpf.Ui.Controls.SymbolRegular.Battery824),
        new(DesktopWidget.Greeting, "Greeting", "Good morning, with your name", Wpf.Ui.Controls.SymbolRegular.HandWave24),
        new(DesktopWidget.Title, "Title", "Any words you like", Wpf.Ui.Controls.SymbolRegular.TextT24),
        new(DesktopWidget.Divider, "Divider line", "A thin line to group things", Wpf.Ui.Controls.SymbolRegular.LineHorizontal124),
    ];
    private readonly Dictionary<string, ImageSource> _pictures = new();
    public ObservableCollection<WidgetTile> MyWidgets { get; } = [];
    public ObservableCollection<PositionCell> Positions { get; } = [];
    public bool HasWidgets => MyWidgets.Count > 0;
    public bool NoWidgets => MyWidgets.Count == 0;
    public bool ShowPickHint => HasWidgets && !HasSelection;
    [ObservableProperty] private bool _galleryOpen;
    public IReadOnlyList<Choice> TimerPresets { get; } = FocusTimer.Presets.Select(p => new Choice(p.Id, p.Name)).ToList();
    public IReadOnlyList<Choice> WeatherUnits { get; } = [new("c", "Celsius (°C)"), new("f", "Fahrenheit (°F)")];
    public string WeatherAttribution => WeatherClient.Attribution;

    /// <summary>Raised (UI thread) with the scene to show in the editor (see Web/desk.js).</summary>
    public event EventHandler<object>? SceneChanged;

    private DesktopSettings D => Context.Settings.Current.Desktop;
    private TaskbarSettings T => D.Taskbar ?? new();

    // ---------------------------------------------------------------- page

    public void Activate()
    {
        _active = true;
        RefreshTranslucentTb();
        _ttbTimer.Start();
        RebuildMonitors();
        _backgrounds.Clear();
        _ = RefreshBackgroundAsync();
        RequestScene();
    }

    public void Deactivate()
    {
        _active = false;
        _ttbTimer.Stop();
    }

    public bool WidgetsOn
    {
        get => D.WidgetsOn;
        set => Update(d => d with { WidgetsOn = value }, undoable: false);
    }

    /// <summary>Widgets lean towards the cursor (turns on the cursor feed for the wallpaper window).</summary>
    public bool FollowCursor
    {
        get => D.FollowCursor;
        set => Update(d => d with { FollowCursor = value }, undoable: false);
    }

    /// <summary>Widgets swell on the beat (turns on the audio feed while they're visible).</summary>
    public bool PulseWithMusic
    {
        get => D.PulseWithMusic;
        set => Update(d => d with { PulseWithMusic = value }, undoable: false);
    }

    public string CurrentTheme => D.Theme;

    /// <summary>A ready-made set from the gallery: replaces the widgets on the display being edited (others stay).</summary>
    [RelayCommand]
    private void ApplySet(SetCard? card)
    {
        GalleryOpen = false;
        if (card is null) return;
        PushUndo(force: true);
        // A set keeps your greeting's name, and turns widgets on (that's why you clicked it).
        var keep = D.Items.Where(w => w.Text is { Length: > 0 }).GroupBy(w => w.Kind).ToDictionary(g => g.Key, g => g.First().Text);
        string suffix = Guid.NewGuid().ToString("N")[..4];
        var others = D.Items.Where(w => !OnMonitor(w, EditMonitor)).ToList();
        var added = WidgetThemes.Build(card.Id)
            .Select(w => keep.TryGetValue(w.Kind, out var text) && w.Kind is DesktopWidget.Greeting ? w with { Text = text } : w)
            .Select(w => w with { Id = w.Id + "-" + suffix, MonitorId = EditMonitor?.Id })
            .Take(Math.Max(0, DesktopSettings.MaxWidgets - others.Count))
            .ToList();
        Update(d => d with { Theme = card.Id, Widgets = [.. others, .. added], WidgetsOn = true }, undoable: false);
        SelectedId = null;
        Context.Notify("Set applied", $"“{card.Name}” is on this display. Undo brings your widgets back.", NoticeLevel.Success);
    }

    /// <summary>Restyles the selected clock like one of the sets' clocks; keeps its type, place and size.</summary>
    [RelayCommand]
    private void ApplyClockStyle(ThemeCard? card)
    {
        if (card is null || Sel is not { Kind: DesktopWidget.Clock }) return;
        var look = WidgetThemes.Build(card.Id).First(w => w.Kind == DesktopWidget.Clock);
        EditById(Sel.Id, w => w with { Font = look.Font, Weight = look.Weight, Color = look.Color, Effect = look.Effect,
            Spacing = look.Spacing, Italic = look.Italic, Upper = look.Upper }, coalesce: false);
    }

    /// <summary>Digital, analog or in words. Switching keeps the clock's look; analog starts with hour marks.</summary>
    [RelayCommand]
    private void SetClockType(ClockTypeCard? card)
    {
        if (card is null || Sel is not { Kind: DesktopWidget.Clock } w || ClockTypeOf(w) == card.Type) return;
        string format = card.Type switch { "analog" => "analog-m", "words" => "words", _ => "24" };
        EditById(w.Id, x => x with { Format = format }, coalesce: false);
    }

    private static string ClockTypeOf(DesktopWidget w) => w.IsAnalog ? "analog" : w.Format == "words" ? "words" : "digital";

    private static readonly (string Type, string Name, string Picture)[] ClockTypeList =
        [("digital", "Digital", DesktopWidget.Clock), ("analog", "Analog", "clock-analog"), ("words", "In words", "clock-words")];

    private void RebuildClockTypes()
    {
        string? current = Sel is { Kind: DesktopWidget.Clock } w ? ClockTypeOf(w) : null;
        if (ClockTypes.Count == ClockTypeList.Length && ClockTypes.Select(c => c.IsCurrent).SequenceEqual(ClockTypeList.Select(t => t.Type == current))) return;
        ClockTypes.Clear();
        foreach (var (type, name, picture) in ClockTypeList) ClockTypes.Add(new ClockTypeCard(type, name, Picture(picture), type == current));
    }

    [RelayCommand]
    private void OpenGallery() => GalleryOpen = true;

    [RelayCommand]
    private void AddWidget(WidgetKindCard? card)
    {
        GalleryOpen = false;
        if (card is null) return;
        if (D.Items.Count >= DesktopSettings.MaxWidgets)
        {
            Context.Notify("That's a full desktop", $"Up to {DesktopSettings.MaxWidgets} widgets fit. Remove one to add another.", NoticeLevel.Info);
            return;
        }
        var kind = new Choice(card.Kind, card.Name);
        var sample = D.Items.FirstOrDefault(w => w.Kind != DesktopWidget.Divider);
        string id = kind.Value + "-" + Guid.NewGuid().ToString("N")[..6];
        var w = new DesktopWidget(id, kind.Value, EditMonitor?.Id, 0.5, 0.62,
            Font: sample?.Font ?? "segoe", Color: sample?.Color ?? "#FFFFFF", Effect: sample?.Effect ?? "shadow",
            Size: kind.Value switch { DesktopWidget.Clock => 9, DesktopWidget.Divider => 8, DesktopWidget.Title => 4, _ when DesktopWidget.CardKinds.Contains(kind.Value) => 1.5, _ => 2.2 },
            Weight: kind.Value == DesktopWidget.Clock ? 200 : 400,
            Text: kind.Value switch
            {
                DesktopWidget.Title => "Your title", DesktopWidget.Note => "To do\n[ ] Something important\n[ ] Something fun",
                DesktopWidget.WorldClock => "America/New_York,Europe/London,Asia/Tokyo", DesktopWidget.Countdown => "New Year", _ => null,
            },
            Format: kind.Value switch
            {
                DesktopWidget.Timer => FocusTimer.Presets[0].Id, DesktopWidget.Weather => "c", DesktopWidget.Calendar => WeekStartFor(),
                DesktopWidget.WorldClock => "24", _ => "",
            });
        if (DesktopWidget.CardKinds.Contains(kind.Value)) w = w with { Align = "left", Effect = "none" };
        Update(d => d with { Theme = "custom", Widgets = [.. d.Items, w], WidgetsOn = true });
        SelectedId = id;
    }

    [RelayCommand]
    private void SelectWidget(WidgetTile? tile) => SelectedId = tile?.Id;

    [RelayCommand]
    private void DuplicateSelected()
    {
        if (Sel is not { } w || D.Items.Count >= DesktopSettings.MaxWidgets) return;
        string id = w.Kind + "-" + Guid.NewGuid().ToString("N")[..6];
        var copy = w with { Id = id, Y = w.Y <= 0.85 ? w.Y + 0.08 : w.Y - 0.08 };
        Update(d => d with { Theme = "custom", Widgets = [.. d.Items, copy] });
        SelectedId = id;
    }

    /// <summary>Moves the selected widget to a corner, an edge or the centre (the 3 × 3 picker).</summary>
    [RelayCommand]
    private void Place(PositionCell? cell)
    {
        if (cell is null || Sel is null) return;
        string align = cell.Column switch { 0 => "left", 2 => "right", _ => "center" };
        double x = cell.Column switch { 0 => 0.05, 2 => 0.95, _ => 0.5 };
        double y = cell.Row switch { 0 => 0.14, 2 => 0.84, _ => 0.5 };
        EditById(Sel.Id, w => w with { X = x, Y = y, Align = align }, coalesce: false);
    }

    private static readonly string[] RowNames = ["Top", "Middle", "Bottom"], ColumnNames = ["left", "centre", "right"];

    /// <summary>Which picker square the widget is nearest to (null when it was dragged somewhere in between).</summary>
    private static (int Row, int Column)? CellOf(DesktopWidget w)
    {
        int col = w.Align switch { "left" when w.X < 0.2 => 0, "right" when w.X > 0.8 => 2, "center" when Math.Abs(w.X - 0.5) < 0.06 => 1, _ => -1 };
        int row = w.Y < 0.25 ? 0 : w.Y > 0.75 ? 2 : Math.Abs(w.Y - 0.5) < 0.08 ? 1 : -1;
        return col < 0 || row < 0 ? null : (row, col);
    }

    private void RebuildPositions()
    {
        var at = Sel is { } w ? CellOf(w) : null;
        var next = new List<PositionCell>(9);
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
            {
                string name = r == 1 && c == 1 ? "Centre" : r == 1 ? $"Middle {ColumnNames[c]}" : $"{RowNames[r]} {ColumnNames[c]}";
                next.Add(new PositionCell(r, c, name, at == (r, c)));
            }
        // Settings change many times a second while a widget is dragged: only touch the squares that changed.
        if (Positions.Count != next.Count) { Positions.Clear(); foreach (var cell in next) Positions.Add(cell); return; }
        for (int i = 0; i < next.Count; i++)
            if (Positions[i] != next[i]) Positions[i] = next[i];
    }

    private ImageSource Picture(string kind)
    {
        if (!_pictures.TryGetValue(kind, out var pic))
            _pictures[kind] = pic = AddKinds.FirstOrDefault(k => k.Kind == kind)?.Picture ?? TryLoad(kind) ?? WidgetKindCard.Load(DesktopWidget.Title);
        return pic;
    }

    private static ImageSource? TryLoad(string name)
    {
        try { return WidgetKindCard.Load(name); }
        catch (Exception ex) when (ex is System.IO.IOException or NotSupportedException) { return null; }
    }

    private static string Describe(DesktopWidget w) => w.Kind switch
    {
        DesktopWidget.Clock => w.IsAnalog ? "Analog" : w.Format == "words" ? "In words" : "Digital",
        DesktopWidget.Note => (w.Text ?? "").Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() is { } first ? Trim(first) : "Empty list",
        DesktopWidget.Title or DesktopWidget.Greeting => w.Text is { Length: > 0 } s ? Trim(s) : w.Kind == DesktopWidget.Greeting ? "No name" : "",
        DesktopWidget.Timer => FocusTimer.Presets.FirstOrDefault(p => p.Id == w.Format)?.Name ?? "",
        DesktopWidget.Weather => w.Format == "f" ? "°F" : "°C",
        DesktopWidget.Countdown => w.Text is { Length: > 0 } label ? Trim(label) : "New Year",
        DesktopWidget.WorldClock => string.Join(", ", (w.Text ?? "").Split(',').Select(z => Cities.FirstOrDefault(c => c.Value == z)?.Label ?? z.Split('/')[^1].Replace('_', ' ')).Take(3)) is { Length: > 0 } c ? Trim(c) : "No cities",
        DesktopWidget.Calendar => w.Format == "sun" ? "Weeks start Sunday" : "Weeks start Monday",
        _ => "",
    };

    private static string Trim(string s) => s.Length > 22 ? s[..21] + "…" : s;

    private void RebuildTiles()
    {
        var on = D.Items.Where(w => OnMonitor(w, EditMonitor)).ToList();
        var next = on.Select(w => new WidgetTile(w.Id, AddKinds.FirstOrDefault(k => k.Kind == w.Kind)?.Name ?? w.Kind, Describe(w),
            Picture(w.IsAnalog ? "clock-analog" : w.Kind == DesktopWidget.Clock && w.Format == "words" ? "clock-words" : w.Kind), w.Id == SelectedId)).ToList();
        if (!next.SequenceEqual(MyWidgets))
        {
            MyWidgets.Clear();
            foreach (var tile in next) MyWidgets.Add(tile);
        }
        OnPropertyChanged(nameof(HasWidgets));
        OnPropertyChanged(nameof(NoWidgets));
        OnPropertyChanged(nameof(ShowPickHint));
    }

    [RelayCommand]
    private void DeleteSelected()
    {
        if (SelectedId is not { } id) return;
        Update(d => d with { Theme = "custom", Widgets = d.Items.Where(w => w.Id != id).ToList() });
        SelectedId = null;
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (!_undo.TryPop(out var previous)) return;
        Context.Settings.Update(s => s with { Desktop = s.Desktop with { Widgets = previous, Theme = "custom" } });
        UndoCommand.NotifyCanExecuteChanged();
    }

    private bool CanUndo() => _undo.Count > 0;

    // ---------------------------------------------------------------- selected widget

    private DesktopWidget? Sel => SelectedId is null ? null : D.Items.FirstOrDefault(w => w.Id == SelectedId);

    public bool HasSelection => Sel is not null;
    public bool SelIsText => Sel is { Kind: not DesktopWidget.Divider };
    public bool SelHasText => Sel is { Kind: DesktopWidget.Title or DesktopWidget.Greeting };
    public bool SelIsNote => Sel?.Kind == DesktopWidget.Note;
    public bool SelIsTimer => Sel?.Kind == DesktopWidget.Timer;
    public bool SelIsWeather => Sel?.Kind == DesktopWidget.Weather;
    public bool SelIsCalendar => Sel?.Kind == DesktopWidget.Calendar;
    public bool SelIsCountdown => Sel?.Kind == DesktopWidget.Countdown;
    public bool SelIsWorldClock => Sel?.Kind == DesktopWidget.WorldClock;
    public bool SelIsBattery => Sel?.Kind == DesktopWidget.Battery;
    public bool SelIsCard => Sel is { IsCard: true };
    /// <summary>Plain text widgets get the typography controls (cards keep their own layout).</summary>
    public bool SelIsTypography => SelIsText && !SelIsCard;
    public bool SelIsClock => Sel?.Kind == DesktopWidget.Clock;
    public bool SelIsDate => Sel?.Kind == DesktopWidget.Date;
    public bool SelIsDigital => Sel is { Kind: DesktopWidget.Clock } w && ClockTypeOf(w) == "digital";
    public bool SelIsAnalog => Sel is { IsAnalog: true };
    /// <summary>Widgets drawn as letters get a font (an analog dial has none; its weight sets the line width).</summary>
    public bool SelHasFont => SelIsText && !SelIsAnalog;
    public bool SelHasLetters => SelIsTypography && !SelIsAnalog;
    public string SelWeightLabel => SelIsAnalog ? "Line weight" : "Weight";
    /// <summary>Analog: hour marks round the dial.</summary>
    public bool SelHourMarks
    {
        get => Sel?.Format is "analog-m" or "analog-ms";
        set { if (Sel is { IsAnalog: true }) Edit(x => x with { Format = AnalogFormat(value, SelSecondsHand) }); }
    }
    /// <summary>Analog: a seconds hand (the clock then redraws every second).</summary>
    public bool SelSecondsHand
    {
        get => Sel?.Format is "analog-s" or "analog-ms";
        set { if (Sel is { IsAnalog: true }) Edit(x => x with { Format = AnalogFormat(SelHourMarks, value) }); }
    }
    private static string AnalogFormat(bool marks, bool seconds) => "analog" + (marks || seconds ? "-" : "") + (marks ? "m" : "") + (seconds ? "s" : "");
    public string SelTitle => Sel?.Kind switch
    {
        DesktopWidget.Clock => "Clock",
        DesktopWidget.Date => "Date",
        DesktopWidget.Greeting => "Greeting",
        DesktopWidget.Title => "Title",
        DesktopWidget.Divider => "Divider line",
        DesktopWidget.Note => "To-do list",
        DesktopWidget.Timer => "Focus timer",
        DesktopWidget.Weather => "Weather",
        DesktopWidget.Music => "Now playing",
        DesktopWidget.Calendar => "Calendar",
        DesktopWidget.Countdown => "Countdown",
        DesktopWidget.WorldClock => "World clock",
        DesktopWidget.Battery => "Battery",
        _ => "Nothing selected",
    };
    public string SelTextLabel => Sel?.Kind == DesktopWidget.Greeting ? "Your name (optional)" : "Text";

    public string SelText { get => Sel?.Text ?? ""; set => Edit(w => w with { Text = string.IsNullOrWhiteSpace(value) ? null : value }); }
    public FontChoice? SelFont { get => Fonts.FirstOrDefault(f => f.Id == Sel?.Font); set { if (value is not null) Edit(w => w with { Font = value.Id }); } }
    public double SelWeight { get => Sel?.Weight ?? 300; set => Edit(w => w with { Weight = (int)Math.Round(value / 100) * 100 }); }
    public double SelSize { get => Sel?.Size ?? 6; set => Edit(w => w with { Size = Math.Round(value, 1) }); }
    public double SelOpacity { get => (Sel?.Opacity ?? 0.9) * 100; set => Edit(w => w with { Opacity = value / 100 }); }
    public double SelSpacing { get => (Sel?.Spacing ?? 0) * 100; set => Edit(w => w with { Spacing = Math.Round(value) / 100 }); }
    public bool SelUpper { get => Sel?.Upper ?? false; set => Edit(w => w with { Upper = value }); }
    public bool SelItalic { get => Sel?.Italic ?? false; set => Edit(w => w with { Italic = value }); }
    public Choice? SelAlign { get => Aligns.FirstOrDefault(a => a.Value == Sel?.Align); set { if (value is not null) Edit(w => w with { Align = value.Value }); } }
    public Choice? SelEffect { get => Effects.FirstOrDefault(a => a.Value == Sel?.Effect); set { if (value is not null) Edit(w => w with { Effect = value.Value }); } }
    public Choice? SelClockFormat { get => ClockFormats.FirstOrDefault(a => a.Value == Sel?.Format); set { if (value is not null) Edit(w => w with { Format = value.Value }); } }
    public Choice? SelDateFormat { get => DateFormats.FirstOrDefault(a => a.Value == Sel?.Format); set { if (value is not null) Edit(w => w with { Format = value.Value }); } }
    /// <summary>The note's lines; "[ ] " and "[x] " start a checkbox you can tick on the desktop.</summary>
    public string SelNoteText
    {
        get => Sel?.Text ?? "";
        set => Edit(w => w with { Text = value.Length > DesktopWidget.MaxNote ? value[..DesktopWidget.MaxNote] : value.Replace("\r\n", "\n") });
    }
    public Choice? SelTimerPreset { get => TimerPresets.FirstOrDefault(a => a.Value == Sel?.Format) ?? TimerPresets[0]; set { if (value is not null) Edit(w => w with { Format = value.Value }); } }
    public Choice? SelWeatherUnit { get => WeatherUnits.FirstOrDefault(a => a.Value == Sel?.Format) ?? WeatherUnits[0]; set { if (value is not null) Edit(w => w with { Format = value.Value }); } }

    // ---------------------------------------------------------------- calendar, countdown, world clock (round 15)

    public IReadOnlyList<Choice> WeekStarts { get; } = [new("mon", "Monday"), new("sun", "Sunday")];
    public IReadOnlyList<Choice> WorldFormats { get; } = [new("24", "24-hour"), new("12", "12-hour")];
    /// <summary>Cities for the world clock (label, IANA zone): one per populated zone people ask for most.</summary>
    public static IReadOnlyList<Choice> Cities { get; } =
    [
        new("", "None"),
        new("Pacific/Honolulu", "Honolulu"), new("America/Los_Angeles", "Los Angeles"), new("America/Denver", "Denver"),
        new("America/Chicago", "Chicago"), new("America/New_York", "New York"), new("America/Toronto", "Toronto"),
        new("America/Mexico_City", "Mexico City"), new("America/Sao_Paulo", "São Paulo"), new("America/Argentina/Buenos_Aires", "Buenos Aires"),
        new("Europe/London", "London"), new("Europe/Lisbon", "Lisbon"), new("Europe/Paris", "Paris"), new("Europe/Berlin", "Berlin"),
        new("Europe/Madrid", "Madrid"), new("Europe/Rome", "Rome"), new("Europe/Amsterdam", "Amsterdam"), new("Europe/Stockholm", "Stockholm"),
        new("Europe/Athens", "Athens"), new("Europe/Istanbul", "Istanbul"), new("Europe/Moscow", "Moscow"), new("Africa/Cairo", "Cairo"),
        new("Africa/Lagos", "Lagos"), new("Africa/Johannesburg", "Johannesburg"), new("Asia/Dubai", "Dubai"), new("Asia/Karachi", "Karachi"),
        new("Asia/Kolkata", "Mumbai"), new("Asia/Dhaka", "Dhaka"), new("Asia/Bangkok", "Bangkok"), new("Asia/Singapore", "Singapore"),
        new("Asia/Hong_Kong", "Hong Kong"), new("Asia/Shanghai", "Shanghai"), new("Asia/Manila", "Manila"), new("Asia/Seoul", "Seoul"),
        new("Asia/Tokyo", "Tokyo"), new("Australia/Perth", "Perth"), new("Australia/Sydney", "Sydney"), new("Pacific/Auckland", "Auckland"),
    ];

    private static string WeekStartFor() => System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek == DayOfWeek.Sunday ? "sun" : "mon";

    public Choice? SelWeekStart { get => WeekStarts.FirstOrDefault(a => a.Value == Sel?.Format) ?? WeekStarts[0]; set { if (value is not null) Edit(w => w with { Format = value.Value }); } }
    public Choice? SelWorldFormat { get => WorldFormats.FirstOrDefault(a => a.Value == Sel?.Format) ?? WorldFormats[0]; set { if (value is not null) Edit(w => w with { Format = value.Value }); } }

    /// <summary>The countdown's day; null = the next New Year.</summary>
    public DateTime? SelCountdownDate
    {
        get => DateTime.TryParseExact(Sel?.Format, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;
        set => Edit(w => w with { Format = value is { } d ? d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : "" });
    }

    private string Zone(int i) => (Sel?.Text ?? "").Split(',') is var z && z.Length > i ? z[i] : "";
    private void SetZone(int i, Choice? city)
    {
        if (city is null) return;
        var zones = Enumerable.Range(0, DesktopWidget.MaxZones).Select(Zone).ToArray();
        zones[i] = city.Value;
        Edit(w => w with { Text = string.Join(',', zones.Where(z => z.Length > 0)) });
        OnPropertyChanged(nameof(SelCity1)); OnPropertyChanged(nameof(SelCity2)); OnPropertyChanged(nameof(SelCity3));
    }
    private Choice CityOf(int i) => Cities.FirstOrDefault(c => c.Value == Zone(i) && c.Value.Length > 0) ?? Cities[0];
    public Choice? SelCity1 { get => CityOf(0); set => SetZone(0, value); }
    public Choice? SelCity2 { get => CityOf(1); set => SetZone(1, value); }
    public Choice? SelCity3 { get => CityOf(2); set => SetZone(2, value); }

    // ---------------------------------------------------------------- weather place

    public string PlaceName => D.Place?.Name ?? "No place set";
    public bool HasPlace => D.Place is not null;
    [ObservableProperty] private string _placeQuery = "";
    [ObservableProperty] private string _placeStatus = "";
    public ObservableCollection<WeatherPlace> PlaceResults { get; } = [];

    [RelayCommand]
    private async Task SearchPlaceAsync()
    {
        string q = PlaceQuery.Trim();
        if (q.Length < 2) return;
        _placeCts?.Cancel();
        _placeCts = new CancellationTokenSource();
        var ct = _placeCts.Token;
        PlaceStatus = "Searching…";
        PlaceResults.Clear();
        try
        {
            var found = await _weather.SearchAsync(q, ct);
            if (ct.IsCancellationRequested) return;
            foreach (var p in found) PlaceResults.Add(p);
            PlaceStatus = found.Count == 0 ? "No places found. Try the city's name in English." : "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or Wavelit.Core.Library.LibrarySourceException)
        {
            PlaceStatus = "Couldn't search right now. Check your connection.";
        }
    }

    [RelayCommand]
    private void ChoosePlace(WeatherPlace? place)
    {
        if (place is not { IsValid: true }) return;
        Update(d => d with { Place = place.Rounded() }, undoable: false);
        PlaceResults.Clear();
        PlaceQuery = "";
        PlaceStatus = "";
    }

    public string SelColor { get => Sel?.Color ?? "#FFFFFF"; set { if (value is { Length: 7 } && value.StartsWith('#')) Edit(w => w with { Color = value }); } }
    public MonitorChoice? SelMonitor
    {
        get => WidgetMonitors.FirstOrDefault(m => m.Id == Sel?.MonitorId) ?? WidgetMonitors.FirstOrDefault();
        set
        {
            if (value is null || Sel is null || Sel.MonitorId == value.Id) return;
            Edit(w => w with { MonitorId = value.Id });
            // Follow the widget to the display it moved to.
            EditMonitor = Monitors.FirstOrDefault(m => m.Id == (value.Id ?? PrimaryId)) ?? EditMonitor;
        }
    }

    [RelayCommand]
    private void PickColor(Swatch? swatch)
    {
        if (swatch is not null) SelColor = swatch.Hex;
    }

    partial void OnSelectedIdChanged(string? value) => RaiseSelection();

    partial void OnEditMonitorChanged(MonitorChoice? value)
    {
        if (Sel is { } w && !OnMonitor(w, value)) SelectedId = null;
        RebuildTiles();
        _ = RefreshBackgroundAsync();
        RequestScene();
    }

    private void RaiseSelection()
    {
        foreach (var name in new[]
        {
            nameof(HasSelection), nameof(SelIsText), nameof(SelHasText), nameof(SelIsClock), nameof(SelIsDate), nameof(SelTitle),
            nameof(SelIsDigital), nameof(SelIsAnalog), nameof(SelHasFont), nameof(SelHasLetters), nameof(SelWeightLabel), nameof(SelHourMarks), nameof(SelSecondsHand),
            nameof(SelTextLabel), nameof(SelText), nameof(SelFont), nameof(SelWeight), nameof(SelSize), nameof(SelOpacity),
            nameof(SelSpacing), nameof(SelUpper), nameof(SelItalic), nameof(SelAlign), nameof(SelEffect), nameof(SelClockFormat),
            nameof(SelDateFormat), nameof(SelColor), nameof(SelMonitor), nameof(SelIsNote), nameof(SelIsTimer), nameof(SelIsWeather),
            nameof(SelIsCard), nameof(SelIsTypography), nameof(SelNoteText), nameof(SelTimerPreset), nameof(SelWeatherUnit),
            nameof(SelIsCalendar), nameof(SelIsCountdown), nameof(SelIsWorldClock), nameof(SelIsBattery), nameof(SelWeekStart),
            nameof(SelWorldFormat), nameof(SelCountdownDate), nameof(SelCity1), nameof(SelCity2), nameof(SelCity3),
            nameof(PlaceName), nameof(HasPlace),
        })
            OnPropertyChanged(name);
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        RebuildTiles();
        RebuildPositions();
        RebuildClockTypes();
    }

    // Called by the editor (Web/desk.js) through the view.
    public void OnEditorSelected(string? id) => SelectedId = id;
    public void OnEditorMoved(string id, double x, double y) => EditById(id, w => w with { X = x, Y = y }, coalesce: false);
    public void OnEditorResized(string id, double size) => EditById(id, w => w with { Size = size }, coalesce: true);
    public void OnEditorDelete(string id)
    {
        SelectedId = id;
        DeleteSelected();
    }

    private void Edit(Func<DesktopWidget, DesktopWidget> change)
    {
        if (SelectedId is { } id) EditById(id, change, coalesce: true);
    }

    private void EditById(string id, Func<DesktopWidget, DesktopWidget> change, bool coalesce)
    {
        if (!D.Items.Any(w => w.Id == id)) return;
        PushUndo(force: !coalesce);
        Update(d => d with { Theme = "custom", Widgets = d.Items.Select(w => w.Id == id ? change(w) : w).ToList() }, undoable: false);
    }

    private void Update(Func<DesktopSettings, DesktopSettings> change, bool undoable = true)
    {
        if (undoable) PushUndo(force: true);
        Context.Settings.Update(s => s with { Desktop = change(s.Desktop) });
    }

    // Slider drags arrive as many small edits; one undo step covers a burst.
    private void PushUndo(bool force)
    {
        var now = DateTime.UtcNow;
        if (!force && now - _lastUndoPush < TimeSpan.FromMilliseconds(800)) { _lastUndoPush = now; return; }
        _lastUndoPush = now;
        _undo.Push(D.Items);
        if (_undo.Count > MaxUndo)
        {
            var keep = _undo.Take(MaxUndo).Reverse().ToList();
            _undo.Clear();
            foreach (var k in keep) _undo.Push(k);
        }
        UndoCommand.NotifyCanExecuteChanged();
    }

    // ---------------------------------------------------------------- taskbar

    /// <summary>The Store build can't change Explorer's or TranslucentTB's settings (see <see cref="TaskbarService.IsAvailable"/>).</summary>
    public bool TaskbarAvailable => TaskbarService.IsAvailable;
    public bool TaskbarUnavailable => !TaskbarService.IsAvailable;

    public Choice? TaskbarAlign
    {
        get => TaskbarAligns.FirstOrDefault(a => a.Value == T.Align);
        set { if (value is not null) Context.Settings.Update(s => s with { Desktop = s.Desktop with { Taskbar = T with { Align = value.Value } } }); }
    }

    public bool TaskbarAutoHide
    {
        get => T.AutoHide;
        set => Context.Settings.Update(s => s with { Desktop = s.Desktop with { Taskbar = T with { AutoHide = value } } });
    }

    public bool TaskbarKeep
    {
        get => T.KeepAfterQuit;
        set => Context.Settings.Update(s => s with { Desktop = s.Desktop with { Taskbar = T with { KeepAfterQuit = value } } });
    }

    // ---- TranslucentTB (plan §23.1): clear / glass taskbar without injecting anything ourselves

    public IReadOnlyList<TaskbarLook> Looks => TranslucentTb.Looks;
    public bool TtbInstalled { get; private set; }
    public bool TtbNotInstalled => !TtbInstalled;
    public bool TtbRunning { get; private set; }
    public bool TtbStopped => TtbInstalled && !TtbRunning;
    public bool TtbHasBackup { get; private set; }
    public string? CurrentLook { get; private set; }

    public bool SolidWhenMaximized
    {
        get => T.SolidWhenMaximized;
        set
        {
            Context.Settings.Update(s => s with { Desktop = s.Desktop with { Taskbar = T with { SolidWhenMaximized = value } } });
            if (CurrentLook is { } id && TranslucentTb.Looks.FirstOrDefault(l => l.Id == id) is { } look) ApplyLook(look);
        }
    }

    private void RefreshTranslucentTb()
    {
        if (!TaskbarAvailable) return;
        var ttb = _taskbar.TranslucentTb;
        TtbInstalled = ttb.IsInstalled;
        TtbRunning = TtbInstalled && TaskbarService.TranslucentTbRunning;
        TtbHasBackup = ttb.HasBackup;
        CurrentLook = TtbInstalled ? ttb.CurrentLook() : null;
        foreach (var name in new[] { nameof(TtbInstalled), nameof(TtbNotInstalled), nameof(TtbRunning), nameof(TtbStopped), nameof(TtbHasBackup), nameof(CurrentLook) })
            OnPropertyChanged(name);
    }

    [RelayCommand]
    private void GetTranslucentTb()
    {
        Open(TranslucentTb.StoreUri, TranslucentTb.StoreWebUrl);
        Context.Notify("Get TranslucentTB", "Install it from the Store (free). This page notices as soon as it's installed.", NoticeLevel.Info);
    }

    [RelayCommand]
    private void StartTranslucentTb()
    {
        if (!_taskbar.StartTranslucentTb())
            Context.Notify("Couldn't start TranslucentTB", "Open it from the Start menu once; it then starts with Windows.", NoticeLevel.Warning);
        _ttbTimer.Start();
    }

    [RelayCommand]
    private void ApplyLook(TaskbarLook? look)
    {
        if (look is null) return;
        try
        {
            _taskbar.TranslucentTb.Apply(look, T.SolidWhenMaximized);
            if (!TaskbarService.TranslucentTbRunning) _taskbar.StartTranslucentTb();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Serilog.Log.Warning(ex, "TranslucentTB settings couldn't be written");
            Context.Notify("Couldn't change TranslucentTB", "Its settings file is in use or read-only. Try again in a moment.", NoticeLevel.Warning);
        }
        RefreshTranslucentTb();
    }

    [RelayCommand]
    private void RestoreTranslucentTb()
    {
        try
        {
            _taskbar.TranslucentTb.Restore();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Serilog.Log.Warning(ex, "TranslucentTB settings couldn't be restored");
        }
        RefreshTranslucentTb();
    }

    private static void Open(string uri, string fallback)
    {
        foreach (string target in new[] { uri, fallback })
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
                return;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Serilog.Log.Debug(ex, "Couldn't open {Target}", target);
            }
        }
    }

    public string? TaskbarProblem => _taskbar.Problem;
    public bool HasTaskbarProblem => _taskbar.Problem is not null;

    private void OnTaskbarStatus(object? sender, EventArgs e) => _dispatcher.BeginInvoke(() =>
    {
        OnPropertyChanged(nameof(TaskbarProblem));
        OnPropertyChanged(nameof(HasTaskbarProblem));
    });

    // ---------------------------------------------------------------- scene

    private string? PrimaryId => Context.Snapshot.Monitors.FirstOrDefault(m => m.IsPrimary)?.Id;

    private bool OnMonitor(DesktopWidget w, MonitorChoice? monitor)
    {
        var m = Context.Snapshot.Monitors.FirstOrDefault(x => x.Id == monitor?.Id);
        return m is not null && D.On(m, Context.Snapshot.Monitors.Select(x => x.Id).ToList()).Contains(w);
    }

    private void RebuildMonitors()
    {
        var monitors = Context.Snapshot.Monitors;
        string? keep = EditMonitor?.Id;
        Monitors.Clear();
        WidgetMonitors.Clear();
        WidgetMonitors.Add(new MonitorChoice(null, "Main display"));
        foreach (var m in monitors)
        {
            string label = $"{m.DisplayName} · {m.Resolution}";
            Monitors.Add(new MonitorChoice(m.Id, label));
            WidgetMonitors.Add(new MonitorChoice(m.Id, label));
        }
        EditMonitor = Monitors.FirstOrDefault(m => m.Id == keep) ?? Monitors.FirstOrDefault(m => m.Id == PrimaryId) ?? Monitors.FirstOrDefault();
    }

    private void RequestScene()
    {
        if (!_active || _disposed) return;
        _sceneTimer.Stop();
        _sceneTimer.Start();
    }

    private void PushScene()
    {
        _sceneTimer.Stop();
        var monitor = Context.Snapshot.Monitors.FirstOrDefault(m => m.Id == EditMonitor?.Id);
        if (monitor is null || _disposed) return;
        var ids = Context.Snapshot.Monitors.Select(m => m.Id).ToList();
        var widgets = D.On(monitor, ids).Select(w => new
        {
            id = w.Id, kind = w.Kind, x = w.X, y = w.Y, align = w.Align, font = w.Font, weight = w.Weight, size = w.Size,
            color = w.Color, opacity = w.Opacity, spacing = w.Spacing, upper = w.Upper, italic = w.Italic,
            effect = w.Effect, format = w.Format, text = w.Text,
        }).ToList();
        _backgrounds.TryGetValue(monitor.Id, out var background);
        SceneChanged?.Invoke(this, new
        {
            type = "scene",
            monitor = new { width = monitor.Bounds.Width, height = monitor.Bounds.Height },
            widgets,
            selected = SelectedId,
            background,
            reserved = new { bottom = Math.Max(0, monitor.Bounds.Bottom - monitor.WorkArea.Bottom) },
            taskbar = new { autoHide = T.AutoHide, align = T.Align },
        });
    }

    /// <summary>A frame of what the monitor shows now, or its wallpaper's thumbnail when it's covered.</summary>
    private async Task RefreshBackgroundAsync()
    {
        if (!_active || EditMonitor?.Id is not { } id) return;
        string? url = null;
        try
        {
            // Without the widgets: the editor draws them itself, so a captured copy would linger behind every change.
            BitmapSource? image = await Context.Wallpapers.CaptureMonitorAsync(id, withoutWidgets: true);
            if (image is null)
            {
                string? itemId = Context.Snapshot.Hosts.FirstOrDefault(h => h.MonitorIds.Contains(id))?.ItemId;
                if (Context.Library.Find(itemId) is { } item)
                    image = await Context.Thumbnails.LoadAsync(item, CancellationToken.None) as BitmapSource;
            }
            if (image is not null) url = ToDataUrl(image);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException)
        {
            Serilog.Log.Debug(ex, "Desktop editor: background capture failed");
        }
        if (_disposed) return;
        _backgrounds[id] = url;
        RequestScene();
    }

    private static string ToDataUrl(BitmapSource image)
    {
        // Keep the message small: the editor shows it at a few hundred pixels.
        double scale = Math.Min(1, 1600.0 / Math.Max(1, image.PixelWidth));
        BitmapSource src = scale < 1 ? new TransformedBitmap(image, new ScaleTransform(scale, scale)) : image;
        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
    }

    private void OnSettingsChanged(object? sender, AppSettings e) => _dispatcher.BeginInvoke(() =>
    {
        if (_disposed) return;
        OnPropertyChanged(nameof(WidgetsOn));
        OnPropertyChanged(nameof(FollowCursor));
        OnPropertyChanged(nameof(PulseWithMusic));
        OnPropertyChanged(nameof(CurrentTheme));
        OnPropertyChanged(nameof(TaskbarAlign));
        OnPropertyChanged(nameof(TaskbarAutoHide));
        OnPropertyChanged(nameof(TaskbarKeep));
        if (SelectedId is not null && Sel is null) SelectedId = null;
        else RaiseSelection();
        RequestScene();
    });

    private void OnContextChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DashboardContext.Snapshot) || _disposed) return;
        bool monitorsChanged = !Context.Snapshot.Monitors.Select(m => m.Id).SequenceEqual(Monitors.Select(m => m.Id));
        if (monitorsChanged) RebuildMonitors();
        RequestScene();
    }

    // ---------------------------------------------------------------- theme cards

    private static string WpfFont(string id) => id switch
    {
        "segoe" => "Segoe UI Variable Display, Segoe UI",
        "bahnschrift" => "Bahnschrift",
        "sitka" => "Sitka Text, Georgia",
        "georgia" => "Georgia",
        "constantia" => "Constantia",
        "gabriola" => "Gabriola",
        "ink" => "Ink Free",
        "mono" => "Consolas",
        _ => "Segoe UI",
    };

    private static ThemeCard MakeThemeCard(string id, string name, string blurb)
    {
        var clock = WidgetThemes.Build(id).First(w => w.Kind == DesktopWidget.Clock);
        const string sample = "21:47";   // a style changes the look only, never the clock's type or format
        var ink = (SolidColorBrush)new BrushConverter().ConvertFromString(clock.Color)!;
        ink.Freeze();
        return new ThemeCard(id, name, blurb, new FontFamily(WpfFont(clock.Font)), FontWeight.FromOpenTypeWeight(clock.Weight), sample, ink, clock.Effect == "glow");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sceneTimer.Stop();
        _placeCts?.Cancel();
        _ttbTimer.Stop();
        Context.Settings.Changed -= OnSettingsChanged;
        Context.PropertyChanged -= OnContextChanged;
        _taskbar.StatusChanged -= OnTaskbarStatus;
    }
}

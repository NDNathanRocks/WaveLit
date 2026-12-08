using System.Text.Json;
using Microsoft.Extensions.Logging;
using Wavelit.App.Wallpaper;
using Wavelit.Core.Desktop;
using Wavelit.Core.Storage;

namespace Wavelit.App.Services;

/// <summary>
/// Feeds the card widgets (round 11): the focus timer's state, the weather for the chosen city and what's playing,
/// sent to every wallpaper window as one <c>widgetData</c> message. Handles the widgets' buttons (desktop clicks),
/// validating every action against the widgets that exist. Each source runs only while a widget shows it.
/// </summary>
public sealed class WidgetLiveService : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SettingsStore _settings;
    private readonly WallpaperService _wallpapers;
    private readonly WeatherClient _weather;
    private readonly MediaSessionWatcher _media;
    private readonly ILogger<WidgetLiveService> _logger;
    private readonly System.Threading.Timer _tick;
    private readonly Lock _gate = new();
    private WeatherNow? _now;
    private WeatherPlace? _fetchedFor;
    private DateTimeOffset _fetchedAt;
    private bool _fetching;
    private object? _music;
    private bool _mediaOn;
    private string? _lastSent;

    /// <summary>Raised when a focus phase ends (title, message), for a tray notification.</summary>
    public event EventHandler<(string Title, string Message)>? PhaseEnded;

    public WidgetLiveService(SettingsStore settings, WallpaperService wallpapers, WeatherClient weather, MediaSessionWatcher media,
        ILogger<WidgetLiveService> logger)
    {
        _settings = settings;
        _wallpapers = wallpapers;
        _weather = weather;
        _media = media;
        _logger = logger;
        _wallpapers.WidgetAction += OnWidgetAction;
        _settings.Changed += (_, _) => Refresh();
        _media.Changed += (_, np) =>
        {
            lock (_gate) _music = np is null ? null : new { title = np.Title, artist = np.Artist, playing = np.Playing, art = np.Art };
            Send();
        };
        // One slow tick: advances the focus timer at phase ends and refreshes the weather when due.
        _tick = new System.Threading.Timer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        Refresh();
    }

    private DesktopSettings D => _settings.Current.Desktop;

    /// <summary>Re-reads the settings: starts or stops the media watcher, fetches weather if needed, resends the data.</summary>
    public void Refresh()
    {
        var d = D;
        bool wantMedia = d.ShowsMusic;
        if (wantMedia != _mediaOn)
        {
            _mediaOn = wantMedia;
            if (wantMedia) _ = _media.StartAsync();
            else { _media.Stop(); lock (_gate) _music = null; }
        }
        MaybeFetchWeather();
        Send();
    }

    private void Tick()
    {
        try
        {
            var d = D;
            if (d.ShowsTimer && d.Focus is { Running: true } f)
            {
                var preset = FocusTimer.PresetOf(TimerPreset(d));
                var (next, ended) = FocusTimer.Advance(f, DateTimeOffset.Now, preset);
                if (ended)
                {
                    _settings.Update(s => s with { Desktop = s.Desktop with { Focus = next } });
                    string message = next.Phase == FocusTimer.Focus ? "Break's over. Time to focus." : next.Phase == FocusTimer.LongBreak
                        ? "Great work: take a long break." : "Nice session. Take a short break.";
                    PhaseEnded?.Invoke(this, ("Focus timer", message));
                }
            }
            MaybeFetchWeather();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Widget tick failed");
        }
    }

    private static string TimerPreset(DesktopSettings d) => d.Items.FirstOrDefault(w => w.Kind == DesktopWidget.Timer)?.Format ?? "classic";

    private void MaybeFetchWeather()
    {
        var d = D;
        if (!d.ShowsWeather || d.Place is not { } place) return;
        lock (_gate)
        {
            if (_fetching) return;
            bool samePlace = _fetchedFor == place;
            if (samePlace && DateTimeOffset.UtcNow - _fetchedAt < WeatherClient.RefreshEvery) return;
            _fetching = true;
            if (!samePlace) _now = null;
        }
        _ = Task.Run(async () =>
        {
            WeatherNow? result = null;
            try { result = await _weather.ForecastAsync(place, CancellationToken.None); }
            finally
            {
                lock (_gate)
                {
                    _fetching = false;
                    _fetchedFor = place;
                    // A failure retries in 5 minutes, not 30, and keeps the last good reading meanwhile.
                    _fetchedAt = result is null ? DateTimeOffset.UtcNow - WeatherClient.RefreshEvery + TimeSpan.FromMinutes(5) : DateTimeOffset.UtcNow;
                    if (result is not null) _now = result;
                }
            }
            Send();
        });
    }

    private void Send()
    {
        var d = D;
        object? focus = null;
        if (d.Focus is { } f)
        {
            var preset = FocusTimer.PresetOf(TimerPreset(d));
            var now = DateTimeOffset.Now;
            focus = new
            {
                phase = f.Phase,
                running = f.Running,
                endsAt = f.Running && f.EndsAt is { } end ? end.ToUnixTimeMilliseconds() : (long?)null,
                remaining = FocusTimer.SecondsLeft(f, now, preset),
                length = FocusTimer.LengthSeconds(f.Phase, preset),
                today = f.TodayDate == now.ToString("yyyy-MM-dd") ? f.Today : 0,
            };
        }
        object? weather;
        object? music;
        lock (_gate)
        {
            weather = _now is { } w && d.Place is { } p && _fetchedFor == p
                ? new { temp = w.Temperature, symbol = w.Symbol, hi = w.High, lo = w.Low, place = ShortName(p.Name) }
                : null;
            music = _music;
        }
        string json = JsonSerializer.Serialize(new { focus, weather, music }, Json);
        lock (_gate)
        {
            if (json == _lastSent) return;
            _lastSent = json;
        }
        _wallpapers.SetWidgetData(json);
    }

    private static string ShortName(string name) => name.Split(',')[0].Trim();

    private void OnWidgetAction(object? sender, WidgetAction a)
    {
        var d = D;
        var widget = d.WidgetsOn ? d.Items.FirstOrDefault(w => w.Id == a.WidgetId) : null;
        if (widget is null) return;   // stale or forged: ignore
        switch (widget.Kind, a.Action)
        {
            case (DesktopWidget.Note, "check") when a.Line is int line && line is >= 0 and < Checklist.MaxLines:
                _settings.Update(s => s with
                {
                    Desktop = s.Desktop with
                    {
                        Widgets = s.Desktop.Items.Select(w => w.Id == widget.Id ? w with { Text = Checklist.Toggle(w.Text ?? "", line) } : w).ToList(),
                    },
                });
                break;
            case (DesktopWidget.Timer, "toggle" or "skip" or "reset"):
                var preset = FocusTimer.PresetOf(widget.Format);
                var now = DateTimeOffset.Now;
                _settings.Update(s => s with
                {
                    Desktop = s.Desktop with
                    {
                        Focus = a.Action switch
                        {
                            "toggle" => FocusTimer.Toggle(FocusTimer.Normalize(s.Desktop.Focus), now, preset),
                            "skip" => FocusTimer.Skip(FocusTimer.Normalize(s.Desktop.Focus), now, preset),
                            _ => FocusTimer.Reset(FocusTimer.Normalize(s.Desktop.Focus)),
                        },
                    },
                });
                break;
            case (DesktopWidget.Music, "playpause" or "next" or "prev"):
                _ = _media.CommandAsync(a.Action);
                break;
        }
    }

    public void Dispose()
    {
        _wallpapers.WidgetAction -= OnWidgetAction;
        _tick.Dispose();
        _media.Dispose();
    }
}

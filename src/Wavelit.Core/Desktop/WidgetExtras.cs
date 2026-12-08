using System.Text.Json.Serialization;

namespace Wavelit.Core.Desktop;

/// <summary>
/// The focus timer (pomodoro) shared by every timer widget. It lives in settings so it survives wallpaper changes and
/// restarts; pages only count down to <see cref="EndsAt"/>. All transitions are pure functions of the state and the
/// time, so they're easy to test and every window agrees.
/// </summary>
/// <param name="Phase">"focus", "break" or "long" (the long break after every <see cref="FocusTimer.RoundsPerLongBreak"/> focus sessions).</param>
/// <param name="Running">Counting down to <paramref name="EndsAt"/>; otherwise paused with <paramref name="RemainingSeconds"/> left.</param>
/// <param name="Round">Focus sessions completed since the last long break.</param>
/// <param name="Today">Focus sessions completed on <paramref name="TodayDate"/> (shown under the timer).</param>
public sealed record FocusState(
    string Phase = FocusTimer.Focus,
    bool Running = false,
    DateTimeOffset? EndsAt = null,
    int RemainingSeconds = 0,
    int Round = 0,
    int Today = 0,
    string? TodayDate = null);

/// <summary>Focus timer lengths (minutes). Presets keep the editor simple; the numbers are standard pomodoro practice.</summary>
public sealed record FocusPreset(string Id, string Name, int FocusMinutes, int BreakMinutes, int LongBreakMinutes);

public static class FocusTimer
{
    public const string Focus = "focus", Break = "break", LongBreak = "long";
    public const int RoundsPerLongBreak = 4;

    public static readonly IReadOnlyList<FocusPreset> Presets =
    [
        new("classic", "Classic 25 / 5", 25, 5, 15),
        new("short", "Quick 15 / 3", 15, 3, 10),
        new("deep", "Deep work 50 / 10", 50, 10, 20),
    ];

    public static FocusPreset PresetOf(string? id) => Presets.FirstOrDefault(p => p.Id == id) ?? Presets[0];

    public static int LengthSeconds(string phase, FocusPreset p) => 60 * (phase switch
    {
        Break => p.BreakMinutes,
        LongBreak => p.LongBreakMinutes,
        _ => p.FocusMinutes,
    });

    /// <summary>Seconds left at <paramref name="now"/> (a fresh, never-started phase shows its full length).</summary>
    public static int SecondsLeft(FocusState s, DateTimeOffset now, FocusPreset p)
    {
        if (s.Running && s.EndsAt is { } end) return Math.Max(0, (int)Math.Ceiling((end - now).TotalSeconds));
        return s.RemainingSeconds > 0 ? s.RemainingSeconds : LengthSeconds(s.Phase, p);
    }

    /// <summary>Start or pause.</summary>
    public static FocusState Toggle(FocusState s, DateTimeOffset now, FocusPreset p)
    {
        if (s.Running) return s with { Running = false, RemainingSeconds = SecondsLeft(s, now, p), EndsAt = null };
        return s with { Running = true, EndsAt = now.AddSeconds(SecondsLeft(s, now, p)), RemainingSeconds = 0 };
    }

    /// <summary>Back to the start of a focus session, paused.</summary>
    public static FocusState Reset(FocusState s) => s with { Phase = Focus, Running = false, EndsAt = null, RemainingSeconds = 0 };

    /// <summary>End the current phase now and go to the next one (it starts running if this one was).</summary>
    public static FocusState Skip(FocusState s, DateTimeOffset now, FocusPreset p) => Next(s, now, p, s.Running, completed: false);

    /// <summary>
    /// Moves a running timer past every phase that has ended by <paramref name="now"/>. Returns the new state and
    /// whether a phase ended (the caller notifies the user).
    /// </summary>
    public static (FocusState State, bool Ended) Advance(FocusState s, DateTimeOffset now, FocusPreset p)
    {
        bool ended = false;
        // A PC that slept for hours shouldn't replay every session: at most one transition per call, then the next
        // phase starts from now.
        if (s.Running && s.EndsAt is { } end && now >= end)
        {
            s = Next(s, now, p, running: true, completed: true);
            ended = true;
        }
        return (CountToday(s, now), ended);
    }

    private static FocusState Next(FocusState s, DateTimeOffset now, FocusPreset p, bool running, bool completed)
    {
        s = CountToday(s, now);
        string next;
        int round = s.Round, today = s.Today;
        if (s.Phase == Focus)
        {
            if (completed) { round++; today++; }
            next = round >= RoundsPerLongBreak ? LongBreak : Break;
            if (next == LongBreak) round = 0;
        }
        else
        {
            next = Focus;
        }
        int length = LengthSeconds(next, p);
        return s with
        {
            Phase = next,
            Round = round,
            Today = today,
            Running = running,
            EndsAt = running ? now.AddSeconds(length) : null,
            RemainingSeconds = running ? 0 : length,
        };
    }

    private static FocusState CountToday(FocusState s, DateTimeOffset now)
    {
        string date = now.ToLocalTime().ToString("yyyy-MM-dd");
        return s.TodayDate == date ? s : s with { TodayDate = date, Today = 0 };
    }

    public static FocusState Normalize(FocusState? s)
    {
        s ??= new FocusState();
        string phase = s.Phase is Focus or Break or LongBreak ? s.Phase : Focus;
        return s with
        {
            Phase = phase,
            RemainingSeconds = Math.Clamp(s.RemainingSeconds, 0, 6 * 3600),
            Round = Math.Clamp(s.Round, 0, RoundsPerLongBreak),
            Today = Math.Clamp(s.Today, 0, 999),
            EndsAt = s.Running ? s.EndsAt : null,
            Running = s.Running && s.EndsAt is not null,
        };
    }
}

/// <summary>The place weather widgets show (chosen by the user from a city search; nothing is detected automatically).</summary>
public sealed record WeatherPlace(string Name, double Latitude, double Longitude)
{
    [JsonIgnore] public bool IsValid => !string.IsNullOrWhiteSpace(Name) && Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180;

    /// <summary>Rounded to about 1 km: enough for a forecast, and the provider asks for at most 4 decimals.</summary>
    public WeatherPlace Rounded() => this with { Latitude = Math.Round(Latitude, 2), Longitude = Math.Round(Longitude, 2), Name = Name.Length > 60 ? Name[..60] : Name };
}

/// <summary>Notes and checklists: lines starting with "[ ]" or "[x]" are checkboxes the user can tick on the desktop.</summary>
public static class Checklist
{
    public const int MaxLines = 14;

    public static bool IsBox(string line, out bool done)
    {
        var t = line.TrimStart();
        done = t.StartsWith("[x]", StringComparison.OrdinalIgnoreCase);
        return done || t.StartsWith("[ ]", StringComparison.Ordinal);
    }

    /// <summary>The note with line <paramref name="index"/> ticked or unticked (unchanged if that line isn't a box).</summary>
    public static string Toggle(string text, int index)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (index < 0 || index >= lines.Length || !IsBox(lines[index], out bool done)) return text;
        int at = lines[index].IndexOf('[');
        lines[index] = lines[index][..at] + (done ? "[ ]" : "[x]") + lines[index][(at + 3)..];
        return string.Join("\n", lines);
    }
}

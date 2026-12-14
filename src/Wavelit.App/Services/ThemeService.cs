using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Serilog;
using Wavelit.Core.Storage;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Wavelit.App.Services;

/// <summary>
/// Light or dark dashboard (plan §29.5). Swaps our token dictionary (Dashboard/Themes/*.xaml) and WPF-UI's theme together,
/// at once, without a restart. "Match Windows" follows the app mode in Windows settings as it changes.
/// The wallpaper windows are never themed.
/// </summary>
public sealed class ThemeService : IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private readonly SettingsStore _settings;
    private readonly Dispatcher _ui;
    private AppTheme _choice;
    private ApplicationTheme? _applied;

    public ThemeService(SettingsStore settings, Dispatcher ui)
    {
        _settings = settings;
        _ui = ui;
        _choice = settings.Current.Theme;
        settings.Changed += OnSettingsChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    /// <summary>Light or dark for a choice; System reads Windows' "app mode" (dark when it can't be read).</summary>
    public static ApplicationTheme Resolve(AppTheme choice) => choice switch
    {
        AppTheme.Light => ApplicationTheme.Light,
        AppTheme.System => WindowsUsesLightApps() ? ApplicationTheme.Light : ApplicationTheme.Dark,
        _ => ApplicationTheme.Dark,
    };

    /// <summary>Applies the current choice. Call on the UI thread.</summary>
    public void Apply()
    {
        var theme = Resolve(_choice);
        if (_applied == theme) return;
        try
        {
            string name = theme == ApplicationTheme.Light ? "Light" : "Dark";
            var tokens = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Dashboard/Themes/{name}.xaml", UriKind.Absolute) };
            ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, updateAccent: false);
            ApplyBrandAccent(tokens);
            var dictionaries = Application.Current.Resources.MergedDictionaries;
            int index = -1;
            for (int i = 0; i < dictionaries.Count; i++)
                if (dictionaries[i].Source?.OriginalString.Contains("Dashboard/Themes/", StringComparison.OrdinalIgnoreCase) == true) { index = i; break; }
            // Our tokens must stay after WPF-UI's dictionaries so they win; replace in place, or add before Styles.xaml.
            if (index >= 0) dictionaries[index] = tokens;
            else dictionaries.Insert(Math.Max(0, dictionaries.Count - 1), tokens);
            _applied = theme;
            Log.Information("Theme: {Theme} ({Choice})", theme, _choice);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Theme: couldn't apply {Theme}", theme);
        }
    }

    /// <summary>
    /// The brand violet replaces the Windows accent in WPF-UI's resources (round 15). WPF-UI fills accent controls with
    /// the "secondary" accent in dark mode and the "primary" one in light mode, and picks black text for bright fills,
    /// so both fills get our colour and the text on them is set to white afterwards.
    /// </summary>
    private static void ApplyBrandAccent(ResourceDictionary tokens)
    {
        Color C(string key) => tokens[key] is Color c ? c : throw new InvalidOperationException($"Theme token {key} is missing");
        Color accent = C("WlAccent"), fill = C("WlAccentFill"), hover = C("WlAccentFillHover"), pressed = C("WlAccentFillPressed");
        ApplicationAccentColorManager.Apply(accent, fill, fill, pressed);
        var r = Application.Current.Resources;
        var onAccent = Colors.White;
        r["TextOnAccentFillColorPrimary"] = onAccent;
        r["TextOnAccentFillColorSecondary"] = Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF);
        r["TextOnAccentFillColorSelectedText"] = onAccent;
        r["TextOnAccentFillColorPrimaryBrush"] = Frozen(onAccent);
        r["TextOnAccentFillColorSecondaryBrush"] = Frozen(Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF));
        // WPF-UI's theme builds these from the text colour with StaticResource, so they keep its black unless replaced.
        foreach (var key in new[] { "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed",
                     "CheckBoxCheckGlyphForeground", "RadioButtonCheckGlyphFill", "ToggleSwitchKnobFillOn",
                     "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed" })
            r[key] = Frozen(onAccent);
        r["AccentFillColorSecondaryBrush"] = Frozen(hover);
        r["AccentFillColorTertiaryBrush"] = Frozen(pressed);
        var text = C("WlAccentTextColor");
        r["AccentTextFillColorPrimaryBrush"] = Frozen(text);
        r["AccentTextFillColorSecondaryBrush"] = Frozen(text);
        r["AccentTextFillColorTertiaryBrush"] = Frozen(text);
        r["SystemFillColorAttentionBrush"] = Frozen(text);
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private void OnSettingsChanged(object? sender, AppSettings s)
    {
        if (s.Theme == _choice) return;
        _choice = s.Theme;
        _ui.BeginInvoke(Apply);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (_choice == AppTheme.System && e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            _ui.BeginInvoke(Apply);
    }

    private static bool WindowsUsesLightApps()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int v && v != 0;
        }
        catch (Exception) { return false; }
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}

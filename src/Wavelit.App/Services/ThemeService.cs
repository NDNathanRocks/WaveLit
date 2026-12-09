using System.Windows;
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
            ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, updateAccent: true);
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

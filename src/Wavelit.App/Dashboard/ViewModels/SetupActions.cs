using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wavelit.App.Services;
using Wavelit.Core.Library;
using Wavelit.Core.Sharing;
using Wavelit.Core.Storage;

namespace Wavelit.App.Dashboard.ViewModels;

/// <summary>
/// Sharing setups from the dashboard (round 11): save the current setup as a .wavelit file, open one (file picker,
/// drag and drop, double-click), apply one from the community, and undo the last one applied. Shared by Home and
/// Community so both behave the same.
/// </summary>
public sealed partial class SetupActions(DashboardContext context, SetupSharing sharing) : ObservableObject
{
    private AppSettings? _before;
    private string? _beforeName;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _busyText;

    public bool CanUndo => _before is not null;
    public string UndoLabel => _beforeName is null ? "Undo" : $"Undo “{_beforeName}”";

    [RelayCommand]
    private Task ExportAsync() => SaveAsync();

    /// <summary>Asks where to save the current setup and saves it; false when the user cancelled or it failed.</summary>
    public async Task<bool> SaveAsync()
    {
        string name = sharing.CurrentWallpaper()?.Title is { Length: > 0 } t ? $"My {t} setup" : "My setup";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Share your setup",
            FileName = Safe(name) + SetupFile.Extension,
            Filter = "Wavelit setup (*.wavelit)|*.wavelit",
            DefaultExt = SetupFile.Extension,
            AddExtension = true,
        };
        if (dialog.ShowDialog() != true) return false;
        try
        {
            IsBusy = true;
            BusyText = "Saving your setup…";
            string title = Path.GetFileNameWithoutExtension(dialog.FileName);
            var result = await sharing.ExportAsync(dialog.FileName, title, null, null);
            context.Notify("Setup saved", (result.Note is { } note ? note + " " : "")
                + "Send the file to a friend, or share it in Community so everyone can use it.", result.Note is null ? NoticeLevel.Success : NoticeLevel.Info);
            Reveal(result.Path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SetupException)
        {
            context.Notify("Couldn't save the setup", ex is SetupException ? ex.Message : "Wavelit couldn't write that file. Try another folder.", NoticeLevel.Error);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Open a setup",
            Filter = "Wavelit setup (*.wavelit)|*.wavelit",
        };
        if (dialog.ShowDialog() != true) return;
        await OpenFileAsync(dialog.FileName);
    }

    /// <summary>Opens a .wavelit file (picker, drag and drop, or double-click in Explorer), asks, then applies it.</summary>
    public async Task OpenFileAsync(string path)
    {
        SetupFile.Contents contents;
        try
        {
            contents = sharing.Read(path);
        }
        catch (SetupException ex)
        {
            context.Notify("Couldn't open the setup", ex.Message, NoticeLevel.Error);
            return;
        }
        if (!await ConfirmAsync(contents.Setup)) return;
        await ApplyAsync(contents);
    }

    /// <summary>Applies a validated setup, remembering what it replaces so it can be undone.</summary>
    public async Task ApplyAsync(SetupFile.Contents contents)
    {
        if (IsBusy) return;
        var before = context.Settings.Current;
        try
        {
            IsBusy = true;
            BusyText = $"Setting up “{contents.Setup.Name}”…";
            await sharing.ApplyAsync(contents, null, CancellationToken.None);
            _before = before;
            _beforeName = contents.Setup.Name;
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(UndoLabel));
            context.Notify("Setup applied", $"“{contents.Setup.Name}” is on your desktop. Make it yours on the Overlays and Desktop pages.", NoticeLevel.Success);
        }
        catch (Exception ex) when (ex is SetupException or LibrarySourceException or HttpRequestException or IOException or TaskCanceledException or InvalidOperationException)
        {
            context.Notify("Couldn't apply the setup", ex is SetupException or LibrarySourceException ? ex.Message
                : "Its wallpaper couldn't be downloaded. Check your connection and try again.", NoticeLevel.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Undo()
    {
        if (_before is not { } b) return;
        context.Settings.Update(s => s with
        {
            Displays = b.Displays,
            Interactive = b.Interactive,
            OverlayLayers = b.OverlayLayers,
            OverlayFor = b.OverlayFor,
            Desktop = s.Desktop with { WidgetsOn = b.Desktop.WidgetsOn, Widgets = b.Desktop.Widgets, Theme = b.Desktop.Theme,
                FollowCursor = b.Desktop.FollowCursor, PulseWithMusic = b.Desktop.PulseWithMusic },
        });
        context.Notify("Setup undone", "Your previous wallpaper, overlays and widgets are back.", NoticeLevel.Info);
        _before = null;
        _beforeName = null;
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(UndoLabel));
    }

    /// <summary>A plain dialog: name, author and description of the setup, before anything changes.</summary>
    private static async Task<bool> ConfirmAsync(WavelitSetup setup)
    {
        var parts = new List<string>();
        if (setup.Wallpaper is { } w) parts.Add("Wallpaper: " + w.Title);
        if (setup.Overlays is { Count: > 0 } o) parts.Add("Overlays: " + string.Join(", ", o.Select(x => Pretty(x.Style))));
        if (setup.Widgets is { On: true, Items.Count: > 0 } wg) parts.Add($"Widgets: {wg.Items.Count}");
        string body = (setup.Description is { } d ? d + "\n\n" : "") + string.Join("\n", parts)
            + "\n\nYour current setup is replaced (you can undo it on the Home page).";
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = setup.Name + (setup.Author is { } a ? $" by {a}" : ""),
            Content = body,
            PrimaryButtonText = "Use this setup",
            CloseButtonText = "Cancel",
        };
        return await box.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }

    private static string Pretty(string style) => InteractiveSettings.IsCustom(style) ? "a Studio overlay" : char.ToUpperInvariant(style[0]) + style[1..];

    private static string Safe(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, ' ');
        return name.Trim();
    }

    private static void Reveal(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}

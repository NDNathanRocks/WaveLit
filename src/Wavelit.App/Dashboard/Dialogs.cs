using System.Windows;
using System.Windows.Controls;

namespace Wavelit.App.Dashboard;

/// <summary>Small Fluent dialogs shared by the pages: ask for a name, confirm an action.</summary>
public static class Dialogs
{
    /// <summary>Asks for a one-line name; null when cancelled or empty.</summary>
    public static async Task<string?> AskNameAsync(string title, string? hint, string initial, string action, int maxLength)
    {
        var box = new Wpf.Ui.Controls.TextBox { Text = initial, MaxLength = maxLength, PlaceholderText = "Name" };
        var panel = new StackPanel { MinWidth = 340 };
        if (hint is not null) panel.Children.Add(new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(box);
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        var dialog = new Wpf.Ui.Controls.MessageBox { Title = title, Content = panel, PrimaryButtonText = action, CloseButtonText = "Cancel" };
        var result = await dialog.ShowDialogAsync();
        if (result != Wpf.Ui.Controls.MessageBoxResult.Primary) return null;
        string n = string.Join(' ', box.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (n.Length > maxLength) n = n[..maxLength].TrimEnd();
        return n.Length == 0 ? null : n;
    }

    public static async Task<bool> ConfirmAsync(string title, string body, string action)
    {
        var dialog = new Wpf.Ui.Controls.MessageBox
        {
            Title = title,
            Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 },
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
        };
        return await dialog.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }
}

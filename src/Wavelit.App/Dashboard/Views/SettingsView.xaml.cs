using System.Windows.Controls;
using System.Windows.Input;

namespace Wavelit.App.Dashboard.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    // Esc on the closed Appearance list must not undo a theme the user picked with the mouse (reported, round 13).
    // Switching themes swaps the colour dictionary under the open combo, and a later Esc restored the selection the
    // combo held when it opened. While the list is closed there is nothing for Esc to cancel, so it is swallowed;
    // while open, Esc just closes the list and keeps the current choice.
    private void OnThemeComboKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || sender is not ComboBox combo) return;
        if (combo.IsDropDownOpen) combo.IsDropDownOpen = false;
        e.Handled = true;
    }
}

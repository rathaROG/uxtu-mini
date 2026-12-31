using System.Windows;

namespace UxtuMini;

internal partial class ResetDialog : Window
{
    internal ResetDialog() => InitializeComponent();

    internal static bool Confirm(Window owner) => new ResetDialog { Owner = owner }.ShowDialog() == true;

    private void RebootClick(object sender, RoutedEventArgs e) => DialogResult = true;
}

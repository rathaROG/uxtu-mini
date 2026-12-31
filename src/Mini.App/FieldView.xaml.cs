using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace UxtuMini;

public partial class FieldView : UserControl
{
    public FieldView() => InitializeComponent();
    internal event Action? SwitchMode;
    private DraftField Field => (DraftField)DataContext;
    private void LinkChanged(object sender, RoutedEventArgs e) => SwitchMode?.Invoke();
    private void Up(object sender, RoutedEventArgs e) => Field.Step(1);
    private void Down(object sender, RoutedEventArgs e) => Field.Step(-1);
    // Choosing the blank slider’s starting position does not raise ValueChanged.
    // Only commit that position in response to an explicit interaction.
    private void TrackReleased(object sender, MouseButtonEventArgs e)
    {
        if (Track.IsMouseCaptureWithin && Track.IsMouseOver && Field.AwaitingInput) Field.Step(0);
    }

    private void TrackKeyPressed(object sender, KeyEventArgs e)
    {
        if (Field.AwaitingInput && (e.Key == Key.Home && Track.Value == Track.Minimum ||
            e.Key == Key.End && Track.Value == Track.Maximum)) Field.Step(0);
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down)) return;
        Field.Step(e.Key == Key.Up ? 1 : -1);
        e.Handled = true;
    }
}

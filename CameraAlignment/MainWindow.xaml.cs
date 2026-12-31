using System.ComponentModel;
using System.Windows;

namespace DICE.CameraAlignment;

public partial class MainWindow : Window
{
    private bool _closing;
    private bool _released;

    public MainWindow() => InitializeComponent();

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_released) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;

        try
        {
            await AlignmentView.ReleaseAsync();
        }
        finally
        {
            _released = true;
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }
}

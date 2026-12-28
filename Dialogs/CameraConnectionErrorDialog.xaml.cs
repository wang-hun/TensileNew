using HandyControl.Controls;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TensileNeW;

public partial class CameraConnectionErrorDialog : UserControl
{
    private readonly Func<Task>? _reconnectRequested;

    public CameraConnectionErrorDialog(Func<Task>? reconnectRequested = null)
    {
        _reconnectRequested = reconnectRequested;
        InitializeComponent();
    }

    private async void Reconnect_Click(object sender, RoutedEventArgs e)
    {
        CloseDialog();
        if (_reconnectRequested is not null)
        {
            await _reconnectRequested();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseDialog();

    private void CloseDialog()
    {
        DependencyObject? current = this;
        while (current is not null)
        {
            if (current is Dialog dialog)
            {
                dialog.Close();
                return;
            }

            current = VisualTreeHelper.GetParent(current);
        }
    }
}

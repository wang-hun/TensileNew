using HandyControl.Controls;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TensileNeW;

public partial class VisionCameraConnectionErrorDialog : UserControl
{
    private readonly Func<Task>? _reconnectRequested;

    public VisionCameraConnectionErrorDialog(Func<Task>? reconnectRequested = null, string? message = null)
    {
        _reconnectRequested = reconnectRequested;
        InitializeComponent();
        if (!string.IsNullOrWhiteSpace(message)) MessageTextBlock.Text = message;
    }

    private async void Reconnect_Click(object sender, RoutedEventArgs e)
    {
        CloseDialog();
        if (_reconnectRequested is not null) await _reconnectRequested();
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

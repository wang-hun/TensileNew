using System.Windows;

namespace DICE.CameraAlignment;

public partial class CameraTemplateWindow : Window
{
    public CameraTemplateWindow(CameraTemplateViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.Saved += (_, _) => DialogResult = true;
        Closed += (_, _) => viewModel.Cancel();
    }
}

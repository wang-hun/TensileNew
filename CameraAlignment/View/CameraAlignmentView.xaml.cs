using System.Windows;
using DICE.Services;

namespace DICE.CameraAlignment;

public partial class CameraAlignmentView : System.Windows.Controls.UserControl
{
    private bool _released;

    public CameraAlignmentView() : this(new CameraAlignmentViewModel(new CameraAlignmentSettingsService(), new WindowsFolderPicker())) { }

    public CameraAlignmentView(CameraAlignmentViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private async void CameraAlignmentView_Loaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is CameraAlignmentViewModel viewModel) await viewModel.InitializeAsync();
    }

    private async void CameraAlignmentView_Unloaded(object sender, RoutedEventArgs e)
        => await ReleaseAsync();

    internal async ValueTask ReleaseAsync()
    {
        if (_released || DataContext is not CameraAlignmentViewModel viewModel) return;
        _released = true;
        await viewModel.DisposeAsync();
    }
}

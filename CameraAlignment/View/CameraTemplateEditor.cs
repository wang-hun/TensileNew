using System.Windows;
using System.Windows.Media.Imaging;

namespace DICE.CameraAlignment;

public interface ICameraTemplateEditor
{
    Task<CameraRecognitionTemplate?> EditAsync(BitmapSource image, string photographPath,
        ICameraRecognitionService service, CancellationToken cancellationToken);
}

public sealed class CameraTemplateEditor : ICameraTemplateEditor
{
    public async Task<CameraRecognitionTemplate?> EditAsync(BitmapSource image, string photographPath,
        ICameraRecognitionService service, CancellationToken cancellationToken)
    {
        await using var model = new CameraTemplateViewModel(image, photographPath, service, cancellationToken);
        var window = new CameraTemplateWindow(model) { Owner = System.Windows.Application.Current.MainWindow };
        using var registration = cancellationToken.Register(() => window.Dispatcher.BeginInvoke(() => window.Close()));
        window.ShowDialog();
        return model.SavedTemplate;
    }
}

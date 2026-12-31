using System.IO;
using System.Windows;

namespace DICE.CameraAlignment;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        string cacheDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CameraAlignment", "GalaxyCache");
        Directory.CreateDirectory(cacheDirectory);
        Environment.SetEnvironmentVariable("GENICAM_GENTL64_PATH", Path.Combine(AppContext.BaseDirectory, "GenTL"));
        Environment.SetEnvironmentVariable("GENICAM_CACHE_V3_0", cacheDirectory);
        Environment.SetEnvironmentVariable("GENICAM_CACHE_V3_4", cacheDirectory);
        base.OnStartup(e);
    }
}

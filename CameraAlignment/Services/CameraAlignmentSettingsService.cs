using System.IO;
using System.Text.Json;

namespace DICE.Services;

public sealed record CameraAlignmentSettings
{
    public string DeviceId { get; init; } = string.Empty;
    public string DeviceName { get; init; } = string.Empty;
    public string SavePath { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        "CameraAlignment");
    public double SaveIntervalSeconds { get; init; } = 0.5;
    public bool ApplyParametersAfterConnecting { get; init; } = true;
    public double Exposure { get; init; } = 30000;
    public double Gain { get; init; } = 16;
    public bool ShowCameraCrosshair { get; init; }
    public bool ShowTargetCrosshair { get; init; }
    public bool ShowDifference { get; init; }
    public double RecognitionIntervalMilliseconds { get; init; } = 500;
}

public interface ICameraAlignmentSettingsService
{
    CameraAlignmentSettings Load();
    void Save(CameraAlignmentSettings settings);
}

public sealed class CameraAlignmentSettingsService : ICameraAlignmentSettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _settingsPath;

    public CameraAlignmentSettingsService()
    {
        _settingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CameraAlignment",
            "camera-alignment.json");
    }

    public CameraAlignmentSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return new CameraAlignmentSettings();
            }

            CameraAlignmentSettings? settings = JsonSerializer.Deserialize<CameraAlignmentSettings>(
                File.ReadAllText(_settingsPath),
                JsonOptions);
            return Normalize(settings ?? new CameraAlignmentSettings());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new CameraAlignmentSettings();
        }
    }

    public void Save(CameraAlignmentSettings settings)
    {
        string? directory = Path.GetDirectoryName(_settingsPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException("相机设置路径无效。");
        }

        Directory.CreateDirectory(directory);
        File.WriteAllText(_settingsPath, JsonSerializer.Serialize(Normalize(settings), JsonOptions));
    }

    private static CameraAlignmentSettings Normalize(CameraAlignmentSettings settings) => settings with
    {
        SavePath = string.IsNullOrWhiteSpace(settings.SavePath)
            ? new CameraAlignmentSettings().SavePath
            : settings.SavePath,
        SaveIntervalSeconds = double.IsFinite(settings.SaveIntervalSeconds) && settings.SaveIntervalSeconds > 0
            ? settings.SaveIntervalSeconds
            : 0.5,
        Exposure = double.IsFinite(settings.Exposure) ? settings.Exposure : 30000,
        Gain = double.IsFinite(settings.Gain) ? settings.Gain : 16,
        RecognitionIntervalMilliseconds = double.IsFinite(settings.RecognitionIntervalMilliseconds) &&
            settings.RecognitionIntervalMilliseconds is >= 1 and <= 3600000
            ? settings.RecognitionIntervalMilliseconds : 500
    };
}

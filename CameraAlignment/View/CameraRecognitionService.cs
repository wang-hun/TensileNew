using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using DICE.DisplacementMeasurement;

namespace DICE.CameraAlignment;

public sealed record CameraRecognitionTemplate(BitmapSource Image, Int32Rect Selection, ShapeSearchOptions Options, string Key);
public sealed record CameraRecognitionAttempt(bool TemplateReady, IReadOnlyList<ShapeResult> Matches, string? Message);

public interface ICameraRecognitionService : IAsyncDisposable
{
    Task<string> CaptureAsync(BitmapSource image, CancellationToken cancellationToken);
    Task<CameraRecognitionTemplate?> LoadAsync(CancellationToken cancellationToken);
    Task SaveAsync(CameraRecognitionTemplate template, CancellationToken cancellationToken);
    Task<IReadOnlyList<ShapeResult>> MatchAsync(CameraRecognitionTemplate template, BitmapSource image,
        CancellationToken cancellationToken, IProgress<ShapeSearchProgress> progress);
    Task<CameraRecognitionAttempt> TryMatchAsync(CameraRecognitionTemplate template, BitmapSource image,
        CancellationToken cancellationToken, IProgress<ShapeSearchProgress> progress);
}

// One owner for the native detector. Live frames stay in memory; only an explicit
// template photograph is written to the application's temporary directory.
public sealed class CameraRecognitionService : ICameraRecognitionService
{
    private readonly ShapeMatchingService _matcher = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _templatePath;
    private readonly string _captureDirectory;

    public CameraRecognitionService(string? storageDirectory = null, string? captureDirectory = null)
    {
        _templatePath = Path.Combine(storageDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CameraAlignment"), "camera-alignment-template.zip");
        _captureDirectory = captureDirectory ?? Path.Combine(AppContext.BaseDirectory, "temp", "camera-alignment");
    }

    public Task<string> CaptureAsync(BitmapSource image, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_captureDirectory);
        string path = Path.Combine(_captureDirectory, $"capture_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}.bmp");
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        var encoder = new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
        return path;
    }, cancellationToken);

    public Task<CameraRecognitionTemplate?> LoadAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(_templatePath)) return null;
        using var zip = ZipFile.OpenRead(_templatePath);
        using var metadata = (zip.GetEntry("template.json") ?? throw new InvalidDataException("相机模板缺少参数。")).Open();
        var stored = JsonSerializer.Deserialize<StoredTemplate>(metadata) ?? throw new InvalidDataException("相机模板参数无效。");
        using var source = (zip.GetEntry("reference.png") ?? throw new InvalidDataException("相机模板缺少照片。")).Open();
        // Decode from a seekable buffer: a ZIP stream can otherwise leave WPF's
        // decoder in a downloading state, which cannot be frozen across threads.
        using var encoded = new MemoryStream();
        source.CopyTo(encoded);
        encoded.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = encoded;
        image.EndInit();
        image.Freeze();
        Validate(image, stored.Selection, stored.Options);
        return new CameraRecognitionTemplate(image, stored.Selection, stored.Options, Guid.NewGuid().ToString("N"));
    }, cancellationToken);

    public Task SaveAsync(CameraRecognitionTemplate template, CancellationToken cancellationToken) => Task.Run(() =>
    {
        Validate(template.Image, template.Selection, template.Options);
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(_templatePath)!);
        string temporary = _templatePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                using (var metadata = zip.CreateEntry("template.json").Open())
                    JsonSerializer.Serialize(metadata, new StoredTemplate(template.Selection, template.Options));
                using var pixels = zip.CreateEntry("reference.png").Open();
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(template.Image));
                // WPF encoders require a seekable stream; ZIP entries are not seekable.
                using var encoded = new MemoryStream();
                encoder.Save(encoded);
                encoded.Position = 0;
                encoded.CopyTo(pixels);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, _templatePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }, cancellationToken);

    public async Task<IReadOnlyList<ShapeResult>> MatchAsync(CameraRecognitionTemplate template, BitmapSource image,
        CancellationToken cancellationToken, IProgress<ShapeSearchProgress> progress)
    {
        CameraRecognitionAttempt attempt = await TryMatchAsync(template, image, cancellationToken, progress);
        return attempt.Matches;
    }

    public async Task<CameraRecognitionAttempt> TryMatchAsync(CameraRecognitionTemplate template, BitmapSource image,
        CancellationToken cancellationToken, IProgress<ShapeSearchProgress> progress)
    {
        Validate(template.Image, template.Selection, template.Options);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ShapeSearchAttempt attempt = await Task.Run(() => _matcher.TrySearch(template.Image, template.Selection, image,
                template.Options, template.Key, null, cancellationToken, progress), CancellationToken.None);
            if (attempt.TemplateReady) return new CameraRecognitionAttempt(true, attempt.Matches, null);
            if (cancellationToken.IsCancellationRequested) return new CameraRecognitionAttempt(false, [], null);
            return new CameraRecognitionAttempt(false, [], DescribeTrainingFailure(attempt.TrainingError));
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try { _matcher.Dispose(); }
        finally { _gate.Release(); }
    }

    internal static void Validate(BitmapSource image, Int32Rect selection, ShapeSearchOptions options)
    {
        if (selection.X < 0 || selection.Y < 0 || selection.Width < 16 || selection.Height < 16 ||
            (long)selection.X + selection.Width > image.PixelWidth || (long)selection.Y + selection.Height > image.PixelHeight)
            throw new InvalidDataException("模板区域须在照片内且至少为 16 × 16 像素。");
        if (!ValidOptions(options)) throw new InvalidDataException("角度、尺寸倍率、相似度或去重参数无效，姿态组合不能超过 1000。");
        if (!ShapeMatchingService.TryGetTrainingLimit(selection, options.MaximumScale, out double maximum))
            throw new InvalidDataException($"模板训练画布超过 8192 像素，请将最大倍率降至 {maximum.ToString("0.###", CultureInfo.InvariantCulture)} 以下或缩小模板。");
    }

    private static string DescribeTrainingFailure(string? error)
    {
        if (error?.Contains("insufficient edge features", StringComparison.OrdinalIgnoreCase) == true)
            return "模板区域缺少可识别的边缘特征。请扩大选框并包含清晰轮廓、角点或纹理后重试。";
        return string.IsNullOrWhiteSpace(error) ? "模板训练失败，请调整选框或参数后重试。" : $"模板训练失败：{error}";
    }

    private static bool ValidOptions(ShapeSearchOptions o)
    {
        float[] values = [o.MinimumAngle, o.MaximumAngle, o.AngleStep, o.MinimumScale, o.MaximumScale, o.ScaleStep, o.Threshold, o.Overlap];
        return values.All(float.IsFinite) && o.MinimumAngle >= -360 && o.MaximumAngle <= 360 &&
            o.MinimumAngle <= o.MaximumAngle && o.AngleStep > 0 && o.MinimumScale >= 0.1f &&
            o.MinimumScale <= o.MaximumScale && o.MaximumScale <= 4 && o.ScaleStep > 0 &&
            o.Threshold is >= 0 and <= 100 && o.Overlap is >= 0 and <= 1 &&
            ((o.MaximumAngle - o.MinimumAngle) / o.AngleStep + 1) * ((o.MaximumScale - o.MinimumScale) / o.ScaleStep + 1) <= 1000;
    }

    private sealed record StoredTemplate(Int32Rect Selection, ShapeSearchOptions Options);
}

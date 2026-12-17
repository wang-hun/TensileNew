using System.IO;

namespace ShapeTemplateIntegration;

/// <summary>主程序与形状模板消费模块之间唯一的接入边界。</summary>
public interface IShapeTemplateConsumer
{
    IShapeTemplateSession Open(string packagePath);

    IShapeTemplateSession OpenBundled(string packageFileName);

    IShapeTemplateSession? OpenSingleBundled();

    IShapeTemplateSession? SelectAndOpenExternal();
}

/// <summary>一个已加载模板模型的检测会话。</summary>
public interface IShapeTemplateSession : IDisposable
{
    double PhysicalWidthMillimeters { get; }

    double SensorPixelSizeMicrometers { get; }

    double FocalLengthMillimeters { get; }

    double ReferenceMillimetersPerPixel { get; }

    /// <summary>Validated export snapshot, or null for legacy packages. Training settings do not create poses.</summary>
    ShapeTemplateRecognitionOptions? RecognitionOptions { get; }

    /// <summary>Uses package detection thresholds unless an explicit options object is supplied.</summary>
    IReadOnlyList<ShapeDetectionResult> Detect(string imagePath, ShapeDetectionOptions? options = null);

    IReadOnlyList<ShapeDetectionResult> DetectBgra32(byte[] pixels, int width, int height, int stride,
        ShapeDetectionOptions? options = null);

    IReadOnlyList<ShapeDetectionResult> DetectGray8(byte[] pixels, int width, int height, int stride,
        ShapeDetectionOptions? options = null, CancellationToken cancellationToken = default);

    IReadOnlyList<ShapeDetectionResult> DetectEncoded(byte[] encodedImage,
        ShapeDetectionOptions? options = null);
}

/// <summary>OpenCvSharp 实现细节封装在 ShapeTemplateConsumer 模块内。</summary>
public sealed class ShapeTemplateConsumer : IShapeTemplateConsumer
{
    public IShapeTemplateSession Open(string packagePath)
    {
        string fullPath = ShapeTemplatePackageFile.Validate(packagePath);
        return new ShapeTemplateSession(new ShapeTemplateDetector(fullPath));
    }

    public IShapeTemplateSession OpenBundled(string packageFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageFileName);
        if (!string.Equals(Path.GetFileName(packageFileName), packageFileName, StringComparison.Ordinal))
            throw new ArgumentException("模板文件名不能包含目录路径。", nameof(packageFileName));

        string packagePath = Path.Combine(AppContext.BaseDirectory, "ShapeTemplates", packageFileName);
        return Open(packagePath);
    }

    public IShapeTemplateSession? OpenSingleBundled()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "ShapeTemplates");
        if (!Directory.Exists(directory))
            return null;

        string[] packages = Directory
            .EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
            .Where(path => path.EndsWith(ShapeTemplatePackageFile.FileExtension, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return packages.Length switch
        {
            0 => null,
            1 => Open(packages[0]),
            _ => throw new InvalidDataException("ShapeTemplates 目录只能包含一个 .dctemplate.zip 形状模板包。")
        };
    }

    public IShapeTemplateSession? SelectAndOpenExternal()
    {
        ShapeTemplatePackageFile.ShowDebugSelectionPrompt();
        IShapeTemplateSession? session = null;
        string? selectedPath = ShapeTemplatePackageFile.Select(path => session = Open(path));
        if (selectedPath is null)
        {
            session?.Dispose();
            return null;
        }

        return session;
    }

    private sealed class ShapeTemplateSession(ShapeTemplateDetector detector) : IShapeTemplateSession
    {
        public double PhysicalWidthMillimeters => detector.PhysicalWidthMillimeters;

        public double SensorPixelSizeMicrometers => detector.SensorPixelSizeMicrometers;

        public double FocalLengthMillimeters => detector.FocalLengthMillimeters;

        public double ReferenceMillimetersPerPixel => detector.ReferenceMillimetersPerPixel;

        public ShapeTemplateRecognitionOptions? RecognitionOptions => detector.RecognitionOptions;

        public IReadOnlyList<ShapeDetectionResult> Detect(string imagePath, ShapeDetectionOptions? options = null) =>
            detector.Detect(imagePath, options);

        public IReadOnlyList<ShapeDetectionResult> DetectBgra32(byte[] pixels, int width, int height, int stride,
            ShapeDetectionOptions? options = null) => detector.DetectBgra32(pixels, width, height, stride, options);

        public IReadOnlyList<ShapeDetectionResult> DetectGray8(byte[] pixels, int width, int height, int stride,
            ShapeDetectionOptions? options = null, CancellationToken cancellationToken = default) =>
            detector.DetectGray8(pixels, width, height, stride, options, cancellationToken);

        public IReadOnlyList<ShapeDetectionResult> DetectEncoded(byte[] encodedImage, ShapeDetectionOptions? options = null) =>
            detector.DetectEncoded(encodedImage, options);

        public void Dispose()
        {
            detector.Dispose();
        }
    }
}

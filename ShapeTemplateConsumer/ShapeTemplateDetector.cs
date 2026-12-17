using OpenCvSharp;
using System.IO;
using System.Runtime.InteropServices;

namespace ShapeTemplateIntegration;

public readonly record struct ShapeDetectionRegion(int X, int Y, int Width, int Height);

public sealed record ShapeDetectionOptions(
    float MinimumScore = 60,
    float MaximumOverlap = 0.3f,
    ShapeDetectionRegion? Region = null,
    int MaximumResults = 1000);

public sealed record ShapeDetectionResult(
    int X,
    int Y,
    int Width,
    int Height,
    float AngleDegrees,
    float Scale,
    float Score);

/// <summary>Loads a trained line2Dup model into the native DICE matcher and reuses it across frames.</summary>
internal sealed class ShapeTemplateDetector : IDisposable
{
    private IntPtr nativeDetector;
    private readonly ShapeDetectionOptions defaultDetectionOptions;

    public ShapeTemplateDetector(string packagePath)
        : this(ShapeTemplatePackage.Load(packagePath))
    {
    }

    public ShapeTemplateDetector(ShapeTemplatePackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        PhysicalWidthMillimeters = package.PhysicalWidthMillimeters;
        SensorPixelSizeMicrometers = package.SensorPixelSizeMicrometers;
        FocalLengthMillimeters = package.FocalLengthMillimeters;
        ReferenceMillimetersPerPixel = package.ReferenceMillimetersPerPixel;
        RecognitionOptions = package.RecognitionOptions;
        defaultDetectionOptions = RecognitionOptions is { } recognition
            ? new ShapeDetectionOptions((float)recognition.MinimumSimilarity, (float)recognition.DuplicateOverlap)
            : new ShapeDetectionOptions();
        nativeDetector = ShapeTemplateNative.LoadModel(package.ModelYaml);
    }

    public double PhysicalWidthMillimeters { get; }

    public double SensorPixelSizeMicrometers { get; }

    public double FocalLengthMillimeters { get; }

    public double ReferenceMillimetersPerPixel { get; }

    public ShapeTemplateRecognitionOptions? RecognitionOptions { get; }

    public IReadOnlyList<ShapeDetectionResult> Detect(string imagePath, ShapeDetectionOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        using var image = Cv2.ImRead(imagePath, ImreadModes.Color);
        if (image.Empty()) throw new InvalidDataException($"无法读取图像：{imagePath}");
        int stride = checked(image.Width * 3);
        byte[] pixels = new byte[checked(stride * image.Height)];
        for (int row = 0; row < image.Height; row++)
            Marshal.Copy(IntPtr.Add(image.Data, checked(row * (int)image.Step())), pixels, row * stride, stride);
        return DetectBgr24(pixels, image.Width, image.Height, stride, options);
    }

    private IReadOnlyList<ShapeDetectionResult> DetectBgr24(byte[] pixels, int width, int height, int stride,
        ShapeDetectionOptions? options)
    {
        if (width <= 0 || height <= 0 || stride < checked(width * 3) || pixels.Length < checked(stride * height))
            throw new ArgumentException("BGR 图像缓冲区尺寸或步长无效。", nameof(pixels));
        options ??= defaultDetectionOptions;
        ValidateOptions(options, width, height);
        byte[] bgra = new byte[checked(width * height * 4)];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int source = y * stride + x * 3;
            int target = (y * width + x) * 4;
            bgra[target] = pixels[source + 2];
            bgra[target + 1] = pixels[source + 1];
            bgra[target + 2] = pixels[source];
            bgra[target + 3] = 255;
        }
        return ShapeTemplateNative.MatchBgra32(nativeDetector, bgra, width, height, width * 4, options);
    }

    public IReadOnlyList<ShapeDetectionResult> Detect(Mat image, ShapeDetectionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        using var bgra = new Mat();
        if (image.Channels() == 4) image.CopyTo(bgra);
        else if (image.Channels() == 3) Cv2.CvtColor(image, bgra, ColorConversionCodes.BGR2BGRA);
        else if (image.Channels() == 1) Cv2.CvtColor(image, bgra, ColorConversionCodes.GRAY2BGRA);
        else throw new ArgumentException("图像必须为灰度、BGR 或 BGRA 格式。", nameof(image));
        int stride = checked(bgra.Width * 4);
        byte[] pixels = new byte[checked(stride * bgra.Height)];
        for (int row = 0; row < bgra.Height; row++)
            Marshal.Copy(IntPtr.Add(bgra.Data, checked(row * (int)bgra.Step())), pixels, row * stride, stride);
        return DetectBgra32(pixels, bgra.Width, bgra.Height, stride, options);
    }

    public IReadOnlyList<ShapeDetectionResult> DetectBgra32(byte[] pixels, int width, int height, int stride,
        ShapeDetectionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        int rowBytes = checked(width * 4);
        if (width <= 0 || height <= 0 || stride < rowBytes || pixels.Length < checked(stride * height))
            throw new ArgumentException("BGRA 图像缓冲区尺寸或步长无效。", nameof(pixels));
        options ??= defaultDetectionOptions;
        ValidateOptions(options, width, height);
        return ShapeTemplateNative.MatchBgra32(nativeDetector, pixels, width, height, stride, options);
    }

    public IReadOnlyList<ShapeDetectionResult> DetectEncoded(byte[] encodedImage, ShapeDetectionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(encodedImage);
        if (encodedImage.Length == 0) throw new ArgumentException("编码图像不能为空。", nameof(encodedImage));
        options ??= defaultDetectionOptions;
        ValidateScoreOptions(options);
        return ShapeTemplateNative.MatchEncoded(nativeDetector, encodedImage, options);
    }

    public void Dispose()
    {
        ShapeTemplateNative.Destroy(nativeDetector);
        nativeDetector = IntPtr.Zero;
    }

    private static void ValidateOptions(ShapeDetectionOptions options, int width, int height)
    {
        ValidateScoreOptions(options);
        if (width < 32 || height < 32)
            throw new ArgumentException("检测图像宽高都必须至少为 32 像素。", nameof(options));
        if (options.Region is { } region &&
            (region.X < 0 || region.Y < 0 || region.Width <= 0 || region.Height <= 0 ||
             region.X > width - region.Width || region.Y > height - region.Height))
            throw new ArgumentOutOfRangeException(nameof(options), "Region 必须位于图像范围内。");
    }

    private static void ValidateScoreOptions(ShapeDetectionOptions options)
    {
        if (!float.IsFinite(options.MinimumScore) || options.MinimumScore < 0 || options.MinimumScore > 100)
            throw new ArgumentOutOfRangeException(nameof(options), "MinimumScore 必须在 0 到 100 之间。");
        if (!float.IsFinite(options.MaximumOverlap) || options.MaximumOverlap < 0 || options.MaximumOverlap > 1)
            throw new ArgumentOutOfRangeException(nameof(options), "MaximumOverlap 必须在 0 到 1 之间。");
        if (options.MaximumResults is < 1 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(options), "MaximumResults 必须在 1 到 1000 之间。");
    }
}

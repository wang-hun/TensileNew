using OpenCvSharp;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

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

/// <summary>Pure C# consumer for DICE line2Dup model packages; uses only the OpenCvSharp dependency.</summary>
internal sealed class ShapeTemplateDetector
{
    private readonly ShapeTemplateVariant[] variants;

    public ShapeTemplateDetector(string packagePath)
        : this(ShapeTemplatePackage.Load(packagePath))
    {
    }

    public ShapeTemplateDetector(ShapeTemplatePackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        PhysicalWidthMillimeters = package.PhysicalWidthMillimeters;
        variants = ReadModel(package.ModelYaml);
    }

    public double PhysicalWidthMillimeters { get; }

    public IReadOnlyList<ShapeDetectionResult> Detect(string imagePath, ShapeDetectionOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        using var image = Cv2.ImRead(imagePath, ImreadModes.Grayscale);
        if (image.Empty()) throw new InvalidDataException($"无法读取图像：{imagePath}");
        return Detect(image, options);
    }

    public IReadOnlyList<ShapeDetectionResult> Detect(Mat image, ShapeDetectionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        options ??= new ShapeDetectionOptions();
        ValidateOptions(options, image.Width, image.Height);
        using var gray = ToGray8(image);
        var region = options.Region ?? new ShapeDetectionRegion(0, 0, gray.Width, gray.Height);
        using var searchImage = new Mat(gray, new Rect(region.X, region.Y, region.Width, region.Height));
        var responses = BuildOrientationResponses(searchImage);
        var candidates = new List<ShapeDetectionResult>();

        foreach (var variant in variants)
        {
            using var scoreMap = ScoreVariant(responses, variant);
            while (candidates.Count < options.MaximumResults && !scoreMap.Empty())
            {
                Cv2.MinMaxLoc(scoreMap, out _, out double maximum, out _, out Point location);
                if (maximum < options.MinimumScore) break;
                var box = new Rect(region.X + location.X, region.Y + location.Y,
                    variant.Width, variant.Height);
                if (box.X >= 0 && box.Y >= 0 && box.Right <= gray.Width && box.Bottom <= gray.Height)
                    candidates.Add(new ShapeDetectionResult(box.X, box.Y, box.Width, box.Height,
                        variant.Angle, variant.Scale, (float)maximum));

                int left = Math.Max(0, location.X - variant.Width / 2);
                int top = Math.Max(0, location.Y - variant.Height / 2);
                int right = Math.Min(scoreMap.Width, location.X + (variant.Width + 1) / 2 + 1);
                int bottom = Math.Min(scoreMap.Height, location.Y + (variant.Height + 1) / 2 + 1);
                Cv2.Rectangle(scoreMap, new Rect(left, top, right - left, bottom - top), Scalar.All(0), -1);
            }
        }

        return SuppressDuplicates(candidates, options.MaximumOverlap, options.MaximumResults);
    }

    private static ShapeTemplateVariant[] ReadModel(byte[] modelYaml)
    {
        string text = Encoding.UTF8.GetString(modelYaml).TrimStart('\uFEFF');
        using var storage = new FileStorage(text,
            FileStorage.Modes.Read | FileStorage.Modes.Memory | FileStorage.Modes.FormatYaml, "");
        if (!storage.IsOpened()) throw new InvalidDataException("model.yml 不是有效的 OpenCV YAML 文件。");

        var root = storage.Root() ?? throw new InvalidDataException("model.yml 缺少根节点。");
        if ((string)root["dice_template_format"]! != "line2Dup" || root["dice_template_version"]!.ToInt32() != 1 ||
            (string)root["input_pixel_format"]! != "GRAY8")
            throw new InvalidDataException("不支持此形状模板模型版本。");

        var posesNode = root["poses"]!;
        var pyramidNode = root["template_pyramids"]!;
        if (!posesNode.IsSeq || !pyramidNode.IsSeq || posesNode.Size <= 0 || posesNode.Size != pyramidNode.Size)
            throw new InvalidDataException("模型的姿态表与特征模板表不匹配。");

        var result = new ShapeTemplateVariant[posesNode.Size];
        for (int id = 0; id < result.Length; id++)
        {
            var pose = posesNode[id]!;
            var templateGroup = pyramidNode[id]!;
            if (templateGroup["template_id"]!.ToInt32() != id)
                throw new InvalidDataException("模型模板编号不连续。");
            var levels = templateGroup["templates"]!;
            if (!levels.IsSeq || levels.Size == 0)
                throw new InvalidDataException("模型缺少特征金字塔。");

            var template = levels[0]!;
            int width = template["width"]!.ToInt32();
            int height = template["height"]!.ToInt32();
            var featureNodes = template["features"]!;
            if (width <= 0 || height <= 0 || !featureNodes.IsSeq || featureNodes.Size is <= 0 or >= 8192)
                throw new InvalidDataException("模型特征模板尺寸或特征数无效。");

            var features = new ShapeFeature[featureNodes.Size];
            for (int i = 0; i < features.Length; i++)
            {
                var feature = featureNodes[i]!;
                if (!feature.IsSeq || feature.Size != 3)
                    throw new InvalidDataException("模型中的特征记录格式无效。");
                int x = feature[0]!.ToInt32();
                int y = feature[1]!.ToInt32();
                int label = feature[2]!.ToInt32();
                if (x < 0 || y < 0 || x > width || y > height || (uint)label >= 8)
                    throw new InvalidDataException($"模型包含越界的特征坐标或方向标签：({x},{y},{label}) / {width}x{height}。");
                features[i] = new ShapeFeature(x, y, label);
            }

            float angle = pose["angle"]!.ToSingle();
            float scale = pose["scale"]!.ToSingle();
            if (!float.IsFinite(angle) || !float.IsFinite(scale) || scale <= 0)
                throw new InvalidDataException("模型包含无效的角度或尺度。");
            result[id] = new ShapeTemplateVariant(width, height, angle, scale, features,
                Math.Max(width, features.Max(feature => feature.X) + 1),
                Math.Max(height, features.Max(feature => feature.Y) + 1));
        }
        return result;
    }

    private static Mat ToGray8(Mat image)
    {
        var gray = new Mat();
        if (image.Channels() == 1) image.CopyTo(gray);
        else if (image.Channels() == 3) Cv2.CvtColor(image, gray, ColorConversionCodes.BGR2GRAY);
        else if (image.Channels() == 4) Cv2.CvtColor(image, gray, ColorConversionCodes.BGRA2GRAY);
        else throw new ArgumentException("图像必须为灰度、BGR 或 BGRA 格式。", nameof(image));
        if (gray.Depth() != MatType.CV_8U) gray.ConvertTo(gray, MatType.CV_8UC1);
        return gray;
    }

    private static Mat[] BuildOrientationResponses(Mat image)
    {
        using var smoothed = new Mat();
        using var dx = new Mat();
        using var dy = new Mat();
        using var magnitude = new Mat();
        using var angle = new Mat();
        Cv2.GaussianBlur(image, smoothed, new Size(7, 7), 0, 0, BorderTypes.Replicate);
        Cv2.Sobel(smoothed, dx, MatType.CV_32FC1, 1, 0, 3, 1, 0, BorderTypes.Replicate);
        Cv2.Sobel(smoothed, dy, MatType.CV_32FC1, 0, 1, 3, 1, 0, BorderTypes.Replicate);
        Cv2.Magnitude(dx, dy, magnitude);
        Cv2.Phase(dx, dy, angle, true);

        int rows = image.Rows;
        int cols = image.Cols;
        var magnitudes = CopyFloatPixels(magnitude, rows, cols);
        var angles = CopyFloatPixels(angle, rows, cols);
        var quantizedPixels = new byte[checked(rows * cols)];
        var histogram = new int[8];
        for (int y = 1; y < rows - 1; y++)
        for (int x = 1; x < cols - 1; x++)
        {
            int index = y * cols + x;
            if (magnitudes[index] <= 30) continue;
            Array.Clear(histogram);
            for (int oy = -1; oy <= 1; oy++)
            for (int ox = -1; ox <= 1; ox++)
            {
                int neighbor = (int)(angles[(y + oy) * cols + x + ox] * (16.0 / 360.0)) & 7;
                histogram[neighbor]++;
            }
            int selected = 0;
            for (int label = 1; label < histogram.Length; label++)
                if (histogram[label] > histogram[selected]) selected = label;
            if (histogram[selected] >= 5) quantizedPixels[index] = (byte)(1 << selected);
        }

        var responseMaps = new Mat[8];
        var responsePixels = Enumerable.Range(0, 8).Select(_ => new byte[checked(rows * cols)]).ToArray();
        for (int label = 0; label < responseMaps.Length; label++)
        {
            for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                byte bits = 0;
                for (int oy = 0; oy < 4 && y + oy < rows; oy++)
                for (int ox = 0; ox < 4 && x + ox < cols; ox++)
                    bits |= quantizedPixels[(y + oy) * cols + x + ox];
                bool exact = (bits & (1 << label)) != 0;
                bool adjacent = (bits & (1 << ((label + 7) & 7))) != 0 || (bits & (1 << ((label + 1) & 7))) != 0;
                responsePixels[label][y * cols + x] = exact ? (byte)4 : adjacent ? (byte)3 : (byte)0;
            }
            responseMaps[label] = new Mat(rows, cols, MatType.CV_8UC1);
            for (int y = 0; y < rows; y++)
                Marshal.Copy(responsePixels[label], y * cols, IntPtr.Add(responseMaps[label].Data, y * cols), cols);
        }
        return responseMaps;
    }

    private static float[] CopyFloatPixels(Mat matrix, int rows, int columns)
    {
        var result = new float[checked(rows * columns)];
        int strideBytes = checked((int)matrix.Step());
        for (int y = 0; y < rows; y++)
            Marshal.Copy(IntPtr.Add(matrix.Data, checked(y * strideBytes)), result, y * columns, columns);
        return result;
    }

    private static Mat ScoreVariant(Mat[] responses, ShapeTemplateVariant variant)
    {
        int resultWidth = responses[0].Cols - variant.ScoreWidth + 1;
        int resultHeight = responses[0].Rows - variant.ScoreHeight + 1;
        if (resultWidth <= 0 || resultHeight <= 0) return new Mat();

        var total = new Mat(resultHeight, resultWidth, MatType.CV_32FC1, Scalar.All(0));
        var featuresByLabel = variant.Features.GroupBy(feature => feature.Label);
        foreach (var group in featuresByLabel)
        {
            using var mask = new Mat(variant.ScoreHeight, variant.ScoreWidth, MatType.CV_8UC1, Scalar.All(0));
            foreach (var feature in group) mask.Set(feature.Y, feature.X, (byte)1);
            using var partial = new Mat();
            Cv2.MatchTemplate(responses[group.Key], mask, partial, TemplateMatchModes.CCorr);
            Cv2.Add(total, partial, total);
        }

        Cv2.Multiply(total, Scalar.All(100.0 / (variant.Features.Length * 4)), total);
        return total;
    }

    private static IReadOnlyList<ShapeDetectionResult> SuppressDuplicates(
        List<ShapeDetectionResult> candidates, float overlapThreshold, int maximumResults)
    {
        var ordered = candidates.OrderByDescending(result => result.Score).ToArray();
        var selected = new List<ShapeDetectionResult>();
        foreach (var candidate in ordered)
        {
            var candidateRect = new Rect(candidate.X, candidate.Y, candidate.Width, candidate.Height);
            bool duplicate = selected.Any(existing =>
            {
                var existingRect = new Rect(existing.X, existing.Y, existing.Width, existing.Height);
                Rect intersectionRect = candidateRect & existingRect;
                double intersection = (double)intersectionRect.Width * intersectionRect.Height;
                double union = (double)candidateRect.Width * candidateRect.Height +
                    (double)existingRect.Width * existingRect.Height - intersection;
                return union > 0 && intersection / union > overlapThreshold;
            });
            if (duplicate) continue;
            selected.Add(candidate);
            if (selected.Count == maximumResults) break;
        }
        return selected;
    }

    private static void ValidateOptions(ShapeDetectionOptions options, int width, int height)
    {
        if (!float.IsFinite(options.MinimumScore) || options.MinimumScore < 0 || options.MinimumScore > 100)
            throw new ArgumentOutOfRangeException(nameof(options), "MinimumScore 必须在 0 到 100 之间。");
        if (!float.IsFinite(options.MaximumOverlap) || options.MaximumOverlap < 0 || options.MaximumOverlap > 1)
            throw new ArgumentOutOfRangeException(nameof(options), "MaximumOverlap 必须在 0 到 1 之间。");
        if (options.MaximumResults is < 1 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(options), "MaximumResults 必须在 1 到 1000 之间。");
        if (width < 32 || height < 32)
            throw new ArgumentException("检测图像宽高都必须至少为 32 像素。", nameof(options));
        if (options.Region is { } region &&
            (region.X < 0 || region.Y < 0 || region.Width <= 0 || region.Height <= 0 ||
             region.X > width - region.Width || region.Y > height - region.Height))
            throw new ArgumentOutOfRangeException(nameof(options), "Region 必须位于图像范围内。");
    }

    private sealed record ShapeFeature(int X, int Y, int Label);
    private sealed record ShapeTemplateVariant(
        int Width, int Height, float Angle, float Scale, ShapeFeature[] Features, int ScoreWidth, int ScoreHeight);
}

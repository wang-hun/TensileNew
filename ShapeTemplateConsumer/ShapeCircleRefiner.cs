using OpenCvSharp;

namespace ShapeTemplateIntegration;

/// <summary>
/// Measures the irregular dark stamp tracked by each stable template match. The template pose owns
/// localization; local illumination normalization and a connected dark boundary measure the real
/// fuzzy or ink-spread mark without requiring the camera edge to be a mathematically perfect circle.
/// </summary>
internal static class ShapeCircleRefiner
{
    private const int MinimumSearchPaddingPixels = 32;
    private const double SearchPaddingRatio = 0.25;
    private const int MaximumParallelCircleDetections = 4;
    private const double ExpectedDiameterRatio = 1.0;
    private const double MinimumDiameterRatio = 0.55;
    private const double MaximumDiameterRatio = 1.55;
    private const double MaximumCenterOffsetRatio = 0.45;
    private const double MaximumAxisRatio = 2.5;
    private const double MinimumContourAreaRatio = 0.12;
    private const double MaximumContourAreaRatio = 1.40;

    internal static IReadOnlyList<ShapeDetectionResult> RefineBgra32(byte[] pixels, int width, int height,
        int stride, IReadOnlyList<ShapeDetectionResult> matches)
    {
        if (matches.Count == 0) return matches;
        using Mat bgra = Mat.FromPixelData(height, width, MatType.CV_8UC4, pixels, stride);
        using var gray = new Mat();
        Cv2.CvtColor(bgra, gray, ColorConversionCodes.BGRA2GRAY);
        return RefineGrayFrame(gray, matches, CancellationToken.None);
    }

    internal static IReadOnlyList<ShapeDetectionResult> RefineGray8(byte[] pixels, int width, int height,
        int stride, IReadOnlyList<ShapeDetectionResult> matches, CancellationToken cancellationToken)
    {
        if (matches.Count == 0) return matches;
        using Mat gray = Mat.FromPixelData(height, width, MatType.CV_8UC1, pixels, stride);
        return RefineGrayFrame(gray, matches, cancellationToken);
    }

    private static IReadOnlyList<ShapeDetectionResult> RefineGrayFrame(Mat gray,
        IReadOnlyList<ShapeDetectionResult> matches, CancellationToken cancellationToken)
    {
        var refined = new ShapeDetectionResult[matches.Count];
        int nextIndex = -1;
        int workerCount = Math.Min(MaximumParallelCircleDetections, matches.Count);
        Task[] workers = new Task[workerCount];
        for (int worker = 0; worker < workerCount; worker++)
        {
            workers[worker] = Task.Run(() =>
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int index = Interlocked.Increment(ref nextIndex);
                    if (index >= matches.Count) return;

                    ShapeDetectionResult match = matches[index];
                    refined[index] = TryMeasureStamp(gray, match, cancellationToken, out var circle)
                        ? match with { Circle = circle }
                        : match;
                }
            }, CancellationToken.None);
        }

        Task.WhenAll(workers).GetAwaiter().GetResult();
        return refined;
    }

    private static bool TryMeasureStamp(Mat gray, ShapeDetectionResult match,
        CancellationToken cancellationToken, out ShapeCircleMeasurement? measurement)
    {
        measurement = null;
        if (match.Width <= 0 || match.Height <= 0) return false;

        int matchShortSide = Math.Min(match.Width, match.Height);
        int searchPadding = Math.Max(MinimumSearchPaddingPixels,
            (int)Math.Ceiling(matchShortSide * SearchPaddingRatio));
        int left = Math.Max(0, match.X - searchPadding);
        int top = Math.Max(0, match.Y - searchPadding);
        int right = Math.Min(gray.Width, match.X + match.Width + searchPadding);
        int bottom = Math.Min(gray.Height, match.Y + match.Height + searchPadding);
        int regionWidth = right - left;
        int regionHeight = bottom - top;
        if (regionWidth < 24 || regionHeight < 24) return false;

        using var cropped = new Mat(gray, new Rect(left, top, regionWidth, regionHeight));
        foreach (double workingLimit in new[] { 800.0, 500.0 })
        {
            cancellationToken.ThrowIfCancellationRequested();
            double scale = Math.Min(1, workingLimit / Math.Max(regionWidth, regionHeight));
            if (workingLimit < 800 && scale >= 1) break;
            if (!TryMeasureAtScale(cropped, match, left, top, scale, cancellationToken,
                    out EllipseMeasurement ellipse)) continue;

            measurement = new ShapeCircleMeasurement(
                left + ellipse.CenterX / ellipse.ScaleX,
                top + ellipse.CenterY / ellipse.ScaleY,
                ellipse.EquivalentDiameter / Math.Sqrt(ellipse.ScaleX * ellipse.ScaleY));
            return true;
        }

        return false;
    }

    private static bool TryMeasureAtScale(Mat cropped, ShapeDetectionResult match, int regionLeft,
        int regionTop, double requestedScale, CancellationToken cancellationToken,
        out EllipseMeasurement measurement)
    {
        measurement = default;
        using var resized = new Mat();
        Mat working = cropped;
        if (requestedScale < 1)
        {
            Cv2.Resize(cropped, resized, new Size(
                Math.Max(1, (int)Math.Round(cropped.Width * requestedScale)),
                Math.Max(1, (int)Math.Round(cropped.Height * requestedScale))),
                interpolation: InterpolationFlags.Area);
            working = resized;
        }

        double scaleX = (double)working.Width / cropped.Width;
        double scaleY = (double)working.Height / cropped.Height;
        double anchorX = (match.X + match.Width / 2.0 - regionLeft) * scaleX;
        double anchorY = (match.Y + match.Height / 2.0 - regionTop) * scaleY;
        double referenceSize = Math.Min(match.Width * scaleX, match.Height * scaleY);
        if (referenceSize < 12) return false;

        // Subtract a broad local-light estimate instead of assuming a pure white background.
        // Both a faint fuzzy stamp and an over-inked stamp become a positive local-darkness object.
        using var localBackground = new Mat();
        double backgroundSigma = Math.Max(5, referenceSize * 0.12);
        Cv2.GaussianBlur(working, localBackground, new Size(0, 0),
            backgroundSigma, backgroundSigma, BorderTypes.Reflect101);
        using var localDarkness = new Mat();
        Cv2.Subtract(localBackground, working, localDarkness);
        Cv2.MeanStdDev(localDarkness, out _, out Scalar darknessDeviation);
        if (darknessDeviation.Val0 < 0.5) return false;

        using var binary = new Mat();
        Cv2.Threshold(localDarkness, binary, 0, 255,
            ThresholdTypes.Binary | ThresholdTypes.Otsu);
        int morphologySize = Math.Max(3, (int)Math.Round(referenceSize * 0.025));
        if ((morphologySize & 1) == 0) morphologySize++;
        using var morphologyKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse,
            new Size(morphologySize, morphologySize));
        Cv2.MorphologyEx(binary, binary, MorphTypes.Close, morphologyKernel);
        cancellationToken.ThrowIfCancellationRequested();

        Cv2.FindContours(binary, out Point[][] contours, out _, RetrievalModes.External,
            ContourApproximationModes.ApproxNone);
        double referenceArea = referenceSize * referenceSize;
        double minimumArea = referenceArea * MinimumContourAreaRatio;
        double maximumArea = referenceArea * MaximumContourAreaRatio;
        double expectedDiameter = referenceSize * ExpectedDiameterRatio;
        RotatedRect? bestEllipse = null;
        double bestScore = double.PositiveInfinity;

        foreach (Point[] contour in contours)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (contour.Length < 5) continue;
            double contourArea = Math.Abs(Cv2.ContourArea(contour));
            if (contourArea < minimumArea || contourArea > maximumArea) continue;

            RotatedRect ellipse = Cv2.FitEllipse(contour);
            double minorAxis = Math.Min(ellipse.Size.Width, ellipse.Size.Height);
            double majorAxis = Math.Max(ellipse.Size.Width, ellipse.Size.Height);
            double equivalentDiameter = Math.Sqrt(minorAxis * majorAxis);
            if (!double.IsFinite(equivalentDiameter) || minorAxis <= 0 ||
                equivalentDiameter < referenceSize * MinimumDiameterRatio ||
                equivalentDiameter > referenceSize * MaximumDiameterRatio ||
                majorAxis / minorAxis > MaximumAxisRatio) continue;

            double centerDistance = Math.Sqrt(
                Math.Pow(ellipse.Center.X - anchorX, 2) +
                Math.Pow(ellipse.Center.Y - anchorY, 2));
            if (centerDistance > referenceSize * MaximumCenterOffsetRatio) continue;

            // Position dominates selection because template matching is already stable. Size is only
            // a soft tie-breaker, so ink spread and weak fuzzy edges are not rejected for being non-ideal.
            double sizeDifference = Math.Abs(Math.Log(equivalentDiameter / expectedDiameter));
            double score = centerDistance / referenceSize * 4 + sizeDifference * 0.35 -
                           Math.Min(0.25, contourArea / referenceArea) * 0.2;
            if (score >= bestScore) continue;
            bestScore = score;
            bestEllipse = ellipse;
        }

        if (bestEllipse is not { } selected) return false;
        measurement = new EllipseMeasurement(
            selected.Center.X,
            selected.Center.Y,
            Math.Sqrt(selected.Size.Width * selected.Size.Height),
            scaleX,
            scaleY);
        return true;
    }

    private readonly record struct EllipseMeasurement(
        double CenterX,
        double CenterY,
        double EquivalentDiameter,
        double ScaleX,
        double ScaleY);
}

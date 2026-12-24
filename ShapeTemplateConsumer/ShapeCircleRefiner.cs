using System.Runtime.InteropServices;
using System.Text;
using OpenCvSharp;

namespace ShapeTemplateIntegration;

/// <summary>
/// Runs the DICE calibration page's EDCircles and radial-caliper pipeline inside each
/// template match expanded by ten pixels on every side. The only fixed business choice is dark-inside polarity.
/// </summary>
internal static class ShapeCircleRefiner
{
    private const int SearchPaddingPixels = 10;
    private const int MaximumParallelCircleDetections = 4;
    private static readonly CircleDetectionOptions DetectionOptions = new(
        EdgeThreshold: 20,
        MinimumRadius: 0,
        MaximumRadius: 0,
        MedianKernel: 5,
        Polarity: CirclePolarity.DarkInside);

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

                    var match = matches[index];
                    refined[index] = TryMeasureCircle(gray, match, cancellationToken, out var circle)
                        ? match with { Circle = circle }
                        : match;
                }
            }, CancellationToken.None);
        }

        Task.WhenAll(workers).GetAwaiter().GetResult();
        return refined;
    }

    private static bool TryMeasureCircle(Mat gray, ShapeDetectionResult match,
        CancellationToken cancellationToken, out ShapeCircleMeasurement? measurement)
    {
        measurement = null;
        if (match.Width <= 0 || match.Height <= 0) return false;

        var left = Math.Max(0, match.X - SearchPaddingPixels);
        var top = Math.Max(0, match.Y - SearchPaddingPixels);
        var right = Math.Min(gray.Width, match.X + match.Width + SearchPaddingPixels);
        var bottom = Math.Min(gray.Height, match.Y + match.Height + SearchPaddingPixels);
        var regionWidth = right - left;
        var regionHeight = bottom - top;
        if (regionWidth < 16 || regionHeight < 16) return false;

        using var cropped = new Mat(gray, new Rect(left, top, regionWidth, regionHeight));
        foreach (var workingLimit in new[] { 800.0, 500.0 })
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scale = Math.Min(1, workingLimit / Math.Max(regionWidth, regionHeight));
            if (workingLimit < 800 && scale >= 1) break;
            var circle = DetectAtScale(cropped, regionWidth, regionHeight, DetectionOptions, scale, cancellationToken);
            if (circle is null) continue;
            measurement = new ShapeCircleMeasurement(
                left + circle.CenterX,
                top + circle.CenterY,
                circle.Radius * 2);
            return true;
        }

        return false;
    }

    private static DetectedCircle? DetectAtScale(Mat cropped, int regionWidth, int regionHeight,
        CircleDetectionOptions options, double scale, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (regionWidth * scale < 16 || regionHeight * scale < 16) return null;
        using var resized = new Mat();
        Mat working = cropped;
        if (scale < 1)
        {
            Cv2.Resize(cropped, resized, new Size(
                (int)Math.Round(regionWidth * scale),
                (int)Math.Round(regionHeight * scale)), interpolation: InterpolationFlags.Area);
            working = resized;
        }

        using var blurred = new Mat();
        Cv2.MedianBlur(working, blurred, options.MedianKernel);
        Cv2.MeanStdDev(blurred, out _, out var deviation);
        if (deviation.Val0 < 1) return null;

        using var gradientX = new Mat();
        using var gradientY = new Mat();
        Cv2.Sobel(blurred, gradientX, MatType.CV_32FC1, 1, 0);
        Cv2.Sobel(blurred, gradientY, MatType.CV_32FC1, 0, 1);

        var actualScale = (double)working.Width / regionWidth;
        var shortSide = Math.Min(working.Width, working.Height);
        var minimumRadius = options.MinimumRadius == 0
            ? Math.Max(4, shortSide / 12)
            : Math.Max(3, (int)Math.Round(options.MinimumRadius * actualScale));
        var maximumRadius = options.MaximumRadius == 0
            ? shortSide / 2 - 2
            : Math.Min(shortSide / 2 - 2, (int)Math.Round(options.MaximumRadius * actualScale));
        if (maximumRadius < minimumRadius) return null;

        var width = blurred.Width;
        var height = blurred.Height;
        var seeds = new NativeCircle[128];
        var error = new StringBuilder(2048);
        var count = FindEdCircles(blurred.Data, width, height, checked((int)blurred.Step()),
            minimumRadius, maximumRadius, seeds, seeds.Length, error, error.Capacity);
        cancellationToken.ThrowIfCancellationRequested();
        if (count < 0 || count > seeds.Length)
            throw new InvalidOperationException($"EDCircles 检测失败：{error}");
        DetectedCircle? best = null;
        var bestScore = double.NegativeInfinity;
        foreach (var seed in seeds.Take(count))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryFitCircle(gradientX, gradientY, seed, minimumRadius, maximumRadius,
                    options.EdgeThreshold, options.Polarity, cancellationToken, out var centerX, out var centerY,
                    out var radius, out var score) || score <= bestScore) continue;

            bestScore = score;
            best = new DetectedCircle(
                centerX / actualScale,
                centerY / ((double)working.Height / regionHeight),
                radius / actualScale);
        }

        return best;
    }

    private static bool TryFitCircle(Mat gradientX, Mat gradientY, NativeCircle seed,
        int minimumRadius, int maximumRadius, double edgeThreshold, CirclePolarity polarity,
        CancellationToken cancellationToken,
        out double centerX, out double centerY, out double radius, out double score)
    {
        centerX = centerY = radius = score = 0;
        var brightPoints = new List<(double X, double Y)>();
        var darkPoints = new List<(double X, double Y)>();
        const int sampleCount = 96;
        var originX = seed.CenterX;
        var originY = seed.CenterY;
        var tolerance = Math.Max(3, (int)Math.Ceiling(seed.Radius * 0.15));
        var fromRadius = Math.Max(minimumRadius, (int)Math.Floor(seed.Radius) - tolerance);
        var toRadius = Math.Min(maximumRadius, (int)Math.Ceiling(seed.Radius) + tolerance);
        for (var sample = 0; sample < sampleCount; sample++)
        {
            if ((sample & 15) == 0) cancellationToken.ThrowIfCancellationRequested();
            var angle = 2 * Math.PI * sample / sampleCount;
            var cosine = Math.Cos(angle);
            var sine = Math.Sin(angle);
            if (polarity != CirclePolarity.DarkInside &&
                TryFindEdge(gradientX, gradientY, originX, originY, cosine, sine,
                    fromRadius, toRadius, edgeThreshold, -1, out var brightPoint)) brightPoints.Add(brightPoint);
            if (polarity != CirclePolarity.BrightInside &&
                TryFindEdge(gradientX, gradientY, originX, originY, cosine, sine,
                    fromRadius, toRadius, edgeThreshold, 1, out var darkPoint)) darkPoints.Add(darkPoint);
        }

        foreach (var points in new[] { brightPoints, darkPoints })
        {
            if (points.Count < sampleCount * 0.5 ||
                !TryFitCircleWithTrimmedOutliers(points, sampleCount, out var inliers,
                    out var fittedX, out var fittedY, out var fittedRadius, out var residual)) continue;

            if (inliers.Count < sampleCount * 0.5 ||
                fittedRadius < minimumRadius || fittedRadius > maximumRadius ||
                residual > Math.Max(2.5, fittedRadius * 0.06) ||
                !HasAngularCoverage(inliers, fittedX, fittedY) ||
                Math.Abs(fittedX - originX) > tolerance ||
                Math.Abs(fittedY - originY) > tolerance ||
                fittedX - fittedRadius < 2 || fittedY - fittedRadius < 2 ||
                fittedX + fittedRadius >= gradientX.Width - 2 ||
                fittedY + fittedRadius >= gradientY.Height - 2) continue;

            var candidateScore = (double)inliers.Count / sampleCount / (1 + residual);
            if (candidateScore <= score) continue;
            score = candidateScore;
            centerX = fittedX;
            centerY = fittedY;
            radius = fittedRadius;
        }

        return score > 0;
    }

    private static bool TryFitCircleWithTrimmedOutliers(
        IReadOnlyList<(double X, double Y)> points, int sampleCount,
        out List<(double X, double Y)> inliers,
        out double centerX, out double centerY, out double radius, out double residual)
    {
        inliers = points.ToList();
        centerX = centerY = radius = residual = 0;
        if (inliers.Count < sampleCount * 0.5 ||
            !TryFitPoints(inliers, out centerX, out centerY, out radius, out residual)) return false;

        // A single locally flattened arc is a structured outlier, not a reason to
        // discard the whole circle. Refit after removing only the worst residuals;
        // keep at least half of the 96 radial samples so a large valid arc remains
        // sufficient to determine a stable center.
        int minimumInliers = (int)Math.Ceiling(sampleCount * 0.5);
        int targetInliers = Math.Max(minimumInliers,
            (int)Math.Ceiling(points.Count * 0.7));
        for (int iteration = 0; iteration < 3; iteration++)
        {
            double currentCenterX = centerX;
            double currentCenterY = centerY;
            double currentRadius = radius;
            var residuals = inliers
                .Select(point => (Point: point, Residual: Math.Abs(
                    Math.Sqrt(Math.Pow(point.X - currentCenterX, 2) +
                              Math.Pow(point.Y - currentCenterY, 2)) - currentRadius)))
                .OrderBy(value => value.Residual)
                .ToList();
            if (residuals.Count <= targetInliers) break;

            double median = residuals[residuals.Count / 2].Residual;
            var deviations = residuals
                .Select(value => Math.Abs(value.Residual - median))
                .OrderBy(value => value)
                .ToArray();
            double mad = deviations[deviations.Length / 2];
            double residualLimit = Math.Max(2.5,
                Math.Max(radius * 0.06, median + mad * 3));
            var next = residuals
                .Where(value => value.Residual <= residualLimit)
                .Select(value => value.Point)
                .ToList();
            if (next.Count < minimumInliers || next.Count == inliers.Count) break;
            inliers = next;
            if (!TryFitPoints(inliers, out centerX, out centerY, out radius, out residual)) return false;
        }

        return inliers.Count >= minimumInliers &&
            TryFitPoints(inliers, out centerX, out centerY, out radius, out residual);
    }

    private static bool HasAngularCoverage(IReadOnlyList<(double X, double Y)> points,
        double centerX, double centerY)
    {
        const int sectors = 12;
        var occupied = new bool[sectors];
        foreach (var point in points)
        {
            var angle = Math.Atan2(point.Y - centerY, point.X - centerX);
            var index = (int)Math.Floor((angle + Math.PI) * sectors / (2 * Math.PI));
            occupied[Math.Clamp(index, 0, sectors - 1)] = true;
        }

        return occupied.Count(value => value) >= 8;
    }

    private static bool TryFindEdge(Mat gradientX, Mat gradientY, double originX, double originY,
        double cosine, double sine, int minimumRadius, int maximumRadius, double threshold, int direction,
        out (double X, double Y) point)
    {
        point = default;
        var strongest = threshold;
        var bestRadius = -1;
        for (var distance = minimumRadius; distance <= maximumRadius; distance++)
        {
            var x = (int)Math.Round(originX + cosine * distance);
            var y = (int)Math.Round(originY + sine * distance);
            if (x < 2 || y < 2 || x >= gradientX.Width - 2 || y >= gradientX.Height - 2) continue;
            var strength = ProjectedGradient(gradientX, gradientY, x, y, cosine, sine, direction);
            if (strength <= strongest) continue;
            strongest = strength;
            bestRadius = distance;
        }

        if (bestRadius < 0) return false;
        var refinedRadius = (double)bestRadius;
        if (bestRadius > minimumRadius && bestRadius < maximumRadius)
        {
            var beforeX = (int)Math.Round(originX + cosine * (bestRadius - 1));
            var beforeY = (int)Math.Round(originY + sine * (bestRadius - 1));
            var afterX = (int)Math.Round(originX + cosine * (bestRadius + 1));
            var afterY = (int)Math.Round(originY + sine * (bestRadius + 1));
            if ((uint)beforeX < (uint)gradientX.Width && (uint)beforeY < (uint)gradientX.Height &&
                (uint)afterX < (uint)gradientX.Width && (uint)afterY < (uint)gradientX.Height)
            {
                var before = ProjectedGradient(gradientX, gradientY, beforeX, beforeY, cosine, sine, direction);
                var after = ProjectedGradient(gradientX, gradientY, afterX, afterY, cosine, sine, direction);
                var denominator = before - 2 * strongest + after;
                if (denominator < -1e-6)
                    refinedRadius += Math.Clamp(0.5 * (before - after) / denominator, -0.5, 0.5);
            }
        }

        point = (originX + refinedRadius * cosine, originY + refinedRadius * sine);
        return true;
    }

    private static double ProjectedGradient(Mat gradientX, Mat gradientY, int x, int y,
        double cosine, double sine, int direction) =>
        direction * (gradientX.At<float>(y, x) * cosine + gradientY.At<float>(y, x) * sine);

    private static bool TryFitPoints(IReadOnlyList<(double X, double Y)> points,
        out double centerX, out double centerY, out double radius, out double residual)
    {
        centerX = centerY = radius = residual = 0;

        var meanX = points.Average(point => point.X);
        var meanY = points.Average(point => point.Y);
        double xx = 0, xy = 0, yy = 0, xb = 0, yb = 0;
        foreach (var point in points)
        {
            var deltaX = point.X - meanX;
            var deltaY = point.Y - meanY;
            var squared = deltaX * deltaX + deltaY * deltaY;
            xx += deltaX * deltaX;
            xy += deltaX * deltaY;
            yy += deltaY * deltaY;
            xb += deltaX * squared;
            yb += deltaY * squared;
        }

        var determinant = xx * yy - xy * xy;
        if (determinant < 1e-6) return false;
        centerX = meanX + (xb * yy - yb * xy) / (2 * determinant);
        centerY = meanY + (yb * xx - xb * xy) / (2 * determinant);
        var fittedCenterX = centerX;
        var fittedCenterY = centerY;
        radius = points.Average(point => Math.Sqrt(
            Math.Pow(point.X - fittedCenterX, 2) + Math.Pow(point.Y - fittedCenterY, 2)));
        var fittedRadius = radius;
        residual = Math.Sqrt(points.Average(point => Math.Pow(
            Math.Sqrt(Math.Pow(point.X - fittedCenterX, 2) + Math.Pow(point.Y - fittedCenterY, 2)) - fittedRadius, 2)));
        return double.IsFinite(centerX) && double.IsFinite(centerY) &&
            double.IsFinite(radius) && double.IsFinite(residual);
    }

    private enum CirclePolarity { Automatic, BrightInside, DarkInside }

    private sealed record CircleDetectionOptions(
        double EdgeThreshold,
        int MinimumRadius,
        int MaximumRadius,
        int MedianKernel,
        CirclePolarity Polarity);

    private sealed record DetectedCircle(double CenterX, double CenterY, double Radius);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeCircle
    {
        public double CenterX;
        public double CenterY;
        public double Radius;
    }

    [DllImport("ShapeTemplateNative", EntryPoint = "ed_find_circles", CallingConvention = CallingConvention.Cdecl)]
    private static extern int FindEdCircles(IntPtr pixels, int width, int height, int stride,
        double minimumRadius, double maximumRadius, [Out] NativeCircle[] output, int capacity,
        StringBuilder error, int errorCapacity);
}

using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DICE.DisplacementMeasurement;

public sealed record ShapeSearchOptions(float MinimumAngle, float MaximumAngle, float AngleStep, float MinimumScale, float MaximumScale, float ScaleStep, float Threshold, float Overlap);
public sealed record ShapeResult(int X, int Y, int Width, int Height, float Angle, float Scale, float Score);
public sealed record ShapeSearchProgress(bool Training, int Completed, int Total);
public sealed record ShapeSearchAttempt(bool TemplateReady, IReadOnlyList<ShapeResult> Matches, string? TrainingError);

public sealed class ShapeMatchingService : IDisposable
{
    private const int MaximumTrainingSide = 8192;
    private IntPtr detector;
    private string? templateKey;

    public static bool TryGetTrainingLimit(Int32Rect selection, float maximumScale, out double maximumAllowedScale)
    {
        double diagonal = Math.Sqrt((double)selection.Width * selection.Width + (double)selection.Height * selection.Height);
        maximumAllowedScale = (MaximumTrainingSide - 32) / diagonal;
        return Math.Ceiling(diagonal * maximumScale / 2) * 2 + 32 <= MaximumTrainingSide;
    }

    public ShapeSearchAttempt TrySearch(BitmapSource reference, Int32Rect selection, BitmapSource target, ShapeSearchOptions options, string key, Int32Rect? mask,
        CancellationToken cancellationToken, IProgress<ShapeSearchProgress> progress)
    {
        TrainingAttempt training = EnsureTrained(reference, selection, options, key, cancellationToken, progress);
        if (!training.Ready) return new ShapeSearchAttempt(false, [], training.Error);
        return new ShapeSearchAttempt(true, SearchTrained(target, options, mask, cancellationToken, progress), null);
    }

    private IReadOnlyList<ShapeResult> SearchTrained(BitmapSource target, ShapeSearchOptions options, Int32Rect? mask,
        CancellationToken cancellationToken, IProgress<ShapeSearchProgress> progress)
    {
        if (cancellationToken.IsCancellationRequested) return [];
        progress.Report(new ShapeSearchProgress(false, 0, 0));
        var matches = new NativeMatch[1000];
        var matchError = new StringBuilder(2048);
        var area = mask ?? new Int32Rect(0, 0, target.PixelWidth, target.PixelHeight);
        int count = ShapeMatch(detector, GetPixels(target), target.PixelWidth, target.PixelHeight, target.PixelWidth,
            options.Threshold, options.Overlap, area.X, area.Y, area.Width, area.Height, matches, matches.Length, matchError, matchError.Capacity);
        if (cancellationToken.IsCancellationRequested) return [];
        if (count < 0) throw new InvalidOperationException($"形状检测失败：{matchError}");
        return matches.Take(count).Select(match => new ShapeResult(match.X, match.Y, match.Width, match.Height, match.Angle, match.Scale, match.Score)).ToArray();
    }

    private TrainingAttempt EnsureTrained(BitmapSource reference, Int32Rect selection, ShapeSearchOptions options, string key,
        CancellationToken cancellationToken, IProgress<ShapeSearchProgress> progress)
    {
        if (cancellationToken.IsCancellationRequested) return new TrainingAttempt(false, null);
        if (detector != IntPtr.Zero && templateKey == key) return new TrainingAttempt(true, null);

        Dispose();
        if (cancellationToken.IsCancellationRequested) return new TrainingAttempt(false, null);
        var template = new CroppedBitmap(reference, selection);
        var pixels = GetPixels(template);
        if (cancellationToken.IsCancellationRequested) return new TrainingAttempt(false, null);
        var error = new StringBuilder(2048);
        ShapeProgressCallback callback = (completed, total) =>
        {
            if (completed == total || completed % Math.Max(1, total / 100) == 0)
                progress.Report(new ShapeSearchProgress(true, completed, total));
            return cancellationToken.IsCancellationRequested ? 0 : 1;
        };
        detector = ShapeCreate(pixels, template.PixelWidth, template.PixelHeight, template.PixelWidth, options.MinimumAngle,
            options.MaximumAngle, options.AngleStep, options.MinimumScale, options.MaximumScale, options.ScaleStep,
            callback, error, error.Capacity);
        if (cancellationToken.IsCancellationRequested) return new TrainingAttempt(false, null);
        if (detector == IntPtr.Zero) return new TrainingAttempt(false, error.ToString());
        templateKey = key;
        return new TrainingAttempt(true, null);
    }

    private static byte[] GetPixels(BitmapSource source)
    {
        var gray = new FormatConvertedBitmap(source, PixelFormats.Gray8, null, 0);
        var pixels = new byte[gray.PixelWidth * gray.PixelHeight];
        gray.CopyPixels(pixels, gray.PixelWidth, 0);
        return pixels;
    }

    public void Dispose()
    {
        if (detector != IntPtr.Zero) ShapeDestroy(detector);
        detector = IntPtr.Zero;
        templateKey = null;
    }

    private sealed record TrainingAttempt(bool Ready, string? Error);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMatch { public int X, Y, Width, Height; public float Angle, Scale, Score; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ShapeProgressCallback(int completed, int total);
    [DllImport("DiceShapeMatching", EntryPoint = "shape_create", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr ShapeCreate(byte[] pixels, int width, int height, int stride, float minimumAngle, float maximumAngle, float angleStep, float minimumScale, float maximumScale, float scaleStep, ShapeProgressCallback callback, StringBuilder error, int errorCapacity);
    [DllImport("DiceShapeMatching", EntryPoint = "shape_match", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ShapeMatch(IntPtr detector, byte[] pixels, int width, int height, int stride, float threshold, float overlap,
        int maskX, int maskY, int maskWidth, int maskHeight, [Out] NativeMatch[] output, int capacity, StringBuilder error, int errorCapacity);
    [DllImport("DiceShapeMatching", EntryPoint = "shape_destroy", CallingConvention = CallingConvention.Cdecl)]
    private static extern void ShapeDestroy(IntPtr detector);
}

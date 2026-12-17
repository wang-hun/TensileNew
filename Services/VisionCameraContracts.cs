using System.Buffers;
using System.Diagnostics;
using System.Windows.Media.Imaging;
using TensileNeW.Models;

namespace TensileNeW.Services;

public sealed record VisionCameraDevice(string Id, string DisplayName);

public sealed record VisionCameraParameters(double Exposure, double Gain);

public sealed record VisionCameraPreferences(
    string DeviceId,
    string DeviceName,
    string SavePath,
    double SaveIntervalSeconds = SettingModel.DefaultVisionCameraSaveIntervalSeconds);

public sealed class VisionCameraGray8Frame : IDisposable
{
    private byte[]? _pixels;
    private int _referenceCount = 1;

    private VisionCameraGray8Frame(int width, int height, int stride)
    {
        Width = width;
        Height = height;
        Stride = stride;
        _pixels = ArrayPool<byte>.Shared.Rent(checked(stride * height));
        CapturedTimestamp = Stopwatch.GetTimestamp();
    }

    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public long CapturedTimestamp { get; }
    public byte[] Pixels => Volatile.Read(ref _pixels)
        ?? throw new ObjectDisposedException(nameof(VisionCameraGray8Frame));

    internal static VisionCameraGray8Frame Rent(int width, int height, int stride) =>
        new(width, height, stride);

    public bool TryAddReference()
    {
        int count;
        do
        {
            count = Volatile.Read(ref _referenceCount);
            if (count == 0) return false;
        } while (Interlocked.CompareExchange(ref _referenceCount, count + 1, count) != count);
        return true;
    }

    public void Dispose()
    {
        int count;
        do
        {
            count = Volatile.Read(ref _referenceCount);
            if (count == 0) return;
        } while (Interlocked.CompareExchange(ref _referenceCount, count - 1, count) != count);
        if (count != 1) return;
        byte[]? pixels = Interlocked.Exchange(ref _pixels, null);
        if (pixels is not null) ArrayPool<byte>.Shared.Return(pixels);
    }
}

public sealed class VisionCameraFrameEventArgs(BitmapSource image, VisionCameraGray8Frame gray8Frame) : EventArgs
{
    public BitmapSource Image { get; } = image;
    /// <summary>
    /// Managed ArrayPool copy detached from the vendor SDK frame. Only valid during the callback unless the
    /// consumer first calls TryAddReference(); retaining it never holds an SDK image or camera stream lock.
    /// </summary>
    public VisionCameraGray8Frame Gray8Frame { get; } = gray8Frame;
}

public sealed class VisionCameraErrorEventArgs(string message) : EventArgs
{
    public string Message { get; } = message;
}

public interface IVisionCameraService : IAsyncDisposable
{
    event EventHandler<VisionCameraFrameEventArgs>? FrameArrived;
    event EventHandler<VisionCameraErrorEventArgs>? CaptureFailed;
    bool IsConnected { get; }
    bool IsCapturing { get; }
    Task<IReadOnlyList<VisionCameraDevice>> EnumerateDevicesAsync(CancellationToken cancellationToken = default);
    Task ConnectAsync(string deviceId, CancellationToken cancellationToken = default);
    Task StartCaptureAsync(CancellationToken cancellationToken = default);
    Task StopCaptureAsync(CancellationToken cancellationToken = default);
    Task<VisionCameraParameters> GetParametersAsync(CancellationToken cancellationToken = default);
    Task SetParametersAsync(double exposure, double gain, CancellationToken cancellationToken = default);
}

public interface IVisionCameraServiceFactory
{
    IVisionCameraService Create();
}

public interface IVisionCameraNativeImageSaver
{
    Task SaveFrameAsync(string filePath, CancellationToken cancellationToken = default);
}

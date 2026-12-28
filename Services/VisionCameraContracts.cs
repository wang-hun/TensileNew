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

    public void Dispose()
    {
        byte[]? pixels = Interlocked.Exchange(ref _pixels, null);
        if (pixels is not null) ArrayPool<byte>.Shared.Return(pixels);
    }
}

public sealed class VisionCameraFrameEventArgs(BitmapSource? image, VisionCameraGray8Frame? gray8Snapshot) : EventArgs, IDisposable
{
    private VisionCameraGray8Frame? _gray8Snapshot = gray8Snapshot;
    public BitmapSource? Image { get; } = image;
    /// <summary>
    /// Optional, one-shot copy of the SDK's original MONO8 bytes, created only for an explicit snapshot request.
    /// Ownership transfers to the consumer when taken; this object disposes an unclaimed snapshot.
    /// </summary>
    public VisionCameraGray8Frame? TakeGray8Snapshot() => Interlocked.Exchange(ref _gray8Snapshot, null);

    public void Dispose() => Interlocked.Exchange(ref _gray8Snapshot, null)?.Dispose();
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
    /// <summary>
    /// Queries the SDK's device-presence state on the camera worker thread.
    /// A false result means the current handle is no longer usable and the
    /// implementation has released its disconnected resources.
    /// </summary>
    Task<bool> CheckConnectionAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<VisionCameraDevice>> EnumerateDevicesAsync(CancellationToken cancellationToken = default);
    Task ConnectAsync(string deviceId, CancellationToken cancellationToken = default);
    Task ReconnectAsync(string deviceId, CancellationToken cancellationToken = default);
    Task StartCaptureAsync(CancellationToken cancellationToken = default);
    Task StopCaptureAsync(CancellationToken cancellationToken = default);
    bool TryRequestGray8Snapshot();
    void CancelGray8SnapshotRequest();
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

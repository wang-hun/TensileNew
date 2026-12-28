using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MVSDK_Net;
using NLog;

namespace TensileNeW.Services;

public sealed class MvsCameraSdkServiceFactory : IVisionCameraServiceFactory
{
    public IVisionCameraService Create() => new MvsCameraSdkService();
}

public sealed class MvsCameraSdkService : IVisionCameraService
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private readonly BlockingCollection<Action> _commands = new();
    private readonly MyCamera _camera = new();
    private readonly Thread _workerThread;
    private volatile bool _connected;
    private volatile bool _capturing;
    private volatile bool _disposed;
    private int _gray8SnapshotRequested;
    private bool _handle;
    private bool _grabberStarted;
    private string? _connectedDeviceId;

    public event EventHandler<VisionCameraFrameEventArgs>? FrameArrived;
    public event EventHandler<VisionCameraErrorEventArgs>? CaptureFailed;
    public bool IsConnected => _connected;
    public bool IsCapturing => _capturing;

    public MvsCameraSdkService()
    {
        _workerThread = new Thread(CameraWorkerLoop)
        {
            IsBackground = true,
            Name = "MVS camera worker"
        };
        _workerThread.Start();
    }

    public Task<IReadOnlyList<VisionCameraDevice>> EnumerateDevicesAsync(CancellationToken ct = default) =>
        RunOnWorkerAsync(EnumerateDevicesCore, ct);

    public Task<bool> CheckConnectionAsync(CancellationToken ct = default) => RunOnWorkerAsync(() =>
    {
        if (!_connected || !_handle)
        {
            return false;
        }

        // MVS documents IMV_IsOpen as false both for a closed handle and for
        // a camera that has gone offline.  It is the SDK-level health signal;
        // do not infer liveness from the last received frame.
        bool isOpen;
        try
        {
            isOpen = _camera.IMV_IsOpen();
        }
        catch (Exception exception)
        {
            Logger.Warn(exception, "华睿相机连接状态查询失败；设备序列号：{0}", _connectedDeviceId);
            isOpen = false;
        }

        if (!isOpen)
        {
            MarkDisconnectedCore();
        }

        return isOpen;
    }, ct);

    public Task ConnectAsync(string deviceId, CancellationToken ct = default) => RunOnWorkerAsync(() =>
    {
        if (_capturing && !string.Equals(_connectedDeviceId, deviceId, StringComparison.Ordinal)) StopCaptureCore();
        if (_connected && string.Equals(_connectedDeviceId, deviceId, StringComparison.Ordinal)) return;
        DisconnectCore();
        ConnectCore(deviceId);
    }, ct);

    public Task ReconnectAsync(string deviceId, CancellationToken ct = default) => RunOnWorkerAsync(() =>
    {
        DisconnectCore();
        ConnectCore(deviceId);
    }, ct);

    private void ConnectCore(string deviceId)
    {
        if (_connected)
        {
            Check(_camera.IMV_Close(), "断开相机");
            _connected = false;
            _connectedDeviceId = null;
        }
        if (_handle)
        {
            Check(_camera.IMV_DestroyHandle(), "释放相机句柄");
            _handle = false;
        }

        IReadOnlyList<VisionCameraDevice> devices = EnumerateDevicesCore();
        int selectedIndex = -1;
        for (int index = 0; index < devices.Count; index++)
        {
            if (string.Equals(devices[index].Id, deviceId, StringComparison.Ordinal))
            {
                selectedIndex = index;
                break;
            }
        }
        if (selectedIndex < 0) throw new InvalidOperationException("未找到所选相机，请刷新设备列表。");

        Check(_camera.IMV_CreateHandle(IMVDefine.IMV_ECreateHandleMode.modeByIndex, selectedIndex), "创建相机句柄");
        _handle = true;
        try
        {
            Check(_camera.IMV_Open(), "连接相机");
            _connected = true;
            _connectedDeviceId = deviceId;
        }
        catch
        {
            _camera.IMV_DestroyHandle();
            _handle = false;
            throw;
        }
    }

    public Task StartCaptureAsync(CancellationToken ct = default) => RunOnWorkerAsync(() =>
    {
        if (!_connected) throw new InvalidOperationException("请先连接相机。");
        if (_capturing) return;
        Check(_camera.IMV_StartGrabbing(), "开始采集");
        _grabberStarted = true;
        _capturing = true;
    }, ct);

    public Task StopCaptureAsync(CancellationToken ct = default) => RunOnWorkerAsync(StopCaptureCore, ct);

    public bool TryRequestGray8Snapshot() => _capturing && !_disposed &&
        Interlocked.CompareExchange(ref _gray8SnapshotRequested, 1, 0) == 0;

    public void CancelGray8SnapshotRequest() => Interlocked.Exchange(ref _gray8SnapshotRequested, 0);

    public Task<VisionCameraParameters> GetParametersAsync(CancellationToken ct = default) => RunOnWorkerAsync(() =>
    {
        if (!_connected) throw new InvalidOperationException("相机尚未连接。");
        double exposure = 0;
        double gain = 0;
        Check(_camera.IMV_GetDoubleFeatureValue("ExposureTime", ref exposure), "读取曝光");
        Check(_camera.IMV_GetDoubleFeatureValue("GainRaw", ref gain), "读取增益");
        return new VisionCameraParameters(exposure, gain);
    }, ct);

    public Task SetParametersAsync(double exposure, double gain, CancellationToken ct = default) => RunOnWorkerAsync(() =>
    {
        if (!_connected) throw new InvalidOperationException("相机尚未连接。");
        Check(_camera.IMV_SetDoubleFeatureValue("ExposureTime", exposure), "设置曝光");
        Check(_camera.IMV_SetDoubleFeatureValue("GainRaw", gain), "设置增益");
    }, ct);

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        try
        {
            await RunOnWorkerAsync(() =>
            {
                StopCaptureCore();
                if (_connected) Check(_camera.IMV_Close(), "断开相机");
                _connected = false;
                _connectedDeviceId = null;
                if (_handle) Check(_camera.IMV_DestroyHandle(), "释放相机句柄");
                _handle = false;
            }).ConfigureAwait(false);
        }
        finally
        {
            _disposed = true;
            _commands.CompleteAdding();
            await Task.Run(_workerThread.Join).ConfigureAwait(false);
            _commands.Dispose();
        }
    }

    private Task RunOnWorkerAsync(Action operation, CancellationToken ct = default) =>
        RunOnWorkerAsync(() =>
        {
            operation();
            return true;
        }, ct);

    private Task<T> RunOnWorkerAsync<T>(Func<T> operation, CancellationToken ct = default)
    {
        if (_disposed) return Task.FromException<T>(new ObjectDisposedException(nameof(MvsCameraSdkService)));
        ct.ThrowIfCancellationRequested();
        TaskCompletionSource<T> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _commands.Add(() =>
            {
                if (ct.IsCancellationRequested)
                {
                    completion.TrySetCanceled(ct);
                    return;
                }
                try
                {
                    completion.TrySetResult(operation());
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            });
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
        return completion.Task;
    }

    private void CameraWorkerLoop()
    {
            while (true)
            {
                if (_commands.TryTake(out Action? command))
                {
                    command();
                    continue;
                }
                if (_commands.IsCompleted) break;
                if (!_capturing)
                {
                    try
                    {
                        command = _commands.Take();
                        command();
                    }
                    catch (InvalidOperationException) when (_commands.IsCompleted)
                    {
                        break;
                    }
                    continue;
                }

                try
                {
                    CaptureOneFrame();
                }
                catch (Exception exception)
                {
                    _capturing = false;
                    Logger.Error(exception, "华睿相机实时采集失败；设备序列号：{0}", _connectedDeviceId);
                    try { CaptureFailed?.Invoke(this, new VisionCameraErrorEventArgs(exception.Message)); }
                    catch { }
                }
            }
    }

    private IReadOnlyList<VisionCameraDevice> EnumerateDevicesCore()
    {
        IMVDefine.IMV_DeviceList list = new();
        Check(MyCamera.IMV_EnumDevices(ref list, (uint)IMVDefine.IMV_EInterfaceType.interfaceTypeAll), "枚举相机");
        List<VisionCameraDevice> result = new();
        int size = Marshal.SizeOf(typeof(IMVDefine.IMV_DeviceInfo));
        for (int index = 0; index < list.nDevNum; index++)
        {
            IMVDefine.IMV_DeviceInfo info = Marshal.PtrToStructure<IMVDefine.IMV_DeviceInfo>(list.pDevInfo + index * size);
            string serialNumber = info.serialNumber?.Trim() ?? string.Empty;
            string deviceId = string.IsNullOrWhiteSpace(serialNumber) ? $"index:{index}" : serialNumber;
            string displayName = string.IsNullOrWhiteSpace(serialNumber)
                ? info.cameraName
                : $"{info.cameraName}（序列号：{serialNumber}）";
            result.Add(new(deviceId, displayName));
        }
        return result;
    }

    private void CaptureOneFrame()
    {
        IMVDefine.IMV_Frame frame = new();
        if (_camera.IMV_GetFrame(ref frame, 50) != IMVDefine.IMV_OK) return;
        VisionCameraGray8Frame? snapshot = null;
        try
        {
            int width = checked((int)frame.frameInfo.width);
            int height = checked((int)frame.frameInfo.height);
            int stride = checked(width + (int)frame.frameInfo.paddingX);
            if (width <= 0 || height <= 0 || stride < width)
                throw new InvalidOperationException("MVS SDK 返回的 MONO8 帧宽度、高度或行步长无效。");
            int length = checked(stride * height);
            if ((long)frame.frameInfo.size < length)
                throw new InvalidOperationException(
                    $"MVS SDK 帧数据不足：width={width}, height={height}, stride={stride}, frameBytes={frame.frameInfo.size}。");
            if (frame.frameInfo.pixelFormat != IMVDefine.IMV_EPixelType.gvspPixelMono8)
                throw new InvalidOperationException(
                    $"相机输出格式为 {frame.frameInfo.pixelFormat}，实时识别只接受 SDK 原始 MONO8，不执行像素格式转换。");

            bool snapshotRequested = Interlocked.Exchange(ref _gray8SnapshotRequested, 0) == 1;
            if (snapshotRequested)
            {
                snapshot = VisionCameraGray8Frame.Rent(width, height, stride);
                Marshal.Copy(frame.pData, snapshot.Pixels, 0, length);
            }

            BitmapSource image;
            IntPtr imageBuffer = frame.pData;
            GCHandle? pinnedSnapshot = snapshotRequested ? GCHandle.Alloc(snapshot!.Pixels, GCHandleType.Pinned) : null;
            if (pinnedSnapshot is { } pinned) imageBuffer = pinned.AddrOfPinnedObject();
            try
            {
                image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null,
                    imageBuffer, length, stride);
                image.Freeze();
            }
            finally { pinnedSnapshot?.Free(); }

            using VisionCameraFrameEventArgs eventArgs = new(image, snapshot);
            snapshot = null;
            FrameArrived?.Invoke(this, eventArgs);
        }
        finally
        {
            _camera.IMV_ReleaseFrame(ref frame);
            snapshot?.Dispose();
        }
    }

    private void StopCaptureCore()
    {
        CancelGray8SnapshotRequest();
        if (!_grabberStarted) return;
        _capturing = false;
        Check(_camera.IMV_StopGrabbing(), "结束采集");
        _grabberStarted = false;
    }

    private void DisconnectCore()
    {
        CancelGray8SnapshotRequest();
        try
        {
            if (_grabberStarted)
            {
                try { StopCaptureCore(); }
                catch (Exception exception) { Logger.Warn(exception, "重连华睿相机前停止采集失败"); }
            }

            if (_connected)
            {
                try { Check(_camera.IMV_Close(), "断开相机"); }
                catch (Exception exception) { Logger.Warn(exception, "重连华睿相机前关闭连接失败"); }
            }
        }
        finally
        {
            _capturing = false;
            _grabberStarted = false;
            _connected = false;
            _connectedDeviceId = null;
            if (_handle)
            {
                try { Check(_camera.IMV_DestroyHandle(), "释放相机句柄"); }
                catch (Exception exception) { Logger.Warn(exception, "重连华睿相机前释放句柄失败"); }
                finally { _handle = false; }
            }
        }
    }

    private void MarkDisconnectedCore()
    {
        CancelGray8SnapshotRequest();
        _capturing = false;
        _grabberStarted = false;
        _connected = false;
        _connectedDeviceId = null;
        if (_handle)
        {
            try { _camera.IMV_DestroyHandle(); }
            catch (Exception exception) { Logger.Warn(exception, "释放掉线的华睿相机句柄失败"); }
            finally { _handle = false; }
        }
    }

    private void Check(int result, string action)
    {
        if (result != IMVDefine.IMV_OK) throw new InvalidOperationException($"{action}失败，SDK 错误码：{result}。");
    }
}

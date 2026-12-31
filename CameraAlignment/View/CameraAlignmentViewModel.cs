using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DICE.Services;

namespace DICE.CameraAlignment;

public sealed partial class CameraAlignmentViewModel : ObservableObject, IAsyncDisposable
{
    private readonly ICameraAlignmentSettingsService _settingsService;
    private readonly IFolderPicker _folderPicker;
    private readonly VisionImageSaveQueue _imageSaveQueue;
    private readonly DispatcherTimer _parameterTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _continuousSaveTimer = new();
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly object _frameLock = new();
    private CameraAlignmentSettings _settings;
    private IVisionCameraService? _cameraService;
    private BitmapSource? _latestCapturedImage;
    private string? _connectedDeviceId;
    private bool _initialized;
    private bool _disposed;
    private bool _isBusy;
    private bool _isConnected;
    private bool _isCapturing;
    private bool _isContinuousSaving;
    private bool _singleSavePending;
    private bool _continuousSavePending;
    private bool _parameterReadPending;
    private bool _updatingParameterText;
    private bool _parametersEdited;
    private VisionCameraDevice? _selectedDevice;
    private BitmapSource? _displayImage;
    private string _connectionStatus = "等待查找大恒相机";
    private string _status = string.Empty;
    private string _saveStatus = string.Empty;
    private string _exposure;
    private string _gain;
    private string _savePath;
    private string _saveIntervalSeconds;
    private bool _applyParametersAfterConnecting;

    public CameraAlignmentViewModel(
        ICameraAlignmentSettingsService settingsService,
        IFolderPicker folderPicker,
        ICameraRecognitionService? recognitionService = null,
        ICameraTemplateEditor? templateEditor = null,
        Func<IVisionCameraService>? cameraFactory = null)
    {
        _settingsService = settingsService;
        _folderPicker = folderPicker;
        _imageSaveQueue = new VisionImageSaveQueue();
        _settings = settingsService.Load();
        _exposure = _settings.Exposure.ToString("0.###", CultureInfo.InvariantCulture);
        _gain = _settings.Gain.ToString("0.###", CultureInfo.InvariantCulture);
        _savePath = _settings.SavePath;
        _saveIntervalSeconds = _settings.SaveIntervalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        _applyParametersAfterConnecting = _settings.ApplyParametersAfterConnecting;

        RefreshDevicesCommand = new AsyncRelayCommand(
            () => RefreshDevicesAsync(autoConnect: false),
            () => !IsBusy && !_disposed);
        ConnectCommand = new AsyncRelayCommand(
            ConnectSelectedDeviceAsync,
            CanConnect);
        StartCaptureCommand = new AsyncRelayCommand(
            StartCaptureAsync,
            () => IsConnected && !IsCapturing && !IsBusy && !_disposed);
        StopCaptureCommand = new AsyncRelayCommand(
            StopCaptureAsync,
            () => IsCapturing && !IsBusy && !_disposed);
        ApplyParametersCommand = new AsyncRelayCommand(
            ApplyParametersAsync,
            CanApplyParameters);
        BrowseSavePathCommand = new RelayCommand(BrowseSavePath, () => !_disposed);
        SaveCurrentFrameCommand = new AsyncRelayCommand(
            SaveCurrentFrameAsync,
            () => IsCapturing && HasLiveFrame && !_singleSavePending && !_disposed);
        StartContinuousSaveCommand = new RelayCommand(
            StartContinuousSave,
            () => IsCapturing && !IsContinuousSaving && !_continuousSavePending && !_disposed);
        StopContinuousSaveCommand = new RelayCommand(
            StopContinuousSave,
            () => IsContinuousSaving && !_disposed);

        _parameterTimer.Tick += ParameterTimer_Tick;
        _continuousSaveTimer.Tick += ContinuousSaveTimer_Tick;
        InitializeRecognition(recognitionService, templateEditor, cameraFactory);
    }

    public ObservableCollection<VisionCameraDevice> Devices { get; } = [];

    public IAsyncRelayCommand RefreshDevicesCommand { get; }
    public IAsyncRelayCommand ConnectCommand { get; }
    public IAsyncRelayCommand StartCaptureCommand { get; }
    public IAsyncRelayCommand StopCaptureCommand { get; }
    public IAsyncRelayCommand ApplyParametersCommand { get; }
    public IRelayCommand BrowseSavePathCommand { get; }
    public IAsyncRelayCommand SaveCurrentFrameCommand { get; }
    public IRelayCommand StartContinuousSaveCommand { get; }
    public IRelayCommand StopContinuousSaveCommand { get; }

    public VisionCameraDevice? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!SetProperty(ref _selectedDevice, value))
            {
                return;
            }

            PersistSettings();
            UpdateCommandStates();
            if (value is not null && !string.Equals(value.Id, _connectedDeviceId, StringComparison.Ordinal))
            {
                ConnectionStatus = IsConnected
                    ? $"已选择 {value.DisplayName}，可切换连接"
                    : $"已发现 {value.DisplayName}，等待连接";
            }
        }
    }

    public BitmapSource? DisplayImage
    {
        get => _displayImage;
        private set
        {
            if (SetProperty(ref _displayImage, value))
            {
                OnPropertyChanged(nameof(HasLiveFrame));
                SaveCurrentFrameCommand.NotifyCanExecuteChanged();
                CaptureTemplateCommand.NotifyCanExecuteChanged();
                if (value is null || value.PixelWidth != _recognitionWidth || value.PixelHeight != _recognitionHeight)
                {
                    InvalidateRecognition();
                    _recognitionWidth = value?.PixelWidth ?? 0;
                    _recognitionHeight = value?.PixelHeight ?? 0;
                }
                OnPropertyChanged(nameof(AlignmentDifference));
            }
        }
    }

    public bool HasLiveFrame => DisplayImage is not null;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                UpdateCommandStates();
            }
        }
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetProperty(ref _isConnected, value))
            {
                UpdateCommandStates();
            }
        }
    }

    public bool IsCapturing
    {
        get => _isCapturing;
        private set
        {
            if (SetProperty(ref _isCapturing, value))
            {
                if (!value) RealtimeRecognition = false;
                UpdateCommandStates();
            }
        }
    }

    public bool IsContinuousSaving
    {
        get => _isContinuousSaving;
        private set
        {
            if (SetProperty(ref _isContinuousSaving, value))
            {
                UpdateCommandStates();
            }
        }
    }

    public string ConnectionStatus
    {
        get => _connectionStatus;
        private set => SetProperty(ref _connectionStatus, value);
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public string SaveStatus
    {
        get => _saveStatus;
        private set => SetProperty(ref _saveStatus, value);
    }

    public string Exposure
    {
        get => _exposure;
        set
        {
            if (SetProperty(ref _exposure, value) && !_updatingParameterText)
            {
                _parametersEdited = true;
                ApplyParametersCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string Gain
    {
        get => _gain;
        set
        {
            if (SetProperty(ref _gain, value) && !_updatingParameterText)
            {
                _parametersEdited = true;
                ApplyParametersCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string SavePath
    {
        get => _savePath;
        set
        {
            if (SetProperty(ref _savePath, value))
            {
                PersistSettings();
            }
        }
    }

    public string SaveIntervalSeconds
    {
        get => _saveIntervalSeconds;
        set
        {
            if (SetProperty(ref _saveIntervalSeconds, value))
            {
                PersistSettings();
            }
        }
    }

    public bool ApplyParametersAfterConnecting
    {
        get => _applyParametersAfterConnecting;
        set
        {
            if (SetProperty(ref _applyParametersAfterConnecting, value))
            {
                PersistSettings();
            }
        }
    }

    public async Task InitializeAsync()
    {
        if (_initialized || _disposed)
        {
            return;
        }

        _initialized = true;
        try
        {
            await LoadRecognitionTemplateAsync();
            if (_disposed) return;
            _cameraService = _cameraFactory();
            _cameraService.FrameArrived += CameraService_FrameArrived;
            _cameraService.CaptureFailed += CameraService_CaptureFailed;
            await RefreshDevicesAsync(autoConnect: true);
        }
        catch (Exception exception)
        {
            ConnectionStatus = "大恒相机 SDK 不可用";
            Status = $"相机初始化失败：{GetMeaningfulMessage(exception)}";
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetimeCancellation.Cancel();
        _parameterTimer.Stop();
        _continuousSaveTimer.Stop();
        await DisposeRecognitionAsync();
        IsContinuousSaving = false;
        if (_cameraService is not null)
        {
            _cameraService.FrameArrived -= CameraService_FrameArrived;
            _cameraService.CaptureFailed -= CameraService_CaptureFailed;
            try
            {
                await _cameraService.DisposeAsync();
            }
            catch (Exception exception)
            {
                Status = $"释放相机失败：{GetMeaningfulMessage(exception)}";
            }

            _cameraService = null;
        }

        await _imageSaveQueue.DisposeAsync();
        _lifetimeCancellation.Dispose();
        UpdateCommandStates();
    }

    private async Task RefreshDevicesAsync(bool autoConnect)
    {
        if (_cameraService is null || _disposed)
        {
            return;
        }

        IsBusy = true;
        ConnectionStatus = "正在查找大恒相机…";
        try
        {
            IReadOnlyList<VisionCameraDevice> devices = await _cameraService.EnumerateDevicesAsync(
                _lifetimeCancellation.Token);
            Devices.Clear();
            foreach (VisionCameraDevice device in devices)
            {
                Devices.Add(device);
            }

            if (devices.Count == 0)
            {
                SelectedDevice = null;
                ConnectionStatus = "未发现大恒相机";
                Status = "请检查相机供电、数据线和 Galaxy SDK 驱动后刷新设备。";
                return;
            }

            SelectedDevice = devices.FirstOrDefault(device =>
                    string.Equals(device.Id, _settings.DeviceId, StringComparison.Ordinal))
                ?? devices.FirstOrDefault(device =>
                    string.Equals(device.DisplayName, _settings.DeviceName, StringComparison.Ordinal))
                ?? devices[0];
            ConnectionStatus = $"已发现 {devices.Count} 台大恒相机";
        }
        catch (OperationCanceledException) when (_disposed)
        {
            return;
        }
        catch (Exception exception)
        {
            ConnectionStatus = "查找相机失败";
            Status = $"查找大恒相机失败：{GetMeaningfulMessage(exception)}";
            return;
        }
        finally
        {
            IsBusy = false;
        }

        if (autoConnect && SelectedDevice is not null)
        {
            await ConnectSelectedDeviceAsync();
        }
    }

    private bool CanConnect() =>
        SelectedDevice is not null &&
        !IsBusy &&
        !_disposed &&
        (!IsConnected || !string.Equals(SelectedDevice.Id, _connectedDeviceId, StringComparison.Ordinal));

    private async Task ConnectSelectedDeviceAsync()
    {
        if (_cameraService is null || SelectedDevice is null || _disposed)
        {
            return;
        }

        VisionCameraDevice selected = SelectedDevice;
        IsBusy = true;
        ConnectionStatus = IsConnected ? "正在切换相机…" : "正在连接相机…";
        StopContinuousSave();
        RealtimeRecognition = false;
        DisplayImage = null;
        lock (_frameLock)
        {
            _latestCapturedImage = null;
        }

        try
        {
            await _cameraService.ConnectAsync(selected.Id, _lifetimeCancellation.Token);
            _connectedDeviceId = selected.Id;
            IsConnected = true;
            ConnectionStatus = $"已连接：{selected.DisplayName}";
            PersistSettings();
            if (ApplyParametersAfterConnecting && TryReadParameterInput(out double exposure, out double gain))
            {
                await _cameraService.SetParametersAsync(exposure, gain, _lifetimeCancellation.Token);
            }

            await ReadParametersAsync(showStatus: false);
            await _cameraService.StartCaptureAsync(_lifetimeCancellation.Token);
            IsCapturing = true;
            _parameterTimer.Start();
            Status = "大恒相机已连接，实时采集已开始。";
        }
        catch (OperationCanceledException) when (_disposed)
        {
            return;
        }
        catch (Exception exception)
        {
            IsConnected = _cameraService.IsConnected;
            IsCapturing = _cameraService.IsCapturing;
            if (!IsConnected)
            {
                _connectedDeviceId = null;
            }

            ConnectionStatus = IsConnected ? "相机已连接，采集启动失败" : "连接相机失败";
            Status = $"连接大恒相机失败：{GetMeaningfulMessage(exception)}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task StartCaptureAsync()
    {
        if (_cameraService is null || _disposed)
        {
            return;
        }

        IsBusy = true;
        try
        {
            lock (_frameLock)
            {
                _latestCapturedImage = null;
            }

            DisplayImage = null;
            await _cameraService.StartCaptureAsync(_lifetimeCancellation.Token);
            IsCapturing = true;
            _parameterTimer.Start();
            Status = "实时采集已开始。";
        }
        catch (Exception exception)
        {
            Status = $"开始实时采集失败：{GetMeaningfulMessage(exception)}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task StopCaptureAsync()
    {
        if (_cameraService is null || _disposed)
        {
            return;
        }

        IsBusy = true;
        StopContinuousSave();
        try
        {
            await _cameraService.StopCaptureAsync(_lifetimeCancellation.Token);
            IsCapturing = false;
            _parameterTimer.Stop();
            Status = "实时采集已结束。";
        }
        catch (Exception exception)
        {
            Status = $"结束实时采集失败：{GetMeaningfulMessage(exception)}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanApplyParameters() =>
        IsConnected &&
        _parametersEdited &&
        !IsBusy &&
        !_disposed &&
        TryReadParameterInput(out _, out _);

    private async Task ApplyParametersAsync()
    {
        if (_cameraService is null || !TryReadParameterInput(out double exposure, out double gain))
        {
            Status = "请输入有效的曝光和增益数值。";
            return;
        }

        IsBusy = true;
        try
        {
            await _cameraService.SetParametersAsync(exposure, gain, _lifetimeCancellation.Token);
            _parametersEdited = false;
            PersistSettings();
            await ReadParametersAsync(showStatus: false);
            Status = "相机参数已应用。";
        }
        catch (Exception exception)
        {
            Status = $"应用相机参数失败：{GetMeaningfulMessage(exception)}";
        }
        finally
        {
            IsBusy = false;
            ApplyParametersCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task ReadParametersAsync(bool showStatus)
    {
        if (_cameraService?.IsConnected != true || _parameterReadPending || _disposed)
        {
            return;
        }

        _parameterReadPending = true;
        try
        {
            VisionCameraParameters parameters = await _cameraService.GetParametersAsync(_lifetimeCancellation.Token);
            if (!_parametersEdited)
            {
                _updatingParameterText = true;
                Exposure = parameters.Exposure.ToString("0.###", CultureInfo.InvariantCulture);
                Gain = parameters.Gain.ToString("0.###", CultureInfo.InvariantCulture);
                _updatingParameterText = false;
            }

            if (showStatus)
            {
                Status = "相机参数已更新。";
            }
        }
        catch (OperationCanceledException) when (_disposed)
        {
            return;
        }
        catch (Exception exception)
        {
            if (showStatus)
            {
                Status = $"读取相机参数失败：{GetMeaningfulMessage(exception)}";
            }
        }
        finally
        {
            _parameterReadPending = false;
        }
    }

    private void BrowseSavePath()
    {
        string? selected = _folderPicker.PickFolder();
        if (!string.IsNullOrWhiteSpace(selected))
        {
            SavePath = selected;
            SaveStatus = $"保存路径：{selected}";
        }
    }

    private async Task SaveCurrentFrameAsync()
    {
        if (_singleSavePending)
        {
            return;
        }

        BitmapSource? image = GetLatestCapturedImage();
        if (image is null)
        {
            SaveStatus = "尚未收到相机图像。";
            return;
        }

        if (string.IsNullOrWhiteSpace(SavePath))
        {
            SaveStatus = "请先选择图片保存路径。";
            return;
        }

        _singleSavePending = true;
        UpdateCommandStates();
        try
        {
            string file = await QueueImageAsync(image);
            SaveStatus = $"图片已保存：{Path.GetFileName(file)}";
        }
        catch (Exception exception)
        {
            StopContinuousSave();
            SaveStatus = $"保存图片失败：{GetMeaningfulMessage(exception)}";
        }
        finally
        {
            _singleSavePending = false;
            UpdateCommandStates();
        }
    }

    private void StartContinuousSave()
    {
        if (!TryReadSaveInterval(out double seconds))
        {
            SaveStatus = "请输入大于 0 的保存间隔秒数。";
            return;
        }

        if (string.IsNullOrWhiteSpace(SavePath))
        {
            SaveStatus = "请先选择图片保存路径。";
            return;
        }

        PersistSettings();
        IsContinuousSaving = true;
        _continuousSaveTimer.Interval = TimeSpan.FromSeconds(seconds);
        _continuousSaveTimer.Start();
        SaveStatus = "连续保存已开始。";
    }

    private void StopContinuousSave()
    {
        _continuousSaveTimer.Stop();
        if (IsContinuousSaving)
        {
            IsContinuousSaving = false;
            SaveStatus = "连续保存已结束。";
        }
    }

    private async void ContinuousSaveTimer_Tick(object? sender, EventArgs e)
    {
        if (_continuousSavePending || !IsContinuousSaving || _disposed)
        {
            return;
        }

        BitmapSource? image = GetLatestCapturedImage();
        if (image is null)
        {
            StopContinuousSave();
            SaveStatus = "连续保存已停止：尚未收到相机图像。";
            return;
        }

        _continuousSavePending = true;
        _continuousSaveTimer.Stop();
        UpdateCommandStates();
        try
        {
            string file = await QueueImageAsync(image);
            SaveStatus = $"图片已保存：{Path.GetFileName(file)}";
        }
        catch (Exception exception)
        {
            StopContinuousSave();
            SaveStatus = $"连续保存已停止：{GetMeaningfulMessage(exception)}";
        }
        finally
        {
            _continuousSavePending = false;
            if (IsContinuousSaving && IsCapturing && !_disposed)
            {
                _continuousSaveTimer.Start();
            }

            UpdateCommandStates();
        }
    }

    private async Task<string> QueueImageAsync(BitmapSource image)
    {
        Task<string> completion = await _imageSaveQueue.QueueAsync(
            image,
            SavePath.Trim(),
            _lifetimeCancellation.Token,
            _cameraService is IVisionCameraNativeImageSaver saver
                ? path => saver.SaveFrameAsync(path, _lifetimeCancellation.Token)
                : null);
        return await completion;
    }

    private async void ParameterTimer_Tick(object? sender, EventArgs e) =>
        await ReadParametersAsync(showStatus: false);

    private void CameraService_FrameArrived(object? sender, VisionCameraFrameEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        lock (_frameLock)
        {
            _latestCapturedImage = e.Image;
        }

        System.Windows.Application.Current.Dispatcher.BeginInvoke(
            DispatcherPriority.Render,
            () =>
            {
                if (!_disposed)
                {
                    DisplayImage = e.Image;
                }
            });
    }

    private void CameraService_CaptureFailed(object? sender, VisionCameraErrorEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
        {
            StopContinuousSave();
            IsCapturing = false;
            _parameterTimer.Stop();
            Status = $"实时采集已停止：{e.Message}";
        });
    }

    private BitmapSource? GetLatestCapturedImage()
    {
        lock (_frameLock)
        {
            return _latestCapturedImage;
        }
    }

    private bool TryReadParameterInput(out double exposure, out double gain)
    {
        bool exposureIsValid = double.TryParse(
            Exposure,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out exposure);
        bool gainIsValid = double.TryParse(
            Gain,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out gain);
        return exposureIsValid &&
               double.IsFinite(exposure) &&
               gainIsValid &&
               double.IsFinite(gain);
    }

    private bool TryReadSaveInterval(out double seconds) =>
        double.TryParse(SaveIntervalSeconds, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) &&
        double.IsFinite(seconds) &&
        seconds > 0 &&
        seconds <= TimeSpan.MaxValue.TotalSeconds;

    private void PersistSettings()
    {
        if (_disposed)
        {
            return;
        }

        _settings = _settings with
        {
            DeviceId = SelectedDevice?.Id ?? _settings.DeviceId,
            DeviceName = SelectedDevice?.DisplayName ?? _settings.DeviceName,
            SavePath = SavePath,
            SaveIntervalSeconds = TryReadSaveInterval(out double interval)
                ? interval
                : _settings.SaveIntervalSeconds,
            ApplyParametersAfterConnecting = ApplyParametersAfterConnecting,
            Exposure = TryReadParameterInput(out double exposure, out _)
                ? exposure
                : _settings.Exposure,
            Gain = TryReadParameterInput(out _, out double gain)
                ? gain
                : _settings.Gain,
            ShowCameraCrosshair = ShowCameraCrosshair,
            ShowTargetCrosshair = ShowTargetCrosshair,
            ShowDifference = ShowDifference,
            RecognitionIntervalMilliseconds = TryReadRecognitionInterval(out double milliseconds)
                ? milliseconds : _settings.RecognitionIntervalMilliseconds
        };

        try
        {
            _settingsService.Save(_settings);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = $"保存相机设置失败：{exception.Message}";
        }
    }

    private void UpdateCommandStates()
    {
        RefreshDevicesCommand.NotifyCanExecuteChanged();
        ConnectCommand.NotifyCanExecuteChanged();
        StartCaptureCommand.NotifyCanExecuteChanged();
        StopCaptureCommand.NotifyCanExecuteChanged();
        ApplyParametersCommand.NotifyCanExecuteChanged();
        BrowseSavePathCommand.NotifyCanExecuteChanged();
        SaveCurrentFrameCommand.NotifyCanExecuteChanged();
        StartContinuousSaveCommand.NotifyCanExecuteChanged();
        StopContinuousSaveCommand.NotifyCanExecuteChanged();
        CaptureTemplateCommand.NotifyCanExecuteChanged();
    }

    private static string GetMeaningfulMessage(Exception exception) =>
        exception.InnerException?.Message ?? exception.Message;
}

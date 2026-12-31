using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MahApps.Metro.IconPacks;
using NLog;
using TensileNeW.Models;
using TensileNeW.Services;

namespace TensileNeW.Controls;

public partial class VisionCameraPanel : System.Windows.Controls.UserControl
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private const double MinimumImageZoom = 0.1;
    private const double MaximumImageZoom = 16;
    private const double ImageZoomStep = 1.15;
    private const double MinimumPreviewHeight = 120;
    private readonly DispatcherTimer _parameterTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _saveTimer = new();
    private readonly DispatcherTimer _centerDebugTimer = new();
    private IVisionCameraService? _service;
    private BitmapSource? _latestImage;
    private BitmapSource? _latestCapturedImage;
    private readonly object _frameDispatchLock = new();
    private BitmapSource? _pendingImage;
    private bool _frameDispatchPending;
    private bool _parameterReadPending;
    private bool _updatingParameters;
    private bool _parametersEdited;
    private bool _parameterSettingsInitialized;
    private bool _autoSetParameters;
    private double _automaticExposure = SettingModel.DefaultVisionCameraExposure;
    private double _automaticGain = SettingModel.DefaultVisionCameraGain;
    private bool _isRefreshingDevices;
    private bool? _captureTransitionStarting;
    private string? _captureActionError;
    private readonly VisionImageSaveQueue _imageSaveQueue = new();
    private string? _saveQueueFailure;
    private bool _continuousSavingRequested;
    private bool _continuousSavePending;
    private bool _centerDebugRequested;
    private bool _centerDebugPending;
    private int _centerDebugGeneration;
    private string? _centerDebugImagePath;
    private Func<Task<VisionHoleCenter?>>? _holeCenterDebugRequest;
    private Func<string, Task<VisionHoleCenter?>>? _outerCenterDebugRequest;
    private bool _holeCenterDebugEnabled;
    private bool _outerCenterDebugEnabled;
    private bool _centerDeltaDebugEnabled;
    private VisionHoleCenter? _holeCenter;
    private VisionHoleCenter? _outerCenter;
    private int _holeCenterImageWidth;
    private int _holeCenterImageHeight;
    private int _outerCenterImageWidth;
    private int _outerCenterImageHeight;
    private bool _singleSavePending;
    private volatile bool _isReleasing;
    private volatile bool _isConnecting;
    private string? _connectedDeviceId;
    private VisionCameraDevice? _selectedDevice;
    private CancellationTokenSource? _connectionMonitorCancellation;
    private int _hasConnected;
    private readonly ScaleTransform _imageScale = new(1, 1);
    private readonly TranslateTransform _imageTranslation = new();
    private double _fitScale = 1;
    private double _userZoom = 1;
    private bool _imageViewAdjusted;
    private Point _dragStartPointer;
    private Point _dragStartTranslation;
    private bool _isDraggingImage;
    private VisionCameraPreferences _preferences = new(string.Empty, string.Empty, string.Empty);

    public VisionCameraPanel()
    {
        InitializeComponent();
        CameraImageCanvas.RenderTransform = new TransformGroup { Children = { _imageScale, _imageTranslation } };
        SavePathTextBox.Text = SettingModel.DefaultVisionCameraSavePath;
        IntervalTextBox.Text = SettingModel.DefaultVisionCameraSaveIntervalSeconds.ToString(CultureInfo.InvariantCulture);
        _parameterTimer.Tick += async (_, _) => await ReadParametersAsync(false);
        _saveTimer.Tick += async (_, _) => await QueueContinuousImageAsync();
        _centerDebugTimer.Tick += async (_, _) => await QueueCenterDebugImageAsync();
    }

    public event Action<string>? ConnectionLost;
    public event Action<string>? CameraModelChanged;
    public event Action? DefectReviewRequested;

    public void SetDefectReviewAvailable(bool isAvailable) => ReviewDefectResultButton.IsEnabled = isAvailable;

    private void ReviewDefectResult_Click(object sender, RoutedEventArgs e) => DefectReviewRequested?.Invoke();

    private void PanelLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool stacked = e.NewSize.Width < 600;
        Grid.SetColumnSpan(SavePathRow, stacked ? 2 : 1);
        Grid.SetColumn(ContinuousSaveRow, stacked ? 0 : 1);
        Grid.SetColumnSpan(ContinuousSaveRow, stacked ? 2 : 1);
        Grid.SetRow(ContinuousSaveRow, stacked ? 1 : 0);
        ContinuousSaveRow.Margin = stacked ? new Thickness(0, 4, 0, 0) : new Thickness(12, 0, 0, 0);
        UpdateSaveOperationsHeight();
    }

    private void CameraToolbar_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSaveOperationsHeight();

    private void UpdateSaveOperationsHeight()
    {
        double available = Math.Max(0, PanelLayout.ActualHeight - CameraToolbarContent.ActualHeight
            - CameraToolbarContent.Margin.Bottom - CameraPreviewBorder.Margin.Bottom);
        SaveOperations.MaxHeight = available - Math.Min(MinimumPreviewHeight, available / 2);
    }

    private void SetConnectionStatus(string summary, string? detail = null)
    {
        ConnectionStatusText.Text = summary;
        ConnectionStatusBadge.ToolTip = detail ?? summary;
    }

    public void Configure(IVisionCameraService service, VisionCameraPreferences preferences, Action<VisionCameraPreferences> savePreferences,
        bool autoSetParameters, double exposure, double gain, Action<bool, double, double> saveParameterSettings)
    {
        _service = service;
        _preferences = preferences;
        _savePreferences = savePreferences;
        _autoSetParameters = autoSetParameters;
        _automaticExposure = double.IsFinite(exposure) ? exposure : SettingModel.DefaultVisionCameraExposure;
        _automaticGain = double.IsFinite(gain) ? gain : SettingModel.DefaultVisionCameraGain;
        _saveParameterSettings = saveParameterSettings;
        ExposureTextBox.Text = _automaticExposure.ToString("0.###", CultureInfo.InvariantCulture);
        GainTextBox.Text = _automaticGain.ToString("0.###", CultureInfo.InvariantCulture);
        AutoSetParametersCheckBox.IsChecked = _autoSetParameters;
        _parameterSettingsInitialized = true;
        SavePathTextBox.Text = string.IsNullOrWhiteSpace(preferences.SavePath)
            ? SettingModel.DefaultVisionCameraSavePath
            : preferences.SavePath;
        double intervalSeconds = double.IsFinite(preferences.SaveIntervalSeconds) && preferences.SaveIntervalSeconds > 0
            ? preferences.SaveIntervalSeconds
            : SettingModel.DefaultVisionCameraSaveIntervalSeconds;
        IntervalTextBox.Text = intervalSeconds.ToString("0.################", CultureInfo.InvariantCulture);
        _service.FrameArrived += Service_FrameArrived;
        _service.CaptureFailed += Service_CaptureFailed;
        StartConnectionMonitor();
    }

    private Action<VisionCameraPreferences>? _savePreferences;
    private Action<bool, double, double>? _saveParameterSettings;

    private void AutoSetParametersCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_parameterSettingsInitialized) return;
        _autoSetParameters = AutoSetParametersCheckBox.IsChecked == true;
        SaveParameterSettings();
    }

    private void SaveParameterSettings()
    {
        _saveParameterSettings?.Invoke(_autoSetParameters, _automaticExposure, _automaticGain);
    }

    private string? _detectionImagePath;
    private int _detectionImageGeneration;
    public string? DetectionImagePath
    {
        get => _detectionImagePath;
        set
        {
            _detectionImagePath = value;
            Interlocked.Increment(ref _detectionImageGeneration);
        }
    }
    private enum DetectionBubbleState { Idle, Detecting, Ok, Ng }
    public void ShowDetectionInProgress() => SetDetectionBubbleState(DetectionBubbleState.Detecting);
    public void ShowDetectionResult(bool isNg) => SetDetectionBubbleState(isNg ? DetectionBubbleState.Ng : DetectionBubbleState.Ok);
    public void ClearDetectionResult() => SetDetectionBubbleState(DetectionBubbleState.Idle);
    private void SetDetectionBubbleState(DetectionBubbleState state)
    {
        if (state == DetectionBubbleState.Idle)
        {
            DetectionResultBubble.Visibility = Visibility.Collapsed;
            return;
        }
        DetectionResultText.Text = state switch
        {
            DetectionBubbleState.Detecting => "检测中",
            DetectionBubbleState.Ok => "OK",
            DetectionBubbleState.Ng => "NG",
            _ => string.Empty
        };
        DetectionResultBubble.Background = state switch
        {
            DetectionBubbleState.Detecting => new SolidColorBrush(Color.FromRgb(15, 95, 168)),
            DetectionBubbleState.Ok => new SolidColorBrush(Color.FromRgb(22, 128, 60)),
            DetectionBubbleState.Ng => new SolidColorBrush(Color.FromRgb(190, 38, 48)),
            _ => Brushes.Transparent
        };
        DetectionResultBubble.Visibility = Visibility.Visible;
    }
    public Action? DetectionImagePublishing { get; set; }
    public Action? DetectionImageSaved { get; set; }
    public Action<Exception>? DetectionImageFailed { get; set; }

    public async Task EnsureCaptureAsync()
    {
        if (_service?.IsConnected != true) throw new InvalidOperationException("视觉相机尚未连接。");
        if (!_service.IsCapturing)
        {
            lock (_frameDispatchLock) _latestCapturedImage = null;
            await _service.StartCaptureAsync();
            ImageHintPanel.Visibility = Visibility.Collapsed;
        }
        UpdateControlAvailability();
    }

    public async Task StartDetectionCaptureAsync(int intervalMilliseconds)
    {
        await EnsureCaptureAsync();
        if (!_continuousSavingRequested)
        {
            IntervalTextBox.Text = (intervalMilliseconds / 1000d).ToString("0.###", CultureInfo.InvariantCulture);
            StartContinuousSaving();
        }
        UpdateControlAvailability();
    }

    public void StopDetectionSaving()
    {
        DetectionImagePath = null;
        StopContinuousSaving();
    }

    public async Task StartCenterDebugAsync(string imagePath, int intervalMilliseconds,
        bool showHoleCenter, bool showOuterCenter, bool showCenterDelta,
        Func<Task<VisionHoleCenter?>> requestHoleCenter,
        Func<string, Task<VisionHoleCenter?>> requestOuterCenter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        ArgumentOutOfRangeException.ThrowIfLessThan(intervalMilliseconds, 1);
        ArgumentNullException.ThrowIfNull(requestHoleCenter);
        ArgumentNullException.ThrowIfNull(requestOuterCenter);

        int generation = Interlocked.Increment(ref _centerDebugGeneration);
        _centerDebugImagePath = imagePath;
        _holeCenterDebugRequest = requestHoleCenter;
        _outerCenterDebugRequest = requestOuterCenter;
        _holeCenterDebugEnabled = showHoleCenter;
        _outerCenterDebugEnabled = showOuterCenter;
        _centerDeltaDebugEnabled = showCenterDelta;
        _centerDebugRequested = true;
        _centerDebugTimer.Interval = TimeSpan.FromMilliseconds(intervalMilliseconds);
        ClearHoleCenterMarker();
        try
        {
            if (_service?.IsConnected != true)
            {
                SetStatus("圆心实时显示正在等待相机连接");
                return;
            }
            await StartCenterDebugCaptureIfReadyAsync();
            if (generation != Volatile.Read(ref _centerDebugGeneration) || !_centerDebugRequested) return;
            SetStatus("圆心实时显示已开始");
        }
        catch
        {
            if (generation == Volatile.Read(ref _centerDebugGeneration)) StopCenterDebug();
            throw;
        }
    }

    public void StopCenterDebug()
    {
        Interlocked.Increment(ref _centerDebugGeneration);
        _centerDebugRequested = false;
        _centerDebugTimer.Stop();
        _centerDebugImagePath = null;
        _holeCenterDebugRequest = null;
        _outerCenterDebugRequest = null;
        _holeCenterDebugEnabled = false;
        _outerCenterDebugEnabled = false;
        _centerDeltaDebugEnabled = false;
        ClearHoleCenterMarker();
    }

    private async Task StartCenterDebugCaptureIfReadyAsync()
    {
        if (!_centerDebugRequested || _service?.IsConnected != true) return;
        await EnsureCaptureAsync();
        if (_centerDebugRequested) _centerDebugTimer.Start();
    }

    public async Task ActivateAsync(bool startCaptureWhenConnected = false)
    {
        await RefreshDevicesAsync(autoConnectSavedDevice: true);
        if (!startCaptureWhenConnected || _service?.IsConnected != true || _service.IsCapturing)
        {
            return;
        }

        try
        {
            await EnsureCaptureAsync();
        }
        catch (Exception exception)
        {
            SetStatus($"自动开始实时预览失败：{exception.Message}");
        }
    }

    public async Task<bool> ReconnectAsync()
    {
        if (_service is null) return false;
        if (_selectedDevice is null)
            await RefreshDevicesAsync(autoConnectSavedDevice: false);
        if (_selectedDevice is null) return false;
        await ConnectSelectedDeviceAsync(isAutomatic: false, forceReconnect: true);
        return _service.IsConnected;
    }

    public async ValueTask ReleaseAsync()
    {
        _connectionMonitorCancellation?.Cancel();
        _connectionMonitorCancellation?.Dispose();
        _connectionMonitorCancellation = null;
        _parameterTimer.Stop();
        _saveTimer.Stop();
        StopCenterDebug();
        _isReleasing = true;
        _continuousSavingRequested = false;
        try
        {
            if (_service is not null)
            {
                _service.FrameArrived -= Service_FrameArrived;
                _service.CaptureFailed -= Service_CaptureFailed;
                await _service.DisposeAsync();
                _service = null;
            }
        }
        finally
        {
            await _imageSaveQueue.DisposeAsync();
        }
    }

    private async void FindDevices_Click(object sender, RoutedEventArgs e) => await RefreshDevicesAsync(autoConnectSavedDevice: false);

    private void StartConnectionMonitor()
    {
        _connectionMonitorCancellation?.Cancel();
        _connectionMonitorCancellation?.Dispose();
        CancellationTokenSource cancellation = new();
        _connectionMonitorCancellation = cancellation;
        _ = Task.Run(() => MonitorConnectionAsync(cancellation.Token));
    }

    private async Task MonitorConnectionAsync(CancellationToken cancellationToken)
    {
        try
        {
            using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(500));
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                IVisionCameraService? service = _service;
                if (service is null || _isReleasing || _isConnecting) continue;

                if (!service.IsConnected)
                {
                    if (Volatile.Read(ref _hasConnected) != 0)
                        await Dispatcher.InvokeAsync(() => HandleConnectionLost(service)).Task.ConfigureAwait(false);
                    continue;
                }

                bool healthy;
                try
                {
                    healthy = await service.CheckConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    Logger.Warn(exception, "工业相机连接状态检查失败");
                    healthy = false;
                }

                if (_isConnecting || _isReleasing) continue;
                if (healthy)
                {
                    Interlocked.Exchange(ref _hasConnected, 1);
                }
                else if (Volatile.Read(ref _hasConnected) != 0)
                {
                    await Dispatcher.InvokeAsync(() => HandleConnectionLost(service)).Task.ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void HandleConnectionLost(IVisionCameraService service)
    {
        if (_isReleasing || _isConnecting || !ReferenceEquals(_service, service) || service.IsConnected ||
            Interlocked.Exchange(ref _hasConnected, 0) == 0) return;
        _parameterTimer.Stop();
        _saveTimer.Stop();
        StopCenterDebug();
        _continuousSavingRequested = false;
        _continuousSavePending = false;
        _singleSavePending = false;
        _connectedDeviceId = null;
        _latestImage = null;
        lock (_frameDispatchLock)
        {
            _latestCapturedImage = null;
            _pendingImage = null;
        }
        CameraImage.Source = null;
        ImageHintText.Text = "检测到相机已掉线，请重新连接相机。";
        ImageHintPanel.Visibility = Visibility.Visible;
        SetConnectionStatus("已掉线", "相机已掉线");
        SetStatus("工业相机连接已断开");
        UpdateControlAvailability();
        ConnectionLost?.Invoke("检测到工业相机已掉线，请检查设备连接和供电后重试。");
    }

    private async Task RefreshDevicesAsync(bool autoConnectSavedDevice)
    {
        if (_service is null) return;
        _isRefreshingDevices = true;
        UpdateControlAvailability();
        SetConnectionStatus("搜索中…", "正在搜索相机…");
        try
        {
            IReadOnlyList<VisionCameraDevice> devices = await _service.EnumerateDevicesAsync();
            VisionCameraDevice? preferredDevice = devices.FirstOrDefault(device =>
                string.Equals(device.Id, _preferences.DeviceId, StringComparison.Ordinal));
            if (preferredDevice is null && !string.IsNullOrWhiteSpace(_preferences.DeviceName))
            {
                preferredDevice = devices.FirstOrDefault(device =>
                    string.Equals(device.DisplayName, _preferences.DeviceName, StringComparison.Ordinal));
            }
            _selectedDevice = preferredDevice ?? devices.FirstOrDefault();
            CameraModelChanged?.Invoke(GetModelName(_selectedDevice?.DisplayName));
            if (devices.Count == 0)
            {
                SetConnectionStatus("未发现", "未发现相机");
                ImageHintText.Text = "未发现相机，请检查相机供电和连接后点击“查找相机”。";
                return;
            }

            if (autoConnectSavedDevice)
            {
                await ConnectSelectedDeviceAsync(isAutomatic: true);
            }
            else if (preferredDevice is null)
            {
                SetConnectionStatus("已找到", $"已发现相机：{_selectedDevice?.DisplayName}");
                ImageHintText.Text = "已发现可用相机，点击“连接相机”即可连接。";
                return;
            }
            else
            {
                bool alreadyConnected = _service.IsConnected && string.Equals(preferredDevice.Id, _connectedDeviceId, StringComparison.Ordinal);
                SetConnectionStatus(alreadyConnected ? "已连接" : "已找到",
                    alreadyConnected ? $"已连接：{preferredDevice.DisplayName}" : "已找到上次使用的相机");
                ImageHintText.Text = alreadyConnected
                    ? "相机已连接，可开始实时预览。"
                    : "找到上次使用的相机，点击“连接相机”即可开始使用。";
            }
        }
        catch (Exception exception)
        {
            SetConnectionStatus("搜索失败", "搜索相机失败");
            SetStatus($"搜索相机失败：{exception.Message}");
        }
        finally
        {
            FindDevicesButton.IsEnabled = true;
            _isRefreshingDevices = false;
            _isConnecting = false;
            UpdateControlAvailability();
        }
    }

    private static string GetModelName(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return string.Empty;
        int serialLabelIndex = displayName.IndexOf('（');
        return (serialLabelIndex >= 0 ? displayName[..serialLabelIndex] : displayName).Trim();
    }

    private async void Reconnect_Click(object sender, RoutedEventArgs e) => await ReconnectAsync();

    private async Task ConnectSelectedDeviceAsync(bool isAutomatic, bool forceReconnect = false)
    {
        if (_isReleasing || _service is null || _selectedDevice is not VisionCameraDevice device) return;
        _isConnecting = true;
        _captureActionError = null;
        _parameterTimer.Stop();
        _saveTimer.Stop();
        if (forceReconnect)
        {
            _continuousSavingRequested = false;
            _continuousSavePending = false;
            _singleSavePending = false;
            StopCenterDebug();
            _latestImage = null;
            lock (_frameDispatchLock) _latestCapturedImage = null;
            CameraImage.Source = null;
            ImageHintPanel.Visibility = Visibility.Visible;
        }
        UpdateControlAvailability();
        SetConnectionStatus("连接中…", isAutomatic ? "正在自动连接…" : forceReconnect ? "正在重新连接相机…" : _service.IsConnected ? "正在切换相机…" : "正在连接相机…");
        try
        {
            bool switchingDevice = _service.IsConnected && !string.Equals(_connectedDeviceId, device.Id, StringComparison.Ordinal);
            if (switchingDevice)
            {
                _saveTimer.Stop();
                _continuousSavingRequested = false;
                _latestImage = null;
                lock (_frameDispatchLock) _latestCapturedImage = null;
                CameraImage.Source = null;
                ImageHintText.Text = $"正在切换到 {device.DisplayName}…";
                ImageHintPanel.Visibility = Visibility.Visible;
            }
            if (forceReconnect)
                await _service.ReconnectAsync(device.Id);
            else
                await _service.ConnectAsync(device.Id);
            _connectedDeviceId = device.Id;
            _selectedDevice = device;
            CameraModelChanged?.Invoke(GetModelName(device.DisplayName));
            Interlocked.Exchange(ref _hasConnected, 1);
            _parametersEdited = false;
            SetConnectionStatus("已连接", $"已连接：{device.DisplayName}");
            SavePreferences(device);
            bool autoSetAttempted = _autoSetParameters;
            if (autoSetAttempted)
            {
                try
                {
                    await _service.SetParametersAsync(_automaticExposure, _automaticGain);
                    SetStatus("已按开机设置应用相机参数");
                }
                catch (Exception exception)
                {
                    SetStatus($"自动设置相机参数失败：{exception.Message}");
                }
            }
            await ReadParametersAsync(!autoSetAttempted);
            await StartCenterDebugCaptureIfReadyAsync();
            string? captureStartFailureMessage = null;
            try
            {
                await EnsureCaptureAsync();
            }
            catch (Exception captureException)
            {
                captureStartFailureMessage = captureException.Message;
                SetStatus($"自动开始实时预览失败：{captureException.Message}");
            }
            _parameterTimer.Start();
            UpdateControlAvailability();
            if (_service?.IsCapturing == true)
            {
                ImageHintPanel.Visibility = Visibility.Collapsed;
            }
            else
            {
                ImageHintText.Text = captureStartFailureMessage is null
                    ? "相机已连接，点击“开始实时预览”显示实时画面。"
                    : $"相机已连接，但实时预览启动失败：{captureStartFailureMessage}。请点击“开始实时预览”重试。";
                ImageHintPanel.Visibility = Visibility.Visible;
            }
        }
        catch (Exception exception)
        {
            if (!_service.IsConnected)
            {
                _connectedDeviceId = null;
                Interlocked.Exchange(ref _hasConnected, 0);
            }
            SetConnectionStatus("连接失败");
            ImageHintText.Text = isAutomatic
                ? "上次使用的相机暂不可用，请检查设备后点击“连接相机”重试。"
                : "相机连接失败，请确认设备后重试。";
            ImageHintPanel.Visibility = Visibility.Visible;
            SetStatus($"{(forceReconnect ? "重新连接相机" : isAutomatic ? "自动连接" : "连接相机")}失败：{exception.Message}");
        }
        finally
        {
            _isConnecting = false;
            FindDevicesButton.IsEnabled = true;
            UpdateControlAvailability();
        }
    }

    private void UpdateControlAvailability()
    {
        bool connected = _service?.IsConnected == true;
        bool capturing = _service?.IsCapturing == true;
        bool cameraActionsAvailable = !_isConnecting && !_isRefreshingDevices && !_isReleasing && !_captureTransitionStarting.HasValue && _service is not null;
        bool reconnect = connected || !string.IsNullOrWhiteSpace(_preferences.DeviceId) || !string.IsNullOrWhiteSpace(_preferences.DeviceName);
        ReconnectButton.IsEnabled = cameraActionsAvailable;
        ConnectionActionLabel.Text = reconnect ? "重连相机" : "连接相机";
        ReconnectActionIcon.Visibility = reconnect ? Visibility.Visible : Visibility.Collapsed;
        ConnectActionIcon.Visibility = reconnect ? Visibility.Collapsed : Visibility.Visible;
        ExposureTextBox.IsEnabled = connected;
        GainTextBox.IsEnabled = connected;
        ApplyParametersButton.IsEnabled = connected && _parametersEdited &&
            double.TryParse(ExposureTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double exposure) && double.IsFinite(exposure) &&
            double.TryParse(GainTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double gain) && double.IsFinite(gain);
        UpdateCaptureControls(connected, capturing);
        ContinuousSaveToggleButton.IsEnabled = _continuousSavingRequested ||
            (connected && capturing && cameraActionsAvailable && !_continuousSavePending);
        UpdateCameraToggleAction(ContinuousSaveToggleButton, ContinuousSaveActionIcon, ContinuousSaveActionLabel,
            _continuousSavingRequested, "连续保存");
        SaveOneButton.IsEnabled = capturing && GetLatestCapturedImage() is not null && !_singleSavePending;
        FindDevicesButton.IsEnabled = cameraActionsAvailable;
        Color statusColor = _isConnecting || _isRefreshingDevices
            ? Color.FromRgb(245, 158, 11)
            : connected ? Color.FromRgb(34, 197, 94) : Color.FromRgb(220, 38, 38);
        ConnectionStatusIndicator.Fill = new SolidColorBrush(statusColor);
    }

    private void SavePreferences(VisionCameraDevice device)
    {
        _preferences = _preferences with
        {
            DeviceId = device.Id,
            DeviceName = device.DisplayName,
            SavePath = SavePathTextBox.Text.Trim()
        };
        _savePreferences?.Invoke(_preferences);
    }
    private void UpdateCaptureControls(bool connected, bool capturing)
    {
        CaptureToggleButton.IsEnabled = connected && !_isReleasing && !_isConnecting && !_isRefreshingDevices && !_captureTransitionStarting.HasValue;
        UpdateCameraToggleAction(CaptureToggleButton, CaptureActionIcon, CaptureActionLabel, connected && capturing, "实时预览");
        (CaptureStatusText.Text, CaptureStatusIndicator.Fill) = (connected, _captureTransitionStarting, capturing, _captureActionError) switch
        {
            (false, _, _, _) => ("未预览", Brushes.Gray),
            (true, true, _, _) => ("启动中…", Brushes.DodgerBlue),
            (true, false, _, _) => ("停止中…", Brushes.DodgerBlue),
            (true, null, true, not null) => ("仍在预览", Brushes.IndianRed),
            (true, null, false, not null) => ("预览失败", Brushes.IndianRed),
            (true, null, true, null) => ("预览中", Brushes.ForestGreen),
            _ => ("未预览", Brushes.Gray)
        };
        CaptureStatusBadge.ToolTip = connected && _captureActionError is not null
            ? $"{CaptureStatusText.Text}：{_captureActionError}"
            : CaptureStatusText.Text;
    }

    private void UpdateCameraToggleAction(Button button, PackIconForkAwesome icon, TextBlock label, bool active, string action)
    {
        button.Style = (Style)Resources[active ? "CameraToolbarStopButton" : "CameraToolbarStartButton"];
        icon.Kind = active ? PackIconForkAwesomeKind.Stop : PackIconForkAwesomeKind.Play;
        label.Text = active ? $"停止{action}" : $"开始{action}";
    }

    private async void CaptureToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_service is not { IsConnected: true } service || _isReleasing || _isConnecting ||
            _isRefreshingDevices || _captureTransitionStarting.HasValue) return;

        bool starting = !service.IsCapturing;
        _captureTransitionStarting = starting;
        _captureActionError = null;
        UpdateControlAvailability();
        try
        {
            if (starting)
            {
                lock (_frameDispatchLock) _latestCapturedImage = null;
                await service.StartCaptureAsync();
                if (_centerDebugRequested) _centerDebugTimer.Start();
                ImageHintPanel.Visibility = Visibility.Collapsed;
                SetStatus("实时预览已开始");
            }
            else
            {
                if (_continuousSavingRequested) StopContinuousSaving();
                _centerDebugTimer.Stop();
                ClearHoleCenterMarker();
                await service.StopCaptureAsync();
                SetStatus("实时预览已停止");
            }
        }
        catch (Exception exception)
        {
            _captureActionError = exception.Message;
            SetStatus($"操作失败：{exception.Message}");
        }
        finally
        {
            _captureTransitionStarting = null;
            UpdateControlAvailability();
        }
    }

    private async Task ReadParametersAsync(bool showStatus)
    {
        if (_service is null || !_service.IsConnected || _parameterReadPending) return;
        _parameterReadPending = true;
        try
        {
            VisionCameraParameters parameters = await _service.GetParametersAsync();
            if (!_parametersEdited && !ExposureTextBox.IsKeyboardFocused && !GainTextBox.IsKeyboardFocused)
            {
                _updatingParameters = true;
                ExposureTextBox.Text = parameters.Exposure.ToString("0.###", CultureInfo.InvariantCulture);
                GainTextBox.Text = parameters.Gain.ToString("0.###", CultureInfo.InvariantCulture);
                _updatingParameters = false;
            }
            if (showStatus) SetStatus("相机参数已更新");
        }
        catch (Exception exception) { if (showStatus) SetStatus($"读取相机参数失败：{exception.Message}"); }
        finally { _parameterReadPending = false; }
    }

    private void ParameterTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingParameters) return;
        _parametersEdited = true;
        UpdateControlAvailability();
    }

    private async void ApplyParameters_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || !double.TryParse(ExposureTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double exposure) ||
            !double.TryParse(GainTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double gain) || !double.IsFinite(exposure) || !double.IsFinite(gain))
        {
            SetStatus("请输入有效的曝光和增益数值。");
            return;
        }
        try
        {
            await _service.SetParametersAsync(exposure, gain);
            _automaticExposure = exposure;
            _automaticGain = gain;
            SaveParameterSettings();
            _parametersEdited = false;
            await ReadParametersAsync(false);
            UpdateControlAvailability();
            SetStatus("相机参数已应用");
        }
        catch (Exception exception) { SetStatus($"操作失败：{exception.Message}"); }
    }

    private void ContinuousSaveToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_continuousSavingRequested)
            StopContinuousSaving();
        else
            StartContinuousSaving();
    }

    private void StartContinuousSaving()
    {
        if (_service?.IsCapturing != true)
        {
            SetStatus("请先开始实时预览，再进行连续保存。");
            return;
        }
        if (!double.TryParse(IntervalTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) || !double.IsFinite(seconds) || seconds <= 0 || seconds > TimeSpan.MaxValue.TotalSeconds)
        {
            SetStatus("请输入大于 0 的保存间隔秒数。");
            return;
        }
        _saveQueueFailure = null;
        PersistSaveInterval(seconds);
        _continuousSavingRequested = true;
        _saveTimer.Interval = TimeSpan.FromSeconds(seconds);
        _saveTimer.Start();
        UpdateControlAvailability();
        SetSaveStatus("连续保存已开始");
    }

    private void IntervalTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (double.TryParse(IntervalTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) &&
            double.IsFinite(seconds) && seconds > 0 && seconds <= TimeSpan.MaxValue.TotalSeconds)
        {
            PersistSaveInterval(seconds);
        }
    }

    private void PersistSaveInterval(double seconds)
    {
        _preferences = _preferences with { SaveIntervalSeconds = seconds };
        _savePreferences?.Invoke(_preferences);
    }

    private void StopContinuousSaving()
    {
        _continuousSavingRequested = false;
        _saveTimer.Stop();
        UpdateControlAvailability();
        SetSaveStatus("连续保存已停止");
    }

    private async void SaveOne_Click(object sender, RoutedEventArgs e) => await QueueSingleImageAsync();

    private async Task QueueSingleImageAsync()
    {
        if (_isReleasing || _singleSavePending) return;
        BitmapSource? latestImage = GetLatestCapturedImage();
        if (latestImage is null) { SetSaveStatus("等待相机图像后才能保存。"); return; }
        string directory = SavePathTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(directory)) { SetSaveStatus("请先选择图片保存路径。"); return; }

        BitmapSource image = latestImage;
        _singleSavePending = true;
        UpdateControlAvailability();
        try
        {
            Task<string> completion = await _imageSaveQueue.QueueAsync(image, directory,
                nativeSave: _service is IVisionCameraNativeImageSaver saver ? path => saver.SaveFrameAsync(path) : null);
            string file = await completion;
            if (_saveQueueFailure is null) SetSaveStatus($"图片已保存：{Path.GetFileName(file)}");
        }
        catch (Exception exception)
        {
            _continuousSavingRequested = false;
            _saveTimer.Stop();
            _saveQueueFailure = $"保存失败，连续保存已停止：{exception.Message}";
            SetSaveStatus(_saveQueueFailure);
        }
        finally
        {
            _singleSavePending = false;
            UpdateControlAvailability();
        }
    }

    private async Task QueueContinuousImageAsync()
    {
        if (_isReleasing || !_continuousSavingRequested || _continuousSavePending) return;
        BitmapSource? latestImage = GetLatestCapturedImage();
        if (latestImage is null)
        {
            _continuousSavingRequested = false;
            _saveTimer.Stop();
            if (DetectionImagePath is not null && _service?.IsCapturing == true)
            {
                _continuousSavingRequested = true;
                _saveTimer.Start();
                SetSaveStatus("正在等待相机图像。");
                return;
            }
            SetSaveStatus("连续保存已停止：尚未收到相机图像。");
            UpdateControlAvailability();
            return;
        }

        string directory = SavePathTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(directory))
        {
            _continuousSavingRequested = false;
            _saveTimer.Stop();
            SetSaveStatus("连续保存已停止：请先选择图片保存路径。");
            UpdateControlAvailability();
            return;
        }

        BitmapSource image = latestImage;
        _continuousSavePending = true;
        _saveTimer.Stop();
        UpdateControlAvailability();
        try
        {
            string? detectionPath = DetectionImagePath;
            int detectionGeneration = Volatile.Read(ref _detectionImageGeneration);
            Task<string> completion = await _imageSaveQueue.QueueAsync(image, directory, latestPath: detectionPath,
                latestSaved: DetectionImageSaved, mayPublish: () => detectionGeneration == Volatile.Read(ref _detectionImageGeneration), latestFailed: DetectionImageFailed, latestPublishing: DetectionImagePublishing,
                nativeSave: _service is IVisionCameraNativeImageSaver saver ? path => saver.SaveFrameAsync(path) : null);
            SetSaveStatus("图片已加入后台保存队列。");
            _ = ObserveQueuedSaveAsync(completion);
        }
        catch (Exception exception)
        {
            _continuousSavingRequested = false;
            _saveQueueFailure = $"连续保存已停止：{exception.Message}";
            SetSaveStatus(_saveQueueFailure);
        }
        finally
        {
            _continuousSavePending = false;
            if (_continuousSavingRequested && _service?.IsCapturing == true) _saveTimer.Start();
            UpdateControlAvailability();
        }
    }

    private async Task QueueCenterDebugImageAsync()
    {
        if (_isReleasing || !_centerDebugRequested || _centerDebugPending) return;
        BitmapSource? latestImage = GetLatestCapturedImage();
        string? imagePath = _centerDebugImagePath;
        Func<Task<VisionHoleCenter?>>? requestHoleCenter = _holeCenterDebugRequest;
        Func<string, Task<VisionHoleCenter?>>? requestOuterCenter = _outerCenterDebugRequest;
        if (latestImage is null || string.IsNullOrWhiteSpace(imagePath) ||
            (_holeCenterDebugEnabled && requestHoleCenter is null) || (_outerCenterDebugEnabled && requestOuterCenter is null)) return;

        int generation = Volatile.Read(ref _centerDebugGeneration);
        BitmapSource image = latestImage;
        _centerDebugPending = true;
        try
        {
            Task<string> completion = await _imageSaveQueue.QueueLatestAsync(image, imagePath,
                mayPublish: () => generation == Volatile.Read(ref _centerDebugGeneration) && _centerDebugRequested,
                nativeSave: _service is IVisionCameraNativeImageSaver saver ? path => saver.SaveFrameAsync(path) : null);
            await completion;
            if (generation != Volatile.Read(ref _centerDebugGeneration) || !_centerDebugRequested) return;

            bool requestHole = _holeCenterDebugEnabled || _centerDeltaDebugEnabled;
            bool requestOuter = _outerCenterDebugEnabled || _centerDeltaDebugEnabled;
            VisionHoleCenter? holeCenter = requestHole ? await requestHoleCenter!() : null;
            if (generation != Volatile.Read(ref _centerDebugGeneration) || !_centerDebugRequested) return;
            VisionHoleCenter? outerCenter = requestOuter ? await requestOuterCenter!(imagePath) : null;
            if (generation != Volatile.Read(ref _centerDebugGeneration) || !_centerDebugRequested) return;

            ShowCenterMarkers(_holeCenterDebugEnabled ? holeCenter : null, _outerCenterDebugEnabled ? outerCenter : null,
                holeCenter, outerCenter, image.PixelWidth, image.PixelHeight);
            if (requestHole && holeCenter is null) SetStatus("识别程序未返回有效孔圆心");
            else if (requestOuter && outerCenter is null) SetStatus("圆环检测 HTTP 接口未返回有效外圆心");
            else if (_centerDeltaDebugEnabled && holeCenter is not null && outerCenter is not null)
            {
                double deltaX = outerCenter.X - holeCenter.X;
                double deltaY = outerCenter.Y - holeCenter.Y;
                SetStatus($"圆心差值：ΔX {deltaX:F2} px，ΔY {deltaY:F2} px");
            }
            else SetStatus("圆心实时显示已更新");
        }
        catch (Exception exception)
        {
            if (generation == Volatile.Read(ref _centerDebugGeneration) && _centerDebugRequested)
            {
                ClearHoleCenterMarker();
                SetStatus($"圆心实时显示失败：{exception.Message}");
            }
        }
        finally
        {
            _centerDebugPending = false;
        }
    }

    private void ShowCenterMarkers(VisionHoleCenter? holeMarker, VisionHoleCenter? outerMarker,
        VisionHoleCenter? holeCenter, VisionHoleCenter? outerCenter, int pixelWidth, int pixelHeight)
    {
        _holeCenter = holeMarker;
        _holeCenterImageWidth = holeMarker?.ImageWidth ?? pixelWidth;
        _holeCenterImageHeight = holeMarker?.ImageHeight ?? pixelHeight;
        _outerCenter = outerMarker;
        _outerCenterImageWidth = outerMarker?.ImageWidth ?? pixelWidth;
        _outerCenterImageHeight = outerMarker?.ImageHeight ?? pixelHeight;
        if (_centerDeltaDebugEnabled && holeCenter is not null && outerCenter is not null)
        {
            double deltaX = outerCenter.X - holeCenter.X;
            double deltaY = outerCenter.Y - holeCenter.Y;
            double distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
            CenterDeltaText.Text = $"ΔX  {deltaX.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)} px    " +
                $"ΔY  {deltaY.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)} px    " +
                $"Δ  {distance.ToString("0.00", CultureInfo.InvariantCulture)} px";
            CenterDeltaText.Visibility = Visibility.Visible;
        }
        else
        {
            CenterDeltaText.Visibility = _centerDeltaDebugEnabled ? Visibility.Visible : Visibility.Collapsed;
            CenterDeltaText.Text = _centerDeltaDebugEnabled ? "等待两个圆心结果…" : string.Empty;
        }
        UpdateHoleCenterMarkerGeometry();
    }

    private void ClearHoleCenterMarker()
    {
        _holeCenter = null;
        _outerCenter = null;
        _holeCenterImageWidth = 0;
        _holeCenterImageHeight = 0;
        _outerCenterImageWidth = 0;
        _outerCenterImageHeight = 0;
        HoleCenterHorizontalLine.Visibility = Visibility.Collapsed;
        HoleCenterVerticalLine.Visibility = Visibility.Collapsed;
        OuterCenterHorizontalLine.Visibility = Visibility.Collapsed;
        OuterCenterVerticalLine.Visibility = Visibility.Collapsed;
        CenterDeltaText.Visibility = Visibility.Collapsed;
    }

    private void UpdateHoleCenterMarkerGeometry()
    {
        double scale = Math.Max(0.0001, _imageScale.ScaleX);
        double halfLength = 12 / scale;
        double thickness = 2 / scale;
        UpdateCenterCrosshair(_holeCenter, _holeCenterImageWidth, _holeCenterImageHeight,
            HoleCenterHorizontalLine, HoleCenterVerticalLine, halfLength, thickness);
        UpdateCenterCrosshair(_outerCenter, _outerCenterImageWidth, _outerCenterImageHeight,
            OuterCenterHorizontalLine, OuterCenterVerticalLine, halfLength, thickness);
    }

    private void UpdateCenterCrosshair(VisionHoleCenter? center, int imageWidth, int imageHeight,
        System.Windows.Shapes.Line horizontal, System.Windows.Shapes.Line vertical, double halfLength, double thickness)
    {
        if (center is null || imageWidth <= 0 || imageHeight <= 0 || CameraImageCanvas.Width <= 0 || CameraImageCanvas.Height <= 0 ||
            center.X < 0 || center.X > imageWidth || center.Y < 0 || center.Y > imageHeight)
        {
            horizontal.Visibility = Visibility.Collapsed;
            vertical.Visibility = Visibility.Collapsed;
            return;
        }

        double x = center.X * CameraImageCanvas.Width / imageWidth;
        double y = center.Y * CameraImageCanvas.Height / imageHeight;
        horizontal.X1 = x - halfLength;
        horizontal.X2 = x + halfLength;
        horizontal.Y1 = horizontal.Y2 = y;
        vertical.X1 = vertical.X2 = x;
        vertical.Y1 = y - halfLength;
        vertical.Y2 = y + halfLength;
        horizontal.StrokeThickness = vertical.StrokeThickness = thickness;
        horizontal.Visibility = vertical.Visibility = Visibility.Visible;
    }

    private async Task ObserveQueuedSaveAsync(Task<string> completion)
    {
        try
        {
            string file = await completion;
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (_saveQueueFailure is null) SetSaveStatus($"图片已保存：{Path.GetFileName(file)}");
            });
        }
        catch (Exception exception)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            await Dispatcher.InvokeAsync(() =>
            {
                _continuousSavingRequested = false;
                _saveTimer.Stop();
                UpdateControlAvailability();
                _saveQueueFailure = $"保存失败，连续保存已停止：{exception.Message}";
                SetSaveStatus(_saveQueueFailure);
            });
        }
    }

    private async void OpenSaveFolder_Click(object sender, RoutedEventArgs e)
    {
        string directory = SavePathTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(directory)) { SetSaveStatus("请先选择图片保存路径。"); return; }
        try
        {
            await Task.Run(() => VisionImageSaveQueue.EnsureSaveDirectory(directory));
            await Task.Run(() => Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true }));
        }
        catch (Exception exception) { SetSaveStatus($"打开图片文件夹失败：{exception.Message}"); }
    }

    private void SavePathTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _preferences = _preferences with { SavePath = SavePathTextBox.Text.Trim() };
        _savePreferences?.Invoke(_preferences);
    }

    private void BrowsePath_Click(object sender, RoutedEventArgs e)
    {
        using System.Windows.Forms.FolderBrowserDialog dialog = new() { SelectedPath = SavePathTextBox.Text, Description = "选择相机图片保存文件夹" };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            SavePathTextBox.Text = dialog.SelectedPath;
            if (_selectedDevice is VisionCameraDevice device) SavePreferences(device);
            else
            {
                _preferences = _preferences with { SavePath = dialog.SelectedPath };
                _savePreferences?.Invoke(_preferences);
            }
        }
    }

    private void Service_FrameArrived(object? sender, VisionCameraFrameEventArgs e)
    {
        if (_isReleasing || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        lock (_frameDispatchLock)
        {
            _latestCapturedImage = e.Image;
            _pendingImage = e.Image;
            if (_frameDispatchPending) return;
            _frameDispatchPending = true;
        }

        try
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
            {
                BitmapSource? image;
                lock (_frameDispatchLock)
                {
                    image = _pendingImage;
                    _pendingImage = null;
                    _frameDispatchPending = false;
                }
                if (image is null || _isReleasing) return;
                _latestImage = image;
                CameraImage.Source = image;
                if (CameraImageCanvas.Width != image.Width || CameraImageCanvas.Height != image.Height)
                {
                    CameraImageCanvas.Width = image.Width;
                    CameraImageCanvas.Height = image.Height;
                    CameraImage.Width = image.Width;
                    CameraImage.Height = image.Height;
                    _imageViewAdjusted = false;
                }
                UpdateHoleCenterMarkerGeometry();
                ResetImageViewButton.IsEnabled = true;
                if (!_imageViewAdjusted) ResetImageView();
                ImageHintPanel.Visibility = Visibility.Collapsed;
                UpdateControlAvailability();
            });
        }
        catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            lock (_frameDispatchLock)
            {
                _pendingImage = null;
                _frameDispatchPending = false;
            }
        }
    }

    private void CameraViewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (CameraImage.Source is null) return;
        Point pointer = e.GetPosition(CameraViewport);
        double factor = e.Delta > 0 ? ImageZoomStep : 1 / ImageZoomStep;
        double zoom = Math.Clamp(_userZoom * factor, MinimumImageZoom, MaximumImageZoom);
        factor = zoom / _userZoom;
        _userZoom = zoom;
        _imageViewAdjusted = true;
        _imageTranslation.X = pointer.X - (pointer.X - _imageTranslation.X) * factor;
        _imageTranslation.Y = pointer.Y - (pointer.Y - _imageTranslation.Y) * factor;
        _imageScale.ScaleX = _fitScale * _userZoom;
        _imageScale.ScaleY = _fitScale * _userZoom;
        UpdateHoleCenterMarkerGeometry();
        ConstrainImageTranslation();
        e.Handled = true;
    }

    private void CameraViewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (CameraImage.Source is null) return;
        if (ResetImageViewButton.IsMouseOver || ReviewDefectResultButton.IsMouseOver) return;
        _isDraggingImage = true;
        _dragStartPointer = e.GetPosition(CameraViewport);
        _dragStartTranslation = new Point(_imageTranslation.X, _imageTranslation.Y);
        _imageViewAdjusted = true;
        CameraViewport.Cursor = Cursors.SizeAll;
        CameraViewport.CaptureMouse();
        e.Handled = true;
    }

    private void CameraViewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingImage) return;
        Point pointer = e.GetPosition(CameraViewport);
        _imageTranslation.X = _dragStartTranslation.X + pointer.X - _dragStartPointer.X;
        _imageTranslation.Y = _dragStartTranslation.Y + pointer.Y - _dragStartPointer.Y;
        ConstrainImageTranslation();
    }

    private void CameraViewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingImage) return;
        _isDraggingImage = false;
        CameraViewport.ReleaseMouseCapture();
        CameraViewport.Cursor = Cursors.Arrow;
    }

    private void CameraViewport_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _isDraggingImage = false;
        CameraViewport.Cursor = Cursors.Arrow;
    }

    private void CameraViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_imageViewAdjusted) ResetImageView();
        else ConstrainImageTranslation();
    }

    private void ResetImageView_Click(object sender, RoutedEventArgs e) => ResetImageView();

    private void ResetImageView()
    {
        if (CameraImage.Source is not BitmapSource image || CameraViewport.ActualWidth <= 0 || CameraViewport.ActualHeight <= 0) return;
        _fitScale = Math.Min(CameraViewport.ActualWidth / image.Width, CameraViewport.ActualHeight / image.Height);
        if (!double.IsFinite(_fitScale) || _fitScale <= 0) _fitScale = 1;
        _userZoom = 1;
        _imageScale.ScaleX = _fitScale;
        _imageScale.ScaleY = _fitScale;
        _imageTranslation.X = (CameraViewport.ActualWidth - image.Width * _fitScale) / 2;
        _imageTranslation.Y = (CameraViewport.ActualHeight - image.Height * _fitScale) / 2;
        _imageViewAdjusted = false;
        UpdateHoleCenterMarkerGeometry();
    }
    private void ConstrainImageTranslation()
    {
        if (CameraImage.Source is null || CameraViewport.ActualWidth <= 0 || CameraViewport.ActualHeight <= 0) return;
        double scaledWidth = CameraImageCanvas.Width * _imageScale.ScaleX;
        double scaledHeight = CameraImageCanvas.Height * _imageScale.ScaleY;
        _imageTranslation.X = scaledWidth <= CameraViewport.ActualWidth
            ? (CameraViewport.ActualWidth - scaledWidth) / 2
            : Math.Clamp(_imageTranslation.X, CameraViewport.ActualWidth - scaledWidth, 0);
        _imageTranslation.Y = scaledHeight <= CameraViewport.ActualHeight
            ? (CameraViewport.ActualHeight - scaledHeight) / 2
            : Math.Clamp(_imageTranslation.Y, CameraViewport.ActualHeight - scaledHeight, 0);
    }

    private void Service_CaptureFailed(object? sender, VisionCameraErrorEventArgs e) => Dispatcher.BeginInvoke(async () =>
    {
        _continuousSavingRequested = false;
        _saveTimer.Stop();
        _centerDebugTimer.Stop();
        ClearHoleCenterMarker();
        if (_service is not null)
        {
            try { await _service.StopCaptureAsync(); }
            catch (Exception exception) { SetStatus($"操作失败：{exception.Message}"); }
        }
        UpdateControlAvailability();
        ImageHintText.Text = $"实时预览已停止：{e.Message}";
        ImageHintPanel.Visibility = Visibility.Visible;
        SetStatus($"相机预览失败：{e.Message}");
    });

    private BitmapSource? GetLatestCapturedImage()
    {
        lock (_frameDispatchLock) return _latestCapturedImage;
    }

    private void SetStatus(string text) => OperationStatusText.Text = text;
    private void SetSaveStatus(string text) => SaveStatusText.Text = text;
}

public sealed class CameraToolbarLayout : System.Windows.Controls.Panel
{
    private const double ColumnGap = 12;
    private const double RowGap = 6;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement group in InternalChildren)
            group.Measure(new Size(double.PositiveInfinity, availableSize.Height));

        double width = 0;
        double height = 0;
        foreach (var row in GetRows(availableSize.Width))
        {
            width = Math.Max(width, row.Width);
            height += (row.Start > 0 ? RowGap : 0) + row.Height;
        }
        return new Size(Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double top = 0;
        foreach (var row in GetRows(finalSize.Width))
        {
            double gapWidth = (row.End - row.Start - 1) * ColumnGap;
            double contentWidth = row.Width - gapWidth;
            double extraWidth = Math.Max(0, finalSize.Width - row.Width);
            double left = 0;
            for (int index = row.Start; index < row.End; index++)
            {
                UIElement group = InternalChildren[index];
                double preferredWidth = group.DesiredSize.Width;
                double groupWidth = preferredWidth + (contentWidth > 0 ? extraWidth * preferredWidth / contentWidth : 0);
                group.Arrange(new Rect(left, top, groupWidth, row.Height));
                left += groupWidth + ColumnGap;
            }
            top += row.Height + RowGap;
        }
        return finalSize;
    }

    private IEnumerable<(int Start, int End, double Width, double Height)> GetRows(double availableWidth)
    {
        int start = 0;
        double width = 0;
        double height = 0;
        for (int index = 0; index < InternalChildren.Count; index++)
        {
            Size size = InternalChildren[index].DesiredSize;
            if (index > start && width + ColumnGap + size.Width > availableWidth)
            {
                yield return (start, index, width, height);
                start = index;
                width = 0;
                height = 0;
            }
            width += (index > start ? ColumnGap : 0) + size.Width;
            height = Math.Max(height, size.Height);
        }
        if (start < InternalChildren.Count)
            yield return (start, InternalChildren.Count, width, height);
    }
}

using System.Globalization;
using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NLog;
using ShapeTemplateIntegration;
using TensileNeW.Models;
using TensileNeW.Services;
using ShapeEllipse = System.Windows.Shapes.Ellipse;
using ShapeLine = System.Windows.Shapes.Line;
using ShapeRectangle = System.Windows.Shapes.Rectangle;

namespace TensileNeW.Controls;

public partial class VisionCameraPanel : System.Windows.Controls.UserControl
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private const double MinimumImageZoom = 0.1;
    private const double MaximumImageZoom = 16;
    private const double ImageZoomStep = 1.15;
    private const double MinimumPreviewHeight = 180;
    private const double DefaultReference2DisplacementCorrectionFactor =
        SettingModel.DefaultReference2DisplacementCorrectionFactor;
    // 仅用于临时对照测试；默认关闭，正常计算读取实时拉伸位移并乘以 α。
    private const bool UseZeroHeightForReference2Test = false;
    private const int RecognitionIdle = 0;
    private const int RecognitionFrameRequested = 1;
    private const int RecognitionFrameClaimed = 2;
    private readonly DispatcherTimer _parameterTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _saveTimer = new();
    private readonly DispatcherTimer _templateRecognitionTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(300) };
    private IVisionCameraService? _service;
    private IShapeTemplateSession? _templateRecognitionSession;
    private IReadOnlyList<ShapeDetectionResult> _detectionResults = Array.Empty<ShapeDetectionResult>();
    private Task? _recognitionTask;
    private CancellationTokenSource? _recognitionCancellation;
    private TimeSpan _templateRecognitionInterval = TimeSpan.FromMilliseconds(300);
    private BitmapSource? _latestImage;
    private BitmapSource? _latestCapturedImage;
    private int _recognitionState;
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
    private readonly VisionImageSaveQueue _imageSaveQueue = new();
    private string? _saveQueueFailure;
    private bool _continuousSavingRequested;
    private bool _continuousSavePending;
    private bool _singleSavePending;
    private bool _isReleasing;
    private bool _isConnecting;
    private bool? _captureTransitionStarting;
    private string? _captureActionError;
    private string? _connectedDeviceId;
    private string _brandName = "相机";
    private VisionCameraDevice? _selectedDevice;
    private CancellationTokenSource? _connectionMonitorCancellation;
    private int _connectionLossReported;
    private Func<double?>? _currentTensileDisplacementProvider;
    private double _reference2DisplacementCorrectionFactor = DefaultReference2DisplacementCorrectionFactor;
    private Action<double>? _saveGeometryExpansionPercent;
    private double _geometryExpansionPercent = SettingModel.DefaultGeometryExpansionPercent;
    private Action<bool, double, double, double, double>? _saveSearchRegionPreferences;
    private Rect _normalizedSearchRegion = new(0, 0, 1, 1);
    private bool _restoringSearchRegionPreferences;
    private double? _currentReference2D1;
    private double? _currentReference2D2;
    private double? _baselineReference2D1;
    private double? _baselineReference2D2;
    private bool _measurementCycleActive;
    private bool _reference2D1ReachedTarget;
    private bool _reference2D2ReachedTarget;
    private bool _stopRequestedForMeasurementCycle;
    private readonly ScaleTransform _imageScale = new(1, 1);
    private readonly TranslateTransform _imageTranslation = new();
    private Rect? _searchRegion;
    private SearchRegionEditor? _searchRegionEditor;
    private bool _isEditingSearchRegion;
    private readonly ShapeCircleMeasurement?[] _lastCircleByRegion = new ShapeCircleMeasurement?[4];
    private double _fitScale = 1;
    private double _userZoom = 1;
    private bool _imageViewAdjusted;
    private Point _dragStartPointer;
    private Point _dragStartTranslation;
    private bool _isDraggingImage;
    private VisionCameraPreferences _preferences = new(string.Empty, string.Empty, string.Empty);

    public event Action? EmergencyStopRequested;
    public event Action<string>? ConnectionLost;
    public event Action<string, string>? CameraIdentityChanged;

    public VisionCameraPanel()
    {
        InitializeComponent();
        CameraImageCanvas.RenderTransform = new TransformGroup { Children = { _imageScale, _imageTranslation } };
        SavePathTextBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ECS");
        _parameterTimer.Tick += async (_, _) => await ReadParametersAsync(false);
        _saveTimer.Tick += async (_, _) => await QueueContinuousImageAsync();
        _templateRecognitionTimer.Tick += TemplateRecognitionTimer_Tick;
    }

    public void SetBrand(string brandName)
    {
        _brandName = string.IsNullOrWhiteSpace(brandName) ? "相机" : brandName;
        RaiseCameraIdentityChanged();
    }

    private void RaiseCameraIdentityChanged() => CameraIdentityChanged?.Invoke(
        _brandName,
        _selectedDevice?.DisplayName ?? _preferences.DeviceName);

    public void SetUnavailable(string message)
    {
        SetConnectionStatus("SDK不可用", message);
        ConnectionStatusIndicator.Fill = Brushes.IndianRed;
        ImageHintText.Text = message;
        SetStatus(message);
        RefreshDevicesButton.IsEnabled = false;
        ReconnectButton.IsEnabled = false;
        UpdateCaptureControls(connected: false, capturing: false);
        StartIntervalButton.IsEnabled = false;
        StopIntervalButton.IsEnabled = false;
        SaveOneButton.IsEnabled = false;
        EnableTemplateRecognitionCheckBox.IsEnabled = false;
        EnableGeometryCalculationCheckBox.IsEnabled = false;
        RecognitionIntervalTextBox.IsEnabled = false;
    }

    private void PanelLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool stacked = e.NewSize.Width < 680;
        Grid.SetColumnSpan(SaveOperations, stacked ? 3 : 1);
        Grid.SetColumn(AnalysisOperations, stacked ? 0 : 2);
        Grid.SetColumnSpan(AnalysisOperations, stacked ? 3 : 1);
        Grid.SetRow(AnalysisOperations, stacked ? 2 : 0);
        OperationsVerticalDivider.Visibility = stacked ? Visibility.Collapsed : Visibility.Visible;
        OperationsHorizontalDivider.Visibility = stacked ? Visibility.Visible : Visibility.Collapsed;
        UpdateOperationsHeight();
    }

    private void CameraToolbar_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateOperationsHeight();

    private void UpdateOperationsHeight()
    {
        double available = Math.Max(0,
            PanelLayout.ActualHeight - CameraToolbarContent.ActualHeight - CameraToolbarContent.Margin.Bottom
            - CameraPreviewBorder.Margin.Bottom);
        CameraOperations.MaxHeight = available - Math.Min(MinimumPreviewHeight, available / 2);
    }

    private void SetConnectionStatus(string summary, string? detail = null)
    {
        ConnectionStatusText.Text = summary;
        ConnectionStatusBadge.ToolTip = detail ?? summary;
    }

    public void Configure(IVisionCameraService service, VisionCameraPreferences preferences, Action<VisionCameraPreferences> savePreferences,
        bool autoSetParameters, double exposure, double gain, Func<double?> currentTensileDisplacementProvider,
        double reference2DisplacementCorrectionFactor, Action<bool, double, double> saveParameterSettings)
    {
        _service = service;
        _currentTensileDisplacementProvider = currentTensileDisplacementProvider
            ?? throw new ArgumentNullException(nameof(currentTensileDisplacementProvider));
        _reference2DisplacementCorrectionFactor = double.IsFinite(reference2DisplacementCorrectionFactor) &&
            reference2DisplacementCorrectionFactor >= 0
                ? reference2DisplacementCorrectionFactor
                : DefaultReference2DisplacementCorrectionFactor;
        EnableTemplateRecognitionCheckBox.IsEnabled = _templateRecognitionSession is not null;
        _preferences = preferences;
        RaiseCameraIdentityChanged();
        _savePreferences = savePreferences;
        _autoSetParameters = autoSetParameters;
        _automaticExposure = double.IsFinite(exposure) ? exposure : SettingModel.DefaultVisionCameraExposure;
        _automaticGain = double.IsFinite(gain) ? gain : SettingModel.DefaultVisionCameraGain;
        _saveParameterSettings = saveParameterSettings;
        ExposureTextBox.Text = _automaticExposure.ToString("0.###", CultureInfo.InvariantCulture);
        GainTextBox.Text = _automaticGain.ToString("0.###", CultureInfo.InvariantCulture);
        UpdateGeometryBaselineAndTargetDisplays();
        AutoSetParametersCheckBox.IsChecked = _autoSetParameters;
        _parameterSettingsInitialized = true;
        SavePathTextBox.Text = string.IsNullOrWhiteSpace(preferences.SavePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ECS")
            : preferences.SavePath;
        double intervalSeconds = double.IsFinite(preferences.SaveIntervalSeconds) && preferences.SaveIntervalSeconds > 0
            ? preferences.SaveIntervalSeconds
            : SettingModel.DefaultVisionCameraSaveIntervalSeconds;
        IntervalTextBox.Text = intervalSeconds.ToString("0.################", CultureInfo.InvariantCulture);
        _service.FrameArrived += Service_FrameArrived;
        _service.CaptureFailed += Service_CaptureFailed;
        StartConnectionMonitor();
    }

    public void SetReference2DisplacementCorrectionFactor(double correctionFactor)
    {
        if (!double.IsFinite(correctionFactor) || correctionFactor < 0) return;
        _reference2DisplacementCorrectionFactor = correctionFactor;
        RenderDetectionOverlay(CameraImageCanvas.Width, CameraImageCanvas.Height);
    }

    public void SetGeometryExpansionPercent(double expansionPercent, Action<double> saveExpansionPercent)
    {
        _geometryExpansionPercent = double.IsFinite(expansionPercent) && expansionPercent >= 0
            ? expansionPercent
            : SettingModel.DefaultGeometryExpansionPercent;
        _saveGeometryExpansionPercent = saveExpansionPercent;
        GeometryExpansionPercentTextBox.Text = _geometryExpansionPercent.ToString("0.##", CultureInfo.InvariantCulture);
        UpdateGeometryBaselineAndTargetDisplays();
    }

    public void SetSearchRegionPreferences(bool enabled, double x, double y, double width, double height,
        Action<bool, double, double, double, double> savePreferences)
    {
        _saveSearchRegionPreferences = savePreferences ?? throw new ArgumentNullException(nameof(savePreferences));
        _normalizedSearchRegion = IsValidNormalizedSearchRegion(x, y, width, height)
            ? new Rect(x, y, width, height)
            : new Rect(0, 0, 1, 1);
        _searchRegion = CameraImage.Source is BitmapSource image
            ? CreateImageSearchRegion(image.PixelWidth, image.PixelHeight)
            : null;
        Array.Clear(_lastCircleByRegion);

        _restoringSearchRegionPreferences = true;
        try
        {
            EnableSearchRegionCheckBox.IsChecked = enabled;
        }
        finally
        {
            _restoringSearchRegionPreferences = false;
        }

        if (CameraImage.Source is BitmapSource currentImage)
            RenderDetectionOverlay(currentImage.PixelWidth, currentImage.PixelHeight);
    }

    // A measurement cycle starts with PLC data collection and remains active until the existing data-reset event.
    public void BeginGeometryMeasurementCycle()
    {
        if (!_measurementCycleActive)
        {
            _reference2D1ReachedTarget = false;
            _reference2D2ReachedTarget = false;
            _stopRequestedForMeasurementCycle = false;
        }
        _measurementCycleActive = true;
        UpdateGeometryBaselineAndTargetDisplays();
    }

    public void EndGeometryMeasurementCycle()
    {
        _measurementCycleActive = false;
        _reference2D1ReachedTarget = false;
        _reference2D2ReachedTarget = false;
        _stopRequestedForMeasurementCycle = false;
        UpdateGeometryBaselineAndTargetDisplays();
    }

    private void RecordGeometryBaseline_Click(object sender, RoutedEventArgs e)
    {
        if (_measurementCycleActive || _currentReference2D1 is not { } d1 || _currentReference2D2 is not { } d2)
        {
            return;
        }

        _baselineReference2D1 = d1;
        _baselineReference2D2 = d2;
        _reference2D1ReachedTarget = false;
        _reference2D2ReachedTarget = false;
        UpdateGeometryBaselineAndTargetDisplays();
    }

    private void GeometryExpansionPercentTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        string valueText = GeometryExpansionPercentTextBox.Text.Trim();
        bool parsed = double.TryParse(valueText, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) ||
                      double.TryParse(valueText, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        if (!parsed || !double.IsFinite(value) || value < 0)
        {
            GeometryExpansionPercentTextBox.Text = _geometryExpansionPercent.ToString("0.##", CultureInfo.InvariantCulture);
            return;
        }

        _geometryExpansionPercent = value;
        GeometryExpansionPercentTextBox.Text = value.ToString("0.##", CultureInfo.InvariantCulture);
        UpdateGeometryBaselineAndTargetDisplays();
        _saveGeometryExpansionPercent?.Invoke(value);
    }

    private void UpdateGeometryBaselineAndTargetDisplays()
    {
        GeometryBaselineD1TextBox.Text = _baselineReference2D1?.ToString("F2", CultureInfo.CurrentCulture) ?? "--";
        GeometryBaselineD2TextBox.Text = _baselineReference2D2?.ToString("F2", CultureInfo.CurrentCulture) ?? "--";
        GeometryTargetD1TextBox.Text = GetGeometryTarget(_baselineReference2D1)?.ToString("F2", CultureInfo.CurrentCulture) ?? "--";
        GeometryTargetD2TextBox.Text = GetGeometryTarget(_baselineReference2D2)?.ToString("F2", CultureInfo.CurrentCulture) ?? "--";
        RecordGeometryBaselineButton.IsEnabled = !_measurementCycleActive && _currentReference2D1.HasValue && _currentReference2D2.HasValue;
    }

    private double? GetGeometryTarget(double? baseline)
    {
        if (baseline is not { } value) return null;
        double target = value * (1 + _geometryExpansionPercent / 100);
        return double.IsFinite(target) ? target : null;
    }

    private void UpdateCurrentReference2Measurements(double? d1, double? d2)
    {
        _currentReference2D1 = d1 is { } first && double.IsFinite(first) ? first : null;
        _currentReference2D2 = d2 is { } second && double.IsFinite(second) ? second : null;
        UpdateGeometryBaselineAndTargetDisplays();

        if (!_measurementCycleActive || _stopRequestedForMeasurementCycle) return;
        if (GetGeometryTarget(_baselineReference2D1) is { } targetD1 && _currentReference2D1 is { } currentD1 && currentD1 >= targetD1)
        {
            _reference2D1ReachedTarget = true;
        }
        if (GetGeometryTarget(_baselineReference2D2) is { } targetD2 && _currentReference2D2 is { } currentD2 && currentD2 >= targetD2)
        {
            _reference2D2ReachedTarget = true;
        }

        // Both dimensions must have crossed their targets at least once in this data-collection-to-reset cycle.
        if (_reference2D1ReachedTarget && _reference2D2ReachedTarget)
        {
            _stopRequestedForMeasurementCycle = true;
            EmergencyStopRequested?.Invoke();
        }
    }

    public void SetTemplateRecognitionSession(IShapeTemplateSession? session)
    {
        _templateRecognitionSession = session;
        EnableTemplateRecognitionCheckBox.IsEnabled = session is not null && _service is not null;
        if (session is null)
        {
            EnableTemplateRecognitionCheckBox.IsChecked = false;
            SetStatus("未加载形状模板，模板识别不可用");
        }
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
            SetStatus($"自动开始实时采集失败：{exception.Message}");
        }
    }

    public async Task<bool> ReconnectAsync()
    {
        if (_service is null || _selectedDevice is null)
        {
            return false;
        }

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
        _templateRecognitionTimer.Stop();
        Interlocked.Exchange(ref _recognitionState, RecognitionIdle);
        _service?.CancelGray8SnapshotRequest();
        _recognitionCancellation?.Cancel();
        _isReleasing = true;
        _continuousSavingRequested = false;
        try
        {
            if (_recognitionTask is not null)
            {
                try { await _recognitionTask; }
                catch (Exception exception) { SetStatus($"结束模板识别失败：{exception.Message}"); }
            }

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

    private async void RefreshDevices_Click(object sender, RoutedEventArgs e) => await RefreshDevicesAsync(autoConnectSavedDevice: false);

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
                if (service is null || !service.IsConnected || _isReleasing)
                {
                    if (service is null || !service.IsConnected)
                    {
                        Interlocked.Exchange(ref _connectionLossReported, 0);
                    }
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

                if (healthy)
                {
                    Interlocked.Exchange(ref _connectionLossReported, 0);
                }
                else if (Interlocked.Exchange(ref _connectionLossReported, 1) == 0)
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
        if (_isReleasing || !ReferenceEquals(_service, service))
        {
            return;
        }

        CancelPendingRecognitionSnapshot();
        _parameterTimer.Stop();
        _saveTimer.Stop();
        _continuousSavingRequested = false;
        _continuousSavePending = false;
        _singleSavePending = false;
        _connectedDeviceId = null;
        _latestImage = null;
        lock (_frameDispatchLock) _latestCapturedImage = null;
        CameraImage.Source = null;
        ImageHintText.Text = "检测到相机已掉线，请点击“重连相机”。";
        ImageHintPanel.Visibility = Visibility.Visible;
        SetConnectionStatus("已掉线", "相机已掉线");
        ConnectionStatusIndicator.Fill = Brushes.IndianRed;
        SetStatus("相机连接已断开");
        UpdateControlAvailability();
        ConnectionLost?.Invoke("检测到工业相机已掉线。");
    }

    private async Task RefreshDevicesAsync(bool autoConnectSavedDevice)
    {
        if (_service is null) return;
        _isRefreshingDevices = true;
        UpdateCaptureControls(_service.IsConnected, _service.IsCapturing);
        RefreshDevicesButton.IsEnabled = false;
        ReconnectButton.IsEnabled = false;
        SetConnectionStatus("搜索中…", "正在搜索相机…");
        ConnectionStatusIndicator.Fill = Brushes.DodgerBlue;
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
            RaiseCameraIdentityChanged();
            if (devices.Count == 0)
            {
                SetConnectionStatus("未发现", "未发现相机");
                ConnectionStatusIndicator.Fill = Brushes.IndianRed;
                ImageHintText.Text = "未发现相机，请检查相机供电和连接后点击“查找相机”。";
                return;
            }

            if (autoConnectSavedDevice)
            {
                await ConnectSelectedDeviceAsync(isAutomatic: true);
            }
            else if (preferredDevice is null)
            {
                SetConnectionStatus("已找到", $"已找到相机：{_selectedDevice?.DisplayName}");
                ConnectionStatusIndicator.Fill = Brushes.DarkOrange;
                ImageHintText.Text = "已找到相机，点击“连接相机”即可开始使用。";
            }
            else
            {
                bool alreadyConnected = _service.IsConnected && string.Equals(preferredDevice.Id, _connectedDeviceId, StringComparison.Ordinal);
                SetConnectionStatus(alreadyConnected ? "已连接" : "已找到",
                    alreadyConnected ? $"已连接：{preferredDevice.DisplayName}" : "已找到上次使用的相机");
                ConnectionStatusIndicator.Fill = alreadyConnected ? Brushes.ForestGreen : Brushes.DarkOrange;
                ImageHintText.Text = alreadyConnected
                    ? "相机已连接，可开始实时采集。"
                    : $"找到上次使用的相机，点击“{ConnectionActionText}”即可开始使用。";
            }
        }
        catch (Exception exception)
        {
            SetConnectionStatus("搜索失败", "搜索相机失败");
            ConnectionStatusIndicator.Fill = Brushes.IndianRed;
            SetStatus($"搜索相机失败：{exception.Message}");
        }
        finally
        {
            RefreshDevicesButton.IsEnabled = true;
            _isRefreshingDevices = false;
            _isConnecting = false;
            UpdateControlAvailability();
        }
    }

    private async void Reconnect_Click(object sender, RoutedEventArgs e) => await ReconnectAsync();

    private async Task ConnectSelectedDeviceAsync(bool isAutomatic, bool forceReconnect = false)
    {
        if (_isReleasing || _service is null || _selectedDevice is not VisionCameraDevice device) return;
        _isConnecting = true;
        _captureActionError = null;
        UpdateCaptureControls(_service.IsConnected, _service.IsCapturing);
        _parameterTimer.Stop();
        _saveTimer.Stop();
        if (forceReconnect)
        {
            _continuousSavingRequested = false;
            _continuousSavePending = false;
            _singleSavePending = false;
            _latestImage = null;
            lock (_frameDispatchLock) _latestCapturedImage = null;
            CameraImage.Source = null;
            ImageHintPanel.Visibility = Visibility.Visible;
        }
        RefreshDevicesButton.IsEnabled = false;
        ReconnectButton.IsEnabled = false;
        ConnectionStatusIndicator.Fill = Brushes.DodgerBlue;
        SetConnectionStatus("连接中…", isAutomatic ? "正在自动连接…" : $"正在{ConnectionActionText}…");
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
            {
                await _service.ReconnectAsync(device.Id);
            }
            else
            {
                await _service.ConnectAsync(device.Id);
            }
            _connectedDeviceId = device.Id;
            Interlocked.Exchange(ref _connectionLossReported, 0);
            RaiseCameraIdentityChanged();
            _parametersEdited = false;
            SetConnectionStatus("已连接", $"已连接：{device.DisplayName}");
            ConnectionStatusIndicator.Fill = Brushes.ForestGreen;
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
            string? captureStartFailureMessage = null;
            try
            {
                await EnsureCaptureAsync();
            }
            catch (Exception captureException)
            {
                captureStartFailureMessage = captureException.Message;
                _captureActionError = $"自动开始实时采集失败：{captureStartFailureMessage}";
                SetStatus(_captureActionError);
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
                    ? "相机已连接，点击“开始实时采集”显示实时画面。"
                    : $"相机已连接，但实时采集启动失败：{captureStartFailureMessage}。请点击“开始实时采集”重试。";
                ImageHintPanel.Visibility = Visibility.Visible;
            }
        }
        catch (Exception exception)
        {
            if (!_service.IsConnected) _connectedDeviceId = null;
            SetConnectionStatus("连接失败");
            ConnectionStatusIndicator.Fill = Brushes.IndianRed;
            ImageHintText.Text = isAutomatic
                ? $"上次使用的相机暂不可用，请检查设备后点击“{ConnectionActionText}”重试。"
                : "相机连接失败，请确认设备后重试。";
            ImageHintPanel.Visibility = Visibility.Visible;
            SetStatus($"{(isAutomatic ? "自动连接" : ConnectionActionText)}失败：{exception.Message}");
        }
        finally
        {
            _isConnecting = false;
            RefreshDevicesButton.IsEnabled = true;
            UpdateControlAvailability();
        }
    }

    private bool ShowReconnectAction => _selectedDevice is { } device &&
        (string.Equals(device.Id, _connectedDeviceId, StringComparison.Ordinal) ||
         string.Equals(device.Id, _preferences.DeviceId, StringComparison.Ordinal));

    private string ConnectionActionText => ShowReconnectAction ? "重连相机" : "连接相机";

    private void UpdateControlAvailability()
    {
        bool connected = _service?.IsConnected == true;
        bool capturing = _service?.IsCapturing == true;
        bool cameraActionsAvailable = !_isConnecting && !_isRefreshingDevices && !_captureTransitionStarting.HasValue;
        ReconnectButton.IsEnabled = cameraActionsAvailable && _selectedDevice is not null;
        ConnectActionIcon.Visibility = ShowReconnectAction ? Visibility.Collapsed : Visibility.Visible;
        ReconnectActionIcon.Visibility = ShowReconnectAction ? Visibility.Visible : Visibility.Collapsed;
        ConnectionActionLabel.Text = ConnectionActionText;
        ExposureTextBox.IsEnabled = connected;
        GainTextBox.IsEnabled = connected;
        ApplyParametersButton.IsEnabled = connected && _parametersEdited &&
            double.TryParse(ExposureTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double exposure) && double.IsFinite(exposure) &&
            double.TryParse(GainTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double gain) && double.IsFinite(gain);
        UpdateCaptureControls(connected, capturing);
        StartIntervalButton.IsEnabled = capturing && !_continuousSavingRequested && !_continuousSavePending;
        StopIntervalButton.IsEnabled = _continuousSavingRequested;
        SaveOneButton.IsEnabled = capturing && GetLatestCapturedImage() is not null && !_singleSavePending;
        RefreshDevicesButton.IsEnabled = cameraActionsAvailable;
    }

    private void UpdateCaptureControls(bool connected, bool capturing)
    {
        CaptureToggleButton.IsEnabled = connected && !_isConnecting && !_isRefreshingDevices && !_captureTransitionStarting.HasValue;
        bool showStop = connected && capturing;
        StartCaptureIcon.Visibility = showStop ? Visibility.Collapsed : Visibility.Visible;
        StopCaptureIcon.Visibility = showStop ? Visibility.Visible : Visibility.Collapsed;
        CaptureActionLabel.Text = showStop ? "结束实时采集" : "开始实时采集";
        (CaptureStatusText.Text, CaptureStatusIndicator.Fill) = (connected, _captureTransitionStarting, capturing, _captureActionError) switch
        {
            (false, _, _, _) => ("未采集", Brushes.Gray),
            (true, true, _, _) => ("启动中…", Brushes.DodgerBlue),
            (true, false, _, _) => ("结束中…", Brushes.DodgerBlue),
            (true, null, true, not null) => ("仍在采集", Brushes.IndianRed),
            (true, null, false, not null) => ("采集失败", Brushes.IndianRed),
            (true, null, true, null) => ("采集中", Brushes.ForestGreen),
            _ => ("未采集", Brushes.Gray)
        };
        CaptureStatusBadge.ToolTip = connected && _captureActionError is not null
            ? $"{CaptureStatusText.Text}：{_captureActionError}"
            : CaptureStatusText.Text;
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
    private async void CaptureToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isReleasing || _isConnecting || _isRefreshingDevices || _captureTransitionStarting.HasValue ||
            _service is not { IsConnected: true } service) return;

        bool starting = !service.IsCapturing;
        _captureTransitionStarting = starting;
        _captureActionError = null;
        UpdateControlAvailability();
        try
        {
            if (starting)
            {
                await EnsureCaptureAsync();
                SetStatus("实时采集已开始");
            }
            else
            {
                CancelPendingRecognitionSnapshot();
                _continuousSavingRequested = false;
                _saveTimer.Stop();
                await service.StopCaptureAsync();
                SetStatus("实时采集已结束");
            }
        }
        catch (Exception exception)
        {
            _captureActionError = $"{(starting ? "开始" : "结束")}实时采集失败：{exception.Message}";
            SetStatus(_captureActionError);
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

    private void StartInterval_Click(object sender, RoutedEventArgs e)
    {
        if (_service?.IsCapturing != true)
        {
            SetStatus("请先开始实时采集，再进行连续保存。");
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

    private void StopInterval_Click(object sender, RoutedEventArgs e)
    {
        _continuousSavingRequested = false;
        _saveTimer.Stop();
        UpdateControlAvailability();
        SetSaveStatus("连续保存已结束");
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
            Task<string> completion = await _imageSaveQueue.QueueAsync(image, directory,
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
            await Task.Run(() => Directory.CreateDirectory(directory));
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
        if (e.Image is { } previewImage)
        {
            bool scheduleDispatch = false;
            lock (_frameDispatchLock)
            {
                _latestCapturedImage = previewImage;
                _pendingImage = previewImage;
                if (!_frameDispatchPending)
                {
                    _frameDispatchPending = true;
                    scheduleDispatch = true;
                }
            }

            if (scheduleDispatch)
            {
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
                        if (CameraImageCanvas.Width != image.PixelWidth || CameraImageCanvas.Height != image.PixelHeight)
                        {
                            _searchRegion = CreateImageSearchRegion(image.PixelWidth, image.PixelHeight);
                            _searchRegionEditor = null;
                            Array.Clear(_lastCircleByRegion);
                            CameraImageCanvas.Width = image.PixelWidth;
                            CameraImageCanvas.Height = image.PixelHeight;
                            CameraImage.Width = image.PixelWidth;
                            CameraImage.Height = image.PixelHeight;
                            _imageViewAdjusted = false;
                            _detectionResults = Array.Empty<ShapeDetectionResult>();
                            DetectionOverlayCanvas.Width = image.PixelWidth;
                            DetectionOverlayCanvas.Height = image.PixelHeight;
                            RenderDetectionOverlay(image.PixelWidth, image.PixelHeight);
                        }
                        // 标记跟随识别结果更新，不在每个预览帧重复清空、计算和创建控件。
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
        }

        VisionCameraGray8Frame? recognitionFrame = e.TakeGray8Snapshot();
        if (recognitionFrame is null) return;
        if (Interlocked.CompareExchange(ref _recognitionState,
                RecognitionFrameClaimed, RecognitionFrameRequested) != RecognitionFrameRequested)
        {
            recognitionFrame.Dispose();
            return;
        }
        try
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Normal,
                () => StartRecognitionForFrame(recognitionFrame));
        }
        catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            recognitionFrame.Dispose();
            Interlocked.CompareExchange(ref _recognitionState,
                RecognitionIdle, RecognitionFrameClaimed);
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
        ConstrainImageTranslation();
        e.Handled = true;
    }

    private void CameraViewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (CameraImage.Source is null) return;
        if (ResetImageViewButton.IsMouseOver) return;
        if (_isEditingSearchRegion && CameraImage.Source is BitmapSource source)
        {
            Point imagePoint = ViewportToImage(e.GetPosition(CameraViewport));
            if (imagePoint.X < 0 || imagePoint.Y < 0 || imagePoint.X > source.PixelWidth || imagePoint.Y > source.PixelHeight)
                return;

            SearchRegionHandle handle = _searchRegion is Rect current
                ? SearchRegionEditor.HitTest(current, imagePoint, 6 / Math.Max(_imageScale.ScaleX, 0.001))
                    ?? SearchRegionHandle.Create
                : SearchRegionHandle.Create;
            Rect original = _searchRegion ?? Rect.Empty;
            _searchRegionEditor = new SearchRegionEditor(original, imagePoint, handle, source.PixelWidth, source.PixelHeight);
            CameraViewport.CaptureMouse();
            CameraViewport.Cursor = handle == SearchRegionHandle.Move ? Cursors.SizeAll : Cursors.Cross;
            RenderDetectionOverlay(source.PixelWidth, source.PixelHeight);
            e.Handled = true;
            return;
        }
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
        if (_searchRegionEditor is not null && CameraImage.Source is BitmapSource source)
        {
            _searchRegionEditor.Update(ViewportToImage(e.GetPosition(CameraViewport)));
            RenderDetectionOverlay(source.PixelWidth, source.PixelHeight);
            e.Handled = true;
            return;
        }
        if (!_isDraggingImage) return;
        Point pointer = e.GetPosition(CameraViewport);
        _imageTranslation.X = _dragStartTranslation.X + pointer.X - _dragStartPointer.X;
        _imageTranslation.Y = _dragStartTranslation.Y + pointer.Y - _dragStartPointer.Y;
        ConstrainImageTranslation();
    }

    private void CameraViewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_searchRegionEditor is not null && CameraImage.Source is BitmapSource source)
        {
            _searchRegionEditor.Update(ViewportToImage(e.GetPosition(CameraViewport)));
            _searchRegion = _searchRegionEditor.ToImageRectangle();
            UpdateNormalizedSearchRegion(_searchRegion.Value, source.PixelWidth, source.PixelHeight);
            SaveSearchRegionPreferences();
            _searchRegionEditor = null;
            Array.Clear(_lastCircleByRegion);
            CameraViewport.ReleaseMouseCapture();
            CameraViewport.Cursor = Cursors.Arrow;
            RenderDetectionOverlay(source.PixelWidth, source.PixelHeight);
            e.Handled = true;
            return;
        }
        if (!_isDraggingImage) return;
        _isDraggingImage = false;
        CameraViewport.ReleaseMouseCapture();
        CameraViewport.Cursor = Cursors.Arrow;
    }

    private void CameraViewport_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _isDraggingImage = false;
        _searchRegionEditor = null;
        CameraViewport.Cursor = Cursors.Arrow;
    }

    private void CameraViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_imageViewAdjusted) ResetImageView();
        else ConstrainImageTranslation();
    }

    private void ResetImageView_Click(object sender, RoutedEventArgs e) => ResetImageView();

    private void TemplateRecognition_Changed(object sender, RoutedEventArgs e)
    {
        bool enabled = EnableTemplateRecognitionCheckBox.IsChecked == true && _templateRecognitionSession is not null;
        RecognitionIntervalTextBox.IsEnabled = enabled;
        EnableGeometryCalculationCheckBox.IsEnabled = enabled;
        if (enabled)
        {
            _templateRecognitionTimer.Interval = _templateRecognitionInterval;
            _templateRecognitionTimer.Start();
            SetStatus(_latestImage is null ? "模板识别已启用，等待相机图像" : "模板识别已启用");
        }
        else
        {
            _templateRecognitionTimer.Stop();
            Interlocked.Exchange(ref _recognitionState, RecognitionIdle);
            _service?.CancelGray8SnapshotRequest();
            _recognitionCancellation?.Cancel();
            _detectionResults = Array.Empty<ShapeDetectionResult>();
            RenderDetectionOverlay(CameraImageCanvas.Width, CameraImageCanvas.Height);
            SetStatus("模板识别已关闭");
        }
    }

    private void SearchRegion_Changed(object sender, RoutedEventArgs e)
    {
        Array.Clear(_lastCircleByRegion);
        if (EnableSearchRegionCheckBox.IsChecked != true)
        {
            _isEditingSearchRegion = false;
            EditSearchRegionButton.Content = "编辑区域";
            CameraViewport.Cursor = Cursors.Arrow;
        }
        else if (_searchRegion is null && CameraImage.Source is BitmapSource currentImage)
        {
            _searchRegion = CreateImageSearchRegion(currentImage.PixelWidth, currentImage.PixelHeight);
        }
        if (!_restoringSearchRegionPreferences) SaveSearchRegionPreferences();
        if (CameraImage.Source is BitmapSource image)
            RenderDetectionOverlay(image.PixelWidth, image.PixelHeight);
    }

    private void EditSearchRegion_Click(object sender, RoutedEventArgs e)
    {
        _isEditingSearchRegion = !_isEditingSearchRegion;
        if (_isEditingSearchRegion)
        {
            EnableSearchRegionCheckBox.IsChecked = true;
            if (_searchRegion is null && CameraImage.Source is BitmapSource currentImage)
                _searchRegion = CreateImageSearchRegion(currentImage.PixelWidth, currentImage.PixelHeight);
            EditSearchRegionButton.Content = "结束编辑";
            CameraViewport.Cursor = Cursors.Cross;
            SetStatus("在图像上拖动绘制识别区域；拖动矩形内部可移动，拖动边角可调整大小");
        }
        else
        {
            EditSearchRegionButton.Content = "编辑区域";
            CameraViewport.Cursor = Cursors.Arrow;
            SetStatus("识别区域编辑已结束");
        }
        if (CameraImage.Source is BitmapSource image)
            RenderDetectionOverlay(image.PixelWidth, image.PixelHeight);
    }

    private void FullImageSearchRegion_Click(object sender, RoutedEventArgs e)
    {
        _normalizedSearchRegion = new Rect(0, 0, 1, 1);
        _searchRegion = CameraImage.Source is BitmapSource currentImage
            ? CreateImageSearchRegion(currentImage.PixelWidth, currentImage.PixelHeight)
            : null;
        _searchRegionEditor = null;
        _isEditingSearchRegion = false;
        Array.Clear(_lastCircleByRegion);
        _restoringSearchRegionPreferences = true;
        try
        {
            EnableSearchRegionCheckBox.IsChecked = false;
        }
        finally
        {
            _restoringSearchRegionPreferences = false;
        }
        SaveSearchRegionPreferences();
        EditSearchRegionButton.Content = "编辑区域";
        CameraViewport.Cursor = Cursors.Arrow;
        if (CameraImage.Source is BitmapSource image)
            RenderDetectionOverlay(image.PixelWidth, image.PixelHeight);
    }

    private void GeometryCalculation_Changed(object sender, RoutedEventArgs e)
    {
        RenderDetectionOverlay(CameraImageCanvas.Width, CameraImageCanvas.Height);
    }

    private void RecognitionIntervalTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e) =>
        e.Handled = e.Text.Any(character => !char.IsDigit(character));

    private void RecognitionIntervalTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(RecognitionIntervalTextBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int milliseconds) ||
            milliseconds is < 1 or > 60000)
        {
            SetStatus("识别间隔必须为 1 到 60000 毫秒。已恢复上次有效值。");
            RecognitionIntervalTextBox.Text = ((int)_templateRecognitionInterval.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
            return;
        }

        _templateRecognitionInterval = TimeSpan.FromMilliseconds(milliseconds);
        _templateRecognitionTimer.Interval = _templateRecognitionInterval;
    }

    private void TemplateRecognitionTimer_Tick(object? sender, EventArgs e)
    {
        if (_isReleasing || _recognitionTask is { IsCompleted: false } ||
            EnableTemplateRecognitionCheckBox.IsChecked != true || _service?.IsCapturing != true ||
            _templateRecognitionSession is null)
        {
            return;
        }

        if (Volatile.Read(ref _recognitionState) != RecognitionIdle) return;

        if (Interlocked.CompareExchange(ref _recognitionState,
                RecognitionFrameRequested, RecognitionIdle) != RecognitionIdle)
        {
            return;
        }
        if (!_service.TryRequestGray8Snapshot())
            Interlocked.CompareExchange(ref _recognitionState,
                RecognitionIdle, RecognitionFrameRequested);
    }

    private void StartRecognitionForFrame(VisionCameraGray8Frame frame)
    {
        if (Volatile.Read(ref _recognitionState) != RecognitionFrameClaimed ||
            _isReleasing || _recognitionTask is { IsCompleted: false } ||
            EnableTemplateRecognitionCheckBox.IsChecked != true || _service?.IsCapturing != true ||
            _templateRecognitionSession is not { } session)
        {
            frame.Dispose();
            Interlocked.CompareExchange(ref _recognitionState,
                RecognitionIdle, RecognitionFrameClaimed);
            return;
        }

        _recognitionTask = DetectAndRenderAsync(session, frame);
    }

    private async Task DetectAndRenderAsync(IShapeTemplateSession session, VisionCameraGray8Frame frame)
    {
        using var cancellation = new CancellationTokenSource();
        _recognitionCancellation = cancellation;
        try
        {
            ShapeTemplateRecognitionOptions? packageOptions = session.RecognitionOptions;
            ShapeDetectionRegion? region = EnableSearchRegionCheckBox.IsChecked == true && _searchRegion is Rect selected
                ? new ShapeDetectionRegion((int)selected.X, (int)selected.Y, (int)selected.Width, (int)selected.Height)
                : null;
            var detectionOptions = new ShapeDetectionOptions(
                (float)(packageOptions?.MinimumSimilarity ?? 60),
                (float)(packageOptions?.DuplicateOverlap ?? 0.3),
                region);
            IReadOnlyList<ShapeDetectionResult> results = await Task.Run(() => session.DetectGray8(
                frame.Pixels, frame.Width, frame.Height, frame.Stride,
                detectionOptions,
                cancellationToken: cancellation.Token));
            TimeSpan elapsed = Stopwatch.GetElapsedTime(frame.CapturedTimestamp);
            if (cancellation.IsCancellationRequested ||
                _isReleasing || EnableTemplateRecognitionCheckBox.IsChecked != true ||
                CameraImageCanvas.Width != frame.Width || CameraImageCanvas.Height != frame.Height)
            {
                return;
            }

            _detectionResults = results;
            UpdateLastRegionCircles(results, frame.Width, frame.Height);
            RenderDetectionOverlay(frame.Width, frame.Height);
            SetStatus($"模板与圆识别完成：{elapsed.TotalMilliseconds:F0} ms");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Cancellation is reserved for explicit disable/release; elapsed recognition time never cancels a run.
        }
        catch (Exception exception)
        {
            if (cancellation.IsCancellationRequested) return;
            if (!_isReleasing)
            {
                _detectionResults = Array.Empty<ShapeDetectionResult>();
                RenderDetectionOverlay(CameraImageCanvas.Width, CameraImageCanvas.Height);
                if (EnableGeometryCalculationCheckBox.IsChecked == true)
                {
                    GeometryStatusText.Text = $"识别失败：{exception.Message}";
                    GeometryStatusText.Visibility = Visibility.Visible;
                    GeometryDimensionsPanel.Visibility = Visibility.Visible;
                }
                SetStatus($"模板识别失败：{exception.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(_recognitionCancellation, cancellation)) _recognitionCancellation = null;
            frame.Dispose();
            Interlocked.CompareExchange(ref _recognitionState,
                RecognitionIdle, RecognitionFrameClaimed);
        }
    }

    private void RenderDetectionOverlay(double imageWidth, double imageHeight)
    {
        DetectionOverlayCanvas.Children.Clear();
        GeometryDimensionsPanel.Visibility = Visibility.Collapsed;
        if (imageWidth <= 0 || imageHeight <= 0) return;

        Rect? searchRegion = _searchRegionEditor?.Preview ?? _searchRegion;
        bool showSearchRegion = searchRegion is Rect &&
            (EnableSearchRegionCheckBox.IsChecked == true || _isEditingSearchRegion);
        foreach (ShapeDetectionResult result in _detectionResults)
        {
            var rectangle = new ShapeRectangle
            {
                Width = result.Width,
                Height = result.Height,
                Stroke = Brushes.Lime,
                StrokeThickness = Math.Max(2, Math.Min(imageWidth, imageHeight) / 600),
                Fill = Brushes.Transparent
            };
            Canvas.SetLeft(rectangle, result.X);
            Canvas.SetTop(rectangle, result.Y);
            DetectionOverlayCanvas.Children.Add(rectangle);

            if (result.Circle is { } circle) DrawCircleOverlay(circle, false, imageWidth, imageHeight);
        }

        if (showSearchRegion) DrawOutsideMask(searchRegion!.Value, imageWidth, imageHeight);

        if (searchRegion is Rect selected && (EnableSearchRegionCheckBox.IsChecked == true || _isEditingSearchRegion))
        {
            double scale = Math.Max(_imageScale.ScaleX, 0.001);
            double handleSize = 7 / scale;
            var outline = new ShapeRectangle
            {
                Width = selected.Width,
                Height = selected.Height,
                Stroke = Brushes.DeepSkyBlue,
                StrokeThickness = 1.5 / scale,
                StrokeDashArray = _searchRegionEditor is null ? null : new DoubleCollection { 5 / scale, 3 / scale },
                Fill = Brushes.Transparent
            };
            Canvas.SetLeft(outline, selected.X);
            Canvas.SetTop(outline, selected.Y);
            DetectionOverlayCanvas.Children.Add(outline);

            AddMaskDiagonal(selected.Left, selected.Top, selected.Right, selected.Bottom, scale);
            AddMaskDiagonal(selected.Right, selected.Top, selected.Left, selected.Bottom, scale);

            if (_isEditingSearchRegion)
            {
                foreach (Point point in new[]
                {
                    selected.TopLeft, selected.TopRight, selected.BottomLeft, selected.BottomRight,
                    new Point(selected.Left + selected.Width / 2, selected.Top),
                    new Point(selected.Left + selected.Width / 2, selected.Bottom),
                    new Point(selected.Left, selected.Top + selected.Height / 2),
                    new Point(selected.Right, selected.Top + selected.Height / 2)
                })
                {
                    var handle = new ShapeRectangle { Width = handleSize, Height = handleSize, Fill = Brushes.DeepSkyBlue };
                    Canvas.SetLeft(handle, point.X - handleSize / 2);
                    Canvas.SetTop(handle, point.Y - handleSize / 2);
                    DetectionOverlayCanvas.Children.Add(handle);
                }
            }
        }

        if (EnableGeometryCalculationCheckBox.IsChecked != true) return;

        Rect activeRegion = GetCircleRetentionRegion(imageWidth, imageHeight);
        bool maskEnabled = EnableSearchRegionCheckBox.IsChecked == true && _searchRegion is not null;
        string regionLabel = maskEnabled ? "遮罩区域" : "全图区域";
        var currentByRegion = new List<ShapeCircleMeasurement>[4]
        {
            new(), new(), new(), new()
        };
        foreach (ShapeDetectionResult result in _detectionResults)
        {
            if (result.Circle is not { } circle) continue;
            int regionIndex = GetMaskRegion(activeRegion,
                result.X + result.Width / 2.0, result.Y + result.Height / 2.0);
            if (regionIndex < 0)
            {
                ShowGeometryUnavailable($"黑圆目标位于{(maskEnabled ? "遮罩" : "全图")}对角线边界，无法唯一归属区域");
                return;
            }
            currentByRegion[regionIndex].Add(circle);
        }

        ShapeCircleMeasurement[] circles = new ShapeCircleMeasurement[4];
        for (int i = 0; i < currentByRegion.Length; i++)
        {
            if (currentByRegion[i].Count > 1)
            {
                ShowGeometryUnavailable($"{regionLabel} {i + 1} 识别到多个黑圆");
                return;
            }
            if (currentByRegion[i].Count == 1)
            {
                circles[i] = currentByRegion[i][0];
                continue;
            }
            if (_lastCircleByRegion[i] is { } previous)
            {
                circles[i] = previous;
                DrawCircleOverlay(previous, true, imageWidth, imageHeight);
                continue;
            }
            ShowGeometryUnavailable($"{regionLabel} {i + 1} 尚无可沿用的黑圆");
            return;
        }

        if (!TryGetDiagonals(circles, out DetectionCenter firstStart, out DetectionCenter firstEnd,
                out DetectionCenter secondStart, out DetectionCenter secondEnd))
        {
            ShowGeometryUnavailable("非凸四边形：四点重合、共线或存在内点");
            return;
        }

        double physicalWidthMillimeters = _templateRecognitionSession?.PhysicalWidthMillimeters ?? 0;
        double millimetersPerPixel = 0;
        if (double.IsFinite(physicalWidthMillimeters) && physicalWidthMillimeters > 0)
        {
            foreach (ShapeCircleMeasurement circle in circles)
            {
                if (circle.DiameterPixels <= 0 || !double.IsFinite(circle.DiameterPixels))
                {
                    millimetersPerPixel = 0;
                    break;
                }
                millimetersPerPixel += physicalWidthMillimeters / circle.DiameterPixels / 4;
            }
        }
        double firstPixelLength = DrawDiagonal(firstStart, firstEnd, imageWidth, imageHeight);
        double secondPixelLength = DrawDiagonal(secondStart, secondEnd, imageWidth, imageHeight);
        // Keep Reference 1 calculations and assignments intact; the corresponding XAML text blocks are UI-hidden only.
        FirstDiagonalText.Text = FormatDiagonal("D1", firstPixelLength, millimetersPerPixel);
        SecondDiagonalText.Text = FormatDiagonal("D2", secondPixelLength, millimetersPerPixel);
        if (TryGetLiftAdjustedMillimetersPerPixel(out double liftAdjustedMillimetersPerPixel, out string unavailableReason))
        {
            double reference2D1 = firstPixelLength * liftAdjustedMillimetersPerPixel;
            double reference2D2 = secondPixelLength * liftAdjustedMillimetersPerPixel;
            FirstDiagonalReference2Text.Text = FormatReference2("D1", reference2D1);
            SecondDiagonalReference2Text.Text = FormatReference2("D2", reference2D2);
            UpdateCurrentReference2Measurements(reference2D1, reference2D2);
            GeometryStatusText.Visibility = Visibility.Collapsed;
        }
        else
        {
            FirstDiagonalReference2Text.Text = "D1：--";
            SecondDiagonalReference2Text.Text = "D2：--";
            UpdateCurrentReference2Measurements(null, null);
            GeometryStatusText.Text = unavailableReason;
            GeometryStatusText.Visibility = Visibility.Visible;
        }
        GeometryDimensionsPanel.Visibility = Visibility.Visible;
    }

    private void ShowGeometryUnavailable(string reason)
    {
        FirstDiagonalText.Text = "D1: --";
        SecondDiagonalText.Text = "D2: --";
        FirstDiagonalReference2Text.Text = "D1：--";
        SecondDiagonalReference2Text.Text = "D2：--";
        UpdateCurrentReference2Measurements(null, null);
        GeometryStatusText.Text = reason;
        GeometryStatusText.Visibility = Visibility.Visible;
        GeometryDimensionsPanel.Visibility = Visibility.Visible;
    }

    private void DrawOutsideMask(Rect region, double imageWidth, double imageHeight)
    {
        var dimBrush = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0));
        AddDimRectangle(0, 0, imageWidth, region.Top, dimBrush);
        AddDimRectangle(0, region.Bottom, imageWidth, imageHeight - region.Bottom, dimBrush);
        AddDimRectangle(0, region.Top, region.Left, region.Height, dimBrush);
        AddDimRectangle(region.Right, region.Top, imageWidth - region.Right, region.Height, dimBrush);
    }

    private void AddDimRectangle(double left, double top, double width, double height, Brush brush)
    {
        if (width <= 0 || height <= 0) return;
        var dim = new ShapeRectangle { Width = width, Height = height, Fill = brush, StrokeThickness = 0 };
        Canvas.SetLeft(dim, left);
        Canvas.SetTop(dim, top);
        DetectionOverlayCanvas.Children.Add(dim);
    }

    private void AddMaskDiagonal(double x1, double y1, double x2, double y2, double scale)
    {
        var line = new ShapeLine
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = Brushes.DeepSkyBlue,
            StrokeThickness = 1.5 / scale,
            StrokeDashArray = new DoubleCollection { 5 / scale, 3 / scale },
            IsHitTestVisible = false
        };
        DetectionOverlayCanvas.Children.Add(line);
    }

    private void DrawCircleOverlay(ShapeCircleMeasurement circle, bool reused, double imageWidth, double imageHeight)
    {
        var circleOutline = new ShapeEllipse
        {
            Width = circle.DiameterPixels,
            Height = circle.DiameterPixels,
            Stroke = reused ? Brushes.Orange : Brushes.White,
            StrokeThickness = Math.Max(2, Math.Min(imageWidth, imageHeight) / 600),
            StrokeDashArray = reused ? new DoubleCollection { 5, 3 } : null,
            Fill = Brushes.Transparent
        };
        Canvas.SetLeft(circleOutline, circle.CenterX - circle.DiameterPixels / 2.0);
        Canvas.SetTop(circleOutline, circle.CenterY - circle.DiameterPixels / 2.0);
        DetectionOverlayCanvas.Children.Add(circleOutline);

        var center = new ShapeEllipse
        {
            Width = 10,
            Height = 10,
            Fill = reused ? Brushes.Orange : Brushes.Yellow,
            Stroke = Brushes.Black,
            StrokeThickness = 1
        };
        Canvas.SetLeft(center, circle.CenterX - center.Width / 2.0);
        Canvas.SetTop(center, circle.CenterY - center.Height / 2.0);
        DetectionOverlayCanvas.Children.Add(center);
    }

    private void UpdateLastRegionCircles(IReadOnlyList<ShapeDetectionResult> results, double imageWidth, double imageHeight)
    {
        Rect region = GetCircleRetentionRegion(imageWidth, imageHeight);
        var counts = new int[4];
        var candidates = new ShapeCircleMeasurement?[4];
        foreach (ShapeDetectionResult result in results)
        {
            if (result.Circle is not { } circle) continue;
            int index = GetMaskRegion(region, result.X + result.Width / 2.0, result.Y + result.Height / 2.0);
            if (index < 0) continue;
            counts[index]++;
            candidates[index] = circle;
        }
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] == 1) _lastCircleByRegion[i] = candidates[i];
        }
    }

    private Rect GetCircleRetentionRegion(double imageWidth, double imageHeight) =>
        EnableSearchRegionCheckBox.IsChecked == true && _searchRegion is Rect selected
            ? selected
            : new Rect(0, 0, imageWidth, imageHeight);

    private Rect CreateImageSearchRegion(double imageWidth, double imageHeight) => new(
        _normalizedSearchRegion.X * imageWidth,
        _normalizedSearchRegion.Y * imageHeight,
        _normalizedSearchRegion.Width * imageWidth,
        _normalizedSearchRegion.Height * imageHeight);

    private void UpdateNormalizedSearchRegion(Rect region, double imageWidth, double imageHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0) return;
        _normalizedSearchRegion = new Rect(
            region.X / imageWidth,
            region.Y / imageHeight,
            region.Width / imageWidth,
            region.Height / imageHeight);
    }

    private void SaveSearchRegionPreferences() => _saveSearchRegionPreferences?.Invoke(
        EnableSearchRegionCheckBox.IsChecked == true,
        _normalizedSearchRegion.X,
        _normalizedSearchRegion.Y,
        _normalizedSearchRegion.Width,
        _normalizedSearchRegion.Height);

    private static bool IsValidNormalizedSearchRegion(double x, double y, double width, double height) =>
        double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(width) && double.IsFinite(height) &&
        x >= 0 && y >= 0 && width > 0 && height > 0 && x + width <= 1 + 1e-9 && y + height <= 1 + 1e-9;

    private static int GetMaskRegion(Rect region, double x, double y)
    {
        if (region.Width <= 0 || region.Height <= 0 || !double.IsFinite(x) || !double.IsFinite(y) ||
            x < region.Left || x > region.Right || y < region.Top || y > region.Bottom)
            return -1;

        double normalizedX = (x - region.Left) / region.Width;
        double normalizedY = (y - region.Top) / region.Height;
        double firstDiagonalSide = normalizedY - normalizedX;
        double secondDiagonalSide = normalizedY - (1 - normalizedX);
        const double boundaryTolerance = 1e-9;
        if (firstDiagonalSide < -boundaryTolerance && secondDiagonalSide < -boundaryTolerance) return 0;
        if (firstDiagonalSide > boundaryTolerance && secondDiagonalSide > boundaryTolerance) return 1;
        if (normalizedX < 0.5 - boundaryTolerance) return 2;
        if (normalizedX > 0.5 + boundaryTolerance) return 3;
        return -1;
    }

    private double DrawDiagonal(DetectionCenter start, DetectionCenter end, double imageWidth, double imageHeight)
    {
        var line = new ShapeLine
        {
            X1 = start.X,
            Y1 = start.Y,
            X2 = end.X,
            Y2 = end.Y,
            Stroke = Brushes.Cyan,
            StrokeThickness = Math.Max(3, Math.Min(imageWidth, imageHeight) / 400),
            StrokeDashArray = new DoubleCollection { 6, 3 }
        };
        DetectionOverlayCanvas.Children.Add(line);

        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double pixelLength = Math.Sqrt(dx * dx + dy * dy);
        return pixelLength;
    }

    private static string FormatDiagonal(string name, double pixelLength, double millimetersPerPixel) =>
        millimetersPerPixel > 0
            ? $"{name}: {pixelLength * millimetersPerPixel:F2} mm"
            : $"{name}: 标定不可用";

    private static string FormatReference2(string name, double measurementMillimeters) =>
        $"{name}：{measurementMillimeters:F2} mm";

    private bool TryGetLiftAdjustedMillimetersPerPixel(out double millimetersPerPixel, out string unavailableReason)
    {
        millimetersPerPixel = 0;
        unavailableReason = string.Empty;
        IShapeTemplateSession? session = _templateRecognitionSession;
        if (session is null)
        {
            unavailableReason = "参考值2不可用：未加载模板参数";
            return false;
        }

        double h;
        if (UseZeroHeightForReference2Test)
        {
            h = 0;
        }
        else
        {
            double? liftDisplacementMillimeters = _currentTensileDisplacementProvider?.Invoke();
            if (liftDisplacementMillimeters is not { } liveH || !double.IsFinite(liveH))
            {
                unavailableReason = "参考值2不可用：实时拉伸位移无效";
                return false;
            }
            // 正常模式下，调试界面设置的 α 修正实时拉伸位移：h = 实时位移 × α。
            h = liveH * _reference2DisplacementCorrectionFactor;
        }
        // d 在包内以 μm（即 μm/px）保存；除以 1000 转成 mm/px 后代入 X = k0 - h*d/f。
        double sensorPixelSizeMillimeters = session.SensorPixelSizeMicrometers / 1000d;
        millimetersPerPixel = session.ReferenceMillimetersPerPixel
            - h * sensorPixelSizeMillimeters / session.FocalLengthMillimeters;
        if (!double.IsFinite(millimetersPerPixel) || millimetersPerPixel <= 0)
        {
            millimetersPerPixel = 0;
            unavailableReason = "参考值2不可用：升起高度换算后的物理/像素比非正数";
            return false;
        }

        return true;
    }

    private static bool TryGetDiagonals(IReadOnlyList<ShapeCircleMeasurement> circles,
        out DetectionCenter firstStart, out DetectionCenter firstEnd,
        out DetectionCenter secondStart, out DetectionCenter secondEnd)
    {
        firstStart = firstEnd = secondStart = secondEnd = default;
        if (circles.Count != 4) return false;
        Span<DetectionCenter> points = stackalloc DetectionCenter[4];
        for (int i = 0; i < points.Length; i++)
        {
            ShapeCircleMeasurement circle = circles[i];
            if (!double.IsFinite(circle.CenterX) || !double.IsFinite(circle.CenterY)) return false;
            points[i] = new DetectionCenter(circle.CenterX, circle.CenterY);
            // 保持 D1 从最左（同 X 时最上）的点出发，避免识别结果排序变化导致 D1/D2 对调。
            if (i > 0 && (points[i].X < points[0].X ||
                (points[i].X == points[0].X && points[i].Y < points[0].Y)))
                (points[0], points[i]) = (points[i], points[0]);
        }

        // 四点只有三种连线配对。两线严格相交即为凸四边形的对角线，无需排序和构造凸包。
        for (int opposite = 1; opposite < 4; opposite++)
        {
            int third = opposite == 1 ? 2 : 1;
            int fourth = opposite == 3 ? 2 : 3;
            if (!HaveOppositeSigns(Cross(points[0], points[opposite], points[third]),
                    Cross(points[0], points[opposite], points[fourth])) ||
                !HaveOppositeSigns(Cross(points[third], points[fourth], points[0]),
                    Cross(points[third], points[fourth], points[opposite]))) continue;
            firstStart = points[0];
            firstEnd = points[opposite];
            secondStart = points[third];
            secondEnd = points[fourth];
            return true;
        }
        return false;
    }

    private static bool HaveOppositeSigns(double first, double second) =>
        (first < 0 && second > 0) || (first > 0 && second < 0);

    private static double Cross(DetectionCenter origin, DetectionCenter first, DetectionCenter second) =>
        (first.X - origin.X) * (second.Y - origin.Y) - (first.Y - origin.Y) * (second.X - origin.X);

    private readonly record struct DetectionCenter(double X, double Y);

    private Point ViewportToImage(Point point)
    {
        double scale = Math.Max(_imageScale.ScaleX, 0.001);
        return new Point((point.X - _imageTranslation.X) / scale, (point.Y - _imageTranslation.Y) / scale);
    }

    private void ResetImageView()
    {
        if (CameraImage.Source is not BitmapSource || CameraViewport.ActualWidth <= 0 || CameraViewport.ActualHeight <= 0 ||
            CameraImageCanvas.Width <= 0 || CameraImageCanvas.Height <= 0) return;
        _fitScale = Math.Min(CameraViewport.ActualWidth / CameraImageCanvas.Width, CameraViewport.ActualHeight / CameraImageCanvas.Height);
        if (!double.IsFinite(_fitScale) || _fitScale <= 0) _fitScale = 1;
        _userZoom = 1;
        _imageScale.ScaleX = _fitScale;
        _imageScale.ScaleY = _fitScale;
        _imageTranslation.X = (CameraViewport.ActualWidth - CameraImageCanvas.Width * _fitScale) / 2;
        _imageTranslation.Y = (CameraViewport.ActualHeight - CameraImageCanvas.Height * _fitScale) / 2;
        _imageViewAdjusted = false;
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
        CancelPendingRecognitionSnapshot();
        _continuousSavingRequested = false;
        _saveTimer.Stop();
        if (_service is not null)
        {
            try { await _service.StopCaptureAsync(); }
            catch (Exception exception) { SetStatus($"操作失败：{exception.Message}"); }
        }
        UpdateControlAvailability();
        ImageHintText.Text = $"实时采集已停止：{e.Message}";
        ImageHintPanel.Visibility = Visibility.Visible;
        SetStatus($"相机采集失败：{e.Message}");
    });

    private void CancelPendingRecognitionSnapshot()
    {
        _service?.CancelGray8SnapshotRequest();
        Interlocked.CompareExchange(ref _recognitionState,
            RecognitionIdle, RecognitionFrameRequested);
    }

    private BitmapSource? GetLatestCapturedImage()
    {
        lock (_frameDispatchLock) return _latestCapturedImage;
    }

    private void SetStatus(string text) => OperationStatusText.Text = text;
    private void SetSaveStatus(string text) => SaveStatusText.Text = text;

    private enum SearchRegionHandle { Create, Move, Left, Right, Top, Bottom, TopLeft, TopRight, BottomLeft, BottomRight }

    private sealed class SearchRegionEditor
    {
        private readonly Rect _original;
        private readonly Point _origin;
        private readonly SearchRegionHandle _handle;
        private readonly double _imageWidth;
        private readonly double _imageHeight;

        public Rect Preview { get; private set; }

        public SearchRegionEditor(Rect original, Point origin, SearchRegionHandle handle, double imageWidth, double imageHeight)
        {
            _original = original;
            _origin = origin;
            _handle = handle;
            _imageWidth = imageWidth;
            _imageHeight = imageHeight;
            Preview = handle == SearchRegionHandle.Create ? new Rect(origin, origin) : original;
        }

        public static SearchRegionHandle? HitTest(Rect rectangle, Point point, double tolerance)
        {
            if (rectangle.IsEmpty || point.X < rectangle.Left - tolerance || point.X > rectangle.Right + tolerance ||
                point.Y < rectangle.Top - tolerance || point.Y > rectangle.Bottom + tolerance) return null;
            bool left = Math.Abs(point.X - rectangle.Left) <= tolerance;
            bool right = Math.Abs(point.X - rectangle.Right) <= tolerance;
            bool top = Math.Abs(point.Y - rectangle.Top) <= tolerance;
            bool bottom = Math.Abs(point.Y - rectangle.Bottom) <= tolerance;
            if (left && top) return SearchRegionHandle.TopLeft;
            if (right && top) return SearchRegionHandle.TopRight;
            if (left && bottom) return SearchRegionHandle.BottomLeft;
            if (right && bottom) return SearchRegionHandle.BottomRight;
            if (left) return SearchRegionHandle.Left;
            if (right) return SearchRegionHandle.Right;
            if (top) return SearchRegionHandle.Top;
            if (bottom) return SearchRegionHandle.Bottom;
            return rectangle.Contains(point) ? SearchRegionHandle.Move : null;
        }

        public void Update(Point point)
        {
            point = new Point(Math.Clamp(point.X, 0, _imageWidth), Math.Clamp(point.Y, 0, _imageHeight));
            if (_handle == SearchRegionHandle.Create)
            {
                Preview = new Rect(_origin, point);
                return;
            }
            double dx = point.X - _origin.X;
            double dy = point.Y - _origin.Y;
            if (_handle == SearchRegionHandle.Move)
            {
                Preview = new Rect(Math.Clamp(_original.X + dx, 0, _imageWidth - _original.Width),
                    Math.Clamp(_original.Y + dy, 0, _imageHeight - _original.Height), _original.Width, _original.Height);
                return;
            }
            double left = _original.Left, right = _original.Right, top = _original.Top, bottom = _original.Bottom;
            if (_handle is SearchRegionHandle.Left or SearchRegionHandle.TopLeft or SearchRegionHandle.BottomLeft)
                left = Math.Clamp(left + dx, 0, right - 3);
            if (_handle is SearchRegionHandle.Right or SearchRegionHandle.TopRight or SearchRegionHandle.BottomRight)
                right = Math.Clamp(right + dx, left + 3, _imageWidth);
            if (_handle is SearchRegionHandle.Top or SearchRegionHandle.TopLeft or SearchRegionHandle.TopRight)
                top = Math.Clamp(top + dy, 0, bottom - 3);
            if (_handle is SearchRegionHandle.Bottom or SearchRegionHandle.BottomLeft or SearchRegionHandle.BottomRight)
                bottom = Math.Clamp(bottom + dy, top + 3, _imageHeight);
            Preview = new Rect(new Point(left, top), new Point(right, bottom));
        }

        public Rect ToImageRectangle()
        {
            double left = Math.Clamp(Math.Floor(Preview.Left), 0, Math.Max(0, _imageWidth - 3));
            double top = Math.Clamp(Math.Floor(Preview.Top), 0, Math.Max(0, _imageHeight - 3));
            double right = Math.Clamp(Math.Ceiling(Preview.Right), left + 3, _imageWidth);
            double bottom = Math.Clamp(Math.Ceiling(Preview.Bottom), top + 3, _imageHeight);
            return new Rect(left, top, right - left, bottom - top);
        }
    }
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

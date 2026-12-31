using System.Globalization;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using DICE.DisplacementMeasurement;
using DICE.Services;

namespace DICE.CameraAlignment;

public sealed partial class CameraAlignmentViewModel
{
    private ICameraRecognitionService _recognitionService = null!;
    private ICameraTemplateEditor _templateEditor = null!;
    private Func<IVisionCameraService> _cameraFactory = null!;
    private readonly DispatcherTimer _recognitionTimer = new();
    private CameraRecognitionTemplate? _template;
    private CancellationTokenSource? _recognitionCancellation;
    private Task _recognitionTask = Task.CompletedTask;
    private bool _recognitionPending;
    private bool _editingTemplate;
    private bool _realtimeRecognition;
    private bool _showCameraCrosshair;
    private bool _showTargetCrosshair;
    private bool _showDifference;
    private long _recognitionVersion;
    private int _recognitionWidth;
    private int _recognitionHeight;
    private string _recognitionIntervalMilliseconds = "500";
    private string _recognitionStatus = "尚未保存模板";
    private IReadOnlyList<ShapeResult> _matches = [];

    public IAsyncRelayCommand CaptureTemplateCommand { get; private set; } = null!;
    public bool HasTemplate => _template is not null;
    public bool CanRecognize => HasTemplate && IsCapturing && !_editingTemplate;
    public string TemplateActionText => HasTemplate ? "拍照更换模板" : "拍照制作模板";
    public IReadOnlyList<ShapeResult> Matches
    {
        get => _matches;
        private set
        {
            SetProperty(ref _matches, value);
            OnPropertyChanged(nameof(AlignmentDifference));
        }
    }

    public string RecognitionStatus { get => _recognitionStatus; private set => SetProperty(ref _recognitionStatus, value); }
    public string TemplateStatus => HasTemplate ? $"已保存模板：{_template!.Selection.Width} × {_template.Selection.Height} px" : "尚未保存模板";
    public string AlignmentDifference => DisplayImage is null ? "ΔX = —    ΔY = —" : Matches.Count switch
    {
        1 => string.Create(CultureInfo.InvariantCulture,
            $"ΔX = {Matches[0].X + Matches[0].Width / 2.0 - DisplayImage.PixelWidth / 2.0:+0.###;-0.###;0} px    ΔY = {Matches[0].Y + Matches[0].Height / 2.0 - DisplayImage.PixelHeight / 2.0:+0.###;-0.###;0} px"),
        0 => "ΔX = —    ΔY = —（未识别到唯一目标）",
        _ => "ΔX = —    ΔY = —（多个目标）"
    };

    public bool ShowCameraCrosshair
    {
        get => _showCameraCrosshair;
        set { if (SetProperty(ref _showCameraCrosshair, value)) PersistSettings(); }
    }
    public bool ShowTargetCrosshair
    {
        get => _showTargetCrosshair;
        set { if (SetProperty(ref _showTargetCrosshair, value)) PersistSettings(); }
    }
    public bool ShowDifference
    {
        get => _showDifference;
        set { if (SetProperty(ref _showDifference, value)) PersistSettings(); }
    }

    public string RecognitionIntervalMilliseconds
    {
        get => _recognitionIntervalMilliseconds;
        set
        {
            if (!SetProperty(ref _recognitionIntervalMilliseconds, value)) return;
            if (!TryReadRecognitionInterval(out double milliseconds))
            {
                RealtimeRecognition = false;
                RecognitionStatus = "识别间隔须为 1–3600000 毫秒。";
                return;
            }
            _recognitionTimer.Interval = TimeSpan.FromMilliseconds(milliseconds);
            PersistSettings();
        }
    }

    public bool RealtimeRecognition
    {
        get => _realtimeRecognition;
        set
        {
            if (value && (!CanRecognize || !TryReadRecognitionInterval(out _)))
            {
                RecognitionStatus = "请先保存模板、开始采集，并输入有效的识别间隔。";
                OnPropertyChanged();
                return;
            }
            if (!SetProperty(ref _realtimeRecognition, value)) return;
            InvalidateRecognition();
            if (value)
            {
                TryReadRecognitionInterval(out double milliseconds);
                _recognitionTimer.Interval = TimeSpan.FromMilliseconds(milliseconds);
                _recognitionTimer.Start();
                RecognitionStatus = "实时识别已开启";
            }
            else
            {
                _recognitionTimer.Stop();
                RecognitionStatus = "实时识别已停止";
            }
        }
    }

    private void InitializeRecognition(ICameraRecognitionService? recognitionService,
        ICameraTemplateEditor? templateEditor, Func<IVisionCameraService>? cameraFactory)
    {
        _recognitionService = recognitionService ?? new CameraRecognitionService();
        _templateEditor = templateEditor ?? new CameraTemplateEditor();
        _cameraFactory = cameraFactory ?? (() => new DahengCameraSdkService());
        _showCameraCrosshair = _settings.ShowCameraCrosshair;
        _showTargetCrosshair = _settings.ShowTargetCrosshair;
        _showDifference = _settings.ShowDifference;
        _recognitionIntervalMilliseconds = _settings.RecognitionIntervalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture);
        CaptureTemplateCommand = new AsyncRelayCommand(CaptureTemplateAsync,
            () => IsCapturing && HasLiveFrame && !IsBusy && !_editingTemplate && !_disposed);
        _recognitionTimer.Tick += (_, _) =>
        {
            if (!_recognitionPending) _recognitionTask = RecognizeFrameAsync();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsCapturing)) OnPropertyChanged(nameof(CanRecognize));
        };
    }

    private async Task LoadRecognitionTemplateAsync()
    {
        try
        {
            _template = await _recognitionService.LoadAsync(_lifetimeCancellation.Token);
            OnPropertyChanged(nameof(HasTemplate));
            OnPropertyChanged(nameof(CanRecognize));
            OnPropertyChanged(nameof(TemplateActionText));
            OnPropertyChanged(nameof(TemplateStatus));
            RecognitionStatus = TemplateStatus;
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception exception) { RecognitionStatus = $"读取相机模板失败：{GetMeaningfulMessage(exception)}"; }
    }

    private async Task CaptureTemplateAsync()
    {
        BitmapSource? image = GetLatestCapturedImage();
        if (image is null || _disposed) return;
        bool replacing = HasTemplate;
        bool resume = RealtimeRecognition;
        RealtimeRecognition = false;
        _editingTemplate = true;
        CaptureTemplateCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRecognize));
        try
        {
            string path = await _recognitionService.CaptureAsync(image, _lifetimeCancellation.Token);
            if (_disposed) return;
            CameraRecognitionTemplate? saved = await _templateEditor.EditAsync(image, path,
                _recognitionService, _lifetimeCancellation.Token);
            if (saved is not null && !_disposed)
            {
                _template = saved;
                InvalidateRecognition();
                OnPropertyChanged(nameof(HasTemplate));
                OnPropertyChanged(nameof(TemplateActionText));
                OnPropertyChanged(nameof(TemplateStatus));
                RecognitionStatus = replacing ? "模板已更换，可开启实时识别。" : "模板已保存，可开启实时识别。";
            }
            else if (replacing && !_disposed) RecognitionStatus = "已取消更换模板，继续使用原模板。";
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception exception)
        {
            RecognitionStatus = replacing
                ? $"更换模板失败，继续使用原模板：{GetMeaningfulMessage(exception)}"
                : $"制作模板失败：{GetMeaningfulMessage(exception)}";
        }
        finally
        {
            _editingTemplate = false;
            OnPropertyChanged(nameof(CanRecognize));
            CaptureTemplateCommand.NotifyCanExecuteChanged();
            if (resume && !_disposed && CanRecognize) RealtimeRecognition = true;
        }
    }

    private async Task RecognizeFrameAsync()
    {
        if (_recognitionPending || !RealtimeRecognition || !CanRecognize || _disposed) return;
        BitmapSource? image = GetLatestCapturedImage();
        CameraRecognitionTemplate? template = _template;
        if (image is null || template is null) return;
        _recognitionPending = true;
        long version = _recognitionVersion;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCancellation.Token);
        _recognitionCancellation = cancellation;
        try
        {
            var progress = new Progress<ShapeSearchProgress>(p =>
            {
                if (version != _recognitionVersion || _disposed) return;
                RecognitionStatus = p.Training ? $"训练模板 {p.Completed}/{p.Total}" : "正在识别当前采集帧…";
            });
            CameraRecognitionAttempt attempt = await _recognitionService.TryMatchAsync(template, image, cancellation.Token, progress);
            if (_disposed || cancellation.IsCancellationRequested || version != _recognitionVersion ||
                !RealtimeRecognition || !IsCapturing || DisplayImage?.PixelWidth != image.PixelWidth ||
                DisplayImage.PixelHeight != image.PixelHeight) return;
            if (!attempt.TemplateReady)
            {
                Matches = [];
                RealtimeRecognition = false;
                RecognitionStatus = attempt.Message ?? "模板训练未完成，请拍照更换模板后重试。";
                return;
            }
            IReadOnlyList<ShapeResult> matches = attempt.Matches;
            Matches = matches;
            RecognitionStatus = $"{DateTime.Now:HH:mm:ss.fff}  检出 {matches.Count} 个目标";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (version == _recognitionVersion && !_disposed)
            {
                RealtimeRecognition = false;
                RecognitionStatus = $"实时识别已停止：{GetMeaningfulMessage(exception)}";
            }
        }
        finally
        {
            if (ReferenceEquals(_recognitionCancellation, cancellation)) _recognitionCancellation = null;
            _recognitionPending = false;
        }
    }

    private void InvalidateRecognition()
    {
        _recognitionVersion++;
        _recognitionCancellation?.Cancel();
        Matches = [];
    }

    private bool TryReadRecognitionInterval(out double milliseconds) =>
        double.TryParse(RecognitionIntervalMilliseconds, NumberStyles.Float, CultureInfo.InvariantCulture, out milliseconds) &&
        double.IsFinite(milliseconds) && milliseconds is >= 1 and <= 3600000;

    private async Task DisposeRecognitionAsync()
    {
        _recognitionTimer.Stop();
        InvalidateRecognition();
        await _recognitionTask;
        if (CaptureTemplateCommand.ExecutionTask is Task editor) await editor;
        await _recognitionService.DisposeAsync();
    }
}

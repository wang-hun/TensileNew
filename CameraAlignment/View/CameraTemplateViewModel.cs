using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DICE.DisplacementMeasurement;

namespace DICE.CameraAlignment;

public sealed partial class CameraTemplateViewModel : ObservableObject, IAsyncDisposable
{
    private readonly ICameraRecognitionService _service;
    private readonly CancellationTokenSource _lifetime;
    private CancellationTokenSource? _testCancellation;
    private CameraRecognitionTemplate? _testedTemplate;
    private int _version;
    private Task _pendingTest = Task.CompletedTask;
    private bool _closed;
    public BitmapSource Image { get; }
    public string PhotographPath { get; }
    public CameraRecognitionTemplate? SavedTemplate { get; private set; }
    public event EventHandler? Saved;

    [ObservableProperty] private Int32Rect? selection;
    [ObservableProperty] private bool isSelecting = true;
    [ObservableProperty] private string minimumAngle = "-180";
    [ObservableProperty] private string maximumAngle = "180";
    [ObservableProperty] private string angleStep = "15";
    [ObservableProperty] private string minimumScale = "1";
    [ObservableProperty] private string maximumScale = "1";
    [ObservableProperty] private string scaleStep = "0.25";
    [ObservableProperty] private string threshold = "60";
    [ObservableProperty] private string overlap = "0.3";
    [ObservableProperty] private string status = "请在照片上框选完整目标，然后测试识别。";
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool isSaving;
    [ObservableProperty] private bool isTraining;
    [ObservableProperty] private double trainingPercent;
    [ObservableProperty] private IReadOnlyList<ShapeResult> matches = [];

    public CameraTemplateViewModel(BitmapSource image, string photographPath, ICameraRecognitionService service, CancellationToken cancellationToken)
    {
        Image = image;
        PhotographPath = photographPath;
        _service = service;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        NewSelectionCommand = new RelayCommand(() => { Selection = null; IsSelecting = true; });
        TestCommand = new AsyncRelayCommand(() => _pendingTest = TestAsync(), () => Selection is not null && !IsBusy && !_closed);
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => _testedTemplate is not null && !IsBusy && !_closed);
    }

    public IRelayCommand NewSelectionCommand { get; }
    public IAsyncRelayCommand TestCommand { get; }
    public IAsyncRelayCommand SaveCommand { get; }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(Selection) or nameof(MinimumAngle) or nameof(MaximumAngle) or nameof(AngleStep) or
            nameof(MinimumScale) or nameof(MaximumScale) or nameof(ScaleStep) or nameof(Threshold) or nameof(Overlap))
        {
            _version++;
            _testCancellation?.Cancel();
            _testedTemplate = null;
            Matches = [];
            Status = "模板区域或参数已更改，请测试识别后保存。";
        }
        TestCommand?.NotifyCanExecuteChanged();
        SaveCommand?.NotifyCanExecuteChanged();
    }

    private async Task TestAsync()
    {
        string[] text = [MinimumAngle, MaximumAngle, AngleStep, MinimumScale, MaximumScale, ScaleStep, Threshold, Overlap];
        var values = new float[text.Length];
        for (int i = 0; i < text.Length; i++)
            if (!float.TryParse(text[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
            { Status = "请输入有效的角度、尺寸倍率、相似度和去重参数。"; return; }
        if (Selection is not Int32Rect roi) return;
        var options = new ShapeSearchOptions(values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7]);
        try { CameraRecognitionService.Validate(Image, roi, options); }
        catch (Exception exception) { Status = exception.Message; return; }
        var template = new CameraRecognitionTemplate(Image, roi, options, Guid.NewGuid().ToString("N"));
        int version = _version;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _testCancellation = cancellation;
        _testedTemplate = null;
        Matches = [];
        IsBusy = true;
        IsTraining = true;
        TrainingPercent = 0;
        try
        {
            var progress = new Progress<ShapeSearchProgress>(p =>
            {
                if (version != _version || _closed || !IsBusy) return;
                IsTraining = p.Training;
                TrainingPercent = p.Total > 0 ? 100.0 * p.Completed / p.Total : 0;
                Status = p.Training ? $"训练模板 {p.Completed}/{p.Total}" : "正在测试识别…";
            });
            CameraRecognitionAttempt attempt = await _service.TryMatchAsync(template, Image, cancellation.Token, progress);
            if (_closed || cancellation.IsCancellationRequested || version != _version) return;
            if (!attempt.TemplateReady)
            {
                Status = attempt.Message ?? "模板训练未完成，请调整选框或参数后重试。";
                return;
            }
            IReadOnlyList<ShapeResult> found = attempt.Matches;
            Matches = found;
            if (found.Count > 0) _testedTemplate = template;
            Status = found.Count > 0 ? $"检出 {found.Count} 个目标；确认结果后保存模板。" : "未识别到目标，请调整选框或参数后重试。";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception) { if (!_closed && version == _version) Status = $"测试识别失败：{exception.Message}"; }
        finally
        {
            _testCancellation = null;
            IsBusy = false;
        }
    }

    private async Task SaveAsync()
    {
        if (_testedTemplate is not CameraRecognitionTemplate template) return;
        IsBusy = true;
        IsSaving = true;
        try
        {
            await _service.SaveAsync(template, _lifetime.Token);
            if (_closed) return;
            SavedTemplate = template;
            Saved?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) { Status = $"保存模板失败：{exception.Message}"; }
        finally { IsSaving = false; IsBusy = false; }
    }

    public void Cancel()
    {
        _closed = true;
        _version++;
        _lifetime.Cancel();
        _testCancellation?.Cancel();
    }

    public async ValueTask DisposeAsync()
    {
        Cancel();
        await _pendingTest;
        if (SaveCommand.ExecutionTask is Task save) await save;
        _lifetime.Dispose();
    }
}

using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using System.Windows.Media.Imaging;
using NLog;
using TensileNeW.Models;

namespace TensileNeW.Services;

public sealed class VisionImageSaveQueue : IAsyncDisposable
{
    private const int QueueCapacity = 2;
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private readonly Channel<SaveRequest> _requests = Channel.CreateBounded<SaveRequest>(new BoundedChannelOptions(QueueCapacity)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
        SingleWriter = false
    });
    private readonly Thread _writerThread;
    private long _fileSequence;
    private string? _trialSerialNumber;
    private DateTime? _trialStartedAt;
    private bool _hasCollectionStarted;

    public VisionImageSaveQueue()
    {
        DataAqc.DataCollectionStarted += OnDataCollectionStarted;
        _writerThread = new Thread(ImageWriterLoop)
        {
            IsBackground = true,
            Name = "Vision image writer"
        };
        _writerThread.Start();
    }

    public async ValueTask<Task<string>> QueueAsync(BitmapSource image, string directory, CancellationToken ct = default, string? latestPath = null, Action? latestSaved = null, Func<bool>? mayPublish = null, Action<Exception>? latestFailed = null, Action? latestPublishing = null, Func<string, Task>? nativeSave = null)
    {
        SaveRequest request = CreateRequest(image, directory, latestPath, latestSaved, mayPublish, latestFailed, latestPublishing, nativeSave);
        await _requests.Writer.WriteAsync(request, ct).ConfigureAwait(false);
        return request.Completion.Task;
    }

    public async ValueTask<Task<string>> QueueLatestAsync(BitmapSource image, string latestPath, CancellationToken ct = default,
        Func<bool>? mayPublish = null, Action<Exception>? latestFailed = null, Action? latestPublishing = null,
        Func<string, Task>? nativeSave = null)
    {
        string directory = Path.GetDirectoryName(latestPath) ?? throw new InvalidOperationException("固定图片路径无效。");
        string fileName = Path.GetFileNameWithoutExtension(latestPath);
        string extension = Path.GetExtension(latestPath);
        string temporaryPath = Path.Combine(directory, $".{fileName}.{Guid.NewGuid():N}.tmp{extension}");
        TaskCompletionSource<string> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SaveRequest request = new(image, temporaryPath, result, latestPath, null, mayPublish, latestFailed,
            latestPublishing, nativeSave, RAM.SettingModel?.VisionTimingEnabled != false ? Stopwatch.GetTimestamp() : 0, true);
        await _requests.Writer.WriteAsync(request, ct).ConfigureAwait(false);
        return request.Completion.Task;
    }

    public async ValueTask DisposeAsync()
    {
        DataAqc.DataCollectionStarted -= OnDataCollectionStarted;
        _requests.Writer.TryComplete();
        await Task.Run(_writerThread.Join).ConfigureAwait(false);
    }

    private void OnDataCollectionStarted()
    {
        if (_hasCollectionStarted && !DataAqc.CurrentCollectionWasReset) return;

        _trialSerialNumber = SNModel.GetSn();
        _trialStartedAt = DateTime.Now;
        Interlocked.Exchange(ref _fileSequence, 0);
        _hasCollectionStarted = true;
    }

    private SaveRequest CreateRequest(BitmapSource image, string directory, string? latestPath, Action? latestSaved, Func<bool>? mayPublish, Action<Exception>? latestFailed, Action? latestPublishing, Func<string, Task>? nativeSave)
    {
        _trialSerialNumber ??= SNModel.GetSn();
        _trialStartedAt ??= DateTime.Now;
        long imageNumber = Interlocked.Increment(ref _fileSequence);
        string filePath = Path.Combine(directory,
            $"{_trialSerialNumber}_{_trialStartedAt:yyyyMMdd_HHmmss}_相机_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{imageNumber:D6}.bmp");
        TaskCompletionSource<string> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return new SaveRequest(image, filePath, result, latestPath, latestSaved, mayPublish, latestFailed, latestPublishing, nativeSave, RAM.SettingModel?.VisionTimingEnabled != false ? Stopwatch.GetTimestamp() : 0, false);
    }

    private void ImageWriterLoop()
    {
        while (true)
        {
            while (_requests.Reader.TryRead(out SaveRequest? request))
            {
                try
                {
                    bool measureTiming = request.QueuedAtTimestamp != 0 && RAM.SettingModel?.VisionTimingEnabled != false;
                    double queueWaitMilliseconds = measureTiming ? Stopwatch.GetElapsedTime(request.QueuedAtTimestamp).TotalMilliseconds : 0;
                    Stopwatch? total = measureTiming ? Stopwatch.StartNew() : null;
                    SaveImage(request.Image, request.FilePath, request.NativeSave);
                    double saveMilliseconds = total?.Elapsed.TotalMilliseconds ?? 0;
                    if (request.LatestPath is not null && request.MayPublish?.Invoke() != false)
                    {
                        try
                        {
                            string latestDirectory = Path.GetDirectoryName(request.LatestPath) ?? throw new InvalidOperationException();
                            Directory.CreateDirectory(latestDirectory);
                            string temporaryPath = request.MoveSourceToLatest ? request.FilePath : request.LatestPath + ".tmp";
                            if (!request.MoveSourceToLatest) File.Copy(request.FilePath, temporaryPath, true);
                            if (request.MayPublish?.Invoke() != false)
                            {
                                request.LatestPublishing?.Invoke();
                                File.Move(temporaryPath, request.LatestPath, true);
                                request.LatestSaved?.Invoke();
                            }
                            else File.Delete(temporaryPath);
                        }
                        catch (Exception exception)
                        {
                            request.LatestFailed?.Invoke(exception);
                            if (request.MoveSourceToLatest) throw;
                        }
                    }
                    else if (request.MoveSourceToLatest) File.Delete(request.FilePath);
                    if (total is not null)
                        Logger.Info("视觉图片保存完成：队列等待 {0:F1}ms，图像写盘 {1:F1}ms，固定路径复制交接 {2:F1}ms，文件 {3}。",
                            queueWaitMilliseconds, saveMilliseconds, total.Elapsed.TotalMilliseconds - saveMilliseconds, request.FilePath);
                    request.Completion.TrySetResult(request.FilePath);
                }
                catch (Exception exception)
                {
                    if (request.MoveSourceToLatest)
                    {
                        try { File.Delete(request.FilePath); }
                        catch (Exception cleanupException) { Logger.Warn(cleanupException, "清理圆心调试临时图片失败：{0}", request.FilePath); }
                    }
                    request.Completion.TrySetException(exception);
                }
            }

            if (_requests.Reader.Completion.IsCompleted) return;
            if (!_requests.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult()) return;
        }
    }

    private static void SaveImage(BitmapSource image, string filePath, Func<string, Task>? nativeSave)
    {
        string? directory = Path.GetDirectoryName(filePath);
        if (string.IsNullOrWhiteSpace(directory)) throw new InvalidOperationException("图片保存路径无效。");
        EnsureSaveDirectory(directory);
        if (nativeSave is not null)
        {
            nativeSave(filePath).GetAwaiter().GetResult();
            return;
        }
        BmpBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using FileStream stream = new(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        encoder.Save(stream);
    }

    internal static void EnsureSaveDirectory(string directory)
    {
        string? root = Path.GetPathRoot(Path.GetFullPath(directory));
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (IOException exception) when (!Directory.Exists(root))
        {
            throw new DriveNotFoundException($"保存路径所在驱动器“{root}”不可用，请选择其他保存路径。", exception);
        }
    }

    private sealed record SaveRequest(BitmapSource Image, string FilePath, TaskCompletionSource<string> Completion, string? LatestPath, Action? LatestSaved, Func<bool>? MayPublish, Action<Exception>? LatestFailed, Action? LatestPublishing, Func<string, Task>? NativeSave, long QueuedAtTimestamp, bool MoveSourceToLatest);
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FgoAuto.Models;
using FgoAuto.Services;

namespace FgoAuto.ViewModels;

public partial class MainViewModel
{
    private bool _livePreviewEnabled;
    private bool _previewDisposed;
    private volatile bool _previewSuspended;
    private readonly SemaphoreSlim _previewLifecycle = new(1, 1);
    private readonly Stopwatch _previewFpsClock = new();
    private CancellationTokenSource? _previewCancellation;
    private AdbVideoPreview? _videoPreview;
    private DispatcherTimer? _previewTimer;
    private int _previewGeneration;
    private int _previewFramesInPeriod;
    private int _previewDispatchPending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayedPreviewImage), nameof(HasPreviewImage))]
    public partial WriteableBitmap? LivePreviewImage { get; set; }

    [ObservableProperty]
    public partial long LivePreviewFrameNumber { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewStatusText))]
    public partial string LivePreviewStatus { get; set; } = "选择设备后自动开启实时预览";

    public Bitmap? DisplayedPreviewImage => IsPreviewFrozen ? PreviewImage : LivePreviewImage ?? PreviewImage;
    public string PreviewStatusText => IsSelectingTemplate
        ? "框选模式 · 原始分辨率（在画面上拖动框选目标）"
        : HasPendingSelection
            ? "画面已定格 · 请在下方为选区命名并保存"
            : HasMatchOverlay
                ? "测试匹配标注 · 点击画面任意处或下方按钮恢复实时预览"
                : LivePreviewStatus;

    partial void OnSelectedDeviceChanged(AdbDevice? value)
    {
        OnPropertyChanged(nameof(IsDeviceReady));
        OnPropertyChanged(nameof(AutomationStateText));
        if (_livePreviewEnabled) _ = RestartVideoPreviewAsync();
    }

    partial void OnAdbPathChanged(string value)
    {
        if (_livePreviewEnabled) _ = RestartVideoPreviewAsync();
    }

    [RelayCommand]
    private Task ReconnectPreviewAsync() => RestartVideoPreviewAsync();

    private async Task RestartVideoPreviewAsync()
    {
        if (_previewDisposed) return;
        var generation = ++_previewGeneration;
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _previewCancellation = cancellation;
        var token = cancellation.Token;
        var device = SelectedDevice;
        var adbPath = AdbPath;
        await _previewLifecycle.WaitAsync();
        try
        {
            if (_previewDisposed || generation != _previewGeneration) return;
            _previewTimer?.Stop();
            if (_videoPreview is { } previous)
            {
                _videoPreview = null;
                previous.FrameAvailable -= OnVideoFrameAvailable;
                await previous.DisposeAsync();
            }
            ClearVideoBitmap();
            if (device is not { IsReady: true } || !File.Exists(adbPath))
            {
                LivePreviewStatus = "请选择可用设备，视频预览会自动连接";
                return;
            }
            LivePreviewStatus = "正在连接实时视频…";
            var stream = await AdbVideoPreview.StartAsync(adbPath, device.Serial, token);
            if (_previewDisposed || generation != _previewGeneration)
            {
                await stream.DisposeAsync();
                return;
            }
            _videoPreview = stream;
            stream.FrameAvailable += OnVideoFrameAvailable;
            _previewFpsClock.Restart();
            _previewFramesInPeriod = 0;
            _previewTimer ??= new DispatcherTimer(DispatcherPriority.Background)
            {
                // Frames schedule their own bounded UI update. This timer monitors failures and idle streams.
                Interval = TimeSpan.FromSeconds(1),
            };
            _previewTimer.Tick -= OnPreviewTick;
            _previewTimer.Tick += OnPreviewTick;
            OnPreviewTick(null, EventArgs.Empty);
            _previewTimer.Start();
            AddLog("实时视频已连接，目标 60 帧/秒；预览与规则识别独立运行。");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (generation == _previewGeneration && !_previewDisposed)
            {
                LivePreviewStatus = "视频预览不可用，可点“重连预览”重试";
                AddLog($"视频预览连接失败：{error.Message}。读取截图和规则识别仍可使用。");
            }
        }
        finally { _previewLifecycle.Release(); }
    }

    private void OnPreviewTick(object? sender, EventArgs e)
    {
        if (_previewDisposed || _videoPreview is not { } stream) return;
        if (stream.Failure is { } error)
        {
            _previewTimer?.Stop();
            _videoPreview = null;
            stream.FrameAvailable -= OnVideoFrameAvailable;
            stream.Dispose();
            ClearVideoBitmap();
            LivePreviewStatus = "视频连接已断开，点“重连预览”重试";
            AddLog($"实时视频已断开：{error.Message}");
            return;
        }
        if (IsPreviewFrozen || _previewSuspended) return;
        using var frame = stream.TakeLatestFrame();
        if (frame is not null)
        {
            if (LivePreviewImage is null || LivePreviewImage.PixelSize != new PixelSize(frame.Width, frame.Height))
            {
                ClearVideoBitmap();
                LivePreviewImage = new WriteableBitmap(new PixelSize(frame.Width, frame.Height), new Vector(96, 96),
                    PixelFormat.Bgra8888, AlphaFormat.Opaque);
            }
            using (var buffer = LivePreviewImage.Lock())
            {
                if (buffer.RowBytes == frame.RowBytes)
                    Marshal.Copy(frame.Pixels, 0, buffer.Address, frame.RowBytes * frame.Height);
                else
                    for (var y = 0; y < frame.Height; y++)
                        Marshal.Copy(frame.Pixels, y * frame.RowBytes, buffer.Address + y * buffer.RowBytes, frame.RowBytes);
            }
            LivePreviewFrameNumber++;
            _previewFramesInPeriod++;
        }
        if (_previewFpsClock.Elapsed.TotalSeconds >= 1 && LivePreviewImage is { } image)
        {
            var fps = _previewFramesInPeriod / _previewFpsClock.Elapsed.TotalSeconds;
            LivePreviewStatus = $"实时 {fps:F1} 帧/秒 · {image.PixelSize.Width} × {image.PixelSize.Height} · 目标 60 帧/秒";
            _previewFramesInPeriod = 0;
            _previewFpsClock.Restart();
        }
    }

    public void SetPreviewSuspended(bool suspended)
    {
        if (_previewSuspended == suspended)
            return;
        _previewSuspended = suspended;
        if (!suspended && !_previewDisposed)
        {
            _previewFpsClock.Restart();
            _previewFramesInPeriod = 0;
            OnPreviewTick(null, EventArgs.Empty);
        }
    }

    private void OnVideoFrameAvailable()
    {
        if (_previewSuspended || IsPreviewFrozen) return;
        if (Interlocked.Exchange(ref _previewDispatchPending, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _previewDispatchPending, 0);
            OnPreviewTick(null, EventArgs.Empty);
        }, DispatcherPriority.Render);
    }

    partial void OnIsSelectingTemplateChanged(bool value)
    {
        _previewFpsClock.Restart();
        _previewFramesInPeriod = 0;
    }

    private void ClearVideoBitmap()
    {
        var previous = LivePreviewImage;
        LivePreviewImage = null;
        previous?.Dispose();
    }

    private void DisposePreview()
    {
        if (_previewDisposed) return;
        _previewDisposed = true;
        _previewGeneration++;
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewTimer?.Stop();
        if (_videoPreview is { } stream) stream.FrameAvailable -= OnVideoFrameAvailable;
        AdbVideoPreview.BeginApplicationShutdown();
        _videoPreview?.Dispose();
        _videoPreview = null;
        ClearVideoBitmap();
        var snapshot = PreviewImage;
        PreviewImage = null;
        snapshot?.Dispose();
    }
}

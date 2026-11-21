using System.Diagnostics;
using System.Globalization;
using System.Text;
using FgoAuto.Models;

namespace FgoAuto.Services;

internal sealed class AdbFastCaptureSession : IDisposable
{
    internal const string RemotePath = "/data/local/tmp/fgoauto-capture-v2.jar";
    private readonly Process _process;
    private readonly Task<string> _stderr;
    private AdbCapturedFrame? _latestFrame;

    private AdbFastCaptureSession(Process process, string adbPath, string serial)
    {
        _process = process;
        _stderr = process.StandardError.ReadToEndAsync();
        AdbPath = adbPath;
        Serial = serial;
    }

    internal string AdbPath { get; }
    internal string Serial { get; }

    internal static async Task<AdbFastCaptureSession> StartAsync(string adbPath, string serial, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(adbPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Encoding.ASCII,
            StandardOutputEncoding = Encoding.ASCII
        };
        foreach (var argument in new[] { "-s", serial, "shell", "-T", $"CLASSPATH={RemotePath} app_process / com.fgoauto.CaptureServer" })
            startInfo.ArgumentList.Add(argument);

        var session = new AdbFastCaptureSession(AdbService.StartProcess(startInfo), adbPath, serial);
        try
        {
            session._process.StandardInput.NewLine = "\n";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var greeting = await session._process.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            if (greeting != "FGOAUTO_CAPTURE_2")
                throw new IOException(await session.DescribeFailureAsync(greeting).ConfigureAwait(false));
            return session;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            session.Dispose();
            throw new TimeoutException("启动快速截图组件超时。");
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    internal async Task<AdbCapturedFrame> CaptureAsync(CancellationToken cancellationToken)
    {
        _latestFrame = null;
        var capturedAt = Stopwatch.GetTimestamp();
        var response = await ExchangeAsync("CAPTURE", cancellationToken).ConfigureAwait(false);
        var parts = response.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 || parts[0] != "FRAME"
            || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var frameId))
            throw new IOException($"快速截图组件返回了无效的帧头：{parts.FirstOrDefault()}。");

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException exception)
        {
            throw new IOException("快速截图组件返回了无效图像数据。", exception);
        }
        if (bytes.Length == 0)
            throw new IOException("快速截图组件返回了空图像。");

        var frame = new AdbCapturedFrame(bytes, frameId, capturedAt);
        _latestFrame = frame;
        return frame;
    }

    internal async Task<GuardedClickResult> TryTapAsync(AdbCapturedFrame frame, ImageMatchHit hit,
        bool checkOnly, CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(frame, _latestFrame))
            return new GuardedClickResult(false, "截图已过期");
        if (!checkOnly)
            _latestFrame = null;

        var operation = checkOnly ? "CHECK" : "TAP";
        var command = FormattableString.Invariant(
            $"{operation} {frame.DeviceFrameId} {hit.CenterX} {hit.CenterY} {hit.Left} {hit.Top} {hit.Width} {hit.Height} 900");
        var response = await ExchangeAsync(command, cancellationToken).ConfigureAwait(false);
        if (response == (checkOnly ? "READY" : "CLICKED"))
            return new GuardedClickResult(true, string.Empty);
        if (response.StartsWith("SKIP ", StringComparison.Ordinal))
            return new GuardedClickResult(false, response[5..]);
        throw new IOException($"快速截图组件返回了无效的点击校验结果：{response}。");
    }

    private async Task<string> ExchangeAsync(string command, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await _process.StandardInput.WriteLineAsync(command.AsMemory(), timeout.Token).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(timeout.Token).ConfigureAwait(false);
            var response = await _process.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            if (response is null || response.StartsWith("ERROR ", StringComparison.Ordinal))
                throw new IOException(await DescribeFailureAsync(response).ConfigureAwait(false));
            return response;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("快速截图组件响应超时。");
        }
    }

    private async Task<string> DescribeFailureAsync(string? response)
    {
        var detail = response ?? (_stderr.IsCompletedSuccessfully ? await _stderr.ConfigureAwait(false) : string.Empty);
        return string.IsNullOrWhiteSpace(detail)
            ? "快速截图组件已结束。"
            : $"快速截图组件失败：{detail.Trim()}";
    }

    public void Dispose()
    {
        AdbService.StopProcess(_process);
        _process.Dispose();
    }
}

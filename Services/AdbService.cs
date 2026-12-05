using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using FgoAuto.Models;

namespace FgoAuto.Services;

public sealed class AdbService : IDisposable
{
    private const uint AdbConnectCommand = 0x4E584E43; // CNXN
    private const uint AdbAuthCommand = 0x48545541; // AUTH
    private const int AdbPacketHeaderSize = 24;
    private const int MaxAdbPayloadLength = 1024 * 1024;
    private static readonly TimeSpan AdbProbeTimeout = TimeSpan.FromMilliseconds(400);
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private AdbFastCaptureSession? _captureSession;
    private (string Path, string Serial)? _failedDevice;
    private string? _lastAdbPath;
    private bool _startedAdbServer;
    private bool _ownsBundledAdb;
    private int _adbServerChecked;
    private int _disposed;

    public string CaptureMode { get; private set; } = "标准截图";
    public string? FastCaptureFailure { get; private set; }

    public static string? FindAdbPath()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var projectDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
        var sdk = Environment.GetEnvironmentVariable("ANDROID_HOME")
            ?? Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT");
        var candidates = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(directory => Path.Combine(directory.Trim('"'), "adb.exe"))
            .Concat([
                Path.Combine(Environment.CurrentDirectory, "platform-tools", "adb.exe"),
                Path.Combine(AppContext.BaseDirectory, "platform-tools", "adb.exe"),
                Path.Combine(projectDirectory, "platform-tools", "adb.exe"),
                Path.Combine(sdk ?? Path.Combine(localAppData, "Android", "Sdk"), "platform-tools", "adb.exe"),
                @"C:\Android\platform-tools\adb.exe",
                @"C:\platform-tools\adb.exe"
            ]);
        return candidates.FirstOrDefault(File.Exists);
    }

    public async Task<IReadOnlyList<AdbDevice>> ListDevicesAsync(string adbPath, CancellationToken cancellationToken = default)
    {
        var bytes = await RunAsync(adbPath, ["devices", "-l"], cancellationToken).ConfigureAwait(false);
        var devices = new List<AdbDevice>();
        var foundHeader = false;
        foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n'))
        {
            var entry = line.Trim();
            if (entry.Equals("List of devices attached", StringComparison.Ordinal))
            {
                foundHeader = true;
                continue;
            }
            if (!foundHeader || entry.Length == 0 || entry.StartsWith('*'))
                continue;

            var parts = entry.Split([' ', '\t'], 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                var state = parts[1];
                var details = parts.Length == 3 ? parts[2] : string.Empty;
                if (state == "no" && details == "permissions")
                {
                    state = "no permissions";
                    details = string.Empty;
                }
                devices.Add(new AdbDevice(parts[0], state, details));
            }
        }
        return devices;
    }

    public async Task<IReadOnlyList<string>> AutoConnectLocalDevicesAsync(string adbPath, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var token = linked.Token;
        var existingDevices = await ListDevicesAsync(adbPath, token).ConfigureAwait(false);
        var readySerials = existingDevices
            .Where(device => device.IsReady)
            .Select(device => device.Serial)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = GetLocalListenerEndpoints()
            .Where(endpoint => !readySerials.Contains(endpoint.Serial))
            .DistinctBy(endpoint => endpoint.Serial, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (candidates.Length == 0)
            return [];

        var adbEndpoints = new ConcurrentBag<LocalAdbEndpoint>();
        await Parallel.ForEachAsync(candidates, new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = 16
        }, async (endpoint, ct) =>
        {
            if (await IsAdbEndpointAsync(endpoint, ct).ConfigureAwait(false))
                adbEndpoints.Add(endpoint);
        }).ConfigureAwait(false);

        if (adbEndpoints.IsEmpty)
            return [];

        foreach (var endpoint in adbEndpoints.OrderBy(endpoint => endpoint.Serial, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await RunAsync(adbPath, ["connect", endpoint.Target], token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or TimeoutException)
            {
                // A device can disappear after the local ADB handshake. Keep other discovered devices usable.
            }
        }

        var connectedDevices = await ListDevicesAsync(adbPath, token).ConfigureAwait(false);
        var oldSerials = existingDevices.Select(device => device.Serial).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return connectedDevices
            .Where(device => !oldSerials.Contains(device.Serial))
            .Select(device => device.Serial)
            .ToArray();
    }

    private static IReadOnlyList<LocalAdbEndpoint> GetLocalListenerEndpoints()
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Where(listener => listener.Address.AddressFamily == AddressFamily.InterNetwork
                    && (IPAddress.IsLoopback(listener.Address) || listener.Address.Equals(IPAddress.Any))
                    && listener.Port >= 1024
                    && listener.Port != 5037)
                .Select(listener => new LocalAdbEndpoint(GetConnectHost(listener.Address), listener.Port))
                .DistinctBy(endpoint => endpoint.Serial, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    private static string GetConnectHost(IPAddress address)
    {
        if (address.Equals(IPAddress.Any))
            return IPAddress.Loopback.ToString();
        if (address.Equals(IPAddress.IPv6Any))
            return IPAddress.IPv6Loopback.ToString();
        return address.ToString();
    }

    private static async Task<bool> IsAdbEndpointAsync(LocalAdbEndpoint endpoint, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AdbProbeTimeout);
        try
        {
            using var client = new TcpClient(endpoint.Address.AddressFamily);
            await client.ConnectAsync(endpoint.Address, endpoint.Port, timeout.Token).ConfigureAwait(false);

            var banner = Encoding.ASCII.GetBytes("host::features=shell_v2\0");
            var packet = new byte[AdbPacketHeaderSize + banner.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0, 4), AdbConnectCommand);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), 0x01000001);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8, 4), MaxAdbPayloadLength);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12, 4), (uint)banner.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(16, 4), Checksum(banner));
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(20, 4), ~AdbConnectCommand);
            banner.CopyTo(packet.AsSpan(AdbPacketHeaderSize));

            var stream = client.GetStream();
            await stream.WriteAsync(packet, timeout.Token).ConfigureAwait(false);
            var response = new byte[AdbPacketHeaderSize];
            await stream.ReadExactlyAsync(response, timeout.Token).ConfigureAwait(false);

            var command = BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(0, 4));
            var dataLength = BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(12, 4));
            var magic = BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(20, 4));
            return magic == ~command
                && command is AdbConnectCommand or AdbAuthCommand
                && dataLength <= MaxAdbPayloadLength;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception) when (exception is IOException or SocketException)
        {
            return false;
        }
    }

    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint checksum = 0;
        foreach (var value in data)
            checksum += value;
        return checksum;
    }

    private sealed record LocalAdbEndpoint(string Host, int Port)
    {
        public string Target => Host.Contains(':') ? $"[{Host}]:{Port}" : $"{Host}:{Port}";
        public string Serial => Target;
        public IPAddress Address => IPAddress.Parse(Host);
    }

    public async Task<byte[]> CaptureScreenshotAsync(string adbPath, string serial, CancellationToken cancellationToken = default)
        => (await CaptureFrameAsync(adbPath, serial, cancellationToken).ConfigureAwait(false)).Image;

    public async Task<AdbCapturedFrame> CaptureFrameAsync(string adbPath, string serial, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var token = linked.Token;
        await _captureGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var device = (Path: adbPath, Serial: serial);
            if (_captureSession is { } active && (active.AdbPath, active.Serial) != device)
                CloseCaptureSession();

            if (_failedDevice != device)
            {
                try
                {
                    if (_captureSession is null)
                    {
                        var helper = Path.Combine(AppContext.BaseDirectory, "Assets", "fgo-capture.jar");
                        if (!File.Exists(helper))
                            throw new FileNotFoundException("缺少快速截图组件。", helper);
                        await RunAsync(adbPath, ["-s", serial, "push", helper, AdbFastCaptureSession.RemotePath], token).ConfigureAwait(false);
                        _captureSession = await AdbFastCaptureSession.StartAsync(adbPath, serial, token).ConfigureAwait(false);
                    }

                    var frame = await _captureSession.CaptureAsync(token).ConfigureAwait(false);
                    CaptureMode = "快速截图";
                    FastCaptureFailure = null;
                    _failedDevice = null;
                    return frame;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    CloseCaptureSession();
                    throw;
                }
                catch (Exception exception) when (exception is IOException or InvalidOperationException or TimeoutException)
                {
                    CloseCaptureSession();
                    _failedDevice = device;
                    FastCaptureFailure = exception.Message;
                    CaptureMode = "标准截图（兼容模式）";
                }
            }

            var capturedAt = Stopwatch.GetTimestamp();
            var png = await RunAsync(adbPath, ["-s", serial, "exec-out", "screencap", "-p"], token).ConfigureAwait(false);
            if (png.Length == 0)
                throw new InvalidOperationException("ADB 没有返回截图数据。请确认设备已授权 USB 调试，并且屏幕处于解锁状态。");
            return new AdbCapturedFrame(png, null, capturedAt);
        }
        finally
        {
            _captureGate.Release();
        }
    }

    public async Task<GuardedClickResult> TryTapFrameAsync(string adbPath, string serial, AdbCapturedFrame frame,
        ImageMatchHit hit, CancellationToken cancellationToken, bool checkOnly = false)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var token = linked.Token;
        await _captureGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (frame.DeviceFrameId is null || _captureSession is null
                || _captureSession.AdbPath != adbPath || _captureSession.Serial != serial)
                throw new InvalidOperationException($"实时画面校验不可用，自动点击已停止。请刷新设备重试。{FastCaptureFailure}");

            return await _captureSession.TryTapAsync(frame, hit, checkOnly, token).ConfigureAwait(false);
        }
        catch
        {
            CloseCaptureSession();
            throw;
        }
        finally
        {
            _captureGate.Release();
        }
    }

    public async Task ResetCaptureConnectionAsync()
    {
        await _captureGate.WaitAsync().ConfigureAwait(false);
        try
        {
            CloseCaptureSession();
            _failedDevice = null;
            FastCaptureFailure = null;
            CaptureMode = "标准截图";
        }
        finally
        {
            _captureGate.Release();
        }
    }

    public async Task TapAsync(string adbPath, string serial, int x, int y, CancellationToken cancellationToken = default)
    {
        await RunAsync(adbPath,
            ["-s", serial, "shell", "input", "tap", x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture)],
            cancellationToken).ConfigureAwait(false);
    }

    public async Task SwipeAsync(string adbPath, string serial, int x1, int y1, int x2, int y2, int durationMs,
        CancellationToken cancellationToken = default)
    {
        await RunAsync(adbPath, ["-s", serial, "shell", "input", "swipe",
            x1.ToString(CultureInfo.InvariantCulture), y1.ToString(CultureInfo.InvariantCulture),
            x2.ToString(CultureInfo.InvariantCulture), y2.ToString(CultureInfo.InvariantCulture),
            durationMs.ToString(CultureInfo.InvariantCulture)], cancellationToken).ConfigureAwait(false);
    }

    private async Task<byte[]> RunAsync(string adbPath, string[] arguments, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0 || _lifetime.IsCancellationRequested)
            throw new OperationCanceledException(_lifetime.Token);
        if (string.IsNullOrWhiteSpace(adbPath) || !File.Exists(adbPath))
            throw new FileNotFoundException("找不到 adb.exe。请在顶部填写 adb.exe 的完整路径。", adbPath);

        TrackAdbServerOwnership(adbPath);

        var startInfo = new ProcessStartInfo(adbPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = StartProcess(startInfo);
        using var output = new MemoryStream();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        linked.CancelAfter(TimeSpan.FromSeconds(15));

        var readOutput = process.StandardOutput.BaseStream.CopyToAsync(output, linked.Token);
        var readError = process.StandardError.ReadToEndAsync(linked.Token);
        try
        {
            await Task.WhenAll(readOutput, readError, process.WaitForExitAsync(linked.Token)).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                var message = (await readError.ConfigureAwait(false)).Trim();
                if (message.Length == 0)
                    message = Encoding.UTF8.GetString(output.ToArray()).Trim();
                throw new InvalidOperationException($"ADB 命令失败：{message}");
            }
            return output.ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_lifetime.IsCancellationRequested)
        {
            throw new TimeoutException("ADB 命令超时。");
        }
        finally
        {
            StopProcess(process);
        }
    }

    internal static Process StartProcess(ProcessStartInfo startInfo)
    {
        try
        {
            return Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动 adb.exe。");
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new InvalidOperationException($"无法启动 adb.exe：{exception.Message}", exception);
        }
    }

    internal static void StopProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    private void CloseCaptureSession()
    {
        _captureSession?.Dispose();
        _captureSession = null;
    }

    private void TrackAdbServerOwnership(string adbPath)
    {
        var fullPath = Path.GetFullPath(adbPath);
        _lastAdbPath = fullPath;
        var projectDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
        if (fullPath.StartsWith(Path.GetFullPath(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase)
            || fullPath.StartsWith(Path.GetFullPath(Environment.CurrentDirectory), StringComparison.OrdinalIgnoreCase)
            || fullPath.StartsWith(projectDirectory, StringComparison.OrdinalIgnoreCase))
            _ownsBundledAdb = true;

        if (Interlocked.Exchange(ref _adbServerChecked, 1) != 0)
            return;

        if (!IsAdbServerListening())
            _startedAdbServer = true;
    }

    private static bool IsAdbServerListening()
    {
        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            var task = client.ConnectAsync(IPAddress.Loopback, 5037);
            return task.Wait(60) && client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private void ShutdownOwnedAdbServer()
    {
        if ((!_startedAdbServer && !_ownsBundledAdb) || string.IsNullOrWhiteSpace(_lastAdbPath) || !File.Exists(_lastAdbPath))
            return;

        try
        {
            var startInfo = new ProcessStartInfo(_lastAdbPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.ArgumentList.Add("kill-server");
            using var process = Process.Start(startInfo);
            if (process is not null && !process.WaitForExit(2000))
                StopProcess(process);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _lifetime.Cancel();
        _captureGate.Wait();
        try
        {
            CloseCaptureSession();
        }
        finally
        {
            _captureGate.Release();
        }
        ShutdownOwnedAdbServer();
    }
}

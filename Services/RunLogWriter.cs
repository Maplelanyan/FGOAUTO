using System.Text;
using System.Threading.Channels;

namespace FgoAuto.Services;

/// <summary>Write diagnostic messages off the UI thread; a disk failure never stops automation.</summary>
public sealed class RunLogWriter : IDisposable
{
    private const int MaxRetainedLogFiles = 20;
    private static readonly TimeSpan MaxLogRetentionAge = TimeSpan.FromDays(7);
    private readonly Channel<string> _messages = Channel.CreateBounded<string>(new BoundedChannelOptions(256)
    { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Task _writer;
    public string FilePath { get; }

    public RunLogWriter(string directory)
    {
        var logsDirectory = Path.Combine(directory, "logs");
        FilePath = Path.Combine(logsDirectory, $"run-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log");
        _writer = Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(logsDirectory);
                CleanupOldLogs(logsDirectory, FilePath);
                using var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096, true);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                await foreach (var message in _messages.Reader.ReadAllAsync())
                {
                    await writer.WriteLineAsync(message);
                    await writer.FlushAsync();
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        });
    }

    private static void CleanupOldLogs(string logsDirectory, string currentFilePath)
    {
        try
        {
            var cutoffUtc = DateTime.UtcNow - MaxLogRetentionAge;
            var files = new DirectoryInfo(logsDirectory)
                .GetFiles("run-*.log")
                .Where(file => !file.FullName.Equals(currentFilePath, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ToArray();

            for (var index = 0; index < files.Length; index++)
            {
                var file = files[index];
                if (index >= MaxRetainedLogFiles - 1 || file.LastWriteTimeUtc < cutoffUtc)
                {
                    try { file.Delete(); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public void Write(string message) => _messages.Writer.TryWrite(message);
    public void Dispose()
    {
        _messages.Writer.TryComplete();
        try { _writer.Wait(TimeSpan.FromSeconds(1)); }
        catch (AggregateException) { }
    }
}

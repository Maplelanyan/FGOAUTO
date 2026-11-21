using System.Diagnostics;

namespace FgoAuto.Models;

public sealed record AdbCapturedFrame(byte[] Image, long? DeviceFrameId, long CapturedAtTimestamp)
{
    public TimeSpan Age => Stopwatch.GetElapsedTime(CapturedAtTimestamp);
}

public sealed record GuardedClickResult(bool Clicked, string Reason);

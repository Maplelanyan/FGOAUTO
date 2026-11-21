namespace FgoAuto.Models;

public sealed record AdbDevice(string Serial, string State, string Details)
{
    public bool IsReady => State == "device";

    public string Display => string.IsNullOrWhiteSpace(Details)
        ? $"{Serial} ({State})"
        : $"{Serial} ({State}) — {Details}";
}

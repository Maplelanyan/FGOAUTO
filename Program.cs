using Avalonia;
using System;

namespace FgoAuto;

sealed class Program
{
    // Configure native decoder settings before Avalonia starts loading templates or video libraries.
    [STAThread]
    public static void Main(string[] args)
    {
        Services.AdbVideoPreview.ConfigureDecoder();
        OpenCvSharp.Cv2.SetNumThreads(Math.Min(2, Environment.ProcessorCount));
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}

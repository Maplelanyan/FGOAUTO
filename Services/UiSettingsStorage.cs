using System.Text.Json;

namespace FgoAuto.Services;

public sealed record UiSettings(bool IsDarkTheme = false, bool IsSidebarVisible = true, int ActiveSidebarTab = 0, bool DisableSplashAnimation = false);

public static class UiSettingsStorage
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static UiSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path))
                return new UiSettings();
            var settings = JsonSerializer.Deserialize<UiSettings>(File.ReadAllText(path), JsonOptions);
            if (settings is null)
                return new UiSettings();
            return settings with { ActiveSidebarTab = Math.Clamp(settings.ActiveSidebarTab, 0, 2) };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new UiSettings();
        }
    }

    public static void Save(string path, UiSettings settings)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            var tempPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, JsonOptions));
                File.Move(tempPath, fullPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

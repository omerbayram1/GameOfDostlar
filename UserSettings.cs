using System;
using System.IO;
using System.Text.Json;

namespace PUBG_Performance_Toolkit;

internal sealed class UserSettings
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PUBGPerformanceToolkit",
        "settings.json");

    public string? GameLoopExecutablePath { get; set; }
    public string? SelectedProfile { get; set; }
    public string? SelectedResolution { get; set; }
    public int SelectedDpi { get; set; } = 160;
    public int SelectedGraphicsQuality { get; set; }
    public int SelectedFps { get; set; } = 60;

    public static UserSettings Load()
    {
        if (!File.Exists(SettingsPath))
            return new UserSettings();

        string json = File.ReadAllText(SettingsPath);
        return JsonSerializer.Deserialize<UserSettings>(json)
            ?? throw new InvalidDataException(
                "Uygulama ayar dosyası boş veya geçersiz.");
    }

    public void Save()
    {
        string? directory = Path.GetDirectoryName(SettingsPath);
        if (directory is null)
            throw new InvalidOperationException(
                "Ayarlar klasörünün yolu belirlenemedi.");

        Directory.CreateDirectory(directory);
        string json = JsonSerializer.Serialize(this,
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(SettingsPath, json);
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace PUBG_Performance_Toolkit;

internal sealed record GameLoopProfile(
    int Width,
    int Height,
    int Dpi,
    int GraphicsQuality,
    int Fps);

internal sealed class GameLoopProfileService
{
    private const string RegistryPath = @"Software\Tencent\MobileGamePC";
    private const string GamePackage = "com.tencent.ig";
    private static readonly string BackupDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PUBGPerformanceToolkit",
        "GameLoopBackups");
    private static readonly string LegacyBackupPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PUBGPerformanceToolkit",
        "gameloop-registry-backup.json");
    private static readonly string[] RegistryValueNames =
    [
        "VMResWidth",
        "VMResHeight",
        "VMDPI",
        $"{GamePackage}_ContentScale",
        $"{GamePackage}_RenderQuality",
        $"{GamePackage}_FPSLevel"
    ];

    private static readonly string[] GameLoopProcessNames =
    [
        "AndroidEmulatorEn",
        "AndroidEmulatorEx",
        "AndroidEmulator",
        "aow_exe",
        "AndroidProcess",
        "GameLoop",
        "AppMarket"
    ];

    public string Apply(GameLoopProfile profile)
    {
        Validate(profile);
        EnsureGameLoopClosed();

        using RegistryKey key = Registry.CurrentUser.OpenSubKey(
            RegistryPath, writable: true)
            ?? throw new InvalidOperationException(
                "GameLoop ayar anahtarı bulunamadı. GameLoop'u bir kez açıp kapattıktan sonra yeniden deneyin.");

        int contentScale = profile.Width <= 1280 && profile.Height <= 720
            ? 0
            : profile.Width <= 1920 && profile.Height <= 1200 ? 1 : 2;
        var updates = new Dictionary<string, int>
        {
            ["VMResWidth"] = profile.Width,
            ["VMResHeight"] = profile.Height,
            ["VMDPI"] = profile.Dpi,
            [$"{GamePackage}_ContentScale"] = contentScale,
            [$"{GamePackage}_RenderQuality"] = profile.GraphicsQuality,
            [$"{GamePackage}_FPSLevel"] = profile.Fps
        };

        RegistrySnapshot snapshot = CaptureSnapshot(key);
        string backupId = SaveSnapshot(snapshot);

        try
        {
            foreach ((string name, int value) in updates)
                key.SetValue(name, value, RegistryValueKind.DWord);

            foreach ((string name, int expected) in updates)
            {
                object? actual = key.GetValue(name);
                if (key.GetValueKind(name) != RegistryValueKind.DWord
                    || actual is not int actualValue || actualValue != expected)
                    throw new InvalidOperationException(
                        $"GameLoop ayarı doğrulanamadı: {name}.");
            }
        }
        catch (Exception applyError)
        {
            try
            {
                RestoreSnapshot(key, snapshot);
            }
            catch (Exception restoreError)
            {
                throw new AggregateException(
                    "Ayarlar uygulanamadı ve önceki değerlerin tamamı geri yüklenemedi.",
                    applyError, restoreError);
            }

            throw new InvalidOperationException(
                "Ayarlar uygulanamadı; kayıt defteri önceki durumuna geri döndürüldü.",
                applyError);
        }

        return backupId;
    }

    public GameLoopBackupInfo CreateBackup()
    {
        EnsureGameLoopClosed();
        using RegistryKey key = Registry.CurrentUser.OpenSubKey(
            RegistryPath, writable: false)
            ?? throw new InvalidOperationException(
                "GameLoop ayar anahtarı bulunamadı. GameLoop'u bir kez açıp kapattıktan sonra yeniden deneyin.");

        RegistrySnapshot snapshot = CaptureSnapshot(key);
        string id = SaveSnapshot(snapshot);
        return new GameLoopBackupInfo(id, snapshot.CreatedAt, snapshot.Values.Length);
    }

    public IReadOnlyList<GameLoopBackupInfo> ListBackups()
    {
        var backups = new List<GameLoopBackupInfo>();
        if (Directory.Exists(BackupDirectory))
        {
            foreach (string path in Directory.EnumerateFiles(
                         BackupDirectory, "*.json", SearchOption.TopDirectoryOnly))
            {
                RegistrySnapshot snapshot = ReadSnapshot(path);
                backups.Add(new GameLoopBackupInfo(
                    Path.GetFileNameWithoutExtension(path),
                    snapshot.CreatedAt == default
                        ? File.GetLastWriteTimeUtc(path)
                        : snapshot.CreatedAt,
                    snapshot.Values.Length));
            }
        }

        if (File.Exists(LegacyBackupPath))
        {
            RegistrySnapshot legacy = ReadSnapshot(LegacyBackupPath);
            backups.Add(new GameLoopBackupInfo(
                "legacy",
                legacy.CreatedAt == default
                    ? File.GetLastWriteTimeUtc(LegacyBackupPath)
                    : legacy.CreatedAt,
                legacy.Values.Length));
        }

        return backups
            .OrderByDescending(backup => backup.CreatedAt)
            .ToArray();
    }

    public void RestoreBackup(string backupId)
    {
        EnsureGameLoopClosed();

        string path;
        if (string.Equals(backupId, "legacy", StringComparison.Ordinal))
        {
            path = LegacyBackupPath;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(backupId)
                || !string.Equals(Path.GetFileName(backupId), backupId,
                    StringComparison.Ordinal)
                || backupId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Yedek kimliği geçersiz.", nameof(backupId));

            path = Path.Combine(BackupDirectory, backupId + ".json");
        }

        if (!File.Exists(path))
            throw new FileNotFoundException("Seçilen GameLoop yedeği bulunamadı.", path);
        RegistrySnapshot snapshot = ReadSnapshot(path);

        using RegistryKey key = Registry.CurrentUser.OpenSubKey(
            RegistryPath, writable: true)
            ?? throw new InvalidOperationException(
                "GameLoop ayar anahtarı bulunamadı; yedek geri yüklenemedi.");

        RegistrySnapshot previous = CaptureSnapshot(key);
        SaveSnapshot(previous);
        try
        {
            RestoreSnapshot(key, snapshot);
        }
        catch (Exception restoreError)
        {
            try
            {
                RestoreSnapshot(key, previous);
            }
            catch (Exception rollbackError)
            {
                throw new AggregateException(
                    "Yedek geri yüklenemedi ve önceki değerler tamamen geri alınamadı.",
                    restoreError, rollbackError);
            }
            throw new InvalidOperationException(
                "Yedek geri yüklenemedi; önceki değerler geri alındı.",
                restoreError);
        }
    }

    private static RegistrySnapshot CaptureSnapshot(RegistryKey key) =>
        new(DateTime.UtcNow,
            RegistryValueNames.Select(name => CaptureValue(key, name)).ToArray());

    private static void Validate(GameLoopProfile profile)
    {
        if (profile.Width is < 320 or > 7680
            || profile.Height is < 240 or > 4320)
            throw new ArgumentOutOfRangeException(nameof(profile),
                "Çözünürlük desteklenen aralığın dışında.");
        if (profile.Dpi is not (120 or 160 or 240 or 320 or 400 or 480))
            throw new ArgumentOutOfRangeException(nameof(profile),
                "DPI değeri desteklenmiyor.");
        if (profile.GraphicsQuality is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(profile),
                "Grafik kalitesi değeri desteklenmiyor.");
        if (profile.Fps is not (0 or 30 or 40 or 60 or 90 or 120))
            throw new ArgumentOutOfRangeException(nameof(profile),
                "FPS değeri desteklenmiyor.");
    }

    private static void EnsureGameLoopClosed()
    {
        foreach (string processName in GameLoopProcessNames)
        {
            foreach (Process process in Process.GetProcessesByName(processName))
            {
                using (process)
                    throw new InvalidOperationException(
                        "Ayarları değiştirmeden önce GameLoop'u tamamen kapatın.");
            }
        }
    }

    private static RegistryValueBackup CaptureValue(
        RegistryKey key, string name)
    {
        if (!key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
            return new RegistryValueBackup(name, false, 0);

        if (key.GetValueKind(name) != RegistryValueKind.DWord
            || key.GetValue(name) is not int value)
            throw new InvalidOperationException(
                $"GameLoop kayıt değeri beklenen DWORD biçiminde değil: {name}.");

        return new RegistryValueBackup(name, true, value);
    }

    private static string SaveSnapshot(RegistrySnapshot snapshot)
    {
        Directory.CreateDirectory(BackupDirectory);
        string id = $"{snapshot.CreatedAt:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}";
        string backupPath = Path.Combine(BackupDirectory, id + ".json");
        string temporaryPath = backupPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(snapshot));
        File.Move(temporaryPath, backupPath);
        return id;
    }

    private static RegistrySnapshot ReadSnapshot(string path)
    {
        RegistrySnapshot snapshot = JsonSerializer.Deserialize<RegistrySnapshot>(
            File.ReadAllText(path))
            ?? throw new InvalidDataException("GameLoop ayar yedeği okunamadı.");
        if (snapshot.Values is null
            || snapshot.Values.Length != RegistryValueNames.Length
            || snapshot.Values.Any(value => value is null || string.IsNullOrWhiteSpace(value.Name))
            || snapshot.Values.Select(value => value.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != snapshot.Values.Length
            || snapshot.Values.Any(value =>
                !RegistryValueNames.Contains(value.Name,
                    StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException(
                "GameLoop ayar yedeği beklenen değerlerle eşleşmiyor.");

        return snapshot;
    }

    private static void RestoreSnapshot(
        RegistryKey key, RegistrySnapshot snapshot)
    {
        foreach (RegistryValueBackup value in snapshot.Values)
        {
            if (value.Exists)
                key.SetValue(value.Name, value.Value, RegistryValueKind.DWord);
            else
                key.DeleteValue(value.Name, throwOnMissingValue: false);
        }

        foreach (RegistryValueBackup value in snapshot.Values)
        {
            bool exists = key.GetValueNames().Contains(
                value.Name, StringComparer.OrdinalIgnoreCase);
            if (exists != value.Exists)
                throw new InvalidOperationException(
                    $"Yedek doğrulanamadı: {value.Name}.");
            if (value.Exists
                && (key.GetValueKind(value.Name) != RegistryValueKind.DWord
                    || key.GetValue(value.Name) is not int actual
                    || actual != value.Value))
                throw new InvalidOperationException(
                    $"Yedek doğrulanamadı: {value.Name}.");
        }
    }

    private sealed record RegistrySnapshot(
        DateTime CreatedAt,
        [property: JsonRequired] RegistryValueBackup[] Values);
    private sealed record RegistryValueBackup(
        [property: JsonRequired] string Name,
        [property: JsonRequired] bool Exists,
        [property: JsonRequired] int Value);
}

internal sealed record GameLoopBackupInfo(
    string Id, DateTime CreatedAt, int ValueCount)
{
    public string Label =>
        $"{CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} • {ValueCount} ayar";
}

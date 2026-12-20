using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace PUBG_Performance_Toolkit;

internal sealed record InstalledPubgMobile(
    string Region, string PackageName, string DetectionSource);

internal sealed record GameLoopDetectionResult(
    bool GameLoopRunning,
    string? EmulatorDevice,
    InstalledPubgMobile? Game,
    string Diagnostic);

internal sealed class GameLoopGameDetector
{
    private static readonly string[] GameLoopProcesses =
    {
        "AndroidEmulatorEn", "AndroidEmulatorEx", "AndroidEmulator", "aow_exe",
        "AndroidProcess", "AppMarket", "GameLoop"
    };

    private static readonly Dictionary<string, string> PubgPackages =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["com.tencent.ig"] = "Global",
            ["com.tencent.iglite"] = "Global Lite",
            ["com.pubg.krmobile"] = "Korea",
            ["com.vng.pubgmobile"] = "Vietnam",
            ["com.rekoo.pubgm"] = "Taiwan",
            ["com.pubg.imobile"] = "India"
        };

    public async Task<GameLoopDetectionResult> DetectAsync(
        CancellationToken cancellationToken = default)
    {
        Process[] processes = Process.GetProcesses();
        bool gameLoopRunning = false;
        foreach (Process process in processes)
        {
            try
            {
                if (GameLoopProcesses.Contains(process.ProcessName,
                        StringComparer.OrdinalIgnoreCase))
                    gameLoopRunning = true;
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception)
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        if (!gameLoopRunning)
            return new GameLoopDetectionResult(
                false, null, FindOfflineInstalledGame(),
                "GameLoop işlemi çalışmıyor; yalnızca yerel kayıtlar ve önbellek kontrol edildi.");

        string[] adbPaths = FindAdbPaths().Take(6).ToArray();
        if (adbPaths.Length == 0)
        {
            InstalledPubgMobile? cachedGame =
                FindCachedInstalledGame(GetGameLoopInstallDirectories());
            return new GameLoopDetectionResult(
                true, null, cachedGame,
                cachedGame is null
                    ? "GameLoop çalışıyor ancak ADB bağlantısı yok ve PUBG için kurulum önbelleği bulunamadı. Otomatik tarama sürüyor."
                    : "Android ADB şu anda erişilemiyor; GameLoop oyun önbelleğinde PUBG kaydı bulundu, önbellek kaydı eski olabilir.");
        }

        var diagnostics = new List<string>();
        var connectedDevices = new List<string>();
        int scannedDevices = 0;
        int readablePackageLists = 0;
        foreach (string adbPath in adbPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                string devicesOutput = await RunAdbAsync(
                    adbPath, cancellationToken, "devices");
                if (!IsGameLoopAdbServer(adbPath))
                {
                    diagnostics.Add(
                        $"ADB sunucusu GameLoop kurulumundan çalışmıyor; bağlı Android cihazları GameLoop taraması dışında bırakıldı.");
                    continue;
                }

                AdbDeviceListing listing = ParseAdbDevices(devicesOutput);
                connectedDevices.AddRange(listing.Devices);
                if (listing.Unauthorized > 0)
                    diagnostics.Add($"ADB {Path.GetFileName(adbPath)}: {listing.Unauthorized} cihaz yetkisiz.");
                if (listing.Offline > 0)
                    diagnostics.Add($"ADB {Path.GetFileName(adbPath)}: {listing.Offline} cihaz çevrimdışı.");

                foreach (string device in listing.Devices)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string qemuProperty = "";
                    try
                    {
                        qemuProperty = await RunAdbAsync(
                            adbPath, cancellationToken,
                            "-s", device, "shell", "getprop", "ro.kernel.qemu");
                    }
                    catch (Exception ex) when (ex is IOException
                                               or InvalidOperationException
                                               or Win32Exception
                                               or TimeoutException
                                               or UnauthorizedAccessException)
                    {
                        diagnostics.Add(
                            $"ADB {Path.GetFileName(adbPath)} cihaz {device}: Android sanallaştırma durumu okunamadı.");
                    }

                    if (!IsGameLoopVirtualAndroid(qemuProperty))
                    {
                        diagnostics.Add(
                            $"ADB cihaz {device}: GameLoop sanal Android olduğu doğrulanamadı; PUBG paket taraması atlandı.");
                        continue;
                    }

                    scannedDevices++;
                    string packages = await RunAdbAsync(
                        adbPath, cancellationToken,
                        "-s", device, "shell", "pm", "list", "packages");

                    if (!ContainsAndroidPackageEntries(packages))
                    {
                        diagnostics.Add(
                            $"ADB {Path.GetFileName(adbPath)} cihaz {device}: Android paket yöneticisi boş veya hatalı yanıt verdi.");
                        continue;
                    }

                    readablePackageLists++;
                    InstalledPubgMobile? game =
                        FindGameLoopPubgPackage(packages, qemuProperty);
                    if (game is not null)
                    {
                        return new GameLoopDetectionResult(
                            true, device,
                            game with
                            {
                                DetectionSource =
                                    "GameLoop sanal Android doğrulandı • paket listesi"
                            },
                            $"PUBG paketi {Path.GetFileName(adbPath)} ile Android paket listesinden bulundu.");
                    }

                    diagnostics.Add(
                        $"ADB {Path.GetFileName(adbPath)} cihaz {device}: Android paket listelendi, desteklenen PUBG paketi bulunamadı.");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException
                                       or InvalidOperationException
                                       or System.ComponentModel.Win32Exception
                                       or TimeoutException
                                       or UnauthorizedAccessException)
            {
                diagnostics.Add($"ADB {Path.GetFileName(adbPath)}: {LimitDiagnostic(ex.Message)}");
            }
        }

        string diagnostic = scannedDevices == 0
            ? diagnostics.Count == 0
                ? $"GameLoop bulundu, ancak ADB bağlı cihaz bildirmedi. Taranan ADB: {adbPaths.Length}."
                : string.Join(" ", diagnostics.Distinct().Take(4))
            : $"Android paket listesi sorgulandı; {scannedDevices} cihazda desteklenen PUBG paketi bulunamadı. " +
              string.Join(" ", diagnostics.Distinct().Take(3));

        if (readablePackageLists == 0)
        {
            InstalledPubgMobile? cachedGame =
                FindCachedInstalledGame(GetGameLoopInstallDirectories());
            if (cachedGame is not null)
            {
                return new GameLoopDetectionResult(
                    true, connectedDevices.FirstOrDefault(),
                    cachedGame,
                    $"{diagnostic} GameLoop oyun önbelleğinde PUBG kaydı bulundu; ADB doğrulaması bekleniyor.");
            }
        }

        return new GameLoopDetectionResult(
            true, connectedDevices.FirstOrDefault(), null, diagnostic);
    }

    internal static AdbDeviceListing ParseAdbDevices(string output)
    {
        var devices = new List<string>();
        int unauthorized = 0;
        int offline = 0;

        foreach (string line in output.Split(
                     new[] { "\r\n", "\n" },
                     StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            string[] fields = line.Split((char[]?)null,
                StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2)
                continue;

            switch (fields[1].Trim())
            {
                case "device":
                    if (devices.Count < 8)
                        devices.Add(fields[0]);
                    break;
                case "unauthorized":
                    unauthorized++;
                    break;
                case "offline":
                    offline++;
                    break;
            }
        }

        return new AdbDeviceListing(devices, unauthorized, offline);
    }

    internal static InstalledPubgMobile? FindPubgPackage(string output)
    {
        foreach (string line in output.Split(
                     new[] { "\r\n", "\n" },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            const string prefix = "package:";
            string packageName = line.Trim();
            if (!packageName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;

            packageName = packageName[prefix.Length..].Trim();
            if (PubgPackages.TryGetValue(packageName, out string? region))
                return new InstalledPubgMobile(region, packageName, "");
        }

        return null;
    }

    internal static InstalledPubgMobile? FindGameLoopPubgPackage(
        string packageOutput, string qemuProperty) =>
        IsGameLoopVirtualAndroid(qemuProperty)
            ? FindPubgPackage(packageOutput)
            : null;

    internal static bool IsVirtualAndroid(string propertyValue) =>
        string.Equals(propertyValue.Trim(), "1",
            StringComparison.OrdinalIgnoreCase);

    internal static bool IsGameLoopVirtualAndroid(string qemuProperty) =>
        IsVirtualAndroid(qemuProperty);

    internal static bool IsGameLoopAdbServerPath(
        string adbClientPath, string adbServerPath) =>
        string.Equals(Path.GetFullPath(adbClientPath),
            Path.GetFullPath(adbServerPath),
            StringComparison.OrdinalIgnoreCase);

    private static bool ContainsAndroidPackageEntries(string output) =>
        output.Split(new[] { "\r\n", "\n" },
                StringSplitOptions.RemoveEmptyEntries)
            .Any(line => line.TrimStart().StartsWith(
                "package:", StringComparison.OrdinalIgnoreCase));

    private static string LimitDiagnostic(string message)
    {
        string compact = string.Join(" ", message.Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return compact.Length <= 220 ? compact : compact[..220] + "...";
    }

    private static InstalledPubgMobile? FindOfflineInstalledGame()
    {
        foreach (RegistryHive hive in new[]
                 {
                     RegistryHive.LocalMachine,
                     RegistryHive.CurrentUser
                 })
        {
            foreach (RegistryView view in new[]
                     {
                         RegistryView.Registry64,
                         RegistryView.Registry32
                     })
            {
                try
                {
                    using RegistryKey baseKey =
                        RegistryKey.OpenBaseKey(hive, view);
                    foreach ((string packageName, string region) in PubgPackages)
                    {
                        using RegistryKey? appKey = baseKey.OpenSubKey(
                            $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{packageName}");
                        if (appKey is not null
                            && (appKey.GetValue("DisplayName") is not null
                                || appKey.GetValue("UninstallString") is not null))
                        {
                            return new InstalledPubgMobile(
                                region, packageName,
                                "Windows/GameLoop kaldırma kaydı");
                        }
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException
                                           or UnauthorizedAccessException
                                           or IOException)
                {
                    // Continue through the remaining registry views.
                }
            }
        }

        return FindCachedInstalledGame(GetGameLoopInstallDirectories());
    }

    private static InstalledPubgMobile? FindCachedInstalledGame(
        IEnumerable<string> installDirectories)
    {
        foreach (string installDirectory in installDirectories)
        {
            foreach (string uiDirectory in new[]
                     {
                         installDirectory,
                         Path.Combine(installDirectory, "ui"),
                         Path.Combine(installDirectory, "UI")
                     }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                foreach ((string packageName, string region) in PubgPackages)
                {
                    string iconPath = Path.Combine(
                        uiDirectory, "Icons", packageName, "Game.Ico");
                    if (File.Exists(iconPath))
                    {
                        return new InstalledPubgMobile(
                            region, packageName,
                            "GameLoop oyun önbelleği (ADB doğrulaması yok; kayıt eski olabilir)");
                    }
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> GetGameLoopInstallDirectories()
    {
        var directories = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (string processDirectory in GetRunningGameLoopDirectories())
        {
            AddInstallDirectoryAndVariants(directories, processDirectory);
            string? parent = Directory.GetParent(processDirectory)?.FullName;
            if (parent is not null)
                AddInstallDirectoryAndVariants(directories, parent);
        }

        foreach (RegistryHive hive in new[]
                 {
                     RegistryHive.LocalMachine,
                     RegistryHive.CurrentUser
                 })
        {
            foreach (RegistryView view in new[]
                     {
                         RegistryView.Registry64,
                         RegistryView.Registry32
                     })
            {
                try
                {
                    using RegistryKey baseKey =
                        RegistryKey.OpenBaseKey(hive, view);
                    foreach (string uiPath in GetRegisteredUiPaths(baseKey))
                        AddInstallDirectoryAndVariants(directories, uiPath);
                }
                catch (Exception ex) when (ex is System.Security.SecurityException
                                           or UnauthorizedAccessException
                                           or IOException)
                {
                    // Continue through other registry views.
                }
            }
        }

        foreach (string baseDirectory in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
                 })
        {
            if (string.IsNullOrWhiteSpace(baseDirectory))
                continue;

            AddInstallDirectoryAndVariants(directories,
                Path.Combine(baseDirectory, "TxGameAssistant"));
            AddInstallDirectoryAndVariants(directories,
                Path.Combine(baseDirectory, "Tencent", "TxGameAssistant"));
            AddInstallDirectoryAndVariants(directories,
                Path.Combine(baseDirectory, "GameLoop"));
        }

        return directories;
    }

    private static IEnumerable<string> GetRegisteredUiPaths(
        RegistryKey baseKey)
    {
        foreach (string subKeyPath in new[]
                 {
                     @"SOFTWARE\Tencent\MobileGamePC\UI",
                     @"SOFTWARE\WOW6432Node\Tencent\MobileGamePC\UI"
                 })
        {
            using RegistryKey? uiKey = baseKey.OpenSubKey(subKeyPath);
            string? installPath = uiKey?.GetValue("InstallPath")?.ToString();
            if (!string.IsNullOrWhiteSpace(installPath)
                && Directory.Exists(installPath))
                yield return installPath;
        }
    }

    private static IEnumerable<string> FindAdbPaths()
    {
        var candidates = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        var installDirectories = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        foreach (string processDirectory in GetRunningGameLoopDirectories())
        {
            AddInstallDirectoryAndVariants(installDirectories, processDirectory);
            string? parent = Directory.GetParent(processDirectory)?.FullName;
            if (parent is not null)
                AddInstallDirectoryAndVariants(installDirectories, parent);
        }

        string programFiles = Environment.GetFolderPath(
            Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(
            Environment.SpecialFolder.ProgramFilesX86);

        foreach (string baseDirectory in new[]
                 {
                     programFiles,
                     programFilesX86,
                     Environment.GetFolderPath(
                         Environment.SpecialFolder.CommonApplicationData)
                 }.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            AddInstallDirectoryAndVariants(installDirectories,
                Path.Combine(baseDirectory, "TxGameAssistant"));
            AddInstallDirectoryAndVariants(installDirectories,
                Path.Combine(baseDirectory, "Tencent", "TxGameAssistant"));
            AddInstallDirectoryAndVariants(installDirectories,
                Path.Combine(baseDirectory, "GameLoop"));
        }

        foreach (RegistryHive hive in new[]
                 {
                     RegistryHive.LocalMachine,
                     RegistryHive.CurrentUser
                 })
        foreach (RegistryView view in new[]
                 {
                     RegistryView.Registry64,
                     RegistryView.Registry32
                 })
        {
            try
            {
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(
                    hive, view);
                foreach (string uiPath in GetRegisteredUiPaths(baseKey))
                    installDirectories.Add(uiPath);

                using RegistryKey? uninstallKey = baseKey.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstallKey is null)
                    continue;

                foreach (string subKeyName in uninstallKey.GetSubKeyNames())
                {
                    using RegistryKey? appKey =
                        uninstallKey.OpenSubKey(subKeyName);
                    if (appKey is null)
                        continue;

                    string displayName =
                        appKey.GetValue("DisplayName")?.ToString() ?? "";
                    if (!displayName.Contains("GameLoop",
                            StringComparison.OrdinalIgnoreCase)
                        && !displayName.Contains("TxGameAssistant",
                            StringComparison.OrdinalIgnoreCase))
                        continue;

                    string installLocation =
                        appKey.GetValue("InstallLocation")?.ToString() ?? "";
                    if (!string.IsNullOrWhiteSpace(installLocation))
                        AddInstallDirectoryAndVariants(
                            installDirectories, installLocation);

                    string displayIcon =
                        appKey.GetValue("DisplayIcon")?.ToString() ?? "";
                    string iconPath = displayIcon.Split(',')[0].Trim('"');
                    if (File.Exists(iconPath))
                        AddInstallDirectoryAndVariants(
                            installDirectories, Path.GetDirectoryName(iconPath)!);
                }
            }
            catch (System.Security.SecurityException)
            {
                // Registry view may be inaccessible for a standard user.
            }
            catch (UnauthorizedAccessException)
            {
                // Registry view may be inaccessible for a standard user.
            }
        }

        foreach (string directory in installDirectories)
        {
            foreach (string relativePath in new[]
                     {
                         "adb.exe",
                         "ui/adb.exe",
                         "AppMarket/adb.exe",
                         "AndroidEmulator/adb.exe",
                         "Engine/adb.exe",
                         "Engine/Android/adb.exe",
                         "UI/adb.exe"
                     })
                AddIfExists(candidates, Path.Combine(
                    directory, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        }

        return candidates.OrderBy(path => path,
            StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsGameLoopAdbServer(string adbPath)
    {
        foreach (Process process in Process.GetProcessesByName("adb"))
        {
            try
            {
                string? serverPath = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(serverPath)
                    && IsGameLoopAdbServerPath(adbPath, serverPath))
                    return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException
                                       or Win32Exception
                                       or NotSupportedException
                                       or System.Security.SecurityException)
            {
                // An inaccessible ADB process cannot validate GameLoop ownership.
            }
            finally
            {
                process.Dispose();
            }
        }

        return false;
    }

    private static IReadOnlyList<string> GetRunningGameLoopDirectories()
    {
        var directories = new List<string>();
        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                if (!GameLoopProcesses.Contains(process.ProcessName,
                        StringComparer.OrdinalIgnoreCase))
                    continue;

                string? executablePath = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(executablePath))
                {
                    string? directory = Path.GetDirectoryName(executablePath);
                    if (directory is not null)
                        directories.Add(directory);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException
                                       or Win32Exception
                                       or NotSupportedException
                                       or System.Security.SecurityException)
            {
                // Continue with process paths that are accessible to this user.
            }
            finally
            {
                process.Dispose();
            }
        }

        return directories;
    }

    private static void AddInstallDirectoryAndVariants(
        ISet<string> directories, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        string expandedPath = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (!Directory.Exists(expandedPath))
            return;

        directories.Add(Path.GetFullPath(expandedPath));
        foreach (string child in new[]
                 {
                     "ui", "UI", "AppMarket", "AndroidEmulator",
                     "Engine", Path.Combine("Engine", "Android")
                 })
        {
            string candidate = Path.Combine(expandedPath, child);
            if (Directory.Exists(candidate))
                directories.Add(Path.GetFullPath(candidate));
        }
    }

    private static void AddIfExists(
        ISet<string> candidates, string candidate)
    {
        if (File.Exists(candidate))
            candidates.Add(candidate);
    }

    private static async Task<string> RunAdbAsync(
        string adbPath,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = adbPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException(
                "GameLoop ADB işlemi başlatılamadı.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));

        Task<string> outputTask = process.StandardOutput.ReadToEndAsync(
            timeout.Token);
        Task<string> errorTask = process.StandardError.ReadToEndAsync(
            timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            string output = await outputTask;
            string error = await errorTask;
            if (process.ExitCode != 0)
                throw new IOException(
                    $"GameLoop ADB komutu başarısız oldu: {error.Trim()}");
            return output;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            throw new TimeoutException("GameLoop ADB zaman aşımına uğradı.");
        }
        catch
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            throw;
        }
    }

    internal sealed record AdbDeviceListing(
        IReadOnlyList<string> Devices,
        int Unauthorized,
        int Offline);
}

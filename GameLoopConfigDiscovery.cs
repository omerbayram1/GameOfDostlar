using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;

namespace PUBG_Performance_Toolkit;

internal sealed record GameLoopConfigScanResult(
    IReadOnlyList<string> InstallPaths,
    IReadOnlyList<string> ConfigFiles,
    IReadOnlyList<string> GraphicsRegistryEntries,
    IReadOnlyList<string> GraphicsConfigKeys);

internal sealed class GameLoopConfigDiscovery
{
    private static readonly string[] ConfigFileNames =
    {
        "Config.json", "config.ini", "UserCustom.ini"
    };

    private static readonly string[] InterestingTerms =
    {
        "fps", "frame", "graphic", "render", "resolution",
        "quality", "texture", "dpi", "scale"
    };

    private static readonly string[] LauncherFileNames =
    {
        "GameLoop.exe",
        "AppMarket.exe",
        "AndroidEmulatorEn.exe",
        "AndroidEmulatorEx.exe",
        "AndroidEmulator.exe"
    };

    private const int MaximumRegistryKeys = 1200;
    private const int MaximumRegistryDepth = 5;

    public GameLoopConfigScanResult Scan()
    {
        var installPaths = GetInstallPaths();
        var configFiles = FindConfigFiles(installPaths);
        var registryEntries = FindGraphicsRegistryEntries();
        var configKeys = FindGraphicsConfigKeys(configFiles);

        return new GameLoopConfigScanResult(
            installPaths.OrderBy(path => path,
                StringComparer.OrdinalIgnoreCase).ToArray(),
            configFiles.OrderBy(path => path,
                StringComparer.OrdinalIgnoreCase).ToArray(),
            registryEntries.OrderBy(path => path,
                StringComparer.OrdinalIgnoreCase).ToArray(),
            configKeys.OrderBy(path => path,
                StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public IReadOnlyList<string> FindLauncherCandidates()
    {
        var directories = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        foreach (string installPath in GetInstallPaths())
        {
            AddSearchDirectory(directories, installPath);

            string? parent = Directory.GetParent(installPath)?.FullName;
            if (parent is null)
                continue;

            AddSearchDirectory(directories, parent);
            foreach (string subdirectory in new[] { "ui", "AppMarket" })
            {
                AddSearchDirectory(directories,
                    Path.Combine(installPath, subdirectory));
                AddSearchDirectory(directories,
                    Path.Combine(parent, subdirectory));
            }
        }

        return directories
            .SelectMany(directory => LauncherFileNames.Select(name =>
                Path.Combine(directory, name)))
            .Where(File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void AddSearchDirectory(
        ISet<string> directories, string path)
    {
        if (Directory.Exists(path))
            directories.Add(Path.GetFullPath(path));
    }

    private static HashSet<string> GetInstallPaths()
    {
        var paths = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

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
                    foreach (string keyPath in new[]
                             {
                                 @"SOFTWARE\Tencent\MobileGamePC\UI",
                                 @"SOFTWARE\WOW6432Node\Tencent\MobileGamePC\UI",
                                 @"Software\Tencent\MobileGamePC\UI"
                             })
                    {
                        using RegistryKey? key =
                            baseKey.OpenSubKey(keyPath);
                        string? installPath =
                            key?.GetValue("InstallPath")?.ToString();
                        AddExistingPath(paths, installPath);
                    }
                }
                catch (Exception ex) when (ex is IOException
                                           or UnauthorizedAccessException
                                           or System.Security.SecurityException)
                {
                    // Continue through the other registry views.
                }
            }
        }

        foreach (string baseDirectory in new[]
                 {
                     Environment.GetFolderPath(
                         Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(
                         Environment.SpecialFolder.ProgramFilesX86)
                 })
        {
            if (string.IsNullOrWhiteSpace(baseDirectory))
                continue;

            AddExistingPath(paths,
                Path.Combine(baseDirectory, "Tencent", "GameLoop"));
            AddExistingPath(paths,
                Path.Combine(baseDirectory, "TxGameAssistant"));
            AddExistingPath(paths,
                Path.Combine(baseDirectory, "Tencent", "TxGameAssistant"));
        }

        return paths;
    }

    private static void AddExistingPath(
        ISet<string> paths, string? path)
    {
        if (!string.IsNullOrWhiteSpace(path)
            && Directory.Exists(path))
            paths.Add(Path.GetFullPath(path));
    }

    private static HashSet<string> FindConfigFiles(
        IEnumerable<string> installPaths)
    {
        var files = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        foreach (string installPath in installPaths)
        {
            var searchDirectories = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase)
            {
                installPath
            };

            string? parent = Directory.GetParent(installPath)?.FullName;
            if (parent is not null)
                searchDirectories.Add(parent);

            foreach (string directory in searchDirectories.ToArray())
            {
                string applicationDirectory =
                    Path.Combine(directory, "Application");
                if (!Directory.Exists(applicationDirectory))
                    continue;

                searchDirectories.Add(applicationDirectory);
                try
                {
                    foreach (string versionDirectory in
                             Directory.EnumerateDirectories(
                                 applicationDirectory, "*",
                                 SearchOption.TopDirectoryOnly).Take(20))
                        searchDirectories.Add(versionDirectory);
                }
                catch (Exception ex) when (ex is IOException
                                           or UnauthorizedAccessException)
                {
                    // A missing or unreadable version folder is not fatal.
                }
            }

            foreach (string directory in searchDirectories)
            {
                foreach (string fileName in ConfigFileNames)
                {
                    string candidate = Path.Combine(directory, fileName);
                    if (File.Exists(candidate))
                        files.Add(candidate);
                }
            }
        }

        return files;
    }

    private static HashSet<string> FindGraphicsRegistryEntries()
    {
        var entries = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        foreach (RegistryHive hive in new[]
                 {
                     RegistryHive.CurrentUser,
                     RegistryHive.LocalMachine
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
                    foreach (string rootPath in new[]
                             {
                                 @"Software\Tencent\MobileGamePC",
                                 @"SOFTWARE\Tencent\MobileGamePC",
                                 @"SOFTWARE\WOW6432Node\Tencent\MobileGamePC"
                             })
                    {
                        using RegistryKey? root =
                            baseKey.OpenSubKey(rootPath);
                        if (root is not null)
                            CollectMatchingValueNames(
                                root, rootPath, 0, entries,
                                MaximumRegistryKeys);
                    }
                }
                catch (Exception ex) when (ex is IOException
                                           or UnauthorizedAccessException
                                           or System.Security.SecurityException)
                {
                    // Continue through the other registry views.
                }
            }
        }

        return entries;
    }

    private static int CollectMatchingValueNames(
        RegistryKey key,
        string keyPath,
        int depth,
        ISet<string> matches,
        int remainingKeys)
    {
        if (remainingKeys <= 0)
            return 0;

        try
        {
            foreach (string valueName in key.GetValueNames())
            {
                if (IsGraphicsSettingName(valueName))
                    matches.Add($"{keyPath} [{valueName}]");
            }

            if (depth >= MaximumRegistryDepth)
                return 1;

            int visited = 1;
            foreach (string childName in key.GetSubKeyNames())
            {
                if (visited >= remainingKeys)
                    break;

                using RegistryKey? child = key.OpenSubKey(childName);
                if (child is null)
                    continue;

                visited += CollectMatchingValueNames(
                    child, $@"{keyPath}\{childName}",
                    depth + 1, matches, remainingKeys - visited);
            }

            return visited;
        }
        catch (Exception ex) when (ex is IOException
                                   or UnauthorizedAccessException
                                   or System.Security.SecurityException)
        {
            return 1;
        }
    }

    private static HashSet<string> FindGraphicsConfigKeys(
        IEnumerable<string> configFiles)
    {
        var keys = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        foreach (string filePath in configFiles)
        {
            try
            {
                var fileInfo = new FileInfo(filePath);
                if (fileInfo.Length > 2 * 1024 * 1024)
                    continue;

                if (string.Equals(Path.GetExtension(filePath), ".json",
                        StringComparison.OrdinalIgnoreCase))
                {
                    using JsonDocument document =
                        JsonDocument.Parse(File.ReadAllText(filePath));
                    CollectJsonPropertyNames(
                        document.RootElement, filePath, keys, 0);
                }
                else
                {
                    foreach (string line in File.ReadLines(filePath).Take(5000))
                    {
                        string trimmed = line.Trim();
                        if (trimmed.Length == 0
                            || trimmed.StartsWith('#')
                            || trimmed.StartsWith(';'))
                            continue;

                        int separator = trimmed.IndexOf('=');
                        if (separator <= 0)
                            continue;

                        string name = trimmed[..separator].Trim();
                        if (IsGraphicsSettingName(name))
                            keys.Add($"{Path.GetFileName(filePath)} [{name}]");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or JsonException)
            {
                // Skip unreadable or malformed candidates, keep scanning.
            }
        }

        return keys;
    }

    private static void CollectJsonPropertyNames(
        JsonElement element,
        string filePath,
        ISet<string> matches,
        int depth)
    {
        if (depth > 12)
            return;

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (IsGraphicsSettingName(property.Name))
                    matches.Add($"{Path.GetFileName(filePath)} [{property.Name}]");

                CollectJsonPropertyNames(
                    property.Value, filePath, matches, depth + 1);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in element.EnumerateArray().Take(1000))
                CollectJsonPropertyNames(
                    child, filePath, matches, depth + 1);
        }
    }

    private static bool IsGraphicsSettingName(string name) =>
        InterestingTerms.Any(term =>
            name.Contains(term, StringComparison.OrdinalIgnoreCase));
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace PUBG_Performance_Toolkit.Updater;

internal static class Program
{
    private const string AppName = "GameOfDOSTLAR.exe";
    private const string UpdaterName =
        "GameOfDOSTLAR.Updater.exe";
    private const string UpdatePlanName = "update-plan.json";

    [STAThread]
    private static int Main(string[] args) =>
        RunAsync(args).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (args.Length is not (5 or 6) || args[0] != "--apply"
                || !int.TryParse(args[1], out int processId))
                throw new ArgumentException(
                    "Güncelleme başlatma parametreleri geçersiz.");

            string appPath = Path.GetFullPath(args[2]);
            string packagePath = Path.GetFullPath(args[3]);
            string expectedHash = args[4];
            string baseVersion = args.Length == 6 ? args[5] : "";
            if (!string.Equals(Path.GetFileName(appPath), AppName,
                    StringComparison.OrdinalIgnoreCase)
                || expectedHash.Length != 64)
                throw new InvalidDataException(
                    "Uygulama yolu veya paket özeti geçersiz.");

            await VerifyPackageAsync(packagePath, expectedHash);
            await WaitForProcessExitAsync(processId);

            string appDirectory = Path.GetDirectoryName(appPath)
                ?? throw new InvalidDataException(
                    "Uygulama klasörü belirlenemedi.");
            string stagingDirectory = Path.Combine(
                appDirectory, ".update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingDirectory);

            try
            {
                using var archive = ZipFile.OpenRead(packagePath);
                if (archive.GetEntry(UpdatePlanName) is { } planEntry)
                {
                    ApplyUpdatePlan(
                        archive, planEntry, stagingDirectory,
                        appDirectory, baseVersion);
                }
                else
                {
                    ExtractRequiredFiles(archive, stagingDirectory);
                    string backupDirectory =
                        Path.Combine(stagingDirectory, ".backups");
                    ReplaceFile(
                        Path.Combine(stagingDirectory, AppName), appPath,
                        Path.Combine(backupDirectory, AppName));
                    ReplaceFile(
                        Path.Combine(stagingDirectory, UpdaterName),
                        Path.Combine(appDirectory, UpdaterName),
                        Path.Combine(backupDirectory, UpdaterName));
                }
            }
            finally
            {
                if (Directory.Exists(stagingDirectory))
                    Directory.Delete(stagingDirectory, recursive: true);
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = appPath,
                UseShellExecute = true
            });
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Güncelleme uygulanamadı: {ex.Message}",
                "GameOfDOSTLAR güncellemesi",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    private static async Task VerifyPackageAsync(
        string packagePath, string expectedHash)
    {
        await using var package = File.OpenRead(packagePath);
        byte[] actualHash = await SHA256.HashDataAsync(package);
        byte[] expected;
        try
        {
            expected = Convert.FromHexString(expectedHash);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException(
                "Paket SHA-256 biçimi geçersiz.", ex);
        }

        if (!CryptographicOperations.FixedTimeEquals(actualHash, expected))
            throw new InvalidDataException(
                "Paket SHA-256 doğrulamasından geçmedi.");
    }

    private static async Task WaitForProcessExitAsync(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            if (!process.WaitForExit(45_000))
                throw new TimeoutException(
                    "Uygulama kapanmadığı için güncelleme başlatılamadı.");
        }
        catch (ArgumentException)
        {
        }

        await Task.CompletedTask;
    }

    private static void ExtractRequiredFiles(
        ZipArchive archive, string stagingDirectory)
    {
        ExtractExactEntry(archive, AppName, stagingDirectory);
        ExtractExactEntry(archive, UpdaterName, stagingDirectory);
    }

    private static void ApplyUpdatePlan(
        ZipArchive archive,
        ZipArchiveEntry planEntry,
        string stagingDirectory,
        string appDirectory,
        string expectedBaseVersion)
    {
        if (planEntry.Length is 0 or > 1_000_000)
            throw new InvalidDataException(
                "Güncelleme planının boyutu geçersiz.");

        UpdatePlan plan;
        using (Stream planStream = planEntry.Open())
        {
            plan = JsonSerializer.Deserialize<UpdatePlan>(
                planStream, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                }) ?? throw new InvalidDataException(
                    "Güncelleme planı okunamadı.");
        }

        if (plan.Files is null || plan.RemovedFiles is null)
            throw new InvalidDataException(
                "Güncelleme planında dosya listeleri eksik.");
        if (expectedBaseVersion.Length > 0
            && !string.Equals(plan.BaseVersion, expectedBaseVersion,
                StringComparison.Ordinal))
            throw new InvalidDataException(
                "Fark paketi mevcut uygulama sürümüyle eşleşmiyor.");
        if (expectedBaseVersion.Length == 0
            && !string.IsNullOrEmpty(plan.BaseVersion))
            throw new InvalidDataException(
                "Tam paket için beklenmeyen temel sürüm belirtildi.");

        var filesByPath = new Dictionary<string, UpdateFile>(
            StringComparer.OrdinalIgnoreCase);
        long totalSize = 0;
        foreach (UpdateFile file in plan.Files)
        {
            string normalizedPath = NormalizeRelativePath(file.Path);
            if (!filesByPath.TryAdd(normalizedPath, file)
                || file.Size <= 0
                || file.Size > 250L * 1024 * 1024
                || !IsSha256(file.Sha256))
                throw new InvalidDataException(
                    $"Güncelleme dosyası için plan geçersiz: {file.Path}");
            totalSize = checked(totalSize + file.Size);
            if (totalSize > 500L * 1024 * 1024)
                throw new InvalidDataException(
                    "Güncelleme dosyalarının toplam boyutu çok büyük.");
        }

        var removedPaths = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (string removedFile in plan.RemovedFiles)
        {
            string normalizedPath = NormalizeRelativePath(removedFile);
            if (!removedPaths.Add(normalizedPath)
                || filesByPath.ContainsKey(normalizedPath))
                throw new InvalidDataException(
                    $"Silinecek dosya için plan geçersiz: {removedFile}");
        }

        var allowedEntries = new HashSet<string>(
            filesByPath.Keys, StringComparer.OrdinalIgnoreCase)
        {
            UpdatePlanName
        };
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                continue;
            string path = NormalizeRelativePath(entry.FullName);
            if (!allowedEntries.Remove(path))
                throw new InvalidDataException(
                    $"Paket içinde plana dahil olmayan dosya var: {entry.FullName}");
        }
        if (allowedEntries.Count != 0)
            throw new InvalidDataException(
                "Paket içinde planlanan tüm dosyalar bulunamadı.");

        foreach ((string relativePath, UpdateFile file) in filesByPath)
        {
            ZipArchiveEntry entry = archive.GetEntry(relativePath)
                ?? throw new InvalidDataException(
                    $"Paket içinde dosya yok: {relativePath}");
            if (entry.Length != file.Size)
                throw new InvalidDataException(
                    $"Paket içindeki dosyanın boyutu eşleşmiyor: {relativePath}");

            string stagedPath = ResolveSafePath(
                stagingDirectory, relativePath);
            Directory.CreateDirectory(
                Path.GetDirectoryName(stagedPath)!);
            using (Stream source = entry.Open())
            using (var destination = new FileStream(
                       stagedPath, FileMode.CreateNew, FileAccess.Write,
                       FileShare.None))
            {
                source.CopyTo(destination);
            }

            using var stagedFile = File.OpenRead(stagedPath);
            string actualHash = Convert.ToHexString(
                SHA256.HashData(stagedFile));
            if (!string.Equals(actualHash, file.Sha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"Paket içindeki dosyanın özeti eşleşmiyor: {relativePath}");
        }

        string backupDirectory = Path.Combine(stagingDirectory, ".backups");
        foreach (string relativePath in filesByPath.Keys
                     .OrderBy(path => string.Equals(path, AppName,
                         StringComparison.OrdinalIgnoreCase) ? 1 : 0))
        {
            string targetPath = ResolveSafePath(appDirectory, relativePath);
            string stagedPath = ResolveSafePath(stagingDirectory, relativePath);
            string backupPath = ResolveSafePath(
                backupDirectory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            ReplaceFile(stagedPath, targetPath, backupPath);
        }

        foreach (string relativePath in removedPaths)
        {
            string targetPath = ResolveSafePath(appDirectory, relativePath);
            if (File.Exists(targetPath))
                File.Delete(targetPath);
        }
    }

    private static void ExtractExactEntry(
        ZipArchive archive, string fileName, string destinationDirectory)
    {
        ZipArchiveEntry entry = archive.GetEntry(fileName)
            ?? throw new InvalidDataException(
                $"Paket içinde dosya yok: {fileName}");
        if (entry.Length == 0 || entry.Length > 250 * 1024 * 1024)
            throw new InvalidDataException(
                $"Paket dosya boyutu geçersiz: {fileName}");

        string destination = ResolveSafePath(destinationDirectory, fileName);
        using Stream source = entry.Open();
        using var output = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write,
            FileShare.None);
        source.CopyTo(output);
    }

    private static void ReplaceFile(
        string stagedPath, string targetPath, string backupPath)
    {
        if (!File.Exists(stagedPath))
            throw new FileNotFoundException(
                "Güncellenmiş dosya bulunamadı.", stagedPath);

        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        string temporaryTarget = targetPath + ".new";
        File.Copy(stagedPath, temporaryTarget, overwrite: true);

        if (File.Exists(targetPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
            File.Replace(temporaryTarget, targetPath, backupPath,
                ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(temporaryTarget, targetPath);
        }
    }

    private static string NormalizeRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
            throw new InvalidDataException(
                "Güncelleme planında geçersiz dosya yolu var.");

        string normalized = path.Replace('\\', '/');
        if (normalized.Split('/').Any(segment =>
                segment.Length == 0 || segment is "." or "..")
            || normalized.Contains(':'))
            throw new InvalidDataException(
                $"Güncelleme planında güvenli olmayan dosya yolu var: {path}");
        return normalized;
    }

    private static string ResolveSafePath(string root, string relativePath)
    {
        string normalized = NormalizeRelativePath(relativePath)
            .Replace('/', Path.DirectorySeparatorChar);
        string rootPath = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        string fullPath = Path.GetFullPath(Path.Combine(rootPath, normalized));
        if (!fullPath.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "Güncelleme dosyası uygulama klasörünün dışına çıkıyor.");
        return fullPath;
    }

    private static bool IsSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length != 64)
            return false;
        foreach (char character in value)
        {
            if (!Uri.IsHexDigit(character))
                return false;
        }

        return true;
    }

    private sealed class UpdatePlan
    {
        public string? BaseVersion { get; set; }
        public List<UpdateFile>? Files { get; set; }
        public List<string>? RemovedFiles { get; set; }
    }

    private sealed class UpdateFile
    {
        public string Path { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public long Size { get; set; }
    }
}

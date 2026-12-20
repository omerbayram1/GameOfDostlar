using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;

namespace PUBG_Performance_Toolkit.Updater;

internal static class Program
{
    private const string AppName = "GameOfDOSTLAR.exe";
    private const string UpdaterName =
        "GameOfDOSTLAR.Updater.exe";

    [STAThread]
    private static int Main(string[] args) =>
        RunAsync(args).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (args.Length != 5 || args[0] != "--apply"
                || !int.TryParse(args[1], out int processId))
                throw new ArgumentException(
                    "Güncelleme başlatma parametreleri geçersiz.");

            string appPath = Path.GetFullPath(args[2]);
            string packagePath = Path.GetFullPath(args[3]);
            string expectedHash = args[4];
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
                ExtractRequiredFiles(packagePath, stagingDirectory);
                ReplaceFile(
                    Path.Combine(stagingDirectory, AppName), appPath);
                ReplaceFile(
                    Path.Combine(stagingDirectory, UpdaterName),
                    Path.Combine(appDirectory, UpdaterName));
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
        string packagePath, string stagingDirectory)
    {
        using var archive = ZipFile.OpenRead(packagePath);
        ExtractExactEntry(archive, AppName, stagingDirectory);
        ExtractExactEntry(archive, UpdaterName, stagingDirectory);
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

        string destination = Path.Combine(destinationDirectory, fileName);
        using Stream source = entry.Open();
        using var output = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write,
            FileShare.None);
        source.CopyTo(output);
    }

    private static void ReplaceFile(string stagedPath, string targetPath)
    {
        string? directory = Path.GetDirectoryName(targetPath);
        if (directory is null || !File.Exists(stagedPath))
            throw new FileNotFoundException(
                "Güncellenmiş dosya bulunamadı.", stagedPath);

        string temporaryTarget = targetPath + ".new";
        File.Copy(stagedPath, temporaryTarget, overwrite: true);

        if (File.Exists(targetPath))
        {
            string backupPath = targetPath + ".backup."
                + Guid.NewGuid().ToString("N");
            File.Replace(temporaryTarget, targetPath, backupPath,
                ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(temporaryTarget, targetPath);
        }
    }
}

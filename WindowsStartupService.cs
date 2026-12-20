using System;
using System.IO;
using Microsoft.Win32;

namespace PUBG_Performance_Toolkit;

internal static class WindowsStartupService
{
    private const string RunKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "GameOfDOSTLAR";
    private const string AppName = "GameOfDOSTLAR.exe";

    public static void Enable()
    {
        string? executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath)
            || !string.Equals(Path.GetFileName(executablePath), AppName,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Uygulamanın Windows başlangıç yolu doğrulanamadı.");

        using RegistryKey runKey =
            Registry.CurrentUser.CreateSubKey(RunKeyPath)
            ?? throw new InvalidOperationException(
                "Windows başlangıç kayıt anahtarı oluşturulamadı.");
        runKey.SetValue(
            StartupValueName, $"\"{executablePath}\"",
            RegistryValueKind.String);
    }
}

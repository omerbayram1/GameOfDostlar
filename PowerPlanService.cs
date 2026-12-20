using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace PUBG_Performance_Toolkit;

internal sealed class PowerPlanService
{
    private static readonly Guid HighPerformance =
        Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Regex GuidPattern = new(
        @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
        RegexOptions.CultureInvariant);
    private readonly string _backupPath;
    private readonly Func<string[], string> _run;

    public PowerPlanService()
        : this(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PUBGPerformanceToolkit", "power-plan-backup.txt"),
            RunPowerCfg)
    {
    }

    internal PowerPlanService(string backupPath, Func<string[], string> run)
    {
        _backupPath = backupPath;
        _run = run;
    }

    public void EnableHighPerformance()
    {
        if (File.Exists(_backupPath))
            throw new InvalidOperationException(
                "Önce daha önce kaydedilen güç planını geri yükleyin.");

        Guid previous = GetActive();
        if (previous == HighPerformance)
            throw new InvalidOperationException(
                "Yüksek performans güç planı zaten etkin.");

        bool available = false;
        foreach (Match match in GuidPattern.Matches(_run(["/list"])))
        {
            if (Guid.Parse(match.Value) == HighPerformance)
                available = true;
        }
        if (!available)
            throw new InvalidOperationException(
                "Windows'ta Yüksek performans güç planı bulunamadı; güç planı değiştirilmedi.");

        string? directory = Path.GetDirectoryName(_backupPath);
        if (directory is null)
            throw new InvalidOperationException("Güç planı yedek konumu belirlenemedi.");
        Directory.CreateDirectory(directory);
        string temporaryPath = _backupPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporaryPath, previous.ToString("D"));
        File.Move(temporaryPath, _backupPath);

        try
        {
            SetActive(HighPerformance);
        }
        catch (Exception applyError)
        {
            try
            {
                SetActive(previous);
                File.Delete(_backupPath);
            }
            catch (Exception rollbackError)
            {
                throw new AggregateException(
                    "Güç planı uygulanamadı ve önceki plan geri yüklenemedi. Yedek korundu.",
                    applyError, rollbackError);
            }
            throw new InvalidOperationException(
                "Güç planı uygulanamadı; önceki plan geri yüklendi.", applyError);
        }
    }

    public void Restore()
    {
        if (!File.Exists(_backupPath))
            throw new InvalidOperationException("Kaydedilmiş güç planı bulunamadı.");
        if (!Guid.TryParseExact(File.ReadAllText(_backupPath).Trim(), "D", out Guid previous))
            throw new InvalidDataException("Güç planı yedeği geçersiz; ayar değiştirilmedi.");

        SetActive(previous);
        File.Delete(_backupPath);
    }

    private Guid GetActive()
    {
        Match match = GuidPattern.Match(_run(["/getactivescheme"]));
        if (!match.Success)
            throw new InvalidOperationException("Etkin Windows güç planı okunamadı.");
        return Guid.Parse(match.Value);
    }

    private void SetActive(Guid scheme)
    {
        _run(["/setactive", scheme.ToString("D")]);
        if (GetActive() != scheme)
            throw new InvalidOperationException(
                "Windows etkin güç planını doğrulayamadı.");
    }

    private static string RunPowerCfg(string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "powercfg.exe"),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Windows powercfg başlatılamadı.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(10000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new TimeoutException("Windows güç planı işlemi zaman aşımına uğradı.");
        }

        Task.WaitAll(output, error);
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"Windows güç planı işlemi başarısız oldu ({process.ExitCode}): {error.Result.Trim()} {output.Result.Trim()}");
        return output.Result;
    }
}

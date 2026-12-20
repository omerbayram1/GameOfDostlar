using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PUBG_Performance_Toolkit;

internal sealed record ReleaseUpdate(
    Version Version,
    string PackageUrl,
    string Sha256,
    string? BaseVersion,
    bool IsDelta);

internal sealed class UpdateService
{
    private const string ReleasesApiUrl =
        "https://api.github.com/repos/omerbayram1/GAME-OF-DOSTLAR/releases/latest";
    private const string PackageName =
        "GameOfDOSTLAR-win-x64.zip";
    private const string DeltaPackageName =
        "GameOfDOSTLAR-delta-win-x64.zip";
    private const string ManifestName = "update-manifest.json";
    private const string UpdaterName =
        "GameOfDOSTLAR.Updater.exe";
    private const string AppName = "GameOfDOSTLAR.exe";
    private const long MaximumPackageSizeBytes = 500L * 1024 * 1024;

    private static readonly HttpClient HttpClient = CreateHttpClient();

    public async Task<ReleaseUpdate?> CheckForUpdateAsync(
        CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage releaseResponse =
            await HttpClient.GetAsync(ReleasesApiUrl,
                HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        releaseResponse.EnsureSuccessStatusCode();

        using JsonDocument releaseDocument = JsonDocument.Parse(
            await releaseResponse.Content.ReadAsStreamAsync(cancellationToken));
        JsonElement release = releaseDocument.RootElement;
        string tag = release.GetProperty("tag_name").GetString()
            ?? throw new InvalidDataException(
                "GitHub sürüm etiketi boş döndü.");
        if (!Version.TryParse(tag.TrimStart('v', 'V'),
                out Version? releaseVersion))
            throw new InvalidDataException(
                $"Geçersiz sürüm etiketi: {tag}");

        Version currentVersion =
            typeof(UpdateService).Assembly.GetName().Version
            ?? new Version(1, 0, 0);
        if (Normalize(releaseVersion).CompareTo(Normalize(currentVersion)) <= 0)
            return null;

        string manifestUrl = FindAssetUrl(release, ManifestName);
        string manifestJson = await HttpClient.GetStringAsync(
            manifestUrl, cancellationToken);
        UpdateManifest manifest =
            JsonSerializer.Deserialize<UpdateManifest>(manifestJson,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                })
            ?? throw new InvalidDataException(
                "Güncelleme manifesti okunamadı.");

        if (!Version.TryParse(manifest.Version, out Version? manifestVersion)
            || Normalize(manifestVersion).CompareTo(Normalize(releaseVersion)) != 0)
            throw new InvalidDataException(
                "Manifest sürümü GitHub sürümüyle eşleşmiyor.");

        if (!string.Equals(manifest.Package, PackageName,
                StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(manifest.Sha256)
            || manifest.Sha256.Length != 64
            || !IsHex(manifest.Sha256))
            throw new InvalidDataException(
                "Güncelleme manifestinin paket adı veya SHA-256 değeri geçersiz.");

        string packageUrl = FindAssetUrl(release, PackageName);
        string packageSha256 = manifest.Sha256.ToLowerInvariant();
        bool isDelta = false;
        string? baseVersion = null;
        if (!string.IsNullOrWhiteSpace(manifest.BaseVersion)
            && Normalize(currentVersion).ToString(3)
                == Normalize(Version.Parse(manifest.BaseVersion)).ToString(3))
        {
            if (!string.Equals(manifest.DeltaPackage, DeltaPackageName,
                    StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(manifest.DeltaSha256)
                || manifest.DeltaSha256.Length != 64
                || !IsHex(manifest.DeltaSha256))
                throw new InvalidDataException(
                    "Güncelleme manifestindeki fark paketi geçersiz.");

            packageUrl = FindAssetUrl(release, DeltaPackageName);
            packageSha256 = manifest.DeltaSha256.ToLowerInvariant();
            baseVersion = manifest.BaseVersion;
            isDelta = true;
        }

        return new ReleaseUpdate(
            releaseVersion,
            packageUrl,
            packageSha256,
            baseVersion,
            isDelta);
    }

    public async Task<(string PackagePath, string UpdaterPath)>
        DownloadAndVerifyAsync(
            ReleaseUpdate update,
            CancellationToken cancellationToken = default)
    {
        string workingDirectory = Path.Combine(
            Path.GetTempPath(), "PUBGPerformanceToolkit",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workingDirectory);

        string packagePath = Path.Combine(workingDirectory, PackageName);
        using (HttpResponseMessage response =
               await HttpClient.GetAsync(update.PackageUrl,
                   HttpCompletionOption.ResponseHeadersRead,
                   cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength
                is > MaximumPackageSizeBytes)
                throw new InvalidDataException(
                    "Güncelleme paketi izin verilen boyutu aşıyor.");

            await using var destination = new FileStream(
                packagePath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, useAsync: true);
            await response.Content.CopyToAsync(destination,
                cancellationToken);
        }

        await using var packageStream = File.OpenRead(packagePath);
        byte[] actualHash =
            await SHA256.HashDataAsync(packageStream, cancellationToken);
        byte[] expectedHash = Convert.FromHexString(update.Sha256);
        if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
            throw new InvalidDataException(
                "İndirilen güncelleme paketi SHA-256 doğrulamasından geçmedi.");

        string updaterPath = Path.Combine(workingDirectory, UpdaterName);
        using var archive = ZipFile.OpenRead(packagePath);
        ZipArchiveEntry? updaterEntry = archive.GetEntry(UpdaterName);
        if (updaterEntry is not null)
        {
            await using Stream source = updaterEntry.Open();
            await using var updaterFile = new FileStream(
                updaterPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, useAsync: true);
            await source.CopyToAsync(updaterFile, cancellationToken);
        }
        else if (update.IsDelta)
        {
            string installedUpdater = Path.Combine(
                AppContext.BaseDirectory, UpdaterName);
            if (!File.Exists(installedUpdater))
                throw new InvalidDataException(
                    "Kurulu güncelleyici bulunamadı ve fark paketinde güncelleyici yok.");
            File.Copy(installedUpdater, updaterPath);
        }
        else
        {
            throw new InvalidDataException(
                "Güncelleme paketinde yardımcı güncelleyici bulunamadı.");
        }

        return (packagePath, updaterPath);
    }

    public static void StartUpdater(
        string updaterPath,
        string packagePath,
        string sha256,
        string? baseVersion)
    {
        string? executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath)
            || !string.Equals(Path.GetFileName(executablePath), AppName,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Çalışan uygulamanın yolu doğrulanamadı.");

        var startInfo = new ProcessStartInfo
        {
            FileName = updaterPath,
            UseShellExecute = true
        };
        startInfo.ArgumentList.Add("--apply");
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
        startInfo.ArgumentList.Add(executablePath);
        startInfo.ArgumentList.Add(packagePath);
        startInfo.ArgumentList.Add(sha256);
        startInfo.ArgumentList.Add(baseVersion ?? "");
        if (Process.Start(startInfo) is null)
            throw new InvalidOperationException(
                "Güncelleme yardımcı uygulaması başlatılamadı.");
    }

    private static string FindAssetUrl(JsonElement release, string assetName)
    {
        foreach (JsonElement asset in release.GetProperty("assets").EnumerateArray())
        {
            if (string.Equals(asset.GetProperty("name").GetString(),
                    assetName, StringComparison.Ordinal))
            {
                string url =
                    asset.GetProperty("browser_download_url").GetString()
                    ?? throw new InvalidDataException(
                        $"GitHub paketi için indirme adresi yok: {assetName}");
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                    || uri.Scheme != Uri.UriSchemeHttps
                    || uri.Host != "github.com")
                    throw new InvalidDataException(
                        "Güncelleme adresi güvenli bir GitHub HTTPS bağlantısı değil.");
                return url;
            }
        }

        throw new InvalidDataException(
            $"GitHub sürümünde gerekli dosya bulunamadı: {assetName}");
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("GameOfDOSTLAR", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build));

    private static bool IsHex(string value)
    {
        foreach (char character in value)
        {
            if (!Uri.IsHexDigit(character))
                return false;
        }

        return true;
    }

    private sealed class UpdateManifest
    {
        public string Version { get; set; } = "";
        public string Package { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public string? BaseVersion { get; set; }
        public string? DeltaPackage { get; set; }
        public string? DeltaSha256 { get; set; }
    }
}

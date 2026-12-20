using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.Threading;

namespace PUBG_Performance_Toolkit;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _updateTimer;
    private readonly DispatcherTimer _gameDetectionTimer;
    private readonly DispatcherTimer _priorityTimer;
    private readonly UserSettings _settings = new();
    private readonly UpdateService _updateService = new();
    private readonly GameLoopGameDetector _gameLoopGameDetector = new();
    private readonly GameLoopPriorityService _gameLoopPriorityService = new();
    private readonly GameLoopConfigDiscovery _configDiscovery = new();
    private readonly long _totalRamMb;
    private readonly string _gpuName;
    private ReleaseUpdate? _availableUpdate;
    private bool _gameDetectionInProgress;
    private bool _priorityApplicationInProgress;
    private bool _configDiscoveryInProgress;
    private PerformanceCounter? _cpuCounter;
    private PerformanceCounter? _availableRamCounter;
    private readonly CancellationTokenSource _windowClosed = new();

    public MainWindow()
    {
        InitializeComponent();
        string version = typeof(MainWindow).Assembly.GetName().Version?
            .ToString(3) ?? "bilinmiyor";
        VersionText.Text = $"Sürüm {version}";
        Title = $"GameOfDOSTLAR v{version}";

        try
        {
            var loadedSettings = UserSettings.Load();
            _settings.GameLoopExecutablePath =
                loadedSettings.GameLoopExecutablePath;
            _settings.SelectedProfile = loadedSettings.SelectedProfile;
            _settings.SelectedResolution = loadedSettings.SelectedResolution;
            _settings.SelectedDpi = loadedSettings.SelectedDpi;
            _settings.SelectedGraphicsQuality =
                loadedSettings.SelectedGraphicsQuality;
            _settings.SelectedFps = loadedSettings.SelectedFps;

            if (_settings.SelectedProfile is not null)
            {
                foreach (System.Windows.Controls.ComboBoxItem item
                         in ProfileComboBox.Items)
                {
                    if (item.Content?.ToString() == _settings.SelectedProfile)
                    {
                        ProfileComboBox.SelectedItem = item;
                        break;
                    }
                }
            }

            SelectComboItemByTag(ResolutionComboBox,
                _settings.SelectedResolution);
            SelectComboItemByTag(DpiComboBox,
                _settings.SelectedDpi.ToString());
            SelectComboItemByTag(GraphicsComboBox,
                _settings.SelectedGraphicsQuality.ToString());
            SelectComboItemByTag(FpsComboBox,
                _settings.SelectedFps.ToString());
        }
        catch (Exception ex)
        {
            FooterText.Text = $"Ayarlar yüklenemedi: {ex.Message}";
        }

        _totalRamMb = GetTotalPhysicalMemoryMb();
        _gpuName = GetGpuName();
        InitializeCounters();

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += (_, _) => RefreshSystem();
        _timer.Start();

        _updateTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromHours(4)
        };
        _updateTimer.Tick += async (_, _) => await CheckForUpdatesAsync();
        _updateTimer.Start();

        _gameDetectionTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(15)
        };
        _gameDetectionTimer.Tick += async (_, _) =>
            await RefreshGameDetectionAsync();
        _gameDetectionTimer.Start();

        _priorityTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _priorityTimer.Tick += async (_, _) =>
            await RefreshGameLoopPriorityAsync();
        _priorityTimer.Start();

        RefreshSystem();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            WindowsStartupService.Enable();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"Windows başlangıç ayarı etkinleştirilemedi: {ex.Message}",
                "Başlangıç ayarı", MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        RefreshBackupList();
        await RefreshGameLoopPriorityAsync();
        await RefreshGameDetectionAsync();
        await FindGameLoopSettingsAsync();
        await CheckForUpdatesAsync();
    }

    private async Task RefreshGameLoopPriorityAsync()
    {
        if (_priorityApplicationInProgress || !IsLoaded)
            return;

        _priorityApplicationInProgress = true;
        try
        {
            PriorityApplyResult result = await Task.Run(
                _gameLoopPriorityService.ApplyHighPriority);
            if (result.HighPriorityCount > 0)
            {
                PriorityStatusText.Text =
                    $"GameLoop/PUBG süreçleri: Yüksek öncelik ({result.HighPriorityCount})";
                if (result.Failures.Count > 0)
                    PriorityStatusText.Text +=
                        $" • Bazı süreçlerde uygulanamadı: {result.Failures[0]}";
            }
            else if (result.Failures.Count > 0)
            {
                PriorityStatusText.Text =
                    $"Yüksek öncelik uygulanamadı: {result.Failures[0]}";
            }
            else
            {
                PriorityStatusText.Text =
                    "GameLoop/PUBG süreçleri bekleniyor; bulunduğunda yüksek öncelik verilecek.";
            }
        }
        catch (Exception ex)
        {
            PriorityStatusText.Text =
                $"Süreç önceliği ayarlanamadı: {ex.Message}";
        }
        finally
        {
            _priorityApplicationInProgress = false;
        }
    }

    private async void FindGameLoopSettings_Click(
        object sender, RoutedEventArgs e)
    {
        await FindGameLoopSettingsAsync();
    }

    private async Task FindGameLoopSettingsAsync()
    {
        if (_configDiscoveryInProgress || !IsLoaded)
            return;

        _configDiscoveryInProgress = true;
        FindGameLoopSettingsButton.IsEnabled = false;
        ConfigDiscoveryText.Text = "GameLoop ayar konumları taranıyor...";
        try
        {
            GameLoopConfigScanResult result =
                await Task.Run(_configDiscovery.Scan);
            var lines = new List<string>();
            lines.Add(result.InstallPaths.Count == 0
                ? "GameLoop kurulum yolu bulunamadı."
                : $"GameLoop kurulum yolu: {result.InstallPaths.Count}");

            foreach (string path in result.InstallPaths.Take(3))
                lines.Add(path);

            lines.Add(result.ConfigFiles.Count == 0
                ? "Config dosyası bulunamadı."
                : $"Aday config dosyası: {result.ConfigFiles.Count}");
            foreach (string path in result.ConfigFiles.Take(4))
                lines.Add(path);

            int settingCount = result.GraphicsRegistryEntries.Count
                + result.GraphicsConfigKeys.Count;
            lines.Add(settingCount == 0
                ? "Grafik/FPS adı taşıyan ayar anahtarı bulunamadı; dosyalara dokunulmadı."
                : $"Grafik/FPS ile ilişkili adlar bulundu: {settingCount}");
            foreach (string entry in result.GraphicsRegistryEntries.Take(4))
                lines.Add($"Kayıt: {entry}");
            foreach (string entry in result.GraphicsConfigKeys.Take(4))
                lines.Add($"Dosya: {entry}");

            ConfigDiscoveryText.Text = string.Join(
                Environment.NewLine, lines);
            FooterText.Text =
                "GameLoop ayar konumları taraması tamamlandı";
        }
        catch (Exception ex)
        {
            ConfigDiscoveryText.Text =
                $"GameLoop ayarları taranamadı: {ex.Message}";
            FooterText.Text = "Ayar konumu taraması başarısız";
        }
        finally
        {
            _configDiscoveryInProgress = false;
            FindGameLoopSettingsButton.IsEnabled = true;
        }
    }

    private async Task RefreshGameDetectionAsync()
    {
        if (_gameDetectionInProgress || !IsLoaded)
            return;

        _gameDetectionInProgress = true;
        PubgStatusText.Text = "Android taranıyor...";
        PubgDetailText.Text =
            "PUBG, sanal Android ve GameLoop oyun önbelleğinde otomatik aranıyor.";
        try
        {
            GameLoopDetectionResult result =
                await _gameLoopGameDetector.DetectAsync();
            if (result.Game is not null)
            {
                PubgStatusText.Text =
                    $"{(result.GameLoopRunning ? "Bulundu" : "Çevrimdışı iz bulundu")} • {result.Game.Region}";
                PubgDetailText.Text =
                    $"{result.Game.PackageName} • {result.Game.DetectionSource}";
                return;
            }

            if (!result.GameLoopRunning)
            {
                PubgStatusText.Text = "Bulunamadı";
                PubgDetailText.Text =
                    "GameLoop kapalı ve PUBG Mobile için yerel kurulum kaydı bulunamadı.";
                return;
            }

            if (result.Game is null)
            {
                PubgStatusText.Text = "Henüz bulunamadı";
                PubgDetailText.Text = result.EmulatorDevice is null
                    ? result.Diagnostic
                    : $"Emülatör {result.EmulatorDevice} bağlı. {result.Diagnostic}";
                return;
            }
        }
        catch (Exception ex)
        {
            PubgStatusText.Text = "Algılama başarısız";
            PubgDetailText.Text = ex.Message;
        }
        finally
        {
            _gameDetectionInProgress = false;
        }
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            await CheckForUpdatesAsync();
            return;
        }

        MessageBoxResult answer = MessageBox.Show(this,
            $"Sürüm {_availableUpdate.Version.ToString(3)} indirilecek ve uygulama yeniden başlatılacak. Devam edilsin mi?",
            "Güncelleme bulundu", MessageBoxButton.YesNo,
            MessageBoxImage.Information);
        if (answer != MessageBoxResult.Yes)
            return;

        UpdateButton.IsEnabled = false;
        try
        {
            FooterText.Text = "Güncelleme indiriliyor ve doğrulanıyor...";
            var package = await _updateService.DownloadAndVerifyAsync(
                _availableUpdate);
            UpdateService.StartUpdater(
                package.UpdaterPath,
                package.PackagePath,
                _availableUpdate.Sha256,
                _availableUpdate.BaseVersion);
            Close();
        }
        catch (Exception ex)
        {
            FooterText.Text = $"Güncelleme başarısız: {ex.Message}";
            MessageBox.Show(this,
                $"Güncelleme kurulamadı: {ex.Message}",
                "Güncelleme hatası", MessageBoxButton.OK,
                MessageBoxImage.Error);
            UpdateButton.IsEnabled = true;
        }
    }

    private async Task CheckForUpdatesAsync()
    {
        if (!IsLoaded)
            return;

        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "Denetleniyor...";
        try
        {
            _availableUpdate =
                await _updateService.CheckForUpdateAsync();
            if (_availableUpdate is null)
            {
                UpdateButton.Content = "Uygulama güncel";
                FooterText.Text =
                    $"Güncelleme denetlendi • {DateTime.Now:HH:mm:ss}";
            }
            else
            {
                UpdateButton.Content =
                    $"v{_availableUpdate.Version.ToString(3)} indir";
                FooterText.Text =
                    $"Yeni sürüm hazır: {_availableUpdate.Version.ToString(3)}";
            }
        }
        catch (Exception ex)
        {
            _availableUpdate = null;
            UpdateButton.Content = "Güncellemeleri denetle";
            FooterText.Text =
                $"Güncelleme kontrol edilemedi: {ex.Message}";
        }
        finally
        {
            UpdateButton.IsEnabled = true;
        }
    }

    private void InitializeCounters()
    {
        try
        {
            _cpuCounter = new PerformanceCounter(
                "Processor", "% Processor Time", "_Total");
            _availableRamCounter = new PerformanceCounter(
                "Memory", "Available MBytes");

            _ = _cpuCounter.NextValue();
            _ = _availableRamCounter.NextValue();
        }
        catch (Exception ex)
        {
            _cpuCounter?.Dispose();
            _availableRamCounter?.Dispose();
            _cpuCounter = null;
            _availableRamCounter = null;

            CpuText.Text = "CPU: kullanılamıyor";
            RamText.Text = "RAM: kullanılamıyor";
            FooterText.Text =
                $"Performans sayaçları kullanılamıyor: {ex.Message}";
        }
    }

    private bool TryReadCounters(out float cpu, out float availableRamMb)
    {
        cpu = 0;
        availableRamMb = 0;

        if (_cpuCounter is null || _availableRamCounter is null)
        {
            FooterText.Text =
                "Performans sayaçları kullanılamıyor";
            return false;
        }

        try
        {
            cpu = _cpuCounter.NextValue();
            availableRamMb = _availableRamCounter.NextValue();
            return true;
        }
        catch (Exception ex)
        {
            CpuText.Text = "CPU: okunamadı";
            RamText.Text = "RAM: okunamadı";
            FooterText.Text =
                $"Sayaç okuma hatası: {ex.Message}";
            return false;
        }
    }

    private void RefreshSystem()
    {
        try
        {
            if (!TryReadCounters(out float cpu, out float availableRamMb))
                return;

            long totalRamMb = _totalRamMb;
            float usedRamMb = Math.Max(0, totalRamMb - availableRamMb);
            float ramPercent = totalRamMb > 0 ? usedRamMb / totalRamMb * 100 : 0;

            CpuText.Text = $"CPU: {cpu:0}%";
            RamText.Text = $"RAM: {ramPercent:0}%";
            RamDetailText.Text =
                $"{availableRamMb:0} MB boş / {totalRamMb:0} MB toplam";

            var gameLoopProcessNames = new[]
            {
                "AndroidEmulatorEn", "AndroidEmulatorEx", "AndroidEmulator",
                "aow_exe", "AndroidProcess",
                "AppMarket", "GameLoop"
            };
            var processes = Process.GetProcesses();
            try
            {
                var game = processes.Where(p => gameLoopProcessNames.Contains(
                        p.ProcessName, StringComparer.OrdinalIgnoreCase))
                    .OrderByDescending(p =>
                {
                    try { return p.WorkingSet64; }
                    catch { return 0; }
                }).FirstOrDefault();

                if (game is not null)
                {
                    GameStatusText.Text = "GameLoop çalışıyor";
                    GameDetailText.Text =
                        $"{game.ProcessName} • Bellek: {game.WorkingSet64 / 1024.0 / 1024.0:0} MB";
                    FooterText.Text =
                        $"İzleme aktif • {DateTime.Now:HH:mm:ss}";
                }
                else
                {
                    GameStatusText.Text = "GameLoop bulunamadı";
                    GameDetailText.Text = "Emülatör işlemi bekleniyor";
                }
            }
            finally
            {
                foreach (Process process in processes)
                    process.Dispose();
            }

            GpuText.Text = $"GPU: {_gpuName}";
        }
        catch (Exception ex)
        {
            FooterText.Text = $"İzleme hatası: {ex.Message}";
        }
    }

    private static long GetTotalPhysicalMemoryMb()
    {
        try
        {
            using var searcher =
                new ManagementObjectSearcher(
                    "SELECT TotalPhysicalMemory FROM Win32_ComputerSystem");

            foreach (ManagementObject item in searcher.Get())
            {
                if (ulong.TryParse(item["TotalPhysicalMemory"]?.ToString(),
                        out ulong bytes))
                    return (long)(bytes / 1024 / 1024);
            }
        }
        catch
        {
        }

        return 0;
    }

    private static string GetGpuName()
    {
        try
        {
            using var searcher =
                new ManagementObjectSearcher(
                    "SELECT Name FROM Win32_VideoController");

            foreach (ManagementObject item in searcher.Get())
            {
                string? name = item["Name"]?.ToString();
                if (!string.IsNullOrWhiteSpace(name))
                    return name;
            }
        }
        catch
        {
        }

        return "Algılanamadı";
    }

    private async void EnablePowerPlan_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this,
                "Windows Yüksek performans planı seçilecek ve mevcut plan yedeklenecek. Bu, enerji tüketimini ve ısınmayı artırabilir; FPS artışı garanti değildir. Devam edilsin mi?",
                "Güç planı", MessageBoxButton.YesNo, MessageBoxImage.Warning)
            != MessageBoxResult.Yes)
            return;

        await ChangePowerPlanAsync(restore: false);
    }

    private async void RestorePowerPlan_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this,
                "Daha önce kaydedilen Windows güç planı geri yüklensin mi?",
                "Güç planını geri yükle", MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        await ChangePowerPlanAsync(restore: true);
    }

    private async Task ChangePowerPlanAsync(bool restore)
    {
        PowerPlanButton.IsEnabled = false;
        RestorePowerPlanButton.IsEnabled = false;
        try
        {
            await Task.Run(() =>
            {
                var service = new PowerPlanService();
                if (restore)
                    service.Restore();
                else
                    service.EnableHighPerformance();
            });
            FooterText.Text = restore
                ? "Önceki güç planı geri yüklendi."
                : "Yüksek performans güç planı etkinleştirildi.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Güç planı değiştirilemedi: {ex.Message}",
                "Güç planı hatası", MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            PowerPlanButton.IsEnabled = true;
            RestorePowerPlanButton.IsEnabled = true;
        }
    }

    private void AnalyzeButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadCounters(out float cpu, out float availableRamMb))
        {
            RecommendationsText.Text =
                "Performans sayaçları şu anda okunamadı. Uygulamayı tekrar açmayı deneyin.";
            return;
        }

        long totalRamMb = GetTotalPhysicalMemoryMb();
        float ramPercent = totalRamMb > 0
            ? (totalRamMb - availableRamMb) / totalRamMb * 100
            : 0;

        var items = new System.Collections.Generic.List<string>();

        if (cpu >= 90)
            items.Add("• CPU yükü çok yüksek; arka plandaki uygulamaları kapatın.");
        else if (cpu >= 70)
            items.Add("• CPU orta-yüksek seviyede; ağır uygulamalar FPS düşürebilir.");
        else
            items.Add("• CPU yükü şu an uygun görünüyor.");

        if (ramPercent >= 90)
            items.Add("• RAM doluluk oranı kritik; tarayıcı sekmelerini azaltın.");
        else if (ramPercent >= 75)
            items.Add("• RAM doluluk oranı yüksek; gereksiz uygulamaları kapatın.");
        else
            items.Add("• RAM kullanımı dengeli görünüyor.");

        items.Add("• PUBG’da Öncelik 'Yüksek' olarak ayarlamak yerine Windows Oyun Modu'nu açık tutun.");
        items.Add("• Sürücüleri resmi GPU uygulamasından güncelleyin.");
        items.Add("• Windows'ta eski arka plan uygulamalarını otomatik başlatmadan kapatın.");

        RecommendationsText.Text = string.Join(Environment.NewLine, items);
        FooterText.Text =
            $"Analiz tamamlandı • {DateTime.Now:HH:mm:ss}";
    }

    private void ShowProfile_Click(object sender, RoutedEventArgs e)
    {
        long totalRamMb = _totalRamMb;
        string gpu = _gpuName;
        string selectedProfile =
            (ProfileComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)
            ?.Content?.ToString() ?? "Donanıma göre otomatik";
        try
        {
            SaveSelectedSettings();
        }
        catch (Exception ex)
        {
            FooterText.Text = $"Profil tercihleri kaydedilemedi: {ex.Message}";
        }

        if (selectedProfile == "Donanıma göre otomatik")
        {
            bool integratedGpu = gpu.Contains("Intel UHD",
                    StringComparison.OrdinalIgnoreCase)
                || gpu.Contains("Intel HD", StringComparison.OrdinalIgnoreCase);
            selectedProfile = totalRamMb < 8192 || integratedGpu
                ? "Akıcı / FPS öncelikli"
                : "Dengeli";
        }

        int emulatorRamMb = totalRamMb < 8192 ? 2048
            : totalRamMb < 16384 ? 4096 : 6144;
        int logicalProcessors = Math.Max(1, Environment.ProcessorCount);
        int emulatorCores = Math.Clamp(logicalProcessors / 2, 2, 8);

        GameLoopSettingsText.Text =
            $"Seçilen profil: {selectedProfile} (GPU: {gpu})\n" +
            $"GameLoop motoru: Smart Mode; grafik sorunu varsa DirectX+ ve OpenGL+ seçeneklerini ayrı ayrı deneyin.\n" +
            $"Kaynak: {emulatorCores} CPU çekirdeği, {emulatorRamMb} MB bellekle başlayın (toplam {totalRamMb:0} MB RAM algılandı).\n" +
            $"Seçilen ekran: {SelectedResolutionText()}, {SelectedTag(DpiComboBox)} DPI.\n" +
            $"PUBG Mobile: {SelectedItemText(GraphicsComboBox)}, {SelectedItemText(FpsComboBox)} hedefi. Gerçek seçenekleri oyun menüsünde doğrulayın.";
    }

    private void LaunchGameLoop_Click(object sender, RoutedEventArgs e)
    {
        string? executablePath = ResolveGameLoopLauncherPath();
        if (executablePath is null)
            return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = true
            });
            FooterText.Text = "GameLoop başlatılıyor...";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"GameLoop başlatılamadı: {ex.Message}",
                "Başlatma hatası", MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void ApplyProfileAndLaunch_Click(
        object sender, RoutedEventArgs e)
    {
        string? executablePath = ResolveGameLoopLauncherPath();
        if (executablePath is null)
            return;

        string selectedFps = SelectedItemText(FpsComboBox);
        MessageBoxResult confirmation = MessageBox.Show(this,
            $"GameLoop kapalıyken seçilen çözünürlük, DPI, grafik ve {selectedFps} ayar hedefi uygulanıp PUBG Mobile açılacak.\n\n" +
            "Mevcut kayıt defteri değerleri yedeklenecek. GameLoop veya oyun bu değerleri sınırlayabilir; özellikle 90/120 FPS garanti edilmez. Devam edilsin mi?",
            "PUBG Mobile ayarlarını uygula",
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes)
            return;

        string? backupId = null;
        try
        {
            SaveSelectedSettings();
            var profile = new GameLoopProfile(
                GetSelectedResolution().Width,
                GetSelectedResolution().Height,
                int.Parse(SelectedTag(DpiComboBox)),
                int.Parse(SelectedTag(GraphicsComboBox)),
                int.Parse(SelectedTag(FpsComboBox)));
            backupId = new GameLoopProfileService().Apply(profile);
            RefreshBackupList();

            using Process? launcher = Process.Start(new ProcessStartInfo
            {
                FileName = executablePath,
                Arguments = "-startpkg com.tencent.ig -from DesktopLink",
                UseShellExecute = true
            });
            if (launcher is null)
                throw new InvalidOperationException("GameLoop başlatıcısı çalıştırılamadı.");
            FooterText.Text =
                "Ayarlar kaydedildi; başlatma isteği gönderildi. Oyunun açıldığını GameLoop'ta doğrulayın.";
        }
        catch (Exception ex)
        {
            string rollbackMessage = string.Empty;
            if (backupId is not null)
            {
                try
                {
                    new GameLoopProfileService().RestoreBackup(backupId);
                    rollbackMessage = "\nAyarlar başlatma hatası nedeniyle geri yüklendi.";
                }
                catch (Exception rollbackError)
                {
                    rollbackMessage =
                        $"\nÖnceki ayarlar otomatik geri alınamadı: {rollbackError.Message}";
                }
            }

            MessageBox.Show(this,
                $"Ayarlar uygulanamadı veya GameLoop başlatılamadı: {ex.Message}{rollbackMessage}",
                "Ayar uygulama hatası", MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void RestoreProfile_Click(object sender, RoutedEventArgs e)
    {
        if (BackupComboBox.SelectedItem is not GameLoopBackupInfo backup)
        {
            MessageBox.Show(this, "Önce geri yüklenecek bir yedek seçin.",
                "Yedek bulunamadı", MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (MessageBox.Show(this,
                $"{backup.Label} yedeğindeki GameLoop ayarları geri yüklensin mi?",
                "GameLoop ayarlarını geri al",
                MessageBoxButton.YesNo, MessageBoxImage.Question)
            != MessageBoxResult.Yes)
            return;

        try
        {
            new GameLoopProfileService().RestoreBackup(backup.Id);
            FooterText.Text = "Seçilen GameLoop yedeği geri yüklendi.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"Ayarlar geri yüklenemedi: {ex.Message}",
                "Geri yükleme hatası", MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            GameLoopBackupInfo backup =
                new GameLoopProfileService().CreateBackup();
            RefreshBackupList();
            BackupComboBox.SelectedValue = backup.Id;
            FooterText.Text = $"GameLoop ayar yedeği alındı • {backup.Label}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"GameLoop ayarları yedeklenemedi: {ex.Message}",
                "Yedekleme hatası", MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void RefreshBackups_Click(object sender, RoutedEventArgs e) =>
        RefreshBackupList();

    private void RefreshBackupList()
    {
        try
        {
            IReadOnlyList<GameLoopBackupInfo> backups =
                new GameLoopProfileService().ListBackups();
            BackupComboBox.ItemsSource = backups;
            BackupComboBox.SelectedValuePath = nameof(GameLoopBackupInfo.Id);
            if (backups.Count > 0)
                BackupComboBox.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            BackupComboBox.ItemsSource = null;
            FooterText.Text = $"GameLoop yedekleri okunamadı: {ex.Message}";
        }
    }

    private string? ResolveGameLoopLauncherPath()
    {
        string? executablePath = _settings.GameLoopExecutablePath;
        if (string.IsNullOrWhiteSpace(executablePath)
            || !File.Exists(executablePath)
            || !IsSupportedGameLoopLauncher(executablePath))
        {
            executablePath = _configDiscovery
                .FindLauncherCandidates()
                .FirstOrDefault(IsSupportedGameLoopLauncher);

            if (executablePath is null)
            {
                var dialog = new OpenFileDialog
                {
                    Title = "GameLoop başlatıcısını seçin",
                    Filter = "GameLoop yürütülebilir dosyası (*.exe)|*.exe",
                    FileName = "GameLoop.exe",
                    CheckFileExists = true
                };

                if (dialog.ShowDialog(this) != true)
                    return null;

                executablePath = dialog.FileName;
            }

            if (!IsSupportedGameLoopLauncher(executablePath))
            {
                MessageBox.Show(this,
                    "GameLoop klasöründeki GameLoop.exe veya emülatör başlatıcısını seçin.",
                    "Geçersiz dosya", MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return null;
            }

            _settings.GameLoopExecutablePath = executablePath;
            try
            {
                _settings.Save();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    $"Başlatıcı yolu kaydedilemedi: {ex.Message}",
                    "Ayar kaydetme hatası", MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        return executablePath;
    }

    private static bool IsSupportedGameLoopLauncher(string path)
    {
        if (!File.Exists(path)
            || !string.Equals(Path.GetExtension(path), ".exe",
                StringComparison.OrdinalIgnoreCase))
            return false;

        string fileName = Path.GetFileName(path);
        if (new[]
            {
                "GameLoop.exe",
                "AppMarket.exe",
                "AndroidEmulatorEn.exe",
                "AndroidEmulatorEx.exe",
                "AndroidEmulator.exe"
            }.Contains(fileName, StringComparer.OrdinalIgnoreCase))
            return true;

        string installPath = Path.GetFullPath(path);
        if (installPath.Contains("TxGameAssistant",
                StringComparison.OrdinalIgnoreCase)
            || installPath.Contains("GameLoop",
                StringComparison.OrdinalIgnoreCase))
            return true;

        var versionInfo = FileVersionInfo.GetVersionInfo(path);
        string identity =
            $"{versionInfo.CompanyName} {versionInfo.ProductName} {versionInfo.FileDescription}";
        return identity.Contains("Tencent", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("GameLoop", StringComparison.OrdinalIgnoreCase);
    }

    private void SaveSelectedSettings()
    {
        var resolution = GetSelectedResolution();
        _settings.SelectedProfile =
            (ProfileComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)
            ?.Content?.ToString();
        _settings.SelectedResolution = $"{resolution.Width}x{resolution.Height}";
        _settings.SelectedDpi = int.Parse(SelectedTag(DpiComboBox));
        _settings.SelectedGraphicsQuality =
            int.Parse(SelectedTag(GraphicsComboBox));
        _settings.SelectedFps = int.Parse(SelectedTag(FpsComboBox));
        _settings.Save();
    }

    private (int Width, int Height) GetSelectedResolution()
    {
        string[] dimensions = SelectedTag(ResolutionComboBox).Split('x');
        if (dimensions.Length != 2
            || !int.TryParse(dimensions[0], out int width)
            || !int.TryParse(dimensions[1], out int height))
            throw new InvalidOperationException(
                "Çözünürlük seçimi okunamadı.");

        return (width, height);
    }

    private string SelectedResolutionText()
    {
        var resolution = GetSelectedResolution();
        return $"{resolution.Width} × {resolution.Height}";
    }

    private static string SelectedTag(
        System.Windows.Controls.ComboBox comboBox) =>
        (comboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)
        ?.Tag?.ToString()
        ?? throw new InvalidOperationException(
            "Ayar seçimi yapılmadı.");

    private static string SelectedItemText(
        System.Windows.Controls.ComboBox comboBox) =>
        (comboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)
        ?.Content?.ToString()
        ?? "Seçilmedi";

    private static void SelectComboItemByTag(
        System.Windows.Controls.ComboBox comboBox, string? tag)
    {
        if (tag is null)
            return;

        foreach (System.Windows.Controls.ComboBoxItem item in comboBox.Items)
        {
            if (item.Tag?.ToString() == tag)
            {
                comboBox.SelectedItem = item;
                return;
            }
        }
    }

    private async void HealthCheckButton_Click(object sender, RoutedEventArgs e)
    {
        AnalyzeButton.IsEnabled = false;
        try
        {
            RecommendationsText.Text = "Bilgisayar kontrol ediliyor...";
            string report = await Task.Run(GetHardwareHealthReport);
            RecommendationsText.Text = report;
            FooterText.Text = $"Sistem kontrolü tamamlandı • {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex)
        {
            RecommendationsText.Text =
                $"Sistem kontrolü yapılamadı: {ex.Message}";
            FooterText.Text = "Sistem kontrolü başarısız";
        }
        finally
        {
            AnalyzeButton.IsEnabled = true;
        }
    }

    private static string GetHardwareHealthReport()
    {
        var report = new List<string>
        {
            $"Windows: {Environment.OSVersion}",
            $"64-bit işletim sistemi: {(Environment.Is64BitOperatingSystem ? "Evet" : "Hayır")}",
            $"Toplam RAM: {GetTotalPhysicalMemoryMb():N0} MB"
        };

        using (var searcher = new ManagementObjectSearcher(
                   "SELECT Name, NumberOfCores, NumberOfLogicalProcessors, VirtualizationFirmwareEnabled FROM Win32_Processor"))
        {
            foreach (ManagementObject processor in searcher.Get())
            {
                using (processor)
                {
                    report.Add(
                        $"CPU: {processor["Name"]} • {processor["NumberOfCores"]} çekirdek / {processor["NumberOfLogicalProcessors"]} mantıksal işlemci");
                    string virtualization =
                        processor["VirtualizationFirmwareEnabled"]?.ToString()
                        ?? "Bilinmiyor";
                    report.Add($"BIOS sanallaştırması: {virtualization}");
                    if (string.Equals(virtualization, "False",
                            StringComparison.OrdinalIgnoreCase))
                        report.Add("Öneri: GameLoop için sanallaştırmayı BIOS/UEFI'den etkinleştirin.");
                }
            }
        }

        using (var searcher = new ManagementObjectSearcher(
                   "SELECT Name, DriverVersion FROM Win32_VideoController"))
        {
            foreach (ManagementObject adapter in searcher.Get())
            {
                using (adapter)
                    report.Add(
                        $"GPU/sürücü: {adapter["Name"]} • {adapter["DriverVersion"]}");
            }
        }

        report.Add("Not: GPU sıcaklığı ve gerçek oyun FPS'i bu kontrolde ölçülmüyor.");
        return string.Join(Environment.NewLine, report);
    }

    private async void BenchmarkButton_Click(object sender, RoutedEventArgs e)
    {
        BenchmarkButton.IsEnabled = false;
        var readings = new List<(DateTime Timestamp, float Cpu, float Ram,
            float AvailableRamMb)>();

        try
        {
            long totalRamMb = _totalRamMb;
            if (totalRamMb <= 0)
                throw new InvalidOperationException("Toplam RAM miktarı okunamadı.");

            using var cpuCounter = new PerformanceCounter(
                "Processor", "% Processor Time", "_Total");
            using var ramCounter = new PerformanceCounter(
                "Memory", "Available MBytes");
            _ = cpuCounter.NextValue();

            for (int second = 1; second <= 30; second++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), _windowClosed.Token);
                float cpu = cpuCounter.NextValue();
                float availableRamMb = ramCounter.NextValue();

                float ramPercent = Math.Clamp((totalRamMb - availableRamMb) /
                    totalRamMb * 100, 0, 100);
                readings.Add((DateTime.UtcNow, cpu, ramPercent,
                    availableRamMb));
                FooterText.Text = $"Performans testi • {second}/30 sn";
            }

            float averageCpu = readings.Average(x => x.Cpu);
            float maximumCpu = readings.Max(x => x.Cpu);
            float averageRam = readings.Average(x => x.Ram);
            float maximumRam = readings.Max(x => x.Ram);
            string reportPath = SaveBenchmarkReport(readings);

            RecommendationsText.Text =
                $"30 saniyelik sistem testi tamamlandı.\n" +
                $"CPU ortalama / tepe: {averageCpu:0}% / {maximumCpu:0}%\n" +
                $"RAM ortalama / tepe: {averageRam:0}% / {maximumRam:0}%\n\n" +
                $"CSV raporu: {reportPath}\n\n" +
                "Not: Bu test gerçek oyun FPS'ini ölçmez. FPS için GameLoop'un kendi oyun içi göstergesini kullanın.";
            FooterText.Text = $"Test ve CSV raporu tamamlandı • {DateTime.Now:HH:mm:ss}";
        }
        catch (OperationCanceledException) when (_windowClosed.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"Performans testi tamamlanamadı: {ex.Message}",
                "Test hatası", MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            BenchmarkButton.IsEnabled = true;
        }
    }

    private static string SaveBenchmarkReport(
        IReadOnlyList<(DateTime Timestamp, float Cpu, float Ram,
            float AvailableRamMb)> readings)
    {
        string directory = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "PUBGPerformanceToolkit",
            "Benchmarks");
        Directory.CreateDirectory(directory);

        string path = Path.Combine(directory,
            $"benchmark-{DateTime.Now:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.csv");
        var lines = new List<string>
        {
            "timestamp_utc,system_cpu_percent,ram_used_percent,ram_available_mb"
        };
        lines.AddRange(readings.Select(reading =>
            $"{reading.Timestamp:O},{reading.Cpu.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}," +
            $"{reading.Ram.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}," +
            $"{reading.AvailableRamMb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}"));
        File.WriteAllLines(path, lines);
        return path;
    }

    protected override void OnClosed(EventArgs e)
    {
        _windowClosed.Cancel();
        _timer.Stop();
        _updateTimer.Stop();
        _gameDetectionTimer.Stop();
        _cpuCounter?.Dispose();
        _availableRamCounter?.Dispose();
        base.OnClosed(e);
    }
}
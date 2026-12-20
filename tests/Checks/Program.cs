using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using PUBG_Performance_Toolkit;

string directory = Path.Combine(Path.GetTempPath(), $"gameofdostlar-{Guid.NewGuid():N}");
Directory.CreateDirectory(directory);
try
{
    CheckBackups();
    CheckPowerPlan();
    CheckAndroidPackageDetection();
    Console.WriteLine("All checks passed.");
}
finally
{
    Directory.Delete(directory, recursive: true);
}

void CheckAndroidPackageDetection()
{
    GameLoopGameDetector.AdbDeviceListing listing =
        GameLoopGameDetector.ParseAdbDevices(
        "List of devices attached\r\nemulator-5554\tdevice product:android\r\n" +
        "127.0.0.1:5555 device product:android\r\nunauthorized-1 unauthorized\r\n" +
        "offline-1 offline\r\n");
    if (listing.Devices.Count != 2 || listing.Unauthorized != 1
        || listing.Offline != 1
        || listing.Devices[0] != "emulator-5554")
        throw new Exception("ADB device parsing failed");

    InstalledPubgMobile? global = GameLoopGameDetector.FindPubgPackage(
        "package:com.example.other\r\n package:com.tencent.ig \r\n");
    if (global?.Region != "Global" || global.PackageName != "com.tencent.ig")
        throw new Exception("PUBG Global package parsing failed");

    InstalledPubgMobile? india = GameLoopGameDetector.FindPubgPackage(
        "package:com.pubg.imobile\r\n");
    if (india?.Region != "India")
        throw new Exception("PUBG India package parsing failed");

    string pubgPackages = "package:com.tencent.ig\r\n";
    if (GameLoopGameDetector.FindGameLoopPubgPackage(pubgPackages, "0") is not null
        || GameLoopGameDetector.FindGameLoopPubgPackage(pubgPackages, "") is not null
        || GameLoopGameDetector.FindGameLoopPubgPackage(pubgPackages, "1")
            ?.PackageName != "com.tencent.ig")
        throw new Exception("PUBG was identified on an unverified Android device");

    string gameloopAdb = Path.Combine(directory, "GameLoop", "adb.exe");
    if (!GameLoopGameDetector.IsGameLoopAdbServerPath(gameloopAdb, gameloopAdb)
        || GameLoopGameDetector.IsGameLoopAdbServerPath(
            gameloopAdb, Path.Combine(directory, "OtherEmulator", "adb.exe")))
        throw new Exception("ADB server ownership validation failed");

    if (!GameLoopGameDetector.IsVirtualAndroid(" 1 \r\n")
        || GameLoopGameDetector.IsVirtualAndroid("0")
        || GameLoopGameDetector.IsVirtualAndroid(""))
        throw new Exception("Android virtualization property parsing failed");

    if (GameLoopGameDetector.FindPubgPackage(
            "package:com.tencent.ig.backup\r\n") is not null
        || GameLoopGameDetector.FindPubgPackage(
            "Error: no devices/emulators found\r\n") is not null)
        throw new Exception("Unknown package was misidentified as PUBG");
}

void CheckBackups()
{
    string[] names =
    [
        "VMResWidth", "VMResHeight", "VMDPI", "com.tencent.ig_ContentScale",
        "com.tencent.ig_RenderQuality", "com.tencent.ig_FPSLevel"
    ];
    string legacy = JsonSerializer.Serialize(new
    {
        Values = names.Select(name => new { Name = name, Exists = true, Value = 1 })
    });
    MethodInfo read = typeof(GameLoopProfileService).GetMethod(
        "ReadSnapshot", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new Exception("ReadSnapshot not found");
    string path = Path.Combine(directory, "backup.json");

    void Check(string json, bool valid)
    {
        File.WriteAllText(path, json);
        try
        {
            read.Invoke(null, new object[] { path });
            if (!valid)
                throw new Exception("Invalid backup was accepted");
        }
        catch (TargetInvocationException ex) when (!valid
            && (ex.InnerException is InvalidDataException
                || ex.InnerException is JsonException))
        {
        }
    }

    Check(legacy, true);
    Check("{\"Values\":[null,null,null,null,null,null]}", false);
    Check(legacy.Replace("\"Exists\":true,", ""), false);
    Check(legacy.Replace("VMResWidth", "UnrelatedValue"), false);
    Check(legacy.Replace("VMResWidth", "VMResHeight"), false);
    Check("{\"Values\":[]}", false);
}

void CheckPowerPlan()
{
    string backup = Path.Combine(directory, "power.txt");
    Guid original = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");
    Guid high = Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    Guid current = original;
    bool available = true;
    bool failHigh = false;
    bool failRestore = false;
    bool ignoreHigh = false;
    string Run(string[] arguments)
    {
        switch (arguments[0])
        {
            case "/getactivescheme":
                return $"Active: {current:D}";
            case "/list":
                return available ? $"Power scheme: {high:D}" : "";
            case "/setactive":
                Guid requested = Guid.Parse(arguments[1]);
                if ((requested == high && failHigh)
                    || (requested == original && failRestore))
                    throw new InvalidOperationException("simulated failure");
                if (requested == high && ignoreHigh)
                    return "";
                current = requested;
                return "";
            default:
                throw new Exception("Unexpected powercfg command");
        }
    }

    void ExpectFailure(Action action)
    {
        bool failed = false;
        try { action(); }
        catch (InvalidOperationException) { failed = true; }
        if (!failed)
            throw new Exception("Expected failure");
    }

    var service = new PowerPlanService(backup, Run);
    available = false;
    ExpectFailure(service.EnableHighPerformance);
    if (File.Exists(backup) || current != original)
        throw new Exception("Unavailable scheme changed state");

    available = true;
    service.EnableHighPerformance();
    if (current != high || File.ReadAllText(backup) != original.ToString("D"))
        throw new Exception("Power plan apply failed");
    ExpectFailure(service.EnableHighPerformance);
    if (File.ReadAllText(backup) != original.ToString("D"))
        throw new Exception("Original backup was overwritten");

    failRestore = true;
    ExpectFailure(service.Restore);
    if (!File.Exists(backup))
        throw new Exception("Failed restoration lost backup");
    failRestore = false;
    service.Restore();
    if (current != original || File.Exists(backup))
        throw new Exception("Power plan restoration failed");

    failHigh = true;
    ExpectFailure(service.EnableHighPerformance);
    if (current != original || File.Exists(backup))
        throw new Exception("Failed apply did not roll back");

    failHigh = false;
    ignoreHigh = true;
    ExpectFailure(service.EnableHighPerformance);
    if (current != original || File.Exists(backup))
        throw new Exception("Unverified apply did not roll back");

    ignoreHigh = false;
    failHigh = true;
    failRestore = true;
    bool aggregateFailure = false;
    try { service.EnableHighPerformance(); }
    catch (AggregateException) { aggregateFailure = true; }
    if (!aggregateFailure || !File.Exists(backup))
        throw new Exception("Failed rollback did not preserve the backup");
    failRestore = false;
    service.Restore();

    failHigh = false;
    current = high;
    ExpectFailure(service.EnableHighPerformance);
    if (File.Exists(backup))
        throw new Exception("Already-active scheme created a backup");
}

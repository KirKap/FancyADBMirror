using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FancyADBMirror.Core;

namespace FancyADBMirror.Qa.Integration;

internal static class Program
{
    private const string UsbSerial = "3A021FDE010042";
    private const string WifiSerial = "192.168.1.24:37851";
    private const string UnauthSerial = "R58M1234XYZ";

    private static int _passed;
    private static readonly List<string> Failures = new();

    private static void Check(bool condition, string name)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine("  ok   " + name);
        }
        else
        {
            Failures.Add(name);
            Console.WriteLine("  FAIL " + name);
        }
    }

    private static void Eq<T>(T expected, T actual, string name) =>
        Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{name} (expected={expected}, actual={actual})");

    private static async Task<int> Main(string[] args)
    {
        string? work = null, fakeBin = null;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--work") work = args[i + 1];
            if (args[i] == "--fake-bin") fakeBin = args[i + 1];
        }
        if (work is null || fakeBin is null)
        {
            Console.Error.WriteLine("usage: Integration --work <dir> --fake-bin <dir>");
            return 2;
        }

        var runtime = Path.GetFullPath(work);
        var appDir = Path.Combine(runtime, "app");
        var toolsDir = Path.Combine(runtime, "tools");
        var statePath = Path.Combine(runtime, "state.json");
        var logPath = Path.Combine(runtime, "invoke.jsonl");
        var fallbackPath = SettingsStore.ForApp(appDir).FallbackPath;
        var fallbackBefore = Snapshot(fallbackPath);

        try
        {
            if (Directory.Exists(runtime)) Directory.Delete(runtime, true);
            Directory.CreateDirectory(appDir);
            Directory.CreateDirectory(toolsDir);

            var fakeExe = Path.Combine(fakeBin, "FakeTool.exe");
            if (!File.Exists(fakeExe)) throw new FileNotFoundException("FakeTool.exe not found", fakeExe);
            foreach (var file in Directory.GetFiles(fakeBin))
            {
                var name = Path.GetFileName(file);
                if (name.Equals("FakeTool.exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
                File.Copy(file, Path.Combine(toolsDir, name), true);
            }
            var adbPath = Path.Combine(toolsDir, "adb.exe");
            var scrcpyPath = Path.Combine(toolsDir, "scrcpy.exe");
            File.Copy(fakeExe, adbPath, true);
            File.Copy(fakeExe, scrcpyPath, true);

            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_LOG", logPath);
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_STATE", statePath);

            await RunAsync(appDir, toolsDir, adbPath, scrcpyPath, statePath, logPath);
            await RunToolDiscoveryAsync(runtime, toolsDir, statePath, logPath);
        }
        catch (Exception ex)
        {
            Failures.Add("unexpected exception: " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine("  FAIL unexpected exception: " + ex);
        }
        finally
        {
            KillLeakedFakeProcesses(logPath);
        }

        Check(Snapshot(fallbackPath) == fallbackBefore, "real user settings file (%LOCALAPPDATA%\\FancyADBMirror\\settings.json) untouched");

        Console.WriteLine($"QA integration checks: passed={_passed}, failed={Failures.Count}");
        foreach (var failure in Failures) Console.WriteLine("  FAILED: " + failure);
        return Failures.Count == 0 ? 0 : 1;
    }

    private static async Task RunAsync(string appDir, string toolsDir, string adbPath, string scrcpyPath, string statePath, string logPath)
    {
        var store = SettingsStore.ForApp(appDir);
        Console.WriteLine("== settings in isolated portable location ==");
        var settings = new AppSettings
        {
            AdbPath = adbPath,
            ScrcpyPath = scrcpyPath,
            Language = "en",
            ControlEnabled = true,
            MaxSize = 1080,
            MaxFps = 60,
            BitRateMbps = 8,
        };
        var saved = store.Save(settings);
        Check(saved == store.PortablePath, "settings saved into isolated portable path");
        Check(File.Exists(store.PortablePath), "isolated portable settings file exists");
        settings = store.Load();
        Eq(adbPath, settings.AdbPath, "loaded settings keep fake adb path");
        Eq(scrcpyPath, settings.ScrcpyPath, "loaded settings keep fake scrcpy path");

        Console.WriteLine("== tool resolution and fake adb devices ==");
        var adbInfo = await ToolLocator.ResolveAsync(ToolKind.Adb, settings.AdbPath, appDir);
        var scrcpyInfo = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, settings.ScrcpyPath, appDir);
        Check(!adbInfo.NotFound && adbInfo.Source == "manual" && adbInfo.Version == "ADB 1.0.41", "fake adb resolved: ADB 1.0.41");
        Check(!scrcpyInfo.NotFound && scrcpyInfo.Source == "manual" && scrcpyInfo.Version == "scrcpy 5.1", "fake scrcpy resolved: scrcpy 5.1");
        var adb = new AdbClient(adbInfo.Path!) { ListTimeout = TimeSpan.FromSeconds(5) };

        SetState(statePath, "run",
            (UsbSerial, "device", "Pixel_8"),
            (WifiSerial, "device", "Galaxy_Tab_S9"),
            (UnauthSerial, "unauthorized", null));
        var mixed = await adb.ListDevicesAsync();
        Check(mixed.Ok && mixed.Devices.Count == 3, "fake adb returned 3 devices (USB, Wi-Fi, unauthorized)");
        var conflict = PhonePolicy.Decide(mixed.Devices, null);
        Eq(PhoneView.Conflict, conflict.View, "mixed USB+Wi-Fi without saved serial is a conflict (no arbitrary pick)");
        Eq(0, CountLaunches(logPath), "no scrcpy process launched on conflict");

        Console.WriteLine("== USB selection, single session, stop, restart ==");
        settings.LastSerial = UsbSerial;
        store.Save(settings);
        settings = store.Load();
        Eq(UsbSerial, settings.LastSerial, "USB LastSerial persisted in isolated settings");
        var usbList = await adb.ListDevicesAsync();
        var usbDecision = PhonePolicy.Decide(usbList.Devices, settings.LastSerial);
        Check(usbDecision.View == PhoneView.Locked && usbDecision.Active?.Serial == UsbSerial, "saved USB serial selects USB among USB+Wi-Fi");
        var usbOptions = settings.ToScrcpyOptions(usbDecision.Active!);
        Check(!usbOptions.ViewOnly, "control enabled by default => not view-only");

        using (var session = new ScrcpySession())
        {
            var launchesBefore = CountLaunches(logPath);
            var started = await session.StartAsync(scrcpyInfo.Path!, usbOptions, adbInfo.Path);
            Check(started && session.Status.State == SessionState.Running && session.IsActive, "USB session started and Running");
            var pid1 = session.ProcessId ?? -1;
            Check(pid1 > 0 && IsAlive(pid1), "USB session process is alive");
            Eq(launchesBefore + 1, CountLaunches(logPath), "USB session spawned exactly one scrcpy process");
            var argv = LastLaunchArgs(logPath);
            Check(HasPair(argv, "--serial", UsbSerial), "actual scrcpy argv contains --serial <USB serial>");
            Check(argv.Contains("--no-audio"), "actual scrcpy argv contains --no-audio");
            Check(!argv.Contains("--no-control"), "control mode: --no-control is NOT passed");
            Check(!argv.Contains("--turn-screen-off") && !argv.Contains("--stay-awake"), "no phone power/sleep flags passed");
            var record = LastLaunch(logPath);
            Eq(adbInfo.Path, record.GetProperty("adbEnv").GetString(), "scrcpy received fake adb path via ADB env");

            var rejected = false;
            try { await session.StartAsync(scrcpyInfo.Path!, settings.ToScrcpyOptions(usbList.Devices.First(d => d.Serial == WifiSerial)), adbInfo.Path); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "second StartAsync while session is running is rejected");
            Eq(launchesBefore + 1, CountLaunches(logPath), "rejected second start spawned no scrcpy process");
            Check(IsAlive(pid1) && session.ProcessId == pid1, "first process stayed alive after rejected second start");

            await session.StopAsync();
            Check(session.Status.State == SessionState.Stopped && session.Status.Reason == SessionEnd.StopRequested && !session.IsActive, "stop leaves session Stopped/StopRequested");
            await WaitUntil(() => !IsAlive(pid1), 3000);
            Check(!IsAlive(pid1), "stopped session process terminated");

            var restarted = await session.StartAsync(scrcpyInfo.Path!, usbOptions, adbInfo.Path);
            var pid2 = session.ProcessId ?? -1;
            Check(restarted && session.Status.State == SessionState.Running, "restart after stop succeeds");
            Check(pid2 > 0 && pid2 != pid1 && IsAlive(pid2), "restart uses a new live process");
            Eq(launchesBefore + 2, CountLaunches(logPath), "restart spawned exactly one more process");
            Check(HasPair(LastLaunchArgs(logPath), "--serial", UsbSerial), "restarted process still targets USB serial");
            await session.StopAsync();
            await WaitUntil(() => !IsAlive(pid2), 3000);
            Check(!IsAlive(pid2), "restarted process terminated after second stop");
        }

        Console.WriteLine("== Wi-Fi selection and view-only (--no-control) ==");
        settings.LastSerial = WifiSerial;
        settings.ControlEnabled = false;
        var savedWifi = store.Save(settings);
        Check(savedWifi == store.PortablePath, "Wi-Fi/view-only settings saved in isolated portable path");
        settings = store.Load();
        Check(!settings.ControlEnabled, "ControlEnabled=false persisted");
        Eq(WifiSerial, settings.LastSerial, "Wi-Fi LastSerial persisted");
        var wifiList = await adb.ListDevicesAsync();
        var wifiDecision = PhonePolicy.Decide(wifiList.Devices, settings.LastSerial);
        Check(wifiDecision.View == PhoneView.Locked && wifiDecision.Active?.Serial == WifiSerial, "saved Wi-Fi serial selects Wi-Fi among USB+Wi-Fi");
        var wifiOptions = settings.ToScrcpyOptions(wifiDecision.Active!);
        Check(wifiOptions.ViewOnly, "ControlEnabled=false => view-only options");

        using (var session = new ScrcpySession())
        {
            var launchesBefore = CountLaunches(logPath);
            var started = await session.StartAsync(scrcpyInfo.Path!, wifiOptions, adbInfo.Path);
            Check(started && session.Status.State == SessionState.Running, "Wi-Fi view-only session started");
            var pid = session.ProcessId ?? -1;
            Check(pid > 0 && IsAlive(pid), "Wi-Fi session process is alive");
            Eq(launchesBefore + 1, CountLaunches(logPath), "Wi-Fi session spawned exactly one process");
            var argv = LastLaunchArgs(logPath);
            Check(HasPair(argv, "--serial", WifiSerial), "actual scrcpy argv contains --serial <Wi-Fi serial>");
            Check(argv.Contains("--no-control"), "view-only: --no-control IS passed");
            Check(argv.Contains("--no-audio"), "view-only: --no-audio passed");
            Check(!argv.Contains("--turn-screen-off") && !argv.Contains("--stay-awake"), "view-only: no phone power/sleep flags");
            Eq(adbInfo.Path, LastLaunch(logPath).GetProperty("adbEnv").GetString(), "Wi-Fi session uses fake adb via ADB env");

            await session.StopAsync();
            await WaitUntil(() => !IsAlive(pid), 3000);
            Check(!IsAlive(pid), "Wi-Fi view-only process terminated after stop");

            var again = await session.StartAsync(scrcpyInfo.Path!, wifiOptions, adbInfo.Path);
            var pidAgain = session.ProcessId ?? -1;
            Check(again && pidAgain > 0 && pidAgain != pid && IsAlive(pidAgain), "Wi-Fi view-only restart after stop succeeds with new process");
            Check(HasPair(LastLaunchArgs(logPath), "--serial", WifiSerial) && LastLaunchArgs(logPath).Contains("--no-control"), "restart keeps Wi-Fi serial and --no-control");
            await session.StopAsync();
            await WaitUntil(() => !IsAlive(pidAgain), 3000);
            Check(!IsAlive(pidAgain), "Wi-Fi restarted process terminated");
        }

        Console.WriteLine("== single-device auto selection ==");
        SetState(statePath, "run", ("USBONLY01", "device", "Pixel_8"));
        var oneUsb = await adb.ListDevicesAsync();
        var oneUsbDecision = PhonePolicy.Decide(oneUsb.Devices, null);
        Check(oneUsb.Ok && oneUsbDecision.View == PhoneView.Locked && oneUsbDecision.Active?.Serial == "USBONLY01", "single USB device auto-selected with empty LastSerial");
        SetState(statePath, "run", ("192.168.50.10:37123", "device", "Galaxy_Tab_S9"));
        var oneWifi = await adb.ListDevicesAsync();
        var oneWifiDecision = PhonePolicy.Decide(oneWifi.Devices, null);
        Check(oneWifi.Ok && oneWifiDecision.View == PhoneView.Locked && oneWifiDecision.Active?.Serial == "192.168.50.10:37123", "single Wi-Fi device auto-selected with empty LastSerial");

        Console.WriteLine("== second session rejected while first is still Starting ==");
        SetState(statePath, "run",
            (UsbSerial, "device", "Pixel_8"),
            (WifiSerial, "device", "Galaxy_Tab_S9"));
        settings.ControlEnabled = true;
        store.Save(settings);
        settings = store.Load();
        var concurrentList = await adb.ListDevicesAsync();
        var concurrentOptions = settings.ToScrcpyOptions(concurrentList.Devices.First(d => d.Serial == UsbSerial));
        var launchesBeforeConcurrent = CountLaunches(logPath);
        using (var session = new ScrcpySession { StartupGrace = TimeSpan.FromMilliseconds(1500) })
        {
            var firstTask = session.StartAsync(scrcpyInfo.Path!, concurrentOptions, adbInfo.Path);
            var spawned = await WaitUntil(() => CountLaunches(logPath) == launchesBeforeConcurrent + 1, 3000);
            Check(spawned, "Starting: first process spawned inside grace window");
            Check(!firstTask.IsCompleted, "Starting: first StartAsync still in progress");
            var rejected = false;
            try { await session.StartAsync(scrcpyInfo.Path!, concurrentOptions, adbInfo.Path); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "second StartAsync during Starting is rejected");
            Eq(launchesBeforeConcurrent + 1, CountLaunches(logPath), "rejected start during Starting spawned no process");
            var firstStarted = await firstTask;
            Check(firstStarted && session.Status.State == SessionState.Running, "first StartAsync completes as Running");
            var pid = session.ProcessId ?? -1;
            Check(pid > 0 && IsAlive(pid), "process alive after concurrent rejection");
            await session.StopAsync();
            await WaitUntil(() => !IsAlive(pid), 3000);
            Check(!IsAlive(pid), "process terminated after concurrent test stop");
        }

        Console.WriteLine("== no leaked fake scrcpy processes ==");
        var leaked = ReadLog(logPath)
            .Where(r => r.GetProperty("tool").GetString() == "scrcpy" && !ArgsOf(r).Contains("--version"))
            .Select(r => r.GetProperty("pid").GetInt32())
            .Where(IsAlive)
            .Distinct()
            .ToList();
        Check(leaked.Count == 0, "all fake scrcpy processes have exited");
    }

    private static void CopyToolSet(string sourceToolsDir, string destDir, bool includeAdb, bool includeScrcpy)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceToolsDir))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("adb.exe", StringComparison.OrdinalIgnoreCase) && !includeAdb) continue;
            if (name.Equals("scrcpy.exe", StringComparison.OrdinalIgnoreCase) && !includeScrcpy) continue;
            File.Copy(file, Path.Combine(destDir, name), true);
        }
    }

    private static void ResetLog(string logPath)
    {
        if (File.Exists(logPath)) File.Delete(logPath);
    }

    private static void SetVersionMode(string mode, string match)
    {
        Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MODE", mode);
        Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MATCH", match);
    }

    private static bool HasVersionCall(string logPath, string exePath, ToolKind kind)
    {
        var expectedArg = kind == ToolKind.Adb ? "version" : "--version";
        return ReadLog(logPath).Any(r =>
            string.Equals(r.GetProperty("exe").GetString(), exePath, StringComparison.OrdinalIgnoreCase) &&
            ArgsOf(r).Contains(expectedArg));
    }

    private static async Task RunToolDiscoveryAsync(string runtime, string toolsDir, string statePath, string logPath)
    {
        Console.WriteLine("== tool discovery on isolated clean PC ==");
        var root = Path.Combine(runtime, "tool-discovery");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);
        var cleanSystem32 = Path.Combine(root, "System32");
        Directory.CreateDirectory(cleanSystem32);
        var cleanApp = Path.Combine(root, "clean-app");
        Directory.CreateDirectory(cleanApp);
        var emptyManaged = Path.Combine(root, "managed-empty");
        Directory.CreateDirectory(emptyManaged);

        var oldPath = Environment.GetEnvironmentVariable("PATH");
        var oldMode = Environment.GetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MODE");
        var oldMatch = Environment.GetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MATCH");
        var oldLog = Environment.GetEnvironmentVariable("FANCYADBMIRROR_QA_LOG");
        var oldState = Environment.GetEnvironmentVariable("FANCYADBMIRROR_QA_STATE");
        try
        {
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_LOG", logPath);
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_STATE", statePath);
            SetState(statePath, "run");

            // 1. Clean PC: PATH only isolated System32, no adb/scrcpy anywhere.
            Environment.SetEnvironmentVariable("PATH", cleanSystem32);
            SetVersionMode("ok", "");
            ResetLog(logPath);
            var adbClean = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, emptyManaged);
            var scrcpyClean = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, emptyManaged);
            Check(adbClean.NotFound && adbClean.Path is null && adbClean.Version is null && adbClean.Error == ToolError.None && !adbClean.ManualInvalid,
                "clean PC: adb NotFound, no version, no false ready");
            Check(scrcpyClean.NotFound && scrcpyClean.Path is null && scrcpyClean.Version is null && scrcpyClean.Error == ToolError.None && !scrcpyClean.ManualInvalid,
                "clean PC: scrcpy NotFound, no version, no false ready");
            var cleanCandidates = ToolLocator.AutoCandidates(ToolKind.Adb, cleanApp, null, emptyManaged);
            Check(cleanCandidates.Count > 0 && cleanCandidates.All(c =>
                    c.StartsWith(cleanApp, StringComparison.OrdinalIgnoreCase) || c.StartsWith(emptyManaged, StringComparison.OrdinalIgnoreCase) || c.StartsWith(cleanSystem32, StringComparison.OrdinalIgnoreCase)),
                "clean PC: auto candidates only from appDir, isolated managed root and isolated System32 PATH");
            Check(ReadLog(logPath).Count == 0, "clean PC: no version probe launched when files are absent");

            // 2. Only one tool available.
            var pathAdbOnly = Path.Combine(root, "path-adb-only");
            CopyToolSet(toolsDir, pathAdbOnly, includeAdb: true, includeScrcpy: false);
            Environment.SetEnvironmentVariable("PATH", pathAdbOnly);
            ResetLog(logPath);
            var adbOnly = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, emptyManaged);
            var scrcpyMissing = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, emptyManaged);
            Check(adbOnly is { NotFound: false, Source: "auto", Version: "ADB 1.0.41" } &&
                  string.Equals(adbOnly.Path, Path.Combine(pathAdbOnly, "adb.exe"), StringComparison.OrdinalIgnoreCase),
                "only adb in PATH: adb found with version");
            Check(scrcpyMissing.NotFound && scrcpyMissing.Version is null, "only adb in PATH: scrcpy still NotFound (no false ready)");
            Check(HasVersionCall(logPath, adbOnly.Path!, ToolKind.Adb), "only adb in PATH: version command actually executed");

            var pathScrcpyOnly = Path.Combine(root, "path-scrcpy-only");
            CopyToolSet(toolsDir, pathScrcpyOnly, includeAdb: false, includeScrcpy: true);
            Environment.SetEnvironmentVariable("PATH", pathScrcpyOnly);
            ResetLog(logPath);
            var scrcpyOnly = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, emptyManaged);
            var adbMissing = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, emptyManaged);
            Check(scrcpyOnly is { NotFound: false, Source: "auto", Version: "scrcpy 5.1" } &&
                  string.Equals(scrcpyOnly.Path, Path.Combine(pathScrcpyOnly, "scrcpy.exe"), StringComparison.OrdinalIgnoreCase),
                "only scrcpy in PATH: scrcpy found with version");
            Check(adbMissing.NotFound && adbMissing.Version is null, "only scrcpy in PATH: adb still NotFound (no false ready)");
            Check(HasVersionCall(logPath, scrcpyOnly.Path!, ToolKind.Scrcpy), "only scrcpy in PATH: --version actually executed");

            var appAdbOnly = Path.Combine(root, "app-adb-only");
            CopyToolSet(toolsDir, appAdbOnly, includeAdb: true, includeScrcpy: false);
            Environment.SetEnvironmentVariable("PATH", cleanSystem32);
            ResetLog(logPath);
            var adbRootOnly = await ToolLocator.ResolveAsync(ToolKind.Adb, null, appAdbOnly, emptyManaged);
            var scrcpyRootMissing = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, appAdbOnly, emptyManaged);
            Check(adbRootOnly is { NotFound: false, Source: "auto", Version: "ADB 1.0.41" } &&
                  string.Equals(adbRootOnly.Path, Path.Combine(appAdbOnly, "adb.exe"), StringComparison.OrdinalIgnoreCase),
                "only adb next to exe: adb found with version");
            Check(scrcpyRootMissing.NotFound, "only adb next to exe: scrcpy still NotFound");

            // 3. Both tools available through PATH; launch uses the verified paths.
            var pathBoth = Path.Combine(root, "path-both");
            CopyToolSet(toolsDir, pathBoth, includeAdb: true, includeScrcpy: true);
            Environment.SetEnvironmentVariable("PATH", pathBoth);
            ResetLog(logPath);
            var adbFromPath = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, emptyManaged);
            var scrcpyFromPath = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, emptyManaged);
            Check(adbFromPath is { NotFound: false, Source: "auto", Version: "ADB 1.0.41" } &&
                  string.Equals(adbFromPath.Path, Path.Combine(pathBoth, "adb.exe"), StringComparison.OrdinalIgnoreCase),
                "both in PATH: adb resolved from PATH");
            Check(scrcpyFromPath is { NotFound: false, Source: "auto", Version: "scrcpy 5.1" } &&
                  string.Equals(scrcpyFromPath.Path, Path.Combine(pathBoth, "scrcpy.exe"), StringComparison.OrdinalIgnoreCase),
                "both in PATH: scrcpy resolved from PATH");
            Check(HasVersionCall(logPath, adbFromPath.Path!, ToolKind.Adb) && HasVersionCall(logPath, scrcpyFromPath.Path!, ToolKind.Scrcpy),
                "both in PATH: version actually executed for both tools");
            using (var session = new ScrcpySession { StartupGrace = TimeSpan.FromMilliseconds(300) })
            {
                var opts = new AppSettings { AdbPath = adbFromPath.Path, ScrcpyPath = scrcpyFromPath.Path, ControlEnabled = true }
                    .ToScrcpyOptions(new AdbDevice(UsbSerial, DeviceState.Online, "device", "Pixel 8", null, null, "1"));
                var started = await session.StartAsync(scrcpyFromPath.Path!, opts, adbFromPath.Path);
                Check(started, "both in PATH: scrcpy session starts with resolved paths");
                var launch = ReadLog(logPath).LastOrDefault(r => r.GetProperty("tool").GetString() == "scrcpy" && !ArgsOf(r).Contains("--version"));
                Check(launch.ValueKind == JsonValueKind.Object &&
                      string.Equals(launch.GetProperty("exe").GetString(), scrcpyFromPath.Path, StringComparison.OrdinalIgnoreCase),
                    "launch command receives verified scrcpy path");
                Check(launch.ValueKind == JsonValueKind.Object &&
                      string.Equals(launch.GetProperty("adbEnv").GetString(), adbFromPath.Path, StringComparison.OrdinalIgnoreCase),
                    "launch command receives verified adb path via ADB env");
                await session.StopAsync();
            }

            // 4. Both tools next to the exe copy.
            var appBoth = Path.Combine(root, "app-both");
            CopyToolSet(toolsDir, appBoth, includeAdb: true, includeScrcpy: true);
            Environment.SetEnvironmentVariable("PATH", cleanSystem32);
            ResetLog(logPath);
            var adbRoot = await ToolLocator.ResolveAsync(ToolKind.Adb, null, appBoth, emptyManaged);
            var scrcpyRoot = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, appBoth, emptyManaged);
            Check(adbRoot is { NotFound: false, Source: "auto", Version: "ADB 1.0.41" } &&
                  string.Equals(adbRoot.Path, Path.Combine(appBoth, "adb.exe"), StringComparison.OrdinalIgnoreCase),
                "both next to exe: adb found at app root");
            Check(scrcpyRoot is { NotFound: false, Source: "auto", Version: "scrcpy 5.1" } &&
                  string.Equals(scrcpyRoot.Path, Path.Combine(appBoth, "scrcpy.exe"), StringComparison.OrdinalIgnoreCase),
                "both next to exe: scrcpy found at app root");
            Check(HasVersionCall(logPath, adbRoot.Path!, ToolKind.Adb) && HasVersionCall(logPath, scrcpyRoot.Path!, ToolKind.Scrcpy),
                "both next to exe: version actually executed for both tools");

            // 5. Supported subfolders next to the exe copy.
            var adbRel = new[] { "adb.exe", @"tools\adb.exe", @"tools\platform-tools\adb.exe", @"tools\scrcpy\adb.exe", @"platform-tools\adb.exe", @"scrcpy\adb.exe" };
            foreach (var rel in adbRel)
            {
                var dir = Path.Combine(root, "sub-adb-" + Guid.NewGuid().ToString("N"));
                var target = Path.Combine(dir, rel);
                CopyToolSet(toolsDir, Path.GetDirectoryName(target)!, includeAdb: true, includeScrcpy: false);
                Environment.SetEnvironmentVariable("PATH", cleanSystem32);
                ResetLog(logPath);
                var info = await ToolLocator.ResolveAsync(ToolKind.Adb, null, dir, emptyManaged);
                Check(info is { NotFound: false, Source: "auto", Version: "ADB 1.0.41" } &&
                      string.Equals(info.Path, target, StringComparison.OrdinalIgnoreCase),
                    $"adb auto candidate in supported subfolder: {rel}");
            }
            var scrcpyRel = new[] { "scrcpy.exe", @"tools\scrcpy.exe", @"tools\scrcpy\scrcpy.exe", @"scrcpy\scrcpy.exe" };
            foreach (var rel in scrcpyRel)
            {
                var dir = Path.Combine(root, "sub-scrcpy-" + Guid.NewGuid().ToString("N"));
                var target = Path.Combine(dir, rel);
                CopyToolSet(toolsDir, Path.GetDirectoryName(target)!, includeAdb: false, includeScrcpy: true);
                Environment.SetEnvironmentVariable("PATH", cleanSystem32);
                ResetLog(logPath);
                var info = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, dir, emptyManaged);
                Check(info is { NotFound: false, Source: "auto", Version: "scrcpy 5.1" } &&
                      string.Equals(info.Path, target, StringComparison.OrdinalIgnoreCase),
                    $"scrcpy auto candidate in supported subfolder: {rel}");
            }
            var appSubBoth = Path.Combine(root, "app-sub-both");
            CopyToolSet(toolsDir, Path.Combine(appSubBoth, "tools", "platform-tools"), includeAdb: true, includeScrcpy: false);
            CopyToolSet(toolsDir, Path.Combine(appSubBoth, "tools", "scrcpy"), includeAdb: false, includeScrcpy: true);
            Environment.SetEnvironmentVariable("PATH", cleanSystem32);
            ResetLog(logPath);
            var adbSub = await ToolLocator.ResolveAsync(ToolKind.Adb, null, appSubBoth, emptyManaged);
            var scrcpySub = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, appSubBoth, emptyManaged);
            Check(adbSub is { NotFound: false, Source: "auto", Version: "ADB 1.0.41" } &&
                  string.Equals(adbSub.Path, Path.Combine(appSubBoth, "tools", "platform-tools", "adb.exe"), StringComparison.OrdinalIgnoreCase),
                "both in supported subfolders: adb found in tools\\platform-tools");
            Check(scrcpySub is { NotFound: false, Source: "auto", Version: "scrcpy 5.1" } &&
                  string.Equals(scrcpySub.Path, Path.Combine(appSubBoth, "tools", "scrcpy", "scrcpy.exe"), StringComparison.OrdinalIgnoreCase),
                "both in supported subfolders: scrcpy found in tools\\scrcpy");

            // 5b. Managed user-folder layout (where the downloader installs tools).
            var managedRoot = Path.Combine(root, "managed-installed");
            CopyToolSet(toolsDir, Path.Combine(managedRoot, "platform-tools"), includeAdb: true, includeScrcpy: false);
            CopyToolSet(toolsDir, Path.Combine(managedRoot, "scrcpy"), includeAdb: false, includeScrcpy: true);
            Environment.SetEnvironmentVariable("PATH", cleanSystem32);
            ResetLog(logPath);
            var adbManaged = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, managedRoot);
            var scrcpyManaged = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, managedRoot);
            Check(adbManaged is { NotFound: false, Source: "auto", Version: "ADB 1.0.41" } &&
                  string.Equals(adbManaged.Path, Path.Combine(managedRoot, "platform-tools", "adb.exe"), StringComparison.OrdinalIgnoreCase),
                "managed LOCALAPPDATA layout: adb found in platform-tools");
            Check(scrcpyManaged is { NotFound: false, Source: "auto", Version: "scrcpy 5.1" } &&
                  string.Equals(scrcpyManaged.Path, Path.Combine(managedRoot, "scrcpy", "scrcpy.exe"), StringComparison.OrdinalIgnoreCase),
                "managed LOCALAPPDATA layout: scrcpy found in scrcpy folder");
            Check(HasVersionCall(logPath, adbManaged.Path!, ToolKind.Adb) && HasVersionCall(logPath, scrcpyManaged.Path!, ToolKind.Scrcpy),
                "managed LOCALAPPDATA layout: version actually executed for both tools");

            // 6. Saved invalid / non-runnable paths, with valid tools present in PATH to catch silent fallback.
            Environment.SetEnvironmentVariable("PATH", pathBoth);
            SetVersionMode("ok", "");
            ResetLog(logPath);
            var missingPath = Path.Combine(root, "missing", "adb.exe");
            var manualMissing = await ToolLocator.ResolveAsync(ToolKind.Adb, missingPath, cleanApp, emptyManaged);
            Check(manualMissing is { NotFound: true, Manual: true, Error: ToolError.ManualFileMissing } &&
                  manualMissing.Path is null && manualMissing.Version is null,
                "saved missing path: ManualFileMissing, no fallback to valid PATH tool");

            var textBadDir = Path.Combine(root, "bad-text");
            Directory.CreateDirectory(textBadDir);
            var textAdb = Path.Combine(textBadDir, "adb.exe");
            File.WriteAllText(textAdb, "not an executable");
            var manualText = await ToolLocator.ResolveAsync(ToolKind.Adb, textAdb, cleanApp, emptyManaged);
            Check(manualText is { NotFound: true, Manual: true, Error: ToolError.ManualNotRunnable } &&
                  manualText.Path is null && manualText.Version is null,
                "saved existing non-executable file: ManualNotRunnable, no fallback");

            var badVersionDir = Path.Combine(root, "bad-version");
            CopyToolSet(toolsDir, badVersionDir, includeAdb: true, includeScrcpy: true);
            SetVersionMode("fail", "");
            var manualFailAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, Path.Combine(badVersionDir, "adb.exe"), cleanApp, emptyManaged);
            var manualFailScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, Path.Combine(badVersionDir, "scrcpy.exe"), cleanApp, emptyManaged);
            Check(manualFailAdb is { NotFound: true, Manual: true, Error: ToolError.ManualNotRunnable } && manualFailAdb.Version is null,
                "saved adb whose version exits non-zero: ManualNotRunnable");
            Check(manualFailScrcpy is { NotFound: true, Manual: true, Error: ToolError.ManualNotRunnable } && manualFailScrcpy.Version is null,
                "saved scrcpy whose --version exits non-zero: ManualNotRunnable");

            SetVersionMode("empty", "");
            var manualEmptyAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, Path.Combine(badVersionDir, "adb.exe"), cleanApp, emptyManaged);
            var manualEmptyScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, Path.Combine(badVersionDir, "scrcpy.exe"), cleanApp, emptyManaged);
            Check(manualEmptyAdb is { NotFound: true, Error: ToolError.ManualNotRunnable } && manualEmptyAdb.Version is null,
                "saved adb whose version prints nothing: ManualNotRunnable");
            Check(manualEmptyScrcpy is { NotFound: true, Error: ToolError.ManualNotRunnable } && manualEmptyScrcpy.Version is null,
                "saved scrcpy whose --version prints nothing: ManualNotRunnable");

            SetVersionMode("garbage", "");
            var manualGarbageAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, Path.Combine(badVersionDir, "adb.exe"), cleanApp, emptyManaged);
            var manualGarbageScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, Path.Combine(badVersionDir, "scrcpy.exe"), cleanApp, emptyManaged);
            Check(manualGarbageAdb is { NotFound: true, Error: ToolError.ManualNotRunnable } && manualGarbageAdb.Version is null,
                "saved adb whose version prints garbage: ManualNotRunnable (valid version output required)");
            Check(manualGarbageScrcpy is { NotFound: true, Error: ToolError.ManualNotRunnable } && manualGarbageScrcpy.Version is null,
                "saved scrcpy whose --version prints garbage: ManualNotRunnable (valid version output required)");

            // 7. Auto discovery must skip existing but non-runnable candidates and never report false ready.
            SetVersionMode("ok", "");
            var appTextBad = Path.Combine(root, "app-text-bad");
            Directory.CreateDirectory(appTextBad);
            File.WriteAllText(Path.Combine(appTextBad, "adb.exe"), "not an executable");
            Environment.SetEnvironmentVariable("PATH", pathBoth);
            ResetLog(logPath);
            var skipText = await ToolLocator.ResolveAsync(ToolKind.Adb, null, appTextBad, emptyManaged);
            Check(skipText is { NotFound: false, Source: "auto", Version: "ADB 1.0.41" } &&
                  string.Equals(skipText.Path, Path.Combine(pathBoth, "adb.exe"), StringComparison.OrdinalIgnoreCase),
                "auto skips existing non-executable appDir file and finds valid PATH tool");

            var appFailBad = Path.Combine(root, "app-fail-bad");
            CopyToolSet(toolsDir, appFailBad, includeAdb: true, includeScrcpy: false);
            SetVersionMode("fail", "app-fail-bad");
            Environment.SetEnvironmentVariable("PATH", pathBoth);
            ResetLog(logPath);
            var skipFail = await ToolLocator.ResolveAsync(ToolKind.Adb, null, appFailBad, emptyManaged);
            Check(skipFail is { NotFound: false, Source: "auto", Version: "ADB 1.0.41" } &&
                  string.Equals(skipFail.Path, Path.Combine(pathBoth, "adb.exe"), StringComparison.OrdinalIgnoreCase),
                "auto skips appDir exe whose version fails and finds valid PATH tool");

            var appGarbageBad = Path.Combine(root, "app-garbage-bad");
            CopyToolSet(toolsDir, appGarbageBad, includeAdb: true, includeScrcpy: false);
            SetVersionMode("garbage", "app-garbage-bad");
            Environment.SetEnvironmentVariable("PATH", pathBoth);
            ResetLog(logPath);
            var skipGarbage = await ToolLocator.ResolveAsync(ToolKind.Adb, null, appGarbageBad, emptyManaged);
            Check(skipGarbage is { NotFound: false, Source: "auto", Version: "ADB 1.0.41" } &&
                  string.Equals(skipGarbage.Path, Path.Combine(pathBoth, "adb.exe"), StringComparison.OrdinalIgnoreCase),
                "auto skips appDir exe whose version prints garbage and finds valid PATH tool");

            var appOnlyBad = Path.Combine(root, "app-only-bad");
            CopyToolSet(toolsDir, appOnlyBad, includeAdb: true, includeScrcpy: false);
            Environment.SetEnvironmentVariable("PATH", cleanSystem32);
            SetVersionMode("fail", "");
            ResetLog(logPath);
            var onlyFail = await ToolLocator.ResolveAsync(ToolKind.Adb, null, appOnlyBad, emptyManaged);
            Check(onlyFail.NotFound && onlyFail.Version is null, "only non-runnable appDir adb (version fails): NotFound, no false ready");
            SetVersionMode("empty", "");
            ResetLog(logPath);
            var onlyEmpty = await ToolLocator.ResolveAsync(ToolKind.Adb, null, appOnlyBad, emptyManaged);
            Check(onlyEmpty.NotFound && onlyEmpty.Version is null, "only non-runnable appDir adb (empty version): NotFound, no false ready");
            SetVersionMode("garbage", "");
            ResetLog(logPath);
            var onlyGarbage = await ToolLocator.ResolveAsync(ToolKind.Adb, null, appOnlyBad, emptyManaged);
            Check(onlyGarbage.NotFound && onlyGarbage.Version is null, "only garbage-version appDir adb: NotFound, no false ready");

            // 8. Manual valid path still resolves as manual.
            SetVersionMode("ok", "");
            var manualOk = await ToolLocator.ResolveAsync(ToolKind.Adb, Path.Combine(pathBoth, "adb.exe"), cleanApp, emptyManaged);
            Check(manualOk is { NotFound: false, Source: "manual", Version: "ADB 1.0.41" } &&
                  string.Equals(manualOk.Path, Path.Combine(pathBoth, "adb.exe"), StringComparison.OrdinalIgnoreCase),
                "saved valid manual path: resolved as manual with version");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MODE", oldMode);
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_VERSION_MATCH", oldMatch);
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_LOG", oldLog);
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_QA_STATE", oldState);
        }
    }

    private static void SetState(string statePath, string scrcpyMode, params (string Serial, string State, string? Model)[] devices)
    {
        var json = JsonSerializer.Serialize(new
        {
            Devices = devices.Select(d => new { d.Serial, d.State, d.Model }).ToArray(),
            ScrcpyMode = scrcpyMode,
        });
        File.WriteAllText(statePath, json, new UTF8Encoding(false));
    }

    private static List<JsonElement> ReadLog(string logPath)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                if (!File.Exists(logPath)) return new List<JsonElement>();
                var lines = File.ReadAllLines(logPath, Encoding.UTF8);
                var list = new List<JsonElement>();
                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        list.Add(doc.RootElement.Clone());
                    }
                    catch (JsonException)
                    {
                        // writer was in the middle of an append; retry whole read
                        throw new IOException("partial log line");
                    }
                }
                return list;
            }
            catch (IOException)
            {
                if (attempt == 29) return new List<JsonElement>();
                Thread.Sleep(25);
            }
        }
        return new List<JsonElement>();
    }

    private static string[] ArgsOf(JsonElement record) =>
        record.GetProperty("args").EnumerateArray().Select(a => a.GetString() ?? "").ToArray();

    private static bool IsLaunch(JsonElement record) =>
        record.GetProperty("tool").GetString() == "scrcpy" && !ArgsOf(record).Contains("--version");

    private static int CountLaunches(string logPath) => ReadLog(logPath).Count(IsLaunch);

    private static JsonElement LastLaunch(string logPath) => ReadLog(logPath).Last(IsLaunch);

    private static string[] LastLaunchArgs(string logPath) => ArgsOf(LastLaunch(logPath));

    private static bool HasPair(string[] args, string flag, string value)
    {
        for (var i = 0; i + 1 < args.Length; i++)
            if (args[i] == flag && args[i + 1] == value) return true;
        return false;
    }

    private static async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(30);
        }
        return condition();
    }

    private static bool IsAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string Snapshot(string path)
    {
        try
        {
            if (!File.Exists(path)) return "absent";
            var bytes = File.ReadAllBytes(path);
            return $"{bytes.Length}:{Convert.ToHexString(SHA256.HashData(bytes))}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "unreadable:" + ex.GetType().Name;
        }
    }

    private static void KillLeakedFakeProcesses(string logPath)
    {
        foreach (var record in ReadLog(logPath))
        {
            var tool = record.GetProperty("tool").GetString();
            if (tool is not ("adb" or "scrcpy")) continue;
            var pid = record.GetProperty("pid").GetInt32();
            if (!IsAlive(pid)) continue;
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill(true);
            }
            catch
            {
            }
        }
    }
}

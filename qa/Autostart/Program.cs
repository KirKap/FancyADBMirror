using System.IO;
using FancyADBMirror.App;
using FancyADBMirror.Core;
using Microsoft.Win32;

namespace FancyADBMirror.Qa.Autostart;

internal static class Program
{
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

    private sealed class FakeAutostartStore : IAutostartStore
    {
        public readonly Dictionary<string, string> Values = new(StringComparer.OrdinalIgnoreCase);
        public bool ThrowOnSet;
        public bool ThrowOnDelete;
        public int SetCalls;
        public int DeleteCalls;
        public string? GetValue(string name) => Values.TryGetValue(name, out var v) ? v : null;
        public void SetValue(string name, string value)
        {
            SetCalls++;
            if (ThrowOnSet) throw new IOException("simulated write failure");
            Values[name] = value;
        }
        public void DeleteValue(string name)
        {
            DeleteCalls++;
            if (ThrowOnDelete) throw new IOException("simulated delete failure");
            Values.Remove(name);
        }
    }

    private static string? ReadRealRunValue()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(WindowsRunStore.DefaultRunKeyPath, writable: false);
            return key?.GetValue(AutostartService.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch
        {
            return null;
        }
    }

    private static int Main()
    {
        var realRunBefore = ReadRealRunValue();
        var testRootName = @"Software\FancyADBMirrorQaTest";
        var testInstanceRoot = testRootName + @"\" + Guid.NewGuid().ToString("N");
        var testKeyPath = testInstanceRoot + @"\Run";
        var exeOld = @"C:\Program Files\FancyADBMirror\FancyADBMirror.exe";
        var exeNew = @"D:\Apps With Spaces\FancyADBMirror\FancyADBMirror.exe";

        try
        {
            Console.WriteLine("== AutostartService with fake store ==");
            Eq("FancyADBMirror", AutostartService.ValueName, "registry value name is FancyADBMirror");
            Eq("--autostart", AutostartService.StartupArgument, "startup argument is --autostart");
            Eq("\"C:\\Program Files\\FancyADBMirror\\FancyADBMirror.exe\" --autostart", AutostartService.BuildCommand(exeOld),
                "command quotes path with spaces and appends --autostart");
            var built = AutostartService.BuildCommand(exeNew);
            Check(built.StartsWith("\"", StringComparison.Ordinal) && built.EndsWith("\" --autostart", StringComparison.Ordinal) &&
                  built.Contains("Apps With Spaces", StringComparison.Ordinal),
                "command keeps quotes around executable path and --autostart outside quotes");
            Check(AutostartService.IsAutostartRequest(new[] { "--autostart" }) &&
                  AutostartService.IsAutostartRequest(new[] { "--AUTOSTART" }) &&
                  AutostartService.IsAutostartRequest(new[] { "foo", "--autostart" }),
                "IsAutostartRequest recognizes --autostart (case-insensitive, any position)");
            Check(!AutostartService.IsAutostartRequest(Array.Empty<string>()) &&
                  !AutostartService.IsAutostartRequest(null) &&
                  !AutostartService.IsAutostartRequest(new[] { "--autostart=1" }) &&
                  !AutostartService.IsAutostartRequest(new[] { "autostart" }),
                "IsAutostartRequest rejects missing/other arguments");

            var store = new FakeAutostartStore();
            store.Values["OtherApp"] = "\"C:\\Other\\other.exe\" --flag";
            var service = new AutostartService(store, exeOld);
            var initial = service.Read();
            Check(!initial.Registered && !initial.UpToDate && initial.Value is null, "absent value reads as disabled");
            service.SetEnabled(true);
            var enabled = service.Read();
            Check(enabled.Registered && enabled.UpToDate && enabled.Value == service.ExpectedCommand, "enable writes expected command");
            Eq("\"C:\\Other\\other.exe\" --flag", store.Values["OtherApp"], "enable preserves foreign Run values");
            service.SetEnabled(true);
            Eq(service.ExpectedCommand, store.Values[AutostartService.ValueName], "repeated enable is idempotent");
            Eq("\"C:\\Other\\other.exe\" --flag", store.Values["OtherApp"], "repeated enable preserves foreign Run values");
            service.SetEnabled(false);
            Check(!service.Read().Registered && !store.Values.ContainsKey(AutostartService.ValueName), "disable removes only own value");
            Eq("\"C:\\Other\\other.exe\" --flag", store.Values["OtherApp"], "disable preserves foreign Run values");
            service.SetEnabled(false);
            Check(!service.Read().Registered && store.Values.Count == 1, "repeated disable is idempotent");

            // Path moved: stale value is updated on next startup only when autostart is enabled.
            service.SetEnabled(true);
            var moved = new AutostartService(store, exeNew);
            var stale = moved.Read();
            Check(stale.Registered && !stale.UpToDate && stale.Value == service.ExpectedCommand, "moved exe detects stale registered path");
            moved.ApplyOnStartup();
            var updated = moved.Read();
            Check(updated.Registered && updated.UpToDate && updated.Value == moved.ExpectedCommand, "ApplyOnStartup updates stale path to new exe");
            Eq("\"C:\\Other\\other.exe\" --flag", store.Values["OtherApp"], "path update preserves foreign Run values");
            var setCallsBefore = store.SetCalls;
            moved.ApplyOnStartup();
            Eq(setCallsBefore, store.SetCalls, "ApplyOnStartup does not rewrite an up-to-date value");

            var absentStore = new FakeAutostartStore();
            absentStore.Values["OtherApp"] = "keep";
            var absentService = new AutostartService(absentStore, exeOld);
            absentService.ApplyOnStartup();
            Check(!absentStore.Values.ContainsKey(AutostartService.ValueName) && absentStore.Values["OtherApp"] == "keep",
                "ApplyOnStartup does not create autostart when it was disabled/removed");

            // Write error must not look enabled.
            var failStore = new FakeAutostartStore();
            failStore.Values["OtherApp"] = "keep";
            failStore.ThrowOnSet = true;
            var failService = new AutostartService(failStore, exeOld);
            var threw = false;
            try { failService.SetEnabled(true); } catch (IOException) { threw = true; }
            Check(threw, "write failure is surfaced to caller");
            Check(!failService.Read().Registered && !failStore.Values.ContainsKey(AutostartService.ValueName),
                "write failure does not produce false enabled state");
            Eq("keep", failStore.Values["OtherApp"], "write failure preserves foreign Run values");

            // Delete error must not look disabled.
            var delStore = new FakeAutostartStore();
            var delService = new AutostartService(delStore, exeOld);
            delService.SetEnabled(true);
            delStore.ThrowOnDelete = true;
            var delThrew = false;
            try { delService.SetEnabled(false); } catch (IOException) { delThrew = true; }
            Check(delThrew && delService.Read().Registered, "delete failure is surfaced and does not produce false disabled state");

            Console.WriteLine("== WindowsRunStore with temporary HKCU test key (real Run untouched) ==");
            var runStore = new WindowsRunStore(testKeyPath);
            var regService = new AutostartService(runStore, exeOld);
            runStore.SetValue("OtherApp", "\"C:\\Other\\other.exe\" --flag");
            Check(!regService.Read().Registered, "temp registry key: absent own value reads disabled");
            regService.SetEnabled(true);
            var regEnabled = regService.Read();
            Check(regEnabled.Registered && regEnabled.UpToDate && regEnabled.Value == regService.ExpectedCommand,
                "temp registry key: enable writes quoted path with --autostart");
            Eq("\"C:\\Other\\other.exe\" --flag", runStore.GetValue("OtherApp"), "temp registry key: foreign value preserved on enable");
            using (var key = Registry.CurrentUser.OpenSubKey(testKeyPath, writable: false))
            {
                Check(key is not null && key.GetValueKind(AutostartService.ValueName) == RegistryValueKind.String,
                    "temp registry key: value is REG_SZ");
                Eq(regService.ExpectedCommand, key?.GetValue(AutostartService.ValueName) as string, "temp registry key: raw value matches expected command");
            }
            regService.SetEnabled(true);
            Eq(regService.ExpectedCommand, runStore.GetValue(AutostartService.ValueName), "temp registry key: repeated enable idempotent");
            var regMoved = new AutostartService(runStore, exeNew);
            Check(regMoved.Read() is { Registered: true, UpToDate: false }, "temp registry key: moved path detected as stale");
            regMoved.ApplyOnStartup();
            Check(regMoved.Read() is { Registered: true, UpToDate: true } &&
                  runStore.GetValue(AutostartService.ValueName) == regMoved.ExpectedCommand,
                "temp registry key: moved path updated to new exe");
            Eq("\"C:\\Other\\other.exe\" --flag", runStore.GetValue("OtherApp"), "temp registry key: foreign value preserved on update");
            regMoved.SetEnabled(false);
            Check(!regMoved.Read().Registered && runStore.GetValue(AutostartService.ValueName) is null,
                "temp registry key: disable removes own value");
            Eq("\"C:\\Other\\other.exe\" --flag", runStore.GetValue("OtherApp"), "temp registry key: foreign value preserved on disable");
            regMoved.SetEnabled(false);
            Check(!regMoved.Read().Registered, "temp registry key: repeated disable idempotent");
        }
        catch (Exception ex)
        {
            Failures.Add("unexpected exception: " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine("  FAIL unexpected exception: " + ex);
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(testInstanceRoot, throwOnMissingSubKey: false); } catch { }
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(testRootName, writable: false);
                if (root is not null && root.SubKeyCount == 0 && root.ValueCount == 0)
                    Registry.CurrentUser.DeleteSubKeyTree(testRootName, throwOnMissingSubKey: false);
            }
            catch { }
        }

        Check(Registry.CurrentUser.OpenSubKey(testKeyPath, writable: false) is null, "temporary test registry key removed");
        Check(Registry.CurrentUser.OpenSubKey(testInstanceRoot, writable: false) is null, "temporary test instance key removed");
        Check(Registry.CurrentUser.OpenSubKey(testRootName, writable: false) is null, "temporary test registry root removed (no traces)");
        Eq(realRunBefore, ReadRealRunValue(), "real HKCU Run value FancyADBMirror untouched");

        Console.WriteLine($"QA autostart checks: passed={_passed}, failed={Failures.Count}");
        foreach (var failure in Failures) Console.WriteLine("  FAILED: " + failure);
        return Failures.Count == 0 ? 0 : 1;
    }
}

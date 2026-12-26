using System.Text;
using System.Text.Json;

namespace FancyADBMirror.Qa.FakeTool;

internal static class Program
{
    private sealed class Device
    {
        public string Serial { get; set; } = "";
        public string State { get; set; } = "device";
        public string? Model { get; set; }
        public Dictionary<string, string>? Props { get; set; }
        public int BatteryLevel { get; set; } = 80;
        public int BatteryStatus { get; set; } = 3;
    }

    private sealed class State
    {
        public List<Device> Devices { get; set; } = new();
        public string ScrcpyMode { get; set; } = "run";
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";

    private static async Task<int> Main(string[] args)
    {
        var tool = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "").ToLowerInvariant();
        Record(tool, args);
        if (tool == "adb") return RunAdb(args);
        if (tool == "scrcpy") return await RunScrcpyAsync(args);
        Console.Error.WriteLine("qa fake: unsupported tool name: " + tool);
        return 2;
    }

    private static void Record(string tool, string[] args)
    {
        var path = Env("FANCYADBMIRROR_QA_LOG");
        if (path.Length == 0) return;
        var line = JsonSerializer.Serialize(new
        {
            tool,
            args,
            adbEnv = Env("ADB"),
            exe = Environment.ProcessPath ?? "",
            pid = Environment.ProcessId,
        }) + "\n";
        var bytes = new UTF8Encoding(false).GetBytes(line);
        for (var attempt = 0; attempt < 50; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush();
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(20);
            }
        }
    }

    private static State ReadState()
    {
        var path = Env("FANCYADBMIRROR_QA_STATE");
        if (path.Length == 0 || !File.Exists(path)) return new State();
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(fs, Encoding.UTF8);
                return JsonSerializer.Deserialize<State>(reader.ReadToEnd(), Json) ?? new State();
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                Thread.Sleep(15);
            }
        }
        return new State();
    }

    private static string VersionMode()
    {
        var mode = Env("FANCYADBMIRROR_QA_VERSION_MODE");
        if (mode.Length == 0) mode = "ok";
        var match = Env("FANCYADBMIRROR_QA_VERSION_MATCH");
        if (match.Length > 0 && !(Environment.ProcessPath ?? "").Contains(match, StringComparison.OrdinalIgnoreCase))
            mode = "ok";
        return mode;
    }

    private static Device? FindDevice(State state, string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return null;
        return state.Devices.FirstOrDefault(d => string.Equals(d.Serial, serial, StringComparison.OrdinalIgnoreCase));
    }

    private static Dictionary<string, string> BuildProps(Device? device)
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        if (device?.Props is not null)
            foreach (var pair in device.Props) props[pair.Key] = pair.Value;
        var model = string.IsNullOrWhiteSpace(device?.Model) ? "QaPhone" : device!.Model!.Trim();
        var display = model.Replace('_', ' ');
        void Add(string key, string value) { if (!props.ContainsKey(key)) props[key] = value; }
        Add("ro.product.model", model.Replace(' ', '_'));
        Add("ro.product.marketname", display);
        Add("ro.product.brand", "QA");
        Add("ro.product.manufacturer", "QA");
        Add("ro.product.name", model.Replace(' ', '_').ToLowerInvariant());
        return props;
    }

    private static int RunAdb(string[] args)
    {
        string? selectedSerial = null;
        var idx = 0;
        if (args.Length >= 2 && args[0] == "-s")
        {
            selectedSerial = args[1];
            idx = 2;
        }
        var cmd = idx < args.Length ? args[idx] : "";
        if (cmd == "shell")
        {
            var sub = idx + 1 < args.Length ? args[idx + 1] : "";
            var state = ReadState();
            var device = FindDevice(state, selectedSerial);
            if (sub == "getprop")
            {
                var props = BuildProps(device);
                if (idx + 2 < args.Length)
                {
                    var key = args[idx + 2];
                    if (props.TryGetValue(key, out var value)) Console.WriteLine(value);
                    return 0;
                }
                foreach (var pair in props.OrderBy(p => p.Key, StringComparer.Ordinal))
                    Console.WriteLine($"[{pair.Key}]: [{pair.Value}]");
                return 0;
            }
            if (sub == "dumpsys" && idx + 2 < args.Length && args[idx + 2] == "battery")
            {
                var level = device?.BatteryLevel ?? 80;
                var status = device?.BatteryStatus ?? 3;
                Console.WriteLine("Current Battery Service state:");
                Console.WriteLine("  AC powered: false");
                Console.WriteLine("  USB powered: true");
                Console.WriteLine("  Wireless powered: false");
                Console.WriteLine($"  status: {status}");
                Console.WriteLine("  health: 2");
                Console.WriteLine("  present: true");
                Console.WriteLine($"  level: {level}");
                Console.WriteLine("  scale: 100");
                Console.WriteLine("  voltage: 4000");
                Console.WriteLine("  temperature: 300");
                Console.WriteLine("  technology: Li-ion");
                return 0;
            }
        }
        if (cmd == "version")
        {
            var mode = VersionMode();
            if (mode == "fail")
            {
                Console.Error.WriteLine("qa fake: version check failed");
                return 1;
            }
            if (mode == "empty") return 0;
            if (mode == "garbage")
            {
                Console.WriteLine("hello from not-a-tool");
                return 0;
            }
            Console.WriteLine("Android Debug Bridge version 1.0.41");
            Console.WriteLine("Version 37.0.4-qa-fake");
            return 0;
        }
        if (cmd == "devices")
        {
            var state = ReadState();
            Console.WriteLine("List of devices attached");
            var index = 1;
            foreach (var d in state.Devices)
            {
                var serial = string.IsNullOrWhiteSpace(d.Serial) ? "UNKNOWN" : d.Serial.Trim();
                var devState = string.IsNullOrWhiteSpace(d.State) ? "device" : d.State.Trim();
                var line = $"{serial}   {devState}";
                if (devState == "device")
                {
                    var model = (string.IsNullOrWhiteSpace(d.Model) ? "QaPhone" : d.Model!.Trim()).Replace(' ', '_');
                    line += $" product:qa model:{model} device:qa";
                }
                line += $" transport_id:{index++}";
                Console.WriteLine(line);
            }
            Console.WriteLine();
            return 0;
        }
        Console.Error.WriteLine("qa fake adb: unsupported command: " + cmd);
        return 1;
    }

    private static async Task<int> RunScrcpyAsync(string[] args)
    {
        if (args.Contains("--version"))
        {
            var mode = VersionMode();
            if (mode == "fail")
            {
                Console.Error.WriteLine("qa fake: version check failed");
                return 1;
            }
            if (mode == "empty") return 0;
            if (mode == "garbage")
            {
                Console.WriteLine("hello from not-a-tool");
                return 0;
            }
            Console.WriteLine("scrcpy 5.1 <https://github.com/Genymobile/scrcpy>");
            return 0;
        }
        var state = ReadState();
        if (state.ScrcpyMode == "fail")
        {
            Console.Error.WriteLine("ERROR: Could not find any ADB device");
            return 1;
        }
        if (state.ScrcpyMode.StartsWith("exit-after-", StringComparison.Ordinal))
        {
            if (int.TryParse(state.ScrcpyMode["exit-after-".Length..], out var ms) && ms >= 0)
            {
                await Task.Delay(ms);
                return 0;
            }
        }
        while (true) await Task.Delay(250);
    }
}

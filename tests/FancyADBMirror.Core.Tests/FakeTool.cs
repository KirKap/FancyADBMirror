using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FancyADBMirror.Core.Tests;

/// <summary>
/// Имитация adb.exe и scrcpy.exe для тестов и демонстрационных сценариев без устройства.
/// Поведение задаётся переменными среды, например FANCYADBMIRROR_FAKE_SCENARIO=pair-wrong.
/// </summary>
internal static class FakeTool
{
    public static async Task<int> RunAsync(string tool, string[] args)
    {
        try
        {
            if (tool == "adb") return await RunAdbAsync(args);
            if (tool == "scrcpy") return await RunScrcpyAsync(args);
            Console.Error.WriteLine("fake: unknown tool " + tool);
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("fake error: " + ex.Message);
            return 3;
        }
    }

    private static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? string.Empty;

    private static void RecordArgs(string tool, string[] args)
    {
        var path = Env("FANCYADBMIRROR_FAKE_ARGS_OUT");
        if (path.Length == 0) return;
        var node = new JsonObject
        {
            ["tool"] = tool,
            ["args"] = new JsonArray(args.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()),
            ["adbEnv"] = Env("ADB"),
            ["pid"] = Environment.ProcessId,
        };
        lock (typeof(FakeTool))
        {
            File.AppendAllText(path, node.ToJsonString() + "\n", new UTF8Encoding(false));
        }
    }

    private static async Task<int> RunAdbAsync(string[] args)
    {
        RecordArgs("adb", args);
        var scenario = Env("FANCYADBMIRROR_FAKE_SCENARIO");
        var statePath = Env("FANCYADBMIRROR_FAKE_STATE");
        var cmd = args.Length > 0 ? args[0] : string.Empty;

        if (cmd == "-s" && args.Length >= 2)
        {
            if (args.Contains("shell") && args.Contains("dumpsys") && args.Contains("battery"))
            {
                if (scenario == "battery-hang") { await Task.Delay(TimeSpan.FromSeconds(20)); return 0; }
                var spec = Env("FANCYADBMIRROR_FAKE_BATTERY");
                if (spec.Length == 0 && statePath.Length > 0 && File.Exists(statePath)) spec = ReadState(statePath).Battery ?? string.Empty;
                if (spec.Length == 0 || spec == "fail") { Console.Error.WriteLine("error: device offline"); return 1; }
                foreach (var part in spec.Split(';', StringSplitOptions.RemoveEmptyEntries)) Console.WriteLine(part.Trim());
                return 0;
            }
            if (args.Length >= 4 && args[2] == "shell")
            {
                var command = string.Join(" ", args.Skip(3));
                return await RunFakeShellAsync(command);
            }
            Console.Error.WriteLine("fake adb: unsupported -s command");
            return 1;
        }

        if (cmd == "version")
        {
            if (scenario == "version-fail") { Console.Error.WriteLine("not an adb"); return 1; }
            Console.WriteLine("Android Debug Bridge version 1.0.41");
            Console.WriteLine("Version 37.0.4-fake");
            return 0;
        }

        if (cmd == "devices")
        {
            if (scenario == "devices-hang") { await Task.Delay(TimeSpan.FromSeconds(20)); return 0; }
            if (scenario == "devices-error") { Console.Error.WriteLine("error: cannot connect to daemon at tcp:5037: Connection refused"); return 1; }
            if (scenario == "devices-garbage") { Console.WriteLine("hello"); return 0; }
            if (statePath.Length > 0 && File.Exists(statePath))
            {
                var state = ReadState(statePath);
                Console.WriteLine("List of devices attached");
                var id = 1;
                foreach (var d in state.Devices)
                {
                    var line = $"{d.Serial}   {d.State}";
                    if (!string.IsNullOrEmpty(d.Model)) line += $" product:fake model:{d.Model.Replace(' ', '_')} device:fake";
                    line += $" transport_id:{id++}";
                    Console.WriteLine(line);
                }
                Console.WriteLine();
                return 0;
            }
            return await DevicesScenarioAsync(scenario);
        }

        if (cmd == "pair")
        {
            if (scenario == "pair-hang") { await Task.Delay(TimeSpan.FromSeconds(20)); return 0; }
            var address = args.Length > 1 ? args[1] : "?";
            var code = await Console.In.ReadLineAsync() ?? string.Empty;
            var stdinOut = Env("FANCYADBMIRROR_FAKE_STDIN_OUT");
            if (stdinOut.Length > 0) File.WriteAllText(stdinOut, code, new UTF8Encoding(false));

            var pairMode = scenario;
            if (statePath.Length > 0 && File.Exists(statePath)) pairMode = ReadState(statePath).Pair;
            if (pairMode == "pair-echo")
            {
                Console.WriteLine($"Failed: code {code} rejected");
                return 1;
            }
            if (pairMode == "pair-wrong" || pairMode == "wrong")
            {
                Console.WriteLine("Failed: Wrong password or connection was dropped.");
                return 1;
            }
            Console.WriteLine("Enter pairing code: Successfully paired to " + address + " [guid=adb-fake]");
            return 0;
        }

        if (cmd == "connect")
        {
            if (scenario == "connect-hang") { await Task.Delay(TimeSpan.FromSeconds(20)); return 0; }
            var address = args.Length > 1 ? args[1] : "?";
            if (statePath.Length > 0 && File.Exists(statePath))
            {
                var state = ReadState(statePath);
                if (state.ConnectFail || scenario == "connect-fail")
                {
                    Console.WriteLine($"failed to connect to '{address}': Connection refused");
                    return 0;
                }
                if (!state.Devices.Any(d => d.Serial == address))
                    state.Devices.Add(new FakeDevice { Serial = address, State = "device", Model = state.ConnectModel, Manual = true });
                WriteState(statePath, state);
                Console.WriteLine("connected to " + address);
                return 0;
            }
            if (scenario == "connect-fail")
            {
                Console.WriteLine($"failed to connect to '{address}': Connection refused");
                return 0;
            }
            var parts = address.Split(':');
            Console.WriteLine($"{parts[0]} {parts[1]}");
            Console.WriteLine("connected to " + address);
            return 0;
        }

        if (cmd == "disconnect")
        {
            var address = args.Length > 1 ? args[1] : "?";
            if (statePath.Length > 0 && File.Exists(statePath))
            {
                var state = ReadState(statePath);
                var removed = state.Devices.RemoveAll(d => d.Serial == address);
                WriteState(statePath, state);
                if (removed == 0 && scenario == "disconnect-missing")
                {
                    Console.WriteLine($"error: no such device '{address}'");
                    return 1;
                }
                Console.WriteLine("disconnected " + address);
                return 0;
            }
            if (scenario == "disconnect-missing")
            {
                Console.WriteLine($"error: no such device '{address}'");
                return 1;
            }
            Console.WriteLine("disconnected " + address);
            return 0;
        }

        Console.Error.WriteLine("fake adb: unsupported command " + cmd);
        return 1;
    }

    private static async Task<int> RunFakeShellAsync(string command)
    {
        var mode = Env("FANCYADBMIRROR_FAKE_SHELL");
        if (mode.Length == 0) mode = "ok";
        var delay = int.TryParse(Env("FANCYADBMIRROR_FAKE_SHELL_DELAY_MS"), out var d) && d >= 0 ? d : 180;
        var statePath = Env("FANCYADBMIRROR_FAKE_STATE");
        if (statePath.Length > 0 && File.Exists(statePath))
        {
            var state = ReadState(statePath);
            if (!string.IsNullOrWhiteSpace(state.Shell)) mode = state.Shell;
            if (state.ShellDelayMs > 0) delay = state.ShellDelayMs;
        }
        switch (mode)
        {
            case "ok":
                Console.WriteLine("ok: " + command);
                return 0;
            case "stderr-ok":
                Console.WriteLine("stdout line");
                Console.Error.WriteLine("warning: fake stderr");
                return 0;
            case "fail-127":
                Console.Error.WriteLine("/system/bin/sh: wmx: not found");
                return 127;
            case "transport":
                Console.Error.WriteLine("error: device offline");
                return 1;
            case "progress":
                for (var i = 1; i <= 3; i++)
                {
                    Console.WriteLine("stream line " + i);
                    await Console.Out.FlushAsync();
                    if (i < 3) await Task.Delay(delay);
                }
                return 0;
            case "hang":
                Console.WriteLine("started");
                await Console.Out.FlushAsync();
                await Task.Delay(TimeSpan.FromSeconds(30));
                return 0;
            case "lines":
            {
                var count = int.TryParse(Env("FANCYADBMIRROR_FAKE_SHELL_LINES"), out var n) && n > 0 ? n : 5000;
                for (var i = 1; i <= count; i++) Console.WriteLine("fake output line " + i);
                return 0;
            }
            case "bytes":
            {
                var total = int.TryParse(Env("FANCYADBMIRROR_FAKE_SHELL_BYTES"), out var b) && b > 0 ? b : 5 * 1024 * 1024;
                var chunk = new string('x', 4096);
                for (var written = 0; written < total; written += chunk.Length)
                {
                    Console.Write(chunk);
                    if ((written / chunk.Length) % 64 == 0) await Console.Out.FlushAsync();
                }
                return 0;
            }
            default:
                Console.Error.WriteLine("fake shell: unknown scenario " + mode);
                return 2;
        }
    }

    private static Task<int> DevicesScenarioAsync(string scenario)
    {
        switch (scenario)
        {
            case "empty":
                Console.WriteLine("List of devices attached");
                Console.WriteLine();
                return Task.FromResult(0);
            case "mixed":
            case "ready":
                Console.WriteLine("List of devices attached");
                Console.WriteLine("3A021FDE010042          device product:husky model:Pixel_8 device:husky transport_id:1");
                Console.WriteLine("192.168.1.24:37851      device product:gta9 model:Galaxy_Tab_S9 device:gta9 transport_id:2");
                Console.WriteLine("R58M1234XYZ             unauthorized usb:1-3 transport_id:3");
                Console.WriteLine();
                return Task.FromResult(0);
            case "wifi-only":
                Console.WriteLine("List of devices attached");
                Console.WriteLine("192.168.1.24:37851      device product:gta9 model:Galaxy_Tab_S9 device:gta9 transport_id:2");
                Console.WriteLine();
                return Task.FromResult(0);
            case "usb-only":
                Console.WriteLine("List of devices attached");
                Console.WriteLine("3A021FDE010042          device product:husky model:Pixel_8 device:husky transport_id:1");
                Console.WriteLine();
                return Task.FromResult(0);
            case "two-usb":
                Console.WriteLine("List of devices attached");
                Console.WriteLine("R58M1234XYZ             device product:a model:Pixel_8 device:a transport_id:1");
                Console.WriteLine("3A021FDE010042          device product:a model:Pixel_8 device:a transport_id:2");
                Console.WriteLine();
                return Task.FromResult(0);
            case "unauthorized":
                Console.WriteLine("List of devices attached");
                Console.WriteLine("R58M1234XYZ             unauthorized usb:1-3 transport_id:3");
                Console.WriteLine();
                return Task.FromResult(0);
            case "offline":
                Console.WriteLine("List of devices attached");
                Console.WriteLine("192.168.1.24:37851      offline transport_id:2");
                Console.WriteLine();
                return Task.FromResult(0);
            case "unauth-offline":
                Console.WriteLine("List of devices attached");
                Console.WriteLine("R58M1234XYZ             unauthorized usb:1-3 transport_id:3");
                Console.WriteLine("192.168.1.24:37851      offline transport_id:2");
                Console.WriteLine();
                return Task.FromResult(0);
            default:
                Console.WriteLine("List of devices attached");
                Console.WriteLine();
                return Task.FromResult(0);
        }
    }

    private static async Task<int> RunScrcpyAsync(string[] args)
    {
        RecordArgs("scrcpy", args);
        if (args.Contains("--version"))
        {
            Console.WriteLine("scrcpy 5.1 <https://github.com/Genymobile/scrcpy>");
            return 0;
        }

        var mode = Env("FANCYADBMIRROR_FAKE_SCRCPY_SCENARIO");
        if (mode.Length == 0) mode = "run";

        if (mode == "window") return await RunFakeScrcpyWindowAsync(args);
        if (mode == "exit0") return 0;
        if (mode == "fail")
        {
            Console.Error.WriteLine("ERROR: Could not find any ADB device");
            return 1;
        }
        if (mode == "unauthorized")
        {
            Console.Error.WriteLine("adb: device unauthorized.");
            Console.Error.WriteLine("This adb server's $ADB_VENDOR_KEYS is not set");
            return 1;
        }

        // «closed-after-1500» — окно закрыто пользователем; «lost-after-1200» — обрыв связи с ошибкой.
        if (mode.StartsWith("closed-after-", StringComparison.Ordinal) || mode.StartsWith("lost-after-", StringComparison.Ordinal))
        {
            var dash = mode.LastIndexOf('-');
            if (int.TryParse(mode[(dash + 1)..], out var ms))
            {
                await Task.Delay(ms);
                if (mode.StartsWith("lost", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("ERROR: Device disconnected");
                    return 1;
                }
                return 0;
            }
        }

        // Обычный «живой» режим: окно висит, пока его не остановят.
        while (true) await Task.Delay(200);
    }

    private delegate IntPtr FakeWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public int ptX, ptY;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern bool GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")]
    private static extern bool UpdateWindow(IntPtr hWnd);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    private static FakeWndProc? _fakeWndProc;

    private static string ArgValue(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == name && i + 1 < args.Length) return args[i + 1];
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase)) return args[i][(name.Length + 1)..];
        }
        return string.Empty;
    }

    private static int ArgInt(string[] args, string name, int fallback) =>
        int.TryParse(ArgValue(args, name), out var value) ? value : fallback;

    private static IntPtr FakeWndProcImpl(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == 0x0002) // WM_DESTROY
        {
            PostQuitMessage(0);
            return IntPtr.Zero;
        }
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private static async Task<int> RunFakeScrcpyWindowAsync(string[] args)
    {
        await Task.Yield();
        var title = ArgValue(args, "--window-title");
        if (title.Length == 0) title = "FancyADBMirror — fake scrcpy";
        var x = ArgInt(args, "--window-x", 120);
        var y = ArgInt(args, "--window-y", 90);
        var w = ArgInt(args, "--window-width", 420);
        var h = ArgInt(args, "--window-height", 640);
        if (w < 160) w = 160;
        if (h < 160) h = 160;
        var className = "FancyFakeScrcpy" + Environment.ProcessId;
        _fakeWndProc = FakeWndProcImpl;
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_fakeWndProc),
            hInstance = GetModuleHandle(null),
            lpszClassName = className,
        };
        RegisterClassEx(ref wc);
        const uint style = 0x00CF0000 | 0x10000000; // WS_OVERLAPPEDWINDOW | WS_VISIBLE
        var hwnd = CreateWindowEx(0, className, title, style, x, y, w, h, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
        {
            Console.Error.WriteLine("fake scrcpy window: CreateWindowEx failed");
            return 1;
        }
        ShowWindow(hwnd, 5);
        UpdateWindow(hwnd);
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0))
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
        return 0;
    }

    public sealed class FakeState
    {
        public List<FakeDevice> Devices { get; set; } = new();
        public string Pair { get; set; } = "ok";
        public bool ConnectFail { get; set; }
        public string ConnectModel { get; set; } = "Pixel 8";
        public string? Battery { get; set; }
        public string? Shell { get; set; }
        public int ShellDelayMs { get; set; }
    }

    public sealed class FakeDevice
    {
        public string Serial { get; set; } = "";
        public string State { get; set; } = "device";
        public string? Model { get; set; }
        public bool Manual { get; set; }
    }

    private static readonly JsonSerializerOptions StateJson = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private static FakeState ReadState(string path)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(fs, Encoding.UTF8);
                return JsonSerializer.Deserialize<FakeState>(reader.ReadToEnd(), StateJson) ?? new FakeState();
            }
            catch (Exception ex)
            {
                Thread.Sleep(15);
            }
        }
        return new FakeState();
    }

    private static void WriteState(string path, FakeState state)
    {
        var json = JsonSerializer.Serialize(state, StateJson);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                var tmp = path + "." + Environment.ProcessId + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                File.Move(tmp, path, true);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(15);
            }
        }
    }
}

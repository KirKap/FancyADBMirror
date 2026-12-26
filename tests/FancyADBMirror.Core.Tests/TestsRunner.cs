using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FancyADBMirror.Core.Tests;

internal static class TestsRunner
{
    private static readonly List<(string Name, Func<Task> Run)> All = new()
    {
        ("Валидатор ввода", TestValidator),
        ("Разбор списка adb devices -l", TestParseDevices),
        ("ADB: список устройств через процесс", TestAdbList),
        ("ADB: сопряжение (код только через stdin)", TestAdbPair),
        ("ADB: connect / disconnect", TestAdbConnectDisconnect),
        ("ADB: состояние и чужие соединения", TestAdbStateFlow),
        ("Поиск инструментов", TestToolLocator),
        ("Автоустановка инструментов: загрузка, проверка, отмена и ошибки", TestToolInstaller),
        ("Автозапуск при входе в Windows", TestAutostart),
        ("Транспорт ADB и выбор телефона", TestAdbTransportAndSelection),
        ("Аргументы scrcpy", TestScrcpyArguments),
        ("scrcpy: ошибки запуска и восстановление", TestScrcpyFailures),
        ("scrcpy: запуск, остановка, чужой процесс", TestScrcpyLifecycle),
        ("scrcpy: закрытие окна и обрыв", TestScrcpyEvents),
        ("Настройки: сохранение и устойчивость", TestSettings),
        ("Заряд: парсинг и adb shell dumpsys battery", TestBattery),
        ("Политика одного телефона", TestPhonePolicy),
        ("Локализация: полнота RU/EN", TestLocalization),
        ("Терминал: shell-команда, стриминг, отмена, лимиты и история", TestTerminalCore),
        ("Терминал: сохранённые команды, DPAPI и локальное хранилище", TestSavedCommands),
        ("Геометрия окон: сериализация, clamp и аргументы scrcpy", TestWindowGeometry),
        ("Один экземпляр приложения", TestSingleInstance),
    };

    public static async Task<int> RunAsync()
    {
        FakeEnv.Setup();
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine($"Тесты FancyADBMirror.Core: {All.Count}");
        var failedTests = 0;
        foreach (var (name, run) in All)
        {
            var before = Check.Failures.Count;
            var sw = Stopwatch.StartNew();
            try
            {
                await run();
            }
            catch (Exception ex)
            {
                Check.Failures.Add($"{name}: исключение {ex.GetType().Name}: {ex.Message}");
                Console.WriteLine($"  EXCEPTION in {name}: {ex}");
            }
            sw.Stop();
            var ok = Check.Failures.Count == before;
            if (!ok) failedTests++;
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name} ({sw.ElapsedMilliseconds} мс)");
        }
        Console.WriteLine($"Проверок: {Check.Passed}, провалов: {Check.Failures.Count}, тестов с ошибками: {failedTests}");
        try { Directory.Delete(FakeEnv.WorkDir, true); } catch { }
        return failedTests == 0 ? 0 : 1;
    }

    private static Task TestValidator()
    {
        foreach (var h in new[] { "192.168.0.57", "10.0.0.1", "0.0.0.0", "255.255.255.255", "phone.local", "localhost", "my-phone.example.com" })
            Check.True(InputValidator.IsValidHost(h), $"хост допустим: {h}");
        foreach (var h in new[] { "", "192.168.1", "256.1.1.1", "1.2.3.4.5", "01.2.3.4", "-evil", "a b", "192.168.1.5:5555", "http://x", "a..b", "a-", "-a", "1.2.3.4 ", "адрес" })
            Check.False(InputValidator.IsValidHost(h), $"хост недопустим: «{h}»");

        foreach (var p in new[] { "1", "5555", "37000", "65535" })
            Check.True(InputValidator.IsValidPort(p, out _), $"порт допустим: {p}");
        foreach (var p in new[] { "", "0", "65536", "05555", "-1", "abc", "123456", " 5555", "5 5" })
            Check.False(InputValidator.IsValidPort(p, out _), $"порт недопустим: «{p}»");

        Check.True(InputValidator.IsValidPairingCode("042618"), "код с ведущим нулём");
        Check.True(InputValidator.IsValidPairingCode("123456"), "код 123456");
        foreach (var c in new[] { "", "12345", "1234567", "abcdef", "12345a", " 123456", "123456\n" })
            Check.False(InputValidator.IsValidPairingCode(c), $"код недопустим: «{c}»");

        Check.True(InputValidator.TrySplitHostPort("192.168.1.24:37851", out var host, out var port) && host == "192.168.1.24" && port == "37851", "вставка ip:port");
        Check.True(InputValidator.TrySplitHostPort("192.168.1.24:99999", out host, out port) && host == "192.168.1.24" && port == "99999", "вставка ip:невалидный порт делится");
        Check.False(InputValidator.TrySplitHostPort("192.168.1.24", out _, out _), "без порта не делится");
        Check.False(InputValidator.TrySplitHostPort("a:b:c", out _, out _), "два двоеточия не делятся");
        Check.False(InputValidator.TrySplitHostPort("192.168.1.24:", out _, out _), "пустой порт не делится");

        foreach (var s in new[] { "192.168.0.57:32777", "R58M1234", "emulator-5554", "adb-R58M._-x" })
            Check.True(InputValidator.TryValidateSerial(s, out _), $"серийный номер допустим: {s}");
        foreach (var s in new[] { "", "-s", "a b", "a;b", "--serial", "a/b", "a\nb" })
            Check.False(InputValidator.TryValidateSerial(s, out _), $"серийный номер недопустим: «{s}»");
        return Task.CompletedTask;
    }

    private static Task TestParseDevices()
    {
        const string output = """
            * daemon not running; starting now at tcp:5037
            * daemon started successfully
            List of devices attached
            3A021FDE010042          device product:husky model:Pixel_8 device:husky transport_id:1
            192.168.1.24:37851      device usb:1-1 product:gta9 model:Galaxy_Tab_S9 device:gta9 transport_id:2
            R58M1234XYZ             unauthorized usb:1-3 transport_id:3
            192.168.0.57:32777      offline transport_id:6
            ????????????            no permissions (user in plugdev group; are your udev rules wrong?); see [http://developer.android.com/tools/device.html]
            emulator-5554           recovery transport_id:7

            """;
        var list = AdbClient.ParseDevices(output);
        Check.Equal(6, list.Count, "количество устройств");
        Check.Equal("3A021FDE010042", list[0].Serial, "serial USB");
        Check.Equal(DeviceState.Online, list[0].State, "USB online");
        Check.Equal("Pixel_8", list[0].Model, "model");
        Check.Equal("1", list[0].TransportId, "transport_id");
        Check.False(list[0].IsNetwork, "USB не сеть");
        Check.True(list[1].IsNetwork, "Wi-Fi — сеть");
        Check.Equal("192.168.1.24:37851", list[1].Serial, "serial Wi-Fi");
        Check.Equal(DeviceState.Unauthorized, list[2].State, "unauthorized");
        Check.Equal(DeviceState.Offline, list[3].State, "offline");
        Check.Equal(DeviceState.NoPermissions, list[4].State, "no permissions");
        Check.Equal(DeviceState.Recovery, list[5].State, "recovery");
        Check.Equal("Pixel 8", list[0].DisplayName, "отображаемое имя: подчёркивания модели заменены пробелами");
        Check.Equal(0, AdbClient.ParseDevices("List of devices attached\n\n").Count, "пустой список");
        return Task.CompletedTask;
    }

    private static async Task TestAdbList()
    {
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "empty"))
        {
            var q = await new AdbClient(FakeEnv.AdbPath).ListDevicesAsync();
            Check.True(q.Ok, "пустой список — успех");
            Check.Equal(0, q.Devices.Count, "пустой список пуст");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "mixed"))
        {
            var q = await new AdbClient(FakeEnv.AdbPath).ListDevicesAsync();
            Check.True(q.Ok, "смешанный список — успех");
            Check.Equal(3, q.Devices.Count, "три устройства");
            Check.Equal("Pixel_8", q.Devices[0].Model, "модель");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "devices-error"))
        {
            var q = await new AdbClient(FakeEnv.AdbPath).ListDevicesAsync();
            Check.False(q.Ok, "ошибка adb");
            Check.Equal(AdbListError.ProcessFailed, q.ErrorKind, "код ошибки ProcessFailed");
            Check.Contains("cannot connect to daemon", q.ErrorDetail, "текст ошибки adb");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "devices-garbage"))
        {
            var q = await new AdbClient(FakeEnv.AdbPath).ListDevicesAsync();
            Check.False(q.Ok, "неожиданный вывод — ошибка");
            Check.Equal(AdbListError.Unexpected, q.ErrorKind, "код ошибки Unexpected");
            Check.Contains("hello", q.ErrorDetail, "текст неожиданного ответа в ошибке");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "devices-hang"))
        {
            var sw = Stopwatch.StartNew();
            var q = await new AdbClient(FakeEnv.AdbPath) { ListTimeout = TimeSpan.FromMilliseconds(400) }.ListDevicesAsync();
            sw.Stop();
            Check.False(q.Ok, "таймаут списка — ошибка");
            Check.Equal(AdbListError.Timeout, q.ErrorKind, "код ошибки Timeout");
            Check.True(sw.ElapsedMilliseconds < 4000, $"таймаут сработал быстро ({sw.ElapsedMilliseconds} мс)");
        }
        var missing = await new AdbClient(Path.Combine(FakeEnv.WorkDir, "no-such-adb.exe")).ListDevicesAsync();
        Check.False(missing.Ok, "отсутствующий adb — ошибка");
        Check.Equal(AdbListError.StartFailed, missing.ErrorKind, "код ошибки StartFailed");
    }

    private static async Task TestAdbPair()
    {
        var argsOut = Path.Combine(FakeEnv.WorkDir, "pair-args.jsonl");
        var stdinOut = Path.Combine(FakeEnv.WorkDir, "pair-stdin.txt");
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "pair-ok").Set("FANCYADBMIRROR_FAKE_ARGS_OUT", argsOut).Set("FANCYADBMIRROR_FAKE_STDIN_OUT", stdinOut))
        {
            var r = await new AdbClient(FakeEnv.AdbPath) { PairTimeout = TimeSpan.FromSeconds(5) }.PairAsync("192.168.1.24", "41289", "042618");
            Check.Equal(OperationOutcome.Success, r.Outcome, "сопряжение успешно");
            Check.Equal("042618", File.ReadAllText(stdinOut).Trim(), "код передан через stdin с ведущим нулём");
            var argsText = File.ReadAllText(argsOut);
            Check.Contains("\"pair\"", argsText, "команда pair");
            Check.Contains("192.168.1.24:41289", argsText, "адрес сопряжения в аргументах");
            Check.NotContains("042618", argsText, "кода нет в аргументах процесса");
            var last = FakeEnv.ReadArgs(argsOut).Last();
            Check.Equal(2, last.GetProperty("args").GetArrayLength(), "у adb pair ровно два аргумента");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "pair-wrong").Set("FANCYADBMIRROR_FAKE_STDIN_OUT", stdinOut))
        {
            var r = await new AdbClient(FakeEnv.AdbPath).PairAsync("192.168.1.24", "41289", "042618");
            Check.Equal(OperationOutcome.Rejected, r.Outcome, "неверный код — отказ");
            Check.Contains("Failed: Wrong password", r.Detail, "технические подробности сохранены");
            Check.NotContains("042618", r.Detail ?? "", "код не попал в сообщения");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "pair-echo").Set("FANCYADBMIRROR_FAKE_STDIN_OUT", stdinOut))
        {
            var r = await new AdbClient(FakeEnv.AdbPath).PairAsync("192.168.1.24", "41289", "654321");
            Check.Equal(OperationOutcome.Rejected, r.Outcome, "эхо кода — отказ");
            Check.NotContains("654321", r.Detail ?? "", "код вычищен из подробностей");
            Check.Contains("••••••", r.Detail, "код заменён маскировкой");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "pair-hang"))
        {
            var sw = Stopwatch.StartNew();
            var r = await new AdbClient(FakeEnv.AdbPath) { PairTimeout = TimeSpan.FromMilliseconds(500) }.PairAsync("192.168.1.24", "41289", "042618");
            sw.Stop();
            Check.Equal(OperationOutcome.Timeout, r.Outcome, "таймаут сопряжения — отказ");
            Check.True(sw.ElapsedMilliseconds < 4000, $"таймаут сопряжения быстро ({sw.ElapsedMilliseconds} мс)");
        }
        var slowSw = Stopwatch.StartNew();
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "pair-ok"))
        {
            var adb = new AdbClient(FakeEnv.AdbPath);
            var badHost = await adb.PairAsync("bad host", "41289", "042618");
            var badPort = await adb.PairAsync("192.168.1.24", "70000", "042618");
            var badCode = await adb.PairAsync("192.168.1.24", "41289", "12ab");
            Check.Equal(OperationOutcome.InvalidHost, badHost.Outcome, "ошибка IP");
            Check.Equal(OperationOutcome.InvalidPort, badPort.Outcome, "ошибка порта");
            Check.Equal(OperationOutcome.InvalidCode, badCode.Outcome, "ошибка кода");
        }
        Check.True(slowSw.ElapsedMilliseconds < 1500, "невалидные данные не запускают adb");
    }

    private static async Task TestAdbConnectDisconnect()
    {
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "connect-ok"))
        {
            var r = await new AdbClient(FakeEnv.AdbPath).ConnectAsync("192.168.1.24", "37851");
            Check.Equal(OperationOutcome.Success, r.Outcome, "connect успешно");
        }
        var argsOut = Path.Combine(FakeEnv.WorkDir, "connect-args.jsonl");
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "connect-fail").Set("FANCYADBMIRROR_FAKE_ARGS_OUT", argsOut))
        {
            var r = await new AdbClient(FakeEnv.AdbPath).ConnectAsync("192.168.1.24", "37851");
            Check.Equal(OperationOutcome.Rejected, r.Outcome, "connect отказ");
            Check.Contains("Connection refused", r.Detail, "детали connect");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "connect-hang"))
        {
            var sw = Stopwatch.StartNew();
            var r = await new AdbClient(FakeEnv.AdbPath) { ConnectTimeout = TimeSpan.FromMilliseconds(400) }.ConnectAsync("192.168.1.24", "37851");
            sw.Stop();
            Check.Equal(OperationOutcome.Timeout, r.Outcome, "таймаут connect");
            Check.True(sw.ElapsedMilliseconds < 4000, $"таймаут connect быстро ({sw.ElapsedMilliseconds} мс)");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "disconnect-ok").Set("FANCYADBMIRROR_FAKE_ARGS_OUT", argsOut))
        {
            var r = await new AdbClient(FakeEnv.AdbPath).DisconnectAsync("192.168.1.24", "37851");
            Check.Equal(OperationOutcome.Success, r.Outcome, "disconnect успешно");
            var last = FakeEnv.ReadArgs(argsOut).Last();
            var a = last.GetProperty("args").EnumerateArray().Select(x => x.GetString()).ToArray();
            Check.Equal(2, a.Length, "disconnect: два аргумента");
            Check.Equal("disconnect", a[0], "disconnect: команда");
            Check.Equal("192.168.1.24:37851", a[1], "disconnect: только свой адрес");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "disconnect-missing"))
        {
            var r = await new AdbClient(FakeEnv.AdbPath).DisconnectAsync("192.168.1.24", "37851");
            Check.Equal(OperationOutcome.Rejected, r.Outcome, "disconnect отсутствующего — отказ");
            Check.Contains("no such device", r.Detail, "детали disconnect");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "connect-ok"))
        {
            var adb = new AdbClient(FakeEnv.AdbPath);
            var bad = await adb.ConnectAsync("192.168.1.24", "0");
            Check.Equal(OperationOutcome.InvalidPort, bad.Outcome, "connect с портом 0 отклонён");
            var d = await adb.DisconnectAsync("-rf", "5555");
            Check.Equal(OperationOutcome.InvalidHost, d.Outcome, "disconnect с инъекцией отклонён");
        }
    }

    private static async Task TestAdbStateFlow()
    {
        var statePath = Path.Combine(FakeEnv.WorkDir, "state.json");
        File.WriteAllText(statePath, """
            { "devices": [ { "serial": "FOREIGN123", "state": "device", "model": "Other Phone" } ], "pair": "ok", "connectFail": false, "connectModel": "Galaxy Tab S9" }
            """);
        using var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "state").Set("FANCYADBMIRROR_FAKE_STATE", statePath);
        var adb = new AdbClient(FakeEnv.AdbPath);

        var before = await adb.ListDevicesAsync();
        Check.True(before.Ok && before.Devices.Count == 1 && before.Devices[0].Serial == "FOREIGN123", "до подключения видно чужое соединение");

        var connected = await adb.ConnectAsync("192.168.1.24", "37851");
        Check.True(connected.Success, "connect добавил устройство");
        var afterConnect = await adb.ListDevicesAsync();
        Check.Equal(2, afterConnect.Devices.Count, "после connect два устройства");
        Check.True(afterConnect.Devices.Any(d => d.Serial == "192.168.1.24:37851" && d.IsReady && d.Model == "Galaxy_Tab_S9"), "новое Wi-Fi устройство готово");

        var paired = await adb.PairAsync("192.168.1.24", "37000", "123456");
        Check.True(paired.Success, "сопряжение в состоянии state");

        var disconnected = await adb.DisconnectAsync("192.168.1.24", "37851");
        Check.True(disconnected.Success, "disconnect своего Wi-Fi");
        var afterDisconnect = await adb.ListDevicesAsync();
        Check.Equal(1, afterDisconnect.Devices.Count, "после disconnect остаётся одно устройство");
        Check.Equal("FOREIGN123", afterDisconnect.Devices[0].Serial, "чужое adb-соединение не разорвано");

        File.WriteAllText(statePath, """
            { "devices": [], "pair": "ok", "connectFail": true, "connectModel": "X" }
            """);
        var refused = await adb.ConnectAsync("192.168.1.24", "37851");
        Check.Equal(OperationOutcome.Rejected, refused.Outcome, "отказ подключения из состояния");
        var stillEmpty = await adb.ListDevicesAsync();
        Check.Equal(0, stillEmpty.Devices.Count, "при отказе устройство не добавилось");
    }

    private static async Task TestToolLocator()
    {
        var appDir = Path.Combine(FakeEnv.WorkDir, "app dir с пробелами");
        var toolsDir = Path.Combine(appDir, "tools", "scrcpy");
        Directory.CreateDirectory(toolsDir);
        foreach (var f in Directory.GetFiles(FakeEnv.FakeBinDir))
            File.Copy(f, Path.Combine(toolsDir, Path.GetFileName(f)), true);
        File.Copy(FakeEnv.ScrcpyPath, Path.Combine(toolsDir, "scrcpy.exe"), true);
        var emptyLocal = Path.Combine(FakeEnv.WorkDir, "local-tools-empty");
        Directory.CreateDirectory(emptyLocal);
        using var env = FakeEnv.Scope();

        var adbAuto = await ToolLocator.ResolveAsync(ToolKind.Adb, null, appDir, emptyLocal);
        Check.True(!adbAuto.NotFound && adbAuto.Source == "auto", "adb найден рядом с exe");
        Check.Equal(Path.Combine(toolsDir, "adb.exe"), adbAuto.Path, "путь adb рядом с exe");
        Check.Equal("ADB 1.0.41", adbAuto.Version, "версия adb");
        Check.Equal(ToolError.None, adbAuto.Error, "нет ошибки у автонайденного adb");

        var scrcpyAuto = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, appDir, emptyLocal);
        Check.True(!scrcpyAuto.NotFound && scrcpyAuto.Source == "auto", "scrcpy найден рядом с exe");
        Check.Equal("scrcpy 5.1", scrcpyAuto.Version, "версия scrcpy");

        var manualBad = await ToolLocator.ResolveAsync(ToolKind.Adb, Path.Combine(appDir, "нет такого", "adb.exe"), appDir, emptyLocal);
        Check.True(manualBad.NotFound && manualBad.ManualInvalid, "неверный ручной путь помечен");
        Check.Equal(ToolError.ManualFileMissing, manualBad.Error, "код ошибки ManualFileMissing");

        var manualOk = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, Path.Combine(toolsDir, "scrcpy.exe"), appDir, emptyLocal);
        Check.True(!manualOk.NotFound && manualOk.Source == "manual" && manualOk.Version == "scrcpy 5.1", "ручной путь scrcpy принят");

        // Файл есть, но это не scrcpy: версия не определяется → ManualNotRunnable.
        var fakeAdbBroken = Path.Combine(appDir, "broken-adb.exe");
        File.Copy(Path.Combine(toolsDir, "adb.exe"), fakeAdbBroken, true);
        var broken = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, fakeAdbBroken, appDir, emptyLocal);
        Check.True(broken.NotFound && broken.Error == ToolError.ManualNotRunnable, "неверная программа для scrcpy помечена как ManualNotRunnable");

        // Посторонняя программа завершается с кодом 0, но не является adb: это не должно приниматься за успех.
        var wrongDir = MakeFakeBin(Path.Combine(FakeEnv.WorkDir, "wrong tool dir"), adb: false, scrcpy: false);
        var wrongPath = Path.Combine(wrongDir, "wrongtool.exe");
        File.Copy(FakeEnv.AdbPath, wrongPath, true);
        var wrongTool = await ToolLocator.ResolveAsync(ToolKind.Adb, wrongPath, appDir, emptyLocal);
        Check.True(wrongTool.NotFound && wrongTool.Error == ToolError.ManualNotRunnable, "exe с кодом 0 и чужим выводом отклонён");
        var wrongToolScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, wrongPath, appDir, emptyLocal);
        Check.True(wrongToolScrcpy.NotFound && wrongToolScrcpy.Error == ToolError.ManualNotRunnable, "чужая программа отклонена и для scrcpy");

        var oldPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            // Чистая машина: PATH только System32, рядом с exe и в LOCALAPPDATA инструментов нет.
            Environment.SetEnvironmentVariable("PATH", Environment.SystemDirectory);
            var cleanApp = Path.Combine(FakeEnv.WorkDir, "clean machine app");
            Directory.CreateDirectory(cleanApp);
            var cleanLocal = Path.Combine(FakeEnv.WorkDir, "clean machine local");
            Directory.CreateDirectory(cleanLocal);
            var cleanAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, cleanLocal);
            var cleanScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, cleanLocal);
            Check.True(cleanAdb.NotFound && cleanAdb.Error == ToolError.None && !cleanAdb.ManualInvalid, "чистая машина: adb не найден");
            Check.True(cleanScrcpy.NotFound && cleanScrcpy.Error == ToolError.None && !cleanScrcpy.ManualInvalid, "чистая машина: scrcpy не найден");

            // Только adb в PATH (путь с пробелами и в кавычках, как допускает PATH Windows).
            var onlyAdbDir = MakeFakeBin(Path.Combine(FakeEnv.WorkDir, "only adb path"), adb: true, scrcpy: false);
            Environment.SetEnvironmentVariable("PATH", "\"" + onlyAdbDir + "\"");
            var pathAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, cleanLocal);
            var pathNoScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, cleanLocal);
            Check.True(!pathAdb.NotFound && pathAdb.Path == Path.Combine(onlyAdbDir, "adb.exe"), "только adb: найден в PATH");
            Check.True(pathNoScrcpy.NotFound, "только adb: scrcpy отсутствует");

            // Только scrcpy в PATH.
            var onlyScrcpyDir = MakeFakeBin(Path.Combine(FakeEnv.WorkDir, "only scrcpy path"), adb: false, scrcpy: true);
            Environment.SetEnvironmentVariable("PATH", onlyScrcpyDir);
            var pathNoAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, cleanLocal);
            var pathScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, cleanLocal);
            Check.True(pathNoAdb.NotFound, "только scrcpy: adb отсутствует");
            Check.True(!pathScrcpy.NotFound && pathScrcpy.Path == Path.Combine(onlyScrcpyDir, "scrcpy.exe"), "только scrcpy: найден в PATH");

            // Оба инструмента доступны через PATH.
            var bothPath = MakeFakeBin(Path.Combine(FakeEnv.WorkDir, "both path"), adb: true, scrcpy: true);
            Environment.SetEnvironmentVariable("PATH", bothPath + ";" + Environment.SystemDirectory);
            var bothAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, cleanLocal);
            var bothScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, cleanLocal);
            Check.True(!bothAdb.NotFound && bothAdb.Path == Path.Combine(bothPath, "adb.exe"), "оба в PATH: adb найден");
            Check.True(!bothScrcpy.NotFound && bothScrcpy.Path == Path.Combine(bothPath, "scrcpy.exe"), "оба в PATH: scrcpy найден");

            // Оба лежат прямо рядом с EXE.
            Environment.SetEnvironmentVariable("PATH", Environment.SystemDirectory);
            var besideApp = MakeFakeBin(Path.Combine(FakeEnv.WorkDir, "beside exe app"), adb: true, scrcpy: true);
            var besideAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, null, besideApp, cleanLocal);
            var besideScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, besideApp, cleanLocal);
            Check.True(!besideAdb.NotFound && besideAdb.Path == Path.Combine(besideApp, "adb.exe"), "рядом с exe: adb найден");
            Check.True(!besideScrcpy.NotFound && besideScrcpy.Path == Path.Combine(besideApp, "scrcpy.exe"), "рядом с exe: scrcpy найден");

            // Согласованные подпапки: tools\platform-tools и tools\scrcpy.
            var subApp = Path.Combine(FakeEnv.WorkDir, "subfolders app");
            var subAdbDir = MakeFakeBin(Path.Combine(subApp, "tools", "platform-tools"), adb: true, scrcpy: false);
            var subScrcpyDir = MakeFakeBin(Path.Combine(subApp, "tools", "scrcpy"), adb: false, scrcpy: true);
            var subAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, null, subApp, cleanLocal);
            var subScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, subApp, cleanLocal);
            Check.True(!subAdb.NotFound && subAdb.Path == Path.Combine(subAdbDir, "adb.exe"), "подпапка tools\\platform-tools: adb найден");
            Check.True(!subScrcpy.NotFound && subScrcpy.Path == Path.Combine(subScrcpyDir, "scrcpy.exe"), "подпапка tools\\scrcpy: scrcpy найден");

            // Стандартная пользовательская папка автоустановки.
            var managedRoot = Path.Combine(FakeEnv.WorkDir, "managed local tools");
            MakeFakeBin(Path.Combine(managedRoot, "platform-tools"), adb: true, scrcpy: false);
            MakeFakeBin(Path.Combine(managedRoot, "scrcpy"), adb: false, scrcpy: true);
            var managedAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, managedRoot);
            var managedScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, managedRoot);
            Check.True(!managedAdb.NotFound && managedAdb.Path == Path.Combine(managedRoot, "platform-tools", "adb.exe"), "LOCALAPPDATA\\tools\\platform-tools: adb найден");
            Check.True(!managedScrcpy.NotFound && managedScrcpy.Path == Path.Combine(managedRoot, "scrcpy", "scrcpy.exe"), "LOCALAPPDATA\\tools\\scrcpy: scrcpy найден");
            Directory.Delete(Path.Combine(managedRoot, "scrcpy"), true);
            var managedScrcpyGone = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, managedRoot);
            Check.True(managedScrcpyGone.NotFound, "после удаления папки scrcpy инструмент снова не найден");

            // Неверный первый кандидат рядом с exe пропускается, находится рабочий в подпапке.
            var mixApp = Path.Combine(FakeEnv.WorkDir, "wrong candidate app");
            Directory.CreateDirectory(mixApp);
            File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), Path.Combine(mixApp, "adb.exe"), true);
            var mixSub = MakeFakeBin(Path.Combine(mixApp, "tools", "platform-tools"), adb: true, scrcpy: false);
            var mixAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, null, mixApp, cleanLocal);
            Check.True(!mixAdb.NotFound && mixAdb.Path == Path.Combine(mixSub, "adb.exe"), "неверный кандидат рядом с exe пропущен");

            // Старый тест: пустой PATH и инструменты в произвольной папке PATH.
            Environment.SetEnvironmentVariable("PATH", string.Empty);
            var noAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, cleanLocal);
            Check.True(noAdb.NotFound, "пустой PATH: adb не найден");
            var sparseApp = Path.Combine(FakeEnv.WorkDir, "empty app");
            Directory.CreateDirectory(sparseApp);
            Environment.SetEnvironmentVariable("PATH", toolsDir);
            var fromPath = await ToolLocator.ResolveAsync(ToolKind.Adb, null, sparseApp, emptyLocal);
            Check.True(!fromPath.NotFound && fromPath.Source == "auto" && fromPath.Path == Path.Combine(toolsDir, "adb.exe"), "adb найден в PATH");
            Environment.SetEnvironmentVariable("PATH", appDir);
            var directApp = MakeFakeBin(Path.Combine(FakeEnv.WorkDir, "direct exe app"), adb: true, scrcpy: false);
            var direct = await ToolLocator.ResolveAsync(ToolKind.Adb, null, directApp, emptyLocal);
            Check.Equal(Path.Combine(directApp, "adb.exe"), direct.Path, "adb найден прямо рядом с exe");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
        }
    }

    private static string MakeFakeBin(string dir, bool adb, bool scrcpy)
    {
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(FakeEnv.FakeBinDir))
        {
            var name = Path.GetFileName(f);
            if (name.Equals("adb.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("scrcpy.exe", StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(f, Path.Combine(dir, name), true);
        }
        if (adb) File.Copy(Path.Combine(FakeEnv.FakeBinDir, "adb.exe"), Path.Combine(dir, "adb.exe"), true);
        if (scrcpy) File.Copy(Path.Combine(FakeEnv.FakeBinDir, "scrcpy.exe"), Path.Combine(dir, "scrcpy.exe"), true);
        return dir;
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _report;
        public SyncProgress(Action<T>? report = null) => _report = report ?? (_ => { });
        public void Report(T value) => _report(value);
    }

    private sealed class FakeAutostartStore : IAutostartStore
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Writes { get; private set; }
        public int Deletes { get; private set; }
        public bool FailWrites { get; set; }
        public bool FailDeletes { get; set; }
        public string? GetValue(string name) => Values.TryGetValue(name, out var value) ? value : null;
        public void SetValue(string name, string value)
        {
            if (FailWrites) throw new UnauthorizedAccessException("write denied");
            Writes++;
            Values[name] = value;
        }
        public void DeleteValue(string name)
        {
            if (FailDeletes) throw new UnauthorizedAccessException("delete denied");
            Deletes++;
            Values.Remove(name);
        }
    }

    private static Task TestAutostart()
    {
        var store = new FakeAutostartStore();
        store.Values["OtherApp"] = "\"C:\\Other\\app.exe\" --tray";
        var exe = @"C:\Users\Test User\App Dir\FancyADBMirror.exe";
        var service = new AutostartService(store, exe);
        var expected = $"\"{exe}\" --autostart";
        Check.Equal(expected, service.ExpectedCommand, "команда автозапуска в кавычках с --autostart");

        var initial = service.Read();
        Check.True(!initial.Registered && !initial.UpToDate, "по умолчанию автозапуск выключен");
        service.ApplyOnStartup();
        Check.Equal(0, store.Writes, "выключенный автозапуск не создаётся сам");
        service.SetEnabled(false);
        Check.True(!store.Values.ContainsKey(AutostartService.ValueName), "удаление отсутствующего значения безопасно");
        Check.Equal("\"C:\\Other\\app.exe\" --tray", store.Values["OtherApp"], "чужое значение не тронуто");

        service.SetEnabled(true);
        Check.Equal(expected, store.GetValue(AutostartService.ValueName), "включение записывает точный путь");
        Check.Equal("\"C:\\Other\\app.exe\" --tray", store.Values["OtherApp"], "чужое значение сохранено при включении");
        var on = service.Read();
        Check.True(on.Registered && on.UpToDate, "включённое состояние актуально");
        var writesBefore = store.Writes;
        service.SetEnabled(true);
        Check.Equal(writesBefore + 1, store.Writes, "повторное включение идемпотентно перезаписывает то же значение");
        Check.Equal(expected, store.GetValue(AutostartService.ValueName), "значение после повтора то же");

        // exe переместили: при следующем запуске путь обновляется, состояние до обновления — устаревшее.
        var moved = @"D:\Portable Apps\Fancy ADB\FancyADBMirror.exe";
        var movedService = new AutostartService(store, moved);
        var stale = movedService.Read();
        Check.True(stale.Registered && !stale.UpToDate, "старый путь распознан как устаревший");
        var beforeSync = store.Writes;
        movedService.ApplyOnStartup();
        Check.Equal(beforeSync + 1, store.Writes, "устаревший путь обновлён при запуске");
        Check.Equal($"\"{moved}\" --autostart", store.GetValue(AutostartService.ValueName), "новый путь с пробелами записан в кавычках");
        Check.True(movedService.Read().UpToDate, "после синхронизации путь актуален");
        var afterSync = store.Writes;
        movedService.ApplyOnStartup();
        Check.Equal(afterSync, store.Writes, "актуальный путь повторно не перезаписывается");

        // Пользователь удалил значение вручную: настройка это учитывает и не восстанавливает его сама.
        store.Values.Remove(AutostartService.ValueName);
        var deleted = movedService.Read();
        Check.True(!deleted.Registered && deleted.Value is null, "удалённое вручную значение считается выключенным");
        var afterDelete = store.Writes;
        movedService.ApplyOnStartup();
        Check.Equal(afterDelete, store.Writes, "удалённое значение не восстанавливается при запуске");

        movedService.SetEnabled(true);
        movedService.SetEnabled(false);
        Check.True(!store.Values.ContainsKey(AutostartService.ValueName), "выключение удаляет своё значение");
        Check.Equal("\"C:\\Other\\app.exe\" --tray", store.Values["OtherApp"], "выключение не трогает чужие значения");
        var deletesBefore = store.Deletes;
        movedService.SetEnabled(false);
        Check.Equal(deletesBefore + 1, store.Deletes, "повторное выключение идемпотентно");
        Check.True(!store.Values.ContainsKey(AutostartService.ValueName), "после повтора значение отсутствует");

        // Ошибки записи/удаления не проглатываются: UI должен показать ошибку и не включать переключатель ложно.
        store.FailWrites = true;
        var writeFailed = false;
        try { movedService.SetEnabled(true); } catch (UnauthorizedAccessException) { writeFailed = true; }
        Check.True(writeFailed, "ошибка записи автозапуска передаётся в UI");
        Check.True(!movedService.Read().Registered, "после ошибки записи значение отсутствует");
        store.FailWrites = false;
        movedService.SetEnabled(true);
        store.FailDeletes = true;
        var deleteFailed = false;
        try { movedService.SetEnabled(false); } catch (UnauthorizedAccessException) { deleteFailed = true; }
        Check.True(deleteFailed, "ошибка удаления автозапуска передаётся в UI");
        Check.True(movedService.Read().Registered && movedService.Read().UpToDate, "после ошибки удаления значение остаётся");
        store.FailDeletes = false;

        // Чужая строка под нашим именем (устаревшая/с аргументами) обновляется при запуске.
        store.Values[AutostartService.ValueName] = "\"C:\\Old\\FancyADBMirror.exe\" --autostart --minimized";
        Check.True(movedService.Read().Registered && !movedService.Read().UpToDate, "неактуальная строка распознана");
        movedService.ApplyOnStartup();
        Check.Equal(movedService.ExpectedCommand, store.GetValue(AutostartService.ValueName), "неактуальная строка заменена актуальной");

        Check.True(AutostartService.IsAutostartRequest(new[] { "--autostart" }), "аргумент --autostart распознан");
        Check.True(AutostartService.IsAutostartRequest(new[] { "--AUTOSTART" }), "регистр аргумента не важен");
        Check.True(AutostartService.IsAutostartRequest(new[] { "--foo", "--autostart", "bar" }), "аргумент среди других распознан");
        Check.False(AutostartService.IsAutostartRequest(Array.Empty<string>()), "обычный запуск без аргумента");
        Check.False(AutostartService.IsAutostartRequest(new[] { "--autostart=1" }), "посторонний аргумент не считается автозапуском");
        return Task.CompletedTask;
    }

    private static byte[] BuildZip(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
                using var s = entry.Open();
                s.Write(data, 0, data.Length);
            }
        }
        return ms.ToArray();
    }

    private static Dictionary<string, byte[]> FakeRuntimeFiles()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.GetFiles(AppContext.BaseDirectory))
        {
            var name = Path.GetFileName(path);
            if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
                files[name] = File.ReadAllBytes(path);
        }
        return files;
    }

    private static byte[] BuildFakeAdbZip()
    {
        var files = FakeRuntimeFiles();
        files["adb.exe"] = File.ReadAllBytes(FakeEnv.AdbPath);
        var entries = files.Select(kv => ("platform-tools/" + kv.Key, kv.Value)).ToList();
        entries.Add(("platform-tools/fastboot.exe", Encoding.ASCII.GetBytes("MZ-not-needed")));
        entries.Add(("platform-tools/NOTICE.txt", Encoding.UTF8.GetBytes("not runtime")));
        entries.Add(("platform-tools/source.properties", Encoding.UTF8.GetBytes("Pkg.Revision=test")));
        return BuildZip(entries.ToArray());
    }

    private static byte[] BuildFakeScrcpyZip()
    {
        var files = FakeRuntimeFiles();
        files["scrcpy.exe"] = File.ReadAllBytes(FakeEnv.ScrcpyPath);
        var entries = files.Select(kv => ("scrcpy-win64-v9.9/" + kv.Key, kv.Value)).ToList();
        entries.Add(("scrcpy-win64-v9.9/scrcpy-server", Encoding.ASCII.GetBytes("fake scrcpy server")));
        entries.Add(("scrcpy-win64-v9.9/adb.exe", Encoding.ASCII.GetBytes("bundled adb must not be installed")));
        entries.Add(("scrcpy-win64-v9.9/scrcpy.png", new byte[] { 1, 2, 3 }));
        entries.Add(("scrcpy-win64-v9.9/LICENSE.txt", Encoding.UTF8.GetBytes("license")));
        entries.Add(("scrcpy-win64-v9.9/open_a_terminal_here.bat", Encoding.ASCII.GetBytes("pause")));
        return BuildZip(entries.ToArray());
    }

    private static async Task<ToolInstallException> ExpectInstallErrorAsync(Func<Task> action, ToolInstallError expected, string name)
    {
        try
        {
            await action();
        }
        catch (ToolInstallException ex)
        {
            Check.Equal(expected, ex.Error, name);
            return ex;
        }
        catch (Exception ex)
        {
            Check.True(false, $"{name}: неожиданное исключение {ex.GetType().Name}: {ex.Message}");
            return new ToolInstallException(expected);
        }
        Check.True(false, $"{name}: ожидалась ошибка, но установка завершилась успешно");
        return new ToolInstallException(expected);
    }

    private static void CheckNoTempDirs(string toolsRoot, string name)
    {
        if (!Directory.Exists(toolsRoot)) return;
        var leftovers = Directory.GetFileSystemEntries(toolsRoot)
            .Where(p => Path.GetFileName(p).StartsWith(".staging-", StringComparison.Ordinal) || Path.GetFileName(p).StartsWith(".backup-", StringComparison.Ordinal))
            .ToList();
        Check.Equal(0, leftovers.Count, name + ": временные папки удалены");
    }

    private static async Task TestToolInstaller()
    {
        using var env = FakeEnv.Scope();
        var workRoot = Path.Combine(Path.GetTempPath(), "fancyadbmirror-installer-tests-" + Guid.NewGuid().ToString("N"));
        var cleanApp = Path.Combine(workRoot, "clean-app");
        Directory.CreateDirectory(cleanApp);
        var adbZip = BuildFakeAdbZip();
        var scrcpyZip = BuildFakeScrcpyZip();
        using var server = new LocalHttpServer();
        server.Add("/adb.zip", adbZip);
        server.Add("/scrcpy.zip", scrcpyZip);
        server.Add("/scrcpy-redirect", Array.Empty<byte>(), status: 302, location: server.BaseUrl + "/scrcpy.zip");
        var api = JsonSerializer.SerializeToUtf8Bytes(new
        {
            tag_name = "v9.9",
            assets = new object[]
            {
                new { name = "scrcpy-win32-v9.9.zip", browser_download_url = server.BaseUrl + "/scrcpy-win64.zip" },
                new { name = "scrcpy-win64-v9.9.zip", browser_download_url = server.BaseUrl + "/scrcpy-redirect" },
            },
        });
        server.Add("/scrcpy-api", api, "application/json");

        try
        {
            // 1. Успешная установка обоих инструментов из официальных по формату архивов через локальный сервер.
            var root = Path.Combine(workRoot, "success");
            var stages = new List<ToolInstallProgress>();
            var progress = new SyncProgress<ToolInstallProgress>(p => stages.Add(p));
            using (var installer = new ToolInstaller(root, adbUrl: new Uri(server.BaseUrl + "/adb.zip"), scrcpyReleaseApiUrl: new Uri(server.BaseUrl + "/scrcpy-api")))
            {
                var result = await installer.InstallAsync(new[] { ToolKind.Scrcpy, ToolKind.Adb }, progress);
                Check.True(result.Installed.SequenceEqual(new[] { ToolKind.Adb, ToolKind.Scrcpy }), "установлены оба инструмента в стабильном порядке");
            }
            var adbInstalled = Path.Combine(root, "platform-tools", "adb.exe");
            var scrcpyInstalled = Path.Combine(root, "scrcpy", "scrcpy.exe");
            Check.True(File.Exists(adbInstalled), "adb.exe установлен в platform-tools");
            Check.True(File.Exists(scrcpyInstalled), "scrcpy.exe установлен в scrcpy");
            Check.True(File.Exists(Path.Combine(root, "scrcpy", "scrcpy-server")), "scrcpy-server извлечён");
            Check.False(File.Exists(Path.Combine(root, "platform-tools", "fastboot.exe")), "лишний fastboot.exe не извлекается");
            Check.False(File.Exists(Path.Combine(root, "platform-tools", "NOTICE.txt")), "документация platform-tools не извлекается");
            Check.False(File.Exists(Path.Combine(root, "scrcpy", "adb.exe")), "встроенный adb.exe из архива scrcpy не извлекается");
            Check.False(File.Exists(Path.Combine(root, "scrcpy", "scrcpy.png")), "картинки scrcpy не извлекаются");
            Check.False(File.Exists(Path.Combine(root, "scrcpy", "LICENSE.txt")), "лицензия scrcpy не извлекается");
            CheckNoTempDirs(root, "успешная установка");

            var resolvedAdb = await ToolLocator.ResolveAsync(ToolKind.Adb, null, cleanApp, root);
            var resolvedScrcpy = await ToolLocator.ResolveAsync(ToolKind.Scrcpy, null, cleanApp, root);
            Check.True(!resolvedAdb.NotFound && resolvedAdb.Path == adbInstalled && resolvedAdb.Version == "ADB 1.0.41", "ToolLocator реально проверил установленный adb");
            Check.True(!resolvedScrcpy.NotFound && resolvedScrcpy.Path == scrcpyInstalled && resolvedScrcpy.Version == "scrcpy 5.1", "ToolLocator реально проверил установленный scrcpy");
            Check.True(stages.Any(p => p.Tool == ToolKind.Adb && p.Stage == ToolInstallStage.Downloading), "прогресс загрузки adb сообщён");
            Check.True(stages.Any(p => p.Tool == ToolKind.Scrcpy && p.Stage == ToolInstallStage.Downloading), "прогресс загрузки scrcpy сообщён");
            Check.True(stages.Any(p => p.Tool == ToolKind.Scrcpy && p.Stage == ToolInstallStage.Extracting), "этап распаковки сообщён");
            Check.True(stages.Any(p => p.Tool == ToolKind.Adb && p.Stage == ToolInstallStage.Completed) && stages.Any(p => p.Tool == ToolKind.Scrcpy && p.Stage == ToolInstallStage.Completed), "этапы завершения сообщены");

            // 2. Один инструмент уже рабочий: устанавливается только scrcpy, adb.zip не запрашивается.
            var partialRoot = Path.Combine(workRoot, "only-scrcpy-needed");
            MakeFakeBin(Path.Combine(partialRoot, "platform-tools"), adb: true, scrcpy: false);
            File.WriteAllText(Path.Combine(partialRoot, "platform-tools", "keep.txt"), "keep");
            var adbHitsBefore = server.Hits("/adb.zip");
            using (var installer = new ToolInstaller(partialRoot, adbUrl: new Uri(server.BaseUrl + "/adb.zip"), scrcpyReleaseApiUrl: new Uri(server.BaseUrl + "/scrcpy-api")))
            {
                var only = await installer.InstallAsync(new[] { ToolKind.Scrcpy });
                Check.True(only.Installed.SequenceEqual(new[] { ToolKind.Scrcpy }), "при рабочем adb скачивается только scrcpy");
            }
            Check.Equal(adbHitsBefore, server.Hits("/adb.zip"), "рабочий adb не скачивался повторно");
            Check.True(File.Exists(Path.Combine(partialRoot, "platform-tools", "keep.txt")), "рабочая папка adb не изменена");
            Check.True(File.Exists(Path.Combine(partialRoot, "scrcpy", "scrcpy.exe")), "scrcpy установлен рядом с рабочим adb");

            // 3. Отмена в середине медленной загрузки: ошибка Cancelled, временные файлы удалены, прежняя папка цела.
            var cancelRoot = Path.Combine(workRoot, "cancel");
            MakeFakeBin(Path.Combine(cancelRoot, "platform-tools"), adb: true, scrcpy: false);
            var slow = Enumerable.Repeat((byte)0x41, 3 * 1024 * 1024).ToArray();
            server.Add("/slow.zip", slow, chunkSize: 4096, delayMs: 15);
            using (var cts = new CancellationTokenSource())
            {
                var cancelProgress = new SyncProgress<ToolInstallProgress>(p =>
                {
                    if (p.Stage == ToolInstallStage.Downloading && p.BytesReceived >= 16384) cts.Cancel();
                });
                var cancelInstaller = new ToolInstaller(cancelRoot, adbUrl: new Uri(server.BaseUrl + "/slow.zip"));
                var ex = await ExpectInstallErrorAsync(() => cancelInstaller.InstallAsync(new[] { ToolKind.Adb }, cancelProgress, cts.Token), ToolInstallError.Cancelled, "отмена в середине загрузки");
                Check.True(ex.Installed.Count == 0, "при отмене ничего не установлено");
                CheckNoTempDirs(cancelRoot, "отмена");
                Check.True(File.Exists(Path.Combine(cancelRoot, "platform-tools", "adb.exe")), "прежний рабочий adb не повреждён отменой");
            }

            // 4. HTTP 404: понятная ошибка HttpStatus, мусор не остаётся.
            var httpRoot = Path.Combine(workRoot, "http404");
            server.Add("/adb404.zip", Array.Empty<byte>(), status: 404);
            using (var installer = new ToolInstaller(httpRoot, adbUrl: new Uri(server.BaseUrl + "/adb404.zip")))
            {
                var ex = await ExpectInstallErrorAsync(() => installer.InstallAsync(new[] { ToolKind.Adb }), ToolInstallError.HttpStatus, "HTTP 404 при загрузке");
                Check.Equal(404, ex.StatusCode, "код HTTP 404 передан");
            }
            Check.False(Directory.Exists(Path.Combine(httpRoot, "platform-tools")), "после HTTP 404 целевая папка не создана");
            CheckNoTempDirs(httpRoot, "HTTP 404");

            // 5. Обрыв соединения без ответа: сетевая ошибка.
            var dropRoot = Path.Combine(workRoot, "drop");
            server.Add("/drop.zip", Array.Empty<byte>(), drop: true);
            using (var installer = new ToolInstaller(dropRoot, adbUrl: new Uri(server.BaseUrl + "/drop.zip")))
                await ExpectInstallErrorAsync(() => installer.InstallAsync(new[] { ToolKind.Adb }), ToolInstallError.Network, "обрыв соединения при загрузке");
            CheckNoTempDirs(dropRoot, "обрыв соединения");

            // 6. Повреждённый архив: ошибка ArchiveInvalid, прежде существовавшая папка не тронута.
            var badZipRoot = Path.Combine(workRoot, "bad-zip");
            MakeFakeBin(Path.Combine(badZipRoot, "platform-tools"), adb: true, scrcpy: false);
            server.Add("/bad.zip", Encoding.UTF8.GetBytes("this is not a zip archive"));
            using (var installer = new ToolInstaller(badZipRoot, adbUrl: new Uri(server.BaseUrl + "/bad.zip")))
                await ExpectInstallErrorAsync(() => installer.InstallAsync(new[] { ToolKind.Adb }), ToolInstallError.ArchiveInvalid, "повреждённый ZIP");
            Check.True(File.Exists(Path.Combine(badZipRoot, "platform-tools", "adb.exe")), "прежний рабочий adb сохранён после битого архива");
            CheckNoTempDirs(badZipRoot, "битый ZIP");

            // 7. Path traversal в архиве: отклоняется до записи, файл вне папки не появляется.
            var traversalRoot = Path.Combine(workRoot, "traversal");
            var evilZip = BuildZip(
                ("platform-tools/adb.exe", Array.Empty<byte>()),
                ("platform-tools/../../escaped.txt", Encoding.ASCII.GetBytes("evil")));
            server.Add("/evil.zip", evilZip);
            using (var installer = new ToolInstaller(traversalRoot, adbUrl: new Uri(server.BaseUrl + "/evil.zip")))
                await ExpectInstallErrorAsync(() => installer.InstallAsync(new[] { ToolKind.Adb }), ToolInstallError.ArchiveUnsafe, "path traversal в ZIP");
            Check.False(File.Exists(Path.Combine(workRoot, "escaped.txt")), "файл вне папки установки не создан");
            Check.False(Directory.Exists(Path.Combine(traversalRoot, "platform-tools")), "небезопасный архив не установлен");
            CheckNoTempDirs(traversalRoot, "path traversal");

            // 8. В архиве нет обязательного файла.
            var missingRoot = Path.Combine(workRoot, "missing-exe");
            var missingZip = BuildZip(("platform-tools/README.txt", Encoding.ASCII.GetBytes("no adb here")));
            server.Add("/missing.zip", missingZip);
            using (var installer = new ToolInstaller(missingRoot, adbUrl: new Uri(server.BaseUrl + "/missing.zip")))
            {
                var ex = await ExpectInstallErrorAsync(() => installer.InstallAsync(new[] { ToolKind.Adb }), ToolInstallError.RequiredFilesMissing, "в архиве нет adb.exe");
                Check.Equal("adb.exe", ex.Detail, "указано имя отсутствующего файла");
            }
            CheckNoTempDirs(missingRoot, "нет adb.exe");

            // 9. Подменённый исполняемый файл (не adb) не проходит фактическую проверку запуска/версии.
            var wrongExeRoot = Path.Combine(workRoot, "wrong-exe");
            var wrongZip = BuildZip(
                ("platform-tools/adb.exe", File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "whoami.exe"))),
                ("platform-tools/AdbWinApi.dll", new byte[] { 1, 2, 3 }));
            server.Add("/wrong-exe.zip", wrongZip);
            using (var installer = new ToolInstaller(wrongExeRoot, adbUrl: new Uri(server.BaseUrl + "/wrong-exe.zip")))
            {
                var ex = await ExpectInstallErrorAsync(() => installer.InstallAsync(new[] { ToolKind.Adb }), ToolInstallError.VerificationFailed, "подменённый exe не прошёл проверку");
                Check.Equal("adb.exe", ex.Detail, "проверка указала adb.exe");
            }
            Check.False(Directory.Exists(Path.Combine(wrongExeRoot, "platform-tools")), "неподходящий exe не установлен");
            CheckNoTempDirs(wrongExeRoot, "подменённый exe");

            // 10. GitHub API: ошибка HTTP, некорректный JSON, отсутствие win64-ассета.
            server.Add("/api-500", Encoding.UTF8.GetBytes("oops"), "text/plain", status: 500);
            server.Add("/api-bad", Encoding.UTF8.GetBytes("{not json"), "application/json");
            var noAsset = JsonSerializer.SerializeToUtf8Bytes(new
            {
                tag_name = "v9.9",
                assets = new object[] { new { name = "scrcpy-win32-v9.9.zip", browser_download_url = server.BaseUrl + "/scrcpy.zip" } },
            });
            server.Add("/api-no-win64", noAsset, "application/json");
            var apiRoot = Path.Combine(workRoot, "api-errors");
            using (var installer = new ToolInstaller(apiRoot, scrcpyReleaseApiUrl: new Uri(server.BaseUrl + "/api-500")))
            {
                var ex = await ExpectInstallErrorAsync(() => installer.InstallAsync(new[] { ToolKind.Scrcpy }), ToolInstallError.ApiUnavailable, "GitHub API HTTP 500");
                Check.Equal(500, ex.StatusCode, "код GitHub API 500 передан");
            }
            using (var installer = new ToolInstaller(apiRoot, scrcpyReleaseApiUrl: new Uri(server.BaseUrl + "/api-bad")))
                await ExpectInstallErrorAsync(() => installer.InstallAsync(new[] { ToolKind.Scrcpy }), ToolInstallError.ApiInvalid, "некорректный JSON GitHub API");
            using (var installer = new ToolInstaller(apiRoot, scrcpyReleaseApiUrl: new Uri(server.BaseUrl + "/api-no-win64")))
                await ExpectInstallErrorAsync(() => installer.InstallAsync(new[] { ToolKind.Scrcpy }), ToolInstallError.ApiAssetMissing, "в релизе нет Windows x64 ZIP");
            Check.False(Directory.Exists(Path.Combine(apiRoot, "scrcpy")), "после ошибок API scrcpy не установлен");
            CheckNoTempDirs(apiRoot, "ошибки API");
        }
        finally
        {
            try { Directory.Delete(workRoot, true); } catch { }
        }
    }

    private static Task TestScrcpyArguments()
    {
        var control = ScrcpyArguments.Build(new ScrcpyOptions("192.168.1.24:37851", 1080, 60, 8, false, "FancyADBMirror — Pixel 8"));
        var joined = string.Join("|", control);
        Check.Contains("--serial|192.168.1.24:37851", joined, "serial");
        Check.Contains("--window-title=FancyADBMirror — Pixel 8", joined, "заголовок окна с пробелами");
        Check.Contains("--max-size|1080", joined, "max-size");
        Check.Contains("--max-fps|60", joined, "max-fps");
        Check.Contains("--video-bit-rate|8M", joined, "битрейт");
        Check.Contains("--no-audio", joined, "без звука");
        Check.NotContains("--no-control", joined, "управление включено (по умолчанию полный ввод)");
        Check.NotContains("--no-mouse", joined, "мышь не отключается");
        Check.NotContains("--no-keyboard", joined, "клавиатура не отключается");
        Check.NotContains("--otg", joined, "USB-режим ввода не включается");
        Check.NotContains("--turn-screen-off", joined, "экран телефона не выключаем");
        Check.NotContains("--stay-awake", joined, "настройки сна не меняем");
        Check.NotContains("kill-server", joined, "сервер не трогаем");

        var view = string.Join("|", ScrcpyArguments.Build(new ScrcpyOptions("USB123", 0, 0, 16, true, "FancyADBMirror — Phone")));
        Check.NotContains("--max-size", view, "без ограничения размера флаг не добавляется");
        Check.NotContains("--max-fps", view, "без ограничения fps флаг не добавляется");
        Check.Contains("--video-bit-rate|16M", view, "битрейт 16");
        Check.Contains("--no-control", view, "только просмотр");
        Check.Contains("--no-audio", view, "по умолчанию звук выключен");

        var audio = string.Join("|", ScrcpyArguments.Build(new ScrcpyOptions("USB123", 1080, 60, 8, false, "FancyADBMirror — Phone", AudioEnabled: true)));
        Check.NotContains("--no-audio", audio, "звук включён — --no-audio не передаётся");
        Check.NotContains("--require-audio", audio, "неподдерживаемое аудио не роняет запуск");
        Check.Contains("--serial|USB123", audio, "остальные аргументы сохранены при звуке");
        return Task.CompletedTask;
    }

    private static async Task TestScrcpyFailures()
    {
        var argsOut = Path.Combine(FakeEnv.WorkDir, "scrcpy-args.jsonl");
        var opts = new ScrcpyOptions("USB123", 1080, 60, 8, false, "FancyADBMirror — Pixel 8");
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCRCPY_SCENARIO", "fail").Set("FANCYADBMIRROR_FAKE_ARGS_OUT", argsOut))
        {
            using var session = new ScrcpySession { StartupGrace = TimeSpan.FromMilliseconds(350) };
            var started = await session.StartAsync(FakeEnv.ScrcpyPath, opts, FakeEnv.AdbPath);
            Check.False(started, "сбой запуска возвращает false");
            Check.Equal(SessionState.Failed, session.Status.State, "состояние Failed");
            Check.Equal(SessionEnd.DeviceNotFound, session.Status.Reason, "причина DeviceNotFound");
            Check.True(session.Status.Unexpected, "сбой помечен как неожиданный");
            Check.Contains("ERROR: Could not find any ADB device", session.LastErrorDetail, "подробности для диалога");
            Check.Contains("exit code: 1", session.LastErrorDetail, "код завершения в подробностях");
            Check.False(session.IsActive, "сеанс не активен после сбоя");
            var rec = FakeEnv.ReadArgs(argsOut).Last();
            Check.Equal(FakeEnv.AdbPath, rec.GetProperty("adbEnv").GetString(), "scrcpy получает тот же adb через ADB");
            Check.True(rec.GetProperty("args").EnumerateArray().Any(a => a.GetString() == "--max-size"), "аргументы переданы");

            var startedAgain = await session.StartAsync(FakeEnv.ScrcpyPath, opts, FakeEnv.AdbPath);
            Check.False(startedAgain, "после сбоя можно повторить запуск (снова сбой в тесте)");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCRCPY_SCENARIO", "unauthorized"))
        {
            using var session = new ScrcpySession { StartupGrace = TimeSpan.FromMilliseconds(350) };
            var started = await session.StartAsync(FakeEnv.ScrcpyPath, opts, null);
            Check.False(started, "unauthorized: запуск не удался");
            Check.Equal(SessionEnd.Unauthorized, session.Status.Reason, "причина Unauthorized");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCRCPY_SCENARIO", "exit0"))
        {
            using var session = new ScrcpySession { StartupGrace = TimeSpan.FromMilliseconds(350) };
            var started = await session.StartAsync(FakeEnv.ScrcpyPath, opts, null);
            Check.False(started, "немедленный выход — не запущено");
            Check.Equal(SessionState.Stopped, session.Status.State, "немедленный выход — Stopped");
            Check.Equal(SessionEnd.WindowClosed, session.Status.Reason, "немедленный выход — WindowClosed");
            Check.False(session.Status.Unexpected, "немедленный выход без ошибки");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCRCPY_SCENARIO", "run"))
        {
            using var session = new ScrcpySession();
            var started = await session.StartAsync(Path.Combine(FakeEnv.WorkDir, "no-scrcpy.exe"), opts, null);
            Check.False(started, "отсутствующий scrcpy — false");
            Check.Equal(SessionState.Failed, session.Status.State, "отсутствующий scrcpy — Failed");
            Check.Equal(SessionEnd.StartFailed, session.Status.Reason, "причина StartFailed");
        }
    }

    private static async Task WaitFor(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(30);
    }

    private static async Task TestScrcpyLifecycle()
    {
        var optsA = new ScrcpyOptions("USB123", 1080, 60, 8, false, "FancyADBMirror — Pixel 8");
        var optsB = new ScrcpyOptions("192.168.1.24:37851", 720, 30, 4, true, "FancyADBMirror — Tablet");
        using var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCRCPY_SCENARIO", "run");

        using var session = new ScrcpySession { StartupGrace = TimeSpan.FromMilliseconds(350) };
        var statuses = new List<SessionStatus>();
        session.StatusChanged += s => { lock (statuses) statuses.Add(s); };
        var started = await session.StartAsync(FakeEnv.ScrcpyPath, optsA, null);
        Check.True(started, "запуск успешен");
        Check.Equal(SessionState.Running, session.Status.State, "состояние Running");
        Check.True(session.IsActive && session.ProcessId is > 0, "процесс существует");
        var pidA = session.ProcessId!.Value;

        var secondStart = false;
        try { await session.StartAsync(FakeEnv.ScrcpyPath, optsB, null); }
        catch (InvalidOperationException) { secondStart = true; }
        Check.True(secondStart, "повторный запуск во время сеанса запрещён");

        await session.StopAsync();
        Check.Equal(SessionState.Stopped, session.Status.State, "после остановки Stopped");
        Check.Equal(SessionEnd.StopRequested, session.Status.Reason, "причина StopRequested");
        Check.False(session.IsActive, "после остановки не активен");
        Check.False(IsAlive(pidA), "процесс сеанса завершён");
        Check.True(statuses.Any(s => s.State == SessionState.Starting), "событие Starting");
        Check.True(statuses.Any(s => s.State == SessionState.Running), "событие Running");
        Check.True(statuses.Any(s => s.State == SessionState.Stopping), "событие Stopping");
        Check.Equal(SessionState.Stopped, statuses[^1].State, "последнее событие Stopped");
        await session.StopAsync();
        Check.Equal(SessionState.Stopped, session.Status.State, "повторная остановка безопасна");

        var startedB = await session.StartAsync(FakeEnv.ScrcpyPath, optsB, null);
        Check.True(startedB, "после остановки запускается другой телефон");
        Check.True(IsAlive(session.ProcessId!.Value), "новый процесс жив");
        await session.StopAsync();
        Check.Equal(SessionState.Stopped, session.Status.State, "второй сеанс остановлен");

        // Чужой процесс scrcpy не должен пострадать при остановке нашего сеанса.
        var foreign = Process.Start(new ProcessStartInfo
        {
            FileName = FakeEnv.ScrcpyPath,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        try
        {
            await Task.Delay(200);
            Check.True(await session.StartAsync(FakeEnv.ScrcpyPath, optsA, null), "свой сеанс запущен рядом с чужим");
            await session.StopAsync();
            Check.False(foreign.HasExited, "чужой процесс scrcpy не остановлен");
        }
        finally
        {
            try { if (!foreign.HasExited) foreign.Kill(true); } catch { }
        }

        Check.True(await session.StartAsync(FakeEnv.ScrcpyPath, optsA, null), "сеанс для Dispose запущен");
        var pid = session.ProcessId!.Value;
        session.Dispose();
        await WaitFor(() => !IsAlive(pid), 3000);
        Check.False(IsAlive(pid), "Dispose завершает свой процесс");
    }

    private static bool IsAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static async Task TestScrcpyEvents()
    {
        var opts = new ScrcpyOptions("USB123", 1080, 60, 8, false, "FancyADBMirror — Pixel 8");

        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCRCPY_SCENARIO", "closed-after-500"))
        {
            using var session = new ScrcpySession { StartupGrace = TimeSpan.FromMilliseconds(250) };
            var started = await session.StartAsync(FakeEnv.ScrcpyPath, opts, null);
            Check.True(started, "запуск до закрытия окна");
            await WaitFor(() => session.Status.State == SessionState.Stopped, 5000);
            Check.Equal(SessionState.Stopped, session.Status.State, "закрытие окна scrcpy → Stopped");
            Check.Equal(SessionEnd.WindowClosed, session.Status.Reason, "причина WindowClosed");
            Check.False(session.Status.Unexpected, "закрытие окна не считается ошибкой");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCRCPY_SCENARIO", "lost-after-500"))
        {
            using var session = new ScrcpySession { StartupGrace = TimeSpan.FromMilliseconds(250) };
            var started = await session.StartAsync(FakeEnv.ScrcpyPath, opts, null);
            Check.True(started, "запуск до обрыва");
            await WaitFor(() => session.Status.State == SessionState.Failed, 5000);
            Check.Equal(SessionState.Failed, session.Status.State, "обрыв → Failed");
            Check.True(session.Status.Unexpected, "обрыв помечен неожиданным");
            Check.Equal(1, session.Status.ExitCode, "код завершения сохранён");
            Check.Contains("ERROR: Device disconnected", session.LastErrorDetail, "подробности обрыва");
        }
    }

    private static Task TestSettings()
    {
        var dir = Path.Combine(FakeEnv.WorkDir, "settings dir");
        var portable = Path.Combine(dir, "data", "settings.json");
        var fallback = Path.Combine(dir, "fallback", "settings.json");
        var store = new SettingsStore(portable, fallback);

        var defaults = store.Load();
        Check.Equal(1080, defaults.MaxSize, "размер по умолчанию");
        Check.Equal(60, defaults.MaxFps, "fps по умолчанию");
        Check.Equal(8, defaults.BitRateMbps, "битрейт по умолчанию");
        Check.True(defaults.ControlEnabled, "управление включено по умолчанию");
        Check.False(defaults.AudioEnabled, "звук по умолчанию выключен");
        Check.True(defaults.Language is null, "язык по умолчанию не зафиксирован");
        Check.Equal("system", defaults.Theme, "тема по умолчанию — системная");
        Check.Equal("exit", defaults.CloseAction, "действие крестика по умолчанию — полный выход");

        var s = new AppSettings { MaxSize = 720, MaxFps = 30, BitRateMbps = 16, ControlEnabled = false, AudioEnabled = true, AdbPath = " C:\\tools with spaces\\adb.exe ", LastSerial = "USB123", Language = "en", Theme = "dark", CloseAction = "tray" };
        var savedPath = store.Save(s);
        Check.Equal(portable, savedPath, "сохранено рядом с программой");
        var loaded = new SettingsStore(portable, fallback).Load();
        Check.Equal(720, loaded.MaxSize, "размер сохранён");
        Check.Equal(30, loaded.MaxFps, "fps сохранён");
        Check.Equal(16, loaded.BitRateMbps, "битрейт сохранён");
        Check.False(loaded.ControlEnabled, "режим просмотра сохранён");
        Check.True(loaded.AudioEnabled, "звук сохранён");
        Check.Equal("C:\\tools with spaces\\adb.exe", loaded.AdbPath, "путь с пробелами сохранён");
        Check.Equal("USB123", loaded.LastSerial, "последний serial сохранён");
        Check.Equal("en", loaded.Language, "выбор языка сохранён");
        Check.Equal("dark", loaded.Theme, "выбор темы сохранён");
        Check.Equal("tray", loaded.CloseAction, "действие крестика сохранено");
        var jsonText = File.ReadAllText(portable);
        Check.NotContains("code", jsonText.Replace("ControlEnabled", "").Replace("Control", ""), "код сопряжения не хранится в настройках");

        File.WriteAllText(portable, """{ "MaxSize": 1080, "Language": "de", "Theme": "neon", "CloseAction": "explode" }""");
        var invalid = store.Load();
        Check.True(invalid.Language is null, "недопустимый язык сбрасывается в автоопределение");
        Check.Equal("system", invalid.Theme, "недопустимая тема сбрасывается в системную");
        Check.Equal("exit", invalid.CloseAction, "недопустимое действие крестика сбрасывается в полный выход");

        File.WriteAllText(portable, """{ "Theme": "light" }""");
        Check.Equal("light", store.Load().Theme, "тема light читается после перезапуска");
        File.WriteAllText(portable, """{ "Theme": "dark" }""");
        Check.Equal("dark", store.Load().Theme, "тема dark читается после перезапуска");

        File.WriteAllText(portable, "{ not json");
        var afterCorrupt = store.Load();
        Check.Equal(1080, afterCorrupt.MaxSize, "повреждённый файл — значения по умолчанию");

        File.WriteAllText(portable, """{ "MaxSize": 999, "MaxFps": 17, "BitRateMbps": 100, "ControlEnabled": false }""");
        var normalized = store.Load();
        Check.Equal(1080, normalized.MaxSize, "недопустимый размер исправлен");
        Check.Equal(60, normalized.MaxFps, "недопустимый fps исправлен");
        Check.Equal(8, normalized.BitRateMbps, "недопустимый битрейт исправлен");
        Check.False(normalized.ControlEnabled, "флажок сохранён");

        var blockedPortable = Path.Combine(dir, "blocked", "settings.json");
        Directory.CreateDirectory(blockedPortable);
        var blocked = new SettingsStore(blockedPortable, fallback);
        var written = blocked.Save(new AppSettings { MaxFps = 30 });
        Check.Equal(fallback, written, "запасной путь при недоступном портативном");
        Check.Equal(30, new SettingsStore(blockedPortable, fallback).Load().MaxFps, "запасные настройки читаются");
        return Task.CompletedTask;
    }

    private static async Task TestBattery()
    {
        static BatteryStatus StatusOf(string output) => BatteryParser.Parse(output).Status;
        static int? LevelOf(string output) => BatteryParser.Parse(output).LevelPercent;

        var drain = BatteryParser.Parse("  level: 100\n  scale: 100\n  status: 3\n  present: true\n");
        Check.Equal(100, drain.LevelPercent, "100% level");
        Check.Equal(BatteryStatus.Discharging, drain.Status, "100% разряжается (статус независим от 100%)");
        Check.False(drain.IsLow, "100% не низкий");

        var charging = BatteryParser.Parse("level: 68\r\nscale: 100\r\nstatus: 2\r\n");
        Check.Equal(68, charging.LevelPercent, "68% level");
        Check.Equal(BatteryStatus.Charging, charging.Status, "68% заряжается");

        var low = BatteryParser.Parse("level: 12\nscale: 100\nstatus: 3");
        Check.True(low.IsLow && low.LevelPercent == 12 && low.Status == BatteryStatus.Discharging, "12% разряжается — низкий");
        Check.True(BatteryParser.Parse("level: 15\nscale: 100\nstatus: 3").IsLow, "15% включительно — низкий");
        Check.False(BatteryParser.Parse("level: 16\nscale: 100\nstatus: 3").IsLow, "16% — не низкий");
        Check.Equal(BatteryStatus.Full, StatusOf("level: 100\nscale: 100\nstatus: 5"), "полный заряд по статусу 5");
        Check.Equal(BatteryStatus.NotCharging, StatusOf("level: 80\nscale: 100\nstatus: 4"), "не заряжается статус 4");
        Check.Equal(80, LevelOf("level: 80\nscale: 100\nstatus: 4"), "80% при статусе «не заряжается»");
        Check.True(BatteryParser.Parse("level: 0\nscale: 100\nstatus: 3").LevelPercent == 0, "явный 0% допустим");
        Check.Equal(65, LevelOf("level: 13\nscale: 20\nstatus: 3"), "level/scale пересчитываются (13/20 = 65%)");
        Check.Equal(68, LevelOf("level: 135\nscale: 200\nstatus: 3"), "округление 135/200 = 67.5 → 68");

        var statusOnly = BatteryParser.Parse("  status: 2\n");
        Check.True(statusOnly.LevelPercent is null && statusOnly.Status == BatteryStatus.Charging && statusOnly.IsAvailable, "только статус известен");
        var levelOnly = BatteryParser.Parse("  level: 50\n  scale: 100\n");
        Check.True(levelOnly.LevelPercent == 50 && levelOnly.Status == BatteryStatus.Unknown, "только уровень известен");
        var badLevel = BatteryParser.Parse("level: 120\nscale: 100\nstatus: 3");
        Check.True(badLevel.LevelPercent is null && badLevel.Status == BatteryStatus.Discharging, "недостоверный уровень отброшен, статус сохранён");
        Check.True(BatteryParser.Parse("level: -5\nscale: 100\nstatus: 3").LevelPercent is null, "отрицательный уровень отброшен");
        Check.True(BatteryParser.Parse("level: 50\nscale: 0\nstatus: 3").LevelPercent is null, "нулевой scale отброшен");
        Check.True(!BatteryParser.Parse("").IsAvailable, "пустой ответ — нет данных");
        Check.True(!BatteryParser.Parse("garbage").IsAvailable, "мусор — нет данных");

        var argsOut = Path.Combine(FakeEnv.WorkDir, "battery-args.jsonl");
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_BATTERY", "level: 68;scale: 100;status: 2").Set("FANCYADBMIRROR_FAKE_ARGS_OUT", argsOut))
        {
            var adb = new AdbClient(FakeEnv.AdbPath);
            var info = await adb.GetBatteryAsync("USB123");
            Check.True(info.LevelPercent == 68 && info.Status == BatteryStatus.Charging, "adb shell dumpsys battery → 68% зарядка");
            var last = FakeEnv.ReadArgs(argsOut).Last();
            var a = last.GetProperty("args").EnumerateArray().Select(x => x.GetString()).ToArray();
            Check.Equal("-s|USB123|shell|dumpsys|battery", string.Join("|", a), "точные аргументы чтения заряда");
            Check.Equal(5, a.Length, "без shell-склейки: пять аргументов");

            var before = File.ReadAllLines(argsOut).Length;
            var bad = await adb.GetBatteryAsync("-rf;rm");
            Check.False(bad.IsAvailable, "невалидный serial не запускает adb");
            Check.Equal(before, File.ReadAllLines(argsOut).Length, "процесс для невалидного serial не запускался");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_BATTERY", "fail"))
        {
            var info = await new AdbClient(FakeEnv.AdbPath).GetBatteryAsync("USB123");
            Check.False(info.IsAvailable, "ошибка adb — нет данных о заряде");
        }
        using (var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_SCENARIO", "battery-hang"))
        {
            var sw = Stopwatch.StartNew();
            var info = await new AdbClient(FakeEnv.AdbPath) { BatteryTimeout = TimeSpan.FromMilliseconds(300) }.GetBatteryAsync("USB123");
            sw.Stop();
            Check.False(info.IsAvailable, "таймаут чтения заряда — нет данных");
            Check.True(sw.ElapsedMilliseconds < 3500, $"таймаут заряда быстрый ({sw.ElapsedMilliseconds} мс)");
        }
        Check.Equal(StatusOf("status: 1"), BatteryStatus.Unknown, "статус 1 → неизвестен");
    }

    private static Task TestAdbTransportAndSelection()
    {
        const string output = """
            List of devices attached
            adb-719736e8-fiKVTu._adb-tls-connect._tcp device product:poco_f7_ultra model:24122RKC7G device:poco_f7_ultra transport_id:1
            adb-second._adb._tcp device product:second model:Second_Phone device:second transport_id:2
            adb-trailing._adb-tls-connect._tcp. device model:Trailing_Phone transport_id:3
            192.168.1.24:37851 device product:gta9 model:Galaxy_Tab_S9 device:gta9 transport_id:4
            R58M1234XYZ device usb:1-3 product:husky model:Pixel_8 device:husky transport_id:5
            emulator-5554 device product:sdk model:sdk_gphone64 device:emu transport_id:6
            plainSerial device product:p model:Plain_Phone device:p transport_id:7
            unknownSerial unauthorized transport_id:8

            """;
        var devices = AdbClient.ParseDevices(output);
        Check.Equal(8, devices.Count, "разбор списка с mDNS, host:port, usb:-атрибутом и эмулятором");

        var mdns = devices[0];
        Check.Equal("adb-719736e8-fiKVTu._adb-tls-connect._tcp", mdns.Serial, "реальный mDNS serial");
        Check.Equal("24122RKC7G", mdns.DisplayName, "модель mDNS-телефона");
        Check.True(mdns.IsNetwork && mdns.IsMdns && !mdns.IsManualHostPort, "mDNS — Wi-Fi, но не ручной host:port");
        Check.Equal(AdbTransportKind.Wifi, mdns.Transport, "транспорт mDNS — Wi-Fi");
        Check.False(mdns.CanDisconnectNetwork, "mDNS нельзя отключать через adb disconnect host:port");
        Check.False(mdns.HasUsbAttribute, "у mDNS нет usb:-атрибута");

        var adbService = devices[1];
        Check.True(adbService.IsNetwork && adbService.IsMdns && !adbService.CanDisconnectNetwork, "второй mDNS-вариант ._adb._tcp тоже Wi-Fi без disconnect");
        var trailing = devices[2];
        Check.True(trailing.IsNetwork && trailing.IsMdns, "mDNS с завершающей точкой тоже распознан");

        var hostPort = devices[3];
        Check.True(hostPort.IsNetwork && !hostPort.IsMdns && hostPort.IsManualHostPort, "host:port — ручной сетевой транспорт");
        Check.True(hostPort.CanDisconnectNetwork, "host:port можно отключить через adb disconnect");
        Check.Equal(AdbTransportKind.Wifi, hostPort.Transport, "транспорт host:port — Wi-Fi");

        var usb = devices[4];
        Check.True(usb.HasUsbAttribute && !usb.IsNetwork && !usb.IsMdns, "USB с usb:-атрибутом — не сеть");
        Check.Equal(AdbTransportKind.Usb, usb.Transport, "транспорт USB с usb:-атрибутом — USB");
        Check.Equal("1-3", usb.Usb, "атрибут usb: сохранён из devices -l");
        Check.False(usb.CanDisconnectNetwork, "USB нельзя отключать как Wi-Fi");

        var emulator = devices[5];
        Check.True(!emulator.IsNetwork && emulator.Transport == AdbTransportKind.Usb, "эмулятор emulator-5554 — USB-транспорт");
        var plain = devices[6];
        Check.True(!plain.IsNetwork && !plain.HasUsbAttribute && plain.Transport == AdbTransportKind.Usb, "обычный serial без usb:-атрибута — USB");
        var unknown = devices[7];
        Check.True(!unknown.IsNetwork && unknown.Transport == AdbTransportKind.Usb && !unknown.IsReady, "неизвестный/неавторизованный serial — USB, не готов");
        Check.True(!AdbTransport.IsNetwork(null) && !AdbTransport.IsNetwork(""), "пустой serial не сеть");
        Check.True(AdbTransport.IsNetwork("phone.local:37000") && !AdbTransport.IsManualHostPort("phone.local:99999"), "host:port с валидным портом — сеть, невалидный порт — нет");
        Check.True(AdbTransport.IsNetwork("adb-x._adb-tls-connect._tcp"), "mDNS определяется без двоеточия");

        // Политика и выбор: выбранный из нескольких закрепляется, остальные не мешают.
        Check.Equal(PhoneView.Empty, PhonePolicy.Decide(Array.Empty<AdbDevice>(), null).View, "0 устройств — пусто");
        Check.Equal("adb-719736e8-fiKVTu._adb-tls-connect._tcp", PhonePolicy.Decide(new[] { mdns }, null).Active?.Serial, "одно устройство выбирается автоматически");
        Check.Equal(PhoneView.Conflict, PhonePolicy.Decide(new[] { mdns, adbService, hostPort }, null).View, "несколько без выбора — выбор устройства");
        var selectedMdns = PhonePolicy.Decide(new[] { adbService, mdns, hostPort }, mdns.Serial);
        Check.True(selectedMdns.View == PhoneView.Locked && selectedMdns.Active?.Serial == mdns.Serial, "выбранный mDNS закреплён при появлении других");
        var selectedUsb = PhonePolicy.Decide(new[] { mdns, usb, hostPort }, usb.Serial);
        Check.True(selectedUsb.View == PhoneView.Locked && selectedUsb.Active?.Serial == usb.Serial, "выбранный USB закреплён при появлении других");
        Check.True(PhonePolicy.Decide(new[] { hostPort }, usb.Serial).Active?.Serial == hostPort.Serial, "после исчезновения выбранного единственный оставшийся выбирается автоматически");
        Check.Equal(PhoneView.Conflict, PhonePolicy.Decide(new[] { adbService, hostPort }, usb.Serial).View, "после исчезновения выбранного несколько оставшихся — снова выбор");
        Check.True(PhonePolicy.IsSelectable(mdns) && PhonePolicy.IsSelectable(usb), "Online-устройства доступны для выбора");
        Check.False(PhonePolicy.IsSelectable(unknown), "неавторизованное устройство недоступно для выбора");
        Check.False(PhonePolicy.IsSelectable(new AdbDevice(hostPort.Serial, DeviceState.Offline, "offline", null, null, null, "9")), "offline-устройство недоступно для выбора");
        return Task.CompletedTask;
    }

    private static Task TestPhonePolicy()
    {
        var usb = new AdbDevice("USB1", DeviceState.Online, "device", "Pixel 8", null, null, "1");
        var wifi = new AdbDevice("192.168.1.24:37851", DeviceState.Online, "device", "Pixel 8", null, null, "2");
        var usb2 = new AdbDevice("USB2", DeviceState.Online, "device", "Pixel 8", null, null, "3");
        var unauthorized = new AdbDevice("R58M", DeviceState.Unauthorized, "unauthorized", "Android", null, null, "4");
        var offline = new AdbDevice("192.168.1.24:37851", DeviceState.Offline, "offline", null, null, null, "5");

        Check.Equal(PhoneView.Empty, PhonePolicy.Decide(Array.Empty<AdbDevice>(), null).View, "нет устройств — пусто");
        var one = PhonePolicy.Decide(new[] { unauthorized }, null);
        Check.True(one.View == PhoneView.Locked && one.Active?.Serial == "R58M", "блокировка с момента обнаружения даже без разрешения");
        Check.Equal("USB1", PhonePolicy.Decide(new[] { usb }, null).Active?.Serial, "единственный телефон занимает канал");
        Check.Equal(PhoneView.Conflict, PhonePolicy.Decide(new[] { usb, wifi }, null).View, "несколько без текущего — конфликт без выбора");
        Check.Equal(PhoneView.Conflict, PhonePolicy.Decide(new[] { usb, unauthorized }, "STALE").View, "несколько и текущий неизвестен — конфликт");
        Check.Equal("192.168.1.24:37851", PhonePolicy.Decide(new[] { usb, wifi, unauthorized }, "192.168.1.24:37851").Active?.Serial, "известный текущий сохраняется при других устройствах");
        Check.Equal("USB1", PhonePolicy.Decide(new[] { wifi, usb, unauthorized }, "USB1").Active?.Serial, "текущий USB не меняется на Wi-Fi");
        var afterRemoved = PhonePolicy.Decide(new[] { wifi }, "USB1");
        Check.True(afterRemoved.View == PhoneView.Locked && afterRemoved.Active?.Serial == "192.168.1.24:37851", "после снятия единственного оставшегося занимает канал");
        Check.Equal(PhoneView.Conflict, PhonePolicy.Decide(new[] { wifi, usb2 }, "USB1").View, "после снятия текущего и нескольких оставшихся — конфликт");
        Check.Equal("192.168.1.24:37851", PhonePolicy.Decide(new[] { offline }, null).Active?.Serial, "offline-телефон тоже занимает канал");
        return Task.CompletedTask;
    }

    private static async Task TestTerminalCore()
    {
        // Нормализация ввода и эвристика секретов.
        Check.True(ShellCommand.TryNormalize("  wm size  ", out var norm) && norm == "wm size", "внешние пробелы удаляются");
        Check.True(ShellCommand.TryNormalize("echo  a   b", out norm) && norm == "echo  a   b", "внутренние пробелы сохраняются");
        Check.False(ShellCommand.TryNormalize("", out _), "пустая команда отклоняется");
        Check.False(ShellCommand.TryNormalize("   \t ", out _), "пробелы отклоняются");
        Check.False(ShellCommand.TryNormalize("wm size\nwm density", out _), "многострочная команда отклоняется");
        Check.False(ShellCommand.TryNormalize("wm size\r\n", out _), "перевод строки в конце отклоняется");
        Check.False(ShellCommand.TryNormalize("wm\0size", out _), "NUL отклоняется");
        Check.True(ShellCommand.LooksSensitive("input text password123"), "input text считается вероятным секретом");
        Check.True(ShellCommand.LooksSensitive("settings put global api_key abc"), "api_key считается вероятным секретом");
        Check.False(ShellCommand.LooksSensitive("getprop ro.build.version.release"), "обычная команда не секрет");

        // Аргументы: только adb -s serial shell command, без host-shell.
        var serial = "adb-719736e8-fiKVTu._adb-tls-connect._tcp";
        var args = ShellCommandRunner.BuildArguments(serial, "  echo hello | grep h  ");
        Check.Equal("-s|" + serial + "|shell|echo hello | grep h", string.Join("|", args), "аргументы adb shell без host-shell");
        Check.Equal(4, args.Count, "команда передаётся одним аргументом после shell");
        Check.True(args[0] == "-s" && args[2] == "shell", "префикс -s serial shell");
        var rejectedSerial = false;
        try { ShellCommandRunner.BuildArguments("a b", "wm size"); } catch (ArgumentException) { rejectedSerial = true; }
        Check.True(rejectedSerial, "невалидный serial отклоняется до запуска");
        var rejectedCommand = false;
        try { ShellCommandRunner.BuildArguments(serial, "a\nb"); } catch (ArgumentException) { rejectedCommand = true; }
        Check.True(rejectedCommand, "многострочная команда отклоняется до запуска");

        var work = Path.Combine(Path.GetTempPath(), "fancyadbmirror-terminal-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var argsPath = Path.Combine(work, "args.jsonl");
            using var env = FakeEnv.Scope().Set("FANCYADBMIRROR_FAKE_ARGS_OUT", argsPath);

            // Обычный stdout.
            var chunks = new List<ShellOutputChunk>();
            var ok = await ShellCommandRunner.RunAsync(FakeEnv.AdbPath, serial, "wm size", c => { lock (chunks) chunks.Add(c); });
            Check.True(ok.Outcome == ShellOutcome.Completed && ok.ExitCode == 0, "успешная команда: реальный код 0");
            Check.True(chunks.Any(c => !c.IsError && c.Text.Contains("ok: wm size")), "stdout доставлен");
            var recorded = FakeEnv.ReadArgs(argsPath);
            Check.Equal(1, recorded.Count, "один запуск adb");
            Check.Equal("adb", recorded[0].GetProperty("tool").GetString(), "запущен adb, не cmd/powershell");
            var recArgs = recorded[0].GetProperty("args").EnumerateArray().Select(x => x.GetString()).ToArray();
            Check.Equal("-s|" + serial + "|shell|wm size", string.Join("|", recArgs), "fake adb получил точные аргументы");
            Check.False(recArgs.Any(a => a is not null && (a.Contains("powershell", StringComparison.OrdinalIgnoreCase) || a.Contains("cmd.exe", StringComparison.OrdinalIgnoreCase))), "host-shell не используется");

            // stderr при коде 0 остаётся stderr, код реальный.
            File.Delete(argsPath);
            chunks.Clear();
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_FAKE_SHELL", "stderr-ok");
            var stderrOk = await ShellCommandRunner.RunAsync(FakeEnv.AdbPath, serial, "ls /data", c => { lock (chunks) chunks.Add(c); });
            Check.True(stderrOk.Outcome == ShellOutcome.Completed && stderrOk.ExitCode == 0, "stderr при коде 0 не ошибка транспорта");
            Check.True(chunks.Any(c => c.IsError && c.Text.Contains("warning: fake stderr")), "stderr помечен");

            // Код 127 — реальный код завершения, не ошибка транспорта.
            chunks.Clear();
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_FAKE_SHELL", "fail-127");
            var fail127 = await ShellCommandRunner.RunAsync(FakeEnv.AdbPath, serial, "wmx size", c => { lock (chunks) chunks.Add(c); });
            Check.True(fail127.Outcome == ShellOutcome.Completed && fail127.ExitCode == 127, "код 127 передан как код завершения");
            Check.True(chunks.Any(c => c.IsError && c.Text.Contains("/system/bin/sh: wmx: not found")), "shell stderr содержит причину");
            Check.False(ShellCommandRunner.LooksLikeTransportError("/system/bin/sh: wmx: not found"), "shell not found не транспортная ошибка");

            // Ошибка транспорта: без выдуманного кода завершения.
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_FAKE_SHELL", "transport");
            var transport = await ShellCommandRunner.RunAsync(FakeEnv.AdbPath, serial, "wm size");
            Check.True(transport.Outcome == ShellOutcome.TransportError, "ошибка транспорта распознана");
            Check.True(transport.ExitCode is null, "при ошибке транспорта код не выдумывается");
            Check.Contains("device offline", transport.ErrorDetail, "детали ошибки транспорта сохранены");
            Check.True(ShellCommandRunner.LooksLikeTransportError("adb: device '" + serial + "' not found"), "adb: device not found — транспорт");

            // Ошибка старта: без кода завершения.
            var startFail = await ShellCommandRunner.RunAsync(Path.Combine(work, "missing-adb.exe"), serial, "wm size");
            Check.True(startFail.Outcome == ShellOutcome.StartFailed, "ошибка старта распознана");
            Check.True(startFail.ExitCode is null, "при ошибке старта код не выдумывается");
            Check.True(!string.IsNullOrWhiteSpace(startFail.ErrorDetail), "ошибка старта содержит детали");

            // Потоковый вывод порциями до завершения процесса.
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_FAKE_SHELL", "progress");
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_FAKE_SHELL_DELAY_MS", "180");
            var times = new List<long>();
            var collected = new StringBuilder();
            var sw = Stopwatch.StartNew();
            var progress = await ShellCommandRunner.RunAsync(FakeEnv.AdbPath, serial, "stream", c =>
            {
                lock (times) { times.Add(sw.ElapsedMilliseconds); collected.Append(c.Text); }
            });
            sw.Stop();
            Check.True(progress.Outcome == ShellOutcome.Completed && progress.ExitCode == 0, "потоковая команда завершена");
            Check.True(times.Count >= 2, "вывод приходит несколькими порциями");
            Check.True(times[0] < sw.ElapsedMilliseconds - 150, "первая порция пришла до завершения процесса");
            Check.Contains("stream line 3", collected.ToString(), "полный потоковый вывод получен");

            // Отмена: только свой процесс, результат Canceled без кода.
            Environment.SetEnvironmentVariable("FANCYADBMIRROR_FAKE_SHELL", "hang");
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cts = new CancellationTokenSource();
            var cancelWatch = Stopwatch.StartNew();
            var runTask = ShellCommandRunner.RunAsync(FakeEnv.AdbPath, serial, "logcat", c =>
            {
                if (c.Text.Contains("started")) started.TrySetResult();
            }, cts.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check.True(started.Task.IsCompletedSuccessfully, "команда hang начала вывод");
            cts.Cancel();
            var canceled = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
            cancelWatch.Stop();
            Check.True(canceled.Outcome == ShellOutcome.Canceled, "отмена даёт Canceled");
            Check.True(canceled.ExitCode is null, "при отмене код завершения не выдумывается");
            Check.True(cancelWatch.ElapsedMilliseconds < 4000, "отмена завершает процесс быстро");
            // Проверим, что PID тестового adb больше не жив (или уже завершён).
            var records = FakeEnv.ReadArgs(argsPath);
            JsonElement? lastRec = records.Count > 0 ? records[^1] : null;
            Check.True(lastRec is not null, "запись запуска для отмены есть");
            if (lastRec is { } lastRecord && lastRecord.TryGetProperty("pid", out var pidEl))
            {
                try
                {
                    using var proc = Process.GetProcessById(pidEl.GetInt32());
                    Check.True(proc.HasExited, "процесс отменённого вызова завершён");
                }
                catch (ArgumentException) { Check.True(true, "процесс отменённого вызова завершён"); }
            }

            // Лимиты журнала: строки и байты, ранние строки удаляются.
            var buffer = new TerminalOutputBuffer();
            var removedTotal = 0;
            buffer.LinesRemoved += n => removedTotal += n;
            buffer.AppendOutput(false, "one\ntwo\npartial");
            Check.Equal(2, buffer.LineCount, "незавершённая строка не добавляется до перевода строки");
            buffer.FlushPending();
            Check.True(buffer.LineCount == 3 && buffer.Snapshot()[2].Text == "partial", "flush добавляет остаток строки");
            buffer.AppendOutput(true, "err line\n");
            Check.Equal(TerminalLineKind.Stderr, buffer.Snapshot()[^1].Kind, "stderr хранится с типом");
            Check.Contains("stderr: err line", buffer.PlainText(), "текст stderr с меткой");
            buffer.Clear();
            Check.True(buffer.LineCount == 0 && !buffer.Truncated && buffer.ByteCount == 0, "очистка сбрасывает журнал и обрезку");
            var big = new StringBuilder();
            for (var i = 1; i <= 10500; i++) big.Append("line ").Append(i).Append('\n');
            buffer.AppendOutput(false, big.ToString());
            Check.Equal(TerminalOutputBuffer.MaxLines, buffer.LineCount, "лимит 10 000 строк");
            Check.True(buffer.Truncated, "обрезка по строкам отмечена");
            Check.Equal(500, removedTotal, "удалены самые ранние 500 строк");
            Check.Equal("line 501", buffer.Snapshot()[0].Text, "в журнале остались последние строки");
            buffer.Clear();
            var longLine = new string('x', 500_000) + "\n";
            for (var i = 0; i < 9; i++) buffer.AppendOutput(false, longLine);
            Check.True(buffer.Truncated && buffer.ByteCount <= TerminalOutputBuffer.MaxBytes, "лимит 4 МиБ соблюдается");
            Check.Equal(8, buffer.LineCount, "при превышении 4 МиБ удаляются ранние строки");

            // История и навигация ↑/↓ с черновиком.
            var history = new CommandHistory();
            Check.True(history.Add("  wm size  "), "история принимает команду");
            Check.False(history.Add("wm size"), "последовательный дубликат объединяется");
            Check.True(history.Add("df -h /data"), "вторая команда добавлена");
            Check.True(history.Add("wm size"), "непоследовательный повтор допустим");
            Check.False(history.Add("input text secret"), "вероятный секрет не попадает в историю");
            Check.Equal(3, history.Items.Count, "история не содержит секрет и дубликат");
            var nav = new CommandHistoryNavigator(history);
            Check.Equal("wm size", nav.Up("draft text"), "↑ из черновика даёт последнюю команду");
            Check.Equal("df -h /data", nav.Up(null), "↑ ведёт к предыдущей");
            Check.Equal("wm size", nav.Up(null), "↑ ведёт к самой ранней");
            Check.Equal("wm size", nav.Up(null), "↑ на границе остаётся на месте");
            Check.Equal("df -h /data", nav.Down(null), "↓ возвращает к более новой");
            Check.Equal("wm size", nav.Down(null), "↓ до последней команды");
            Check.Equal("draft text", nav.Down(null), "↓ за последней возвращает черновик");
            Check.True(nav.Down(null) is null && !nav.IsBrowsing, "↓ вне истории ничего не делает");
            Check.Equal("wm size", nav.Up("new draft"), "повторный ↑ снова начинает с последней");
            nav.Reset();
            Check.True(!nav.IsBrowsing, "сброс навигации после запуска");
            var cap = new CommandHistory();
            for (var i = 1; i <= 105; i++) cap.Add("cmd " + i);
            Check.Equal(100, cap.Items.Count, "история хранит 100 команд");
            Check.Equal("cmd 6", cap.Items[0], "самые ранние записи вытесняются");

            // Настройки и локализация: отдельное хранилище не зависит от settings.json.
            var settingsPath = Path.Combine(work, "settings.json");
            var store = new SettingsStore(settingsPath, Path.Combine(work, "fallback.json"));
            var settings = new AppSettings { MaxSize = 720, ControlEnabled = false };
            store.Save(settings);
            Check.False(File.ReadAllText(settingsPath).Contains("ShowDeviceImage", StringComparison.Ordinal), "в настройках нет поля изображения модели");
            Check.True(Loc.Russian["terminal.commandLine"] == "Командная строка" && Loc.English["terminal.commandLine"] == "Command line", "локализация кнопки входа терминала RU/EN");
            Check.True(Loc.Russian.TryGetValue("terminal.savedTab", out var ruTab) && ruTab.Contains("{0}") && Loc.English["terminal.savedTab"].Contains("{0}"), "локализация вкладки сохранённых с count");
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
    }

    private static Task TestSavedCommands()
    {
        var work = Path.Combine(Path.GetTempPath(), "fancyadbmirror-saved-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            // DPAPI CurrentUser: roundtrip и отсутствие открытого текста.
            var secretBytes = Encoding.UTF8.GetBytes("wm size secret payload");
            var protectedBytes = DpapiProtector.Protect(secretBytes);
            Check.False(protectedBytes.AsSpan().SequenceEqual(secretBytes), "DPAPI шифрует данные");
            Check.False(Encoding.UTF8.GetString(protectedBytes).Contains("wm size", StringComparison.Ordinal), "в зашифрованных байтах нет открытого текста");
            Check.True(DpapiProtector.Unprotect(protectedBytes).AsSpan().SequenceEqual(secretBytes), "DPAPI roundtrip CurrentUser");
            var tampered = protectedBytes.ToArray();
            tampered[tampered.Length / 2] ^= 0xFF;
            var tamperFailed = false;
            try { DpapiProtector.Unprotect(tampered); } catch (System.Security.Cryptography.CryptographicException) { tamperFailed = true; }
            Check.True(tamperFailed, "повреждённый DPAPI-блок отклоняется");

            // Env override каталога только для тестов/QA.
            var dir = Path.Combine(work, "store-env");
            using (new EnvScope().Set(SavedCommandStore.DirectoryEnv, dir))
            {
                var forApp = SavedCommandStore.ForApp();
                Check.Equal(Path.GetFullPath(dir), forApp.DirectoryPath, "FANCYADBMIRROR_CONSOLE_STORE задаёт каталог хранилища");
            }
            using (new EnvScope().Set(SavedCommandStore.DirectoryEnv, null))
            {
                var localPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var forApp = SavedCommandStore.ForApp();
                Check.Equal(Path.GetFullPath(Path.Combine(localPath, "FancyADBMirror", "console")), forApp.DirectoryPath, "обычный режим — LocalAppData");
            }

            // Roundtrip, дубликаты, порядок, удаление и отсутствие serial/сети.
            var store = new SavedCommandStore(dir);
            Check.Equal(0, store.Load().Count, "новое хранилище пусто");
            Check.False(store.CorruptOnLoad, "отсутствие файла — не повреждение");
            Check.Equal(SavedCommandAddResult.Invalid, store.Add("   "), "пустая команда не сохраняется");
            Check.Equal(SavedCommandAddResult.Invalid, store.Add("wm size\nwm density"), "многострочная команда не сохраняется");
            Check.Equal(SavedCommandAddResult.Added, store.Add("  wm size  "), "первая команда сохранена");
            var fileBytes = File.ReadAllBytes(store.FilePath);
            var rawText = Encoding.UTF8.GetString(fileBytes);
            Check.False(rawText.Contains("wm size", StringComparison.Ordinal), "файл хранилища не содержит команду открытым текстом");
            Check.False(rawText.Contains("adb-", StringComparison.OrdinalIgnoreCase), "файл хранилища не содержит serial");
            var decrypted = Encoding.UTF8.GetString(DpapiProtector.Unprotect(fileBytes));
            Check.Contains("\"Commands\":[\"wm size\"]", decrypted, "внутри только команда");
            Check.False(decrypted.Contains("adb-", StringComparison.OrdinalIgnoreCase), "в payload нет serial");
            Check.False(decrypted.Contains("results", StringComparison.OrdinalIgnoreCase) || decrypted.Contains("stdout", StringComparison.OrdinalIgnoreCase), "в payload нет результатов");
            Check.Equal(SavedCommandAddResult.Duplicate, store.Add(" wm size "), "дубликат не создаётся (после внешних пробелов)");
            Check.Equal(SavedCommandAddResult.Added, store.Add("df -h /data"), "вторая команда добавлена");
            Check.True(store.Items.SequenceEqual(new[] { "df -h /data", "wm size" }), "новые команды первыми");
            Check.Equal(SavedCommandAddResult.Duplicate, store.Add("df -h /data"), "повторный клик не создаёт дубликат");
            Check.Equal(2, store.Items.Count, "количество записей не изменилось");

            // Переживает пересоздание (перезапуск) и удаляется.
            var reloaded = new SavedCommandStore(dir);
            Check.True(reloaded.Load().SequenceEqual(new[] { "df -h /data", "wm size" }), "список восстанавливается после перезапуска");
            Check.Equal(SavedCommandRemoveResult.Removed, reloaded.Remove("df -h /data"), "удаление записи");
            var afterRemove = new SavedCommandStore(dir);
            Check.True(afterRemove.Load().SequenceEqual(new[] { "wm size" }), "удаление сохраняется на диске");
            Check.Equal(SavedCommandRemoveResult.NotFound, afterRemove.Remove("missing command"), "удаление отсутствующей записи");
            Check.Equal(0, Directory.GetFiles(dir).Count(f => f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)), "временных файлов атомарной записи не осталось");
            Check.Equal(SavedCommandStore.FileName, Path.GetFileName(Directory.GetFiles(dir).Single()), "в каталоге только файл хранилища");

            // Повреждённый файл: пустой список без исключения; следующая запись восстанавливает хранилище.
            File.WriteAllBytes(afterRemove.FilePath, Encoding.UTF8.GetBytes("not a dpapi blob"));
            var broken = new SavedCommandStore(dir);
            Check.Equal(0, broken.Load().Count, "повреждённый файл даёт пустой список");
            Check.True(broken.CorruptOnLoad, "повреждение отмечено");
            Check.Equal(SavedCommandAddResult.Added, broken.Add("getprop ro.build.version.release"), "после повреждения можно сохранить заново");
            var recovered = new SavedCommandStore(dir);
            Check.True(recovered.Load().SequenceEqual(new[] { "getprop ro.build.version.release" }), "хранилище восстановлено после новой записи");
            Check.False(recovered.CorruptOnLoad, "новый файл читается без ошибок");

            // Ошибка записи: список не меняется, возвращается Failed.
            var blockedDir = Path.Combine(work, "blocked");
            File.WriteAllText(blockedDir, "file blocks directory");
            var failedStore = new SavedCommandStore(blockedDir);
            failedStore.Load();
            Check.Equal(SavedCommandAddResult.Failed, failedStore.Add("wm density"), "ошибка записи возвращает Failed");
            Check.Equal(0, failedStore.Items.Count, "при ошибке список не меняется");

            // Общее хранилище не привязано к устройству и не содержит serial в составе.
            var shared = new SavedCommandStore(Path.Combine(work, "shared"));
            shared.Load();
            shared.Add("wm size");
            var sharedReload = new SavedCommandStore(Path.Combine(work, "shared"));
            Check.True(sharedReload.Load().SequenceEqual(new[] { "wm size" }), "общее хранилище не зависит от выбранного устройства");
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
        return Task.CompletedTask;
    }

    private static Task TestWindowGeometry()
    {
        // Валидация и минимумы.
        var raw = new WindowPlacementSettings { Left = 100, Top = 80, Width = 50, Height = 20, Maximized = true, MonitorDevice = "  \\\\.\\DISPLAY1  " };
        var sanitized = WindowGeometry.Sanitize(raw, 480, 320);
        Check.True(sanitized is not null && sanitized.Width == 480 && sanitized.Height == 320, "размеры терминала ограничены минимумом 480×320");
        Check.True(sanitized!.Left == 100 && sanitized.Top == 80 && sanitized.Maximized, "позиция и maximized сохраняются при санитизации");
        Check.Equal("\\\\.\\DISPLAY1", sanitized.MonitorDevice, "имя монитора нормализовано");
        Check.Equal(160.0, WindowGeometry.Sanitize(new WindowPlacementSettings { Left = 0, Top = 0, Width = 20, Height = 10 }, 160, 160)!.Width, "scrcpy минимум ширины 160");
        Check.Equal(160.0, WindowGeometry.Sanitize(new WindowPlacementSettings { Left = 0, Top = 0, Width = 20, Height = 10 }, 160, 160)!.Height, "scrcpy минимум высоты 160");
        Check.True(WindowGeometry.Sanitize(new WindowPlacementSettings { Left = 0, Top = 0, Width = 0, Height = 100 }, 480, 320) is null, "нулевая ширина отбрасывается");
        Check.True(WindowGeometry.Sanitize(new WindowPlacementSettings { Left = 0, Top = 0, Width = -10, Height = 100 }, 480, 320) is null, "отрицательная ширина отбрасывается");
        Check.True(WindowGeometry.Sanitize(new WindowPlacementSettings { Left = double.NaN, Top = 0, Width = 500, Height = 400 }, 480, 320) is null, "NaN координата отбрасывается");
        Check.True(WindowGeometry.Sanitize(new WindowPlacementSettings { Left = 0, Top = double.PositiveInfinity, Width = 500, Height = 400 }, 480, 320) is null, "бесконечность отбрасывается");
        Check.True(WindowGeometry.Sanitize(new WindowPlacementSettings { Left = 0, Top = 0, Width = 500 }, 480, 320) is null, "отсутствующая высота отбрасывается");
        Check.True(WindowGeometry.Sanitize(null, 480, 320) is null, "null размещение допустим");
        Check.Equal(WindowGeometry.MaxWindowSize, WindowGeometry.Sanitize(new WindowPlacementSettings { Left = 0, Top = 0, Width = 1_000_000, Height = 500 }, 480, 320)!.Width, "абсурдно большой размер ограничивается сверху");

        // Один монитор: позиция сохраняется, окно целиком удерживается в рабочей области.
        var primary = new MonitorArea("\\\\.\\DISPLAY1", new ScreenRect(0, 0, 1920, 1040));
        var monitors = new[]
        {
            primary,
            new MonitorArea("\\\\.\\DISPLAY2", new ScreenRect(1920, 0, 1920, 1040)),
            new MonitorArea("\\\\.\\DISPLAYLEFT", new ScreenRect(-1920, 0, 1920, 1040)),
        };
        Check.True(WindowGeometry.TryResolve(new WindowPlacementSettings { Left = 100, Top = 90, Width = 800, Height = 600, MonitorDevice = "\\\\.\\DISPLAY1", Maximized = true }, monitors, 480, 320, out var r1), "корректная геометрия разрешается");
        Check.True(r1.Left == 100 && r1.Top == 90 && r1.Width == 800 && r1.Height == 600 && r1.Maximized && r1.MonitorDevice == "\\\\.\\DISPLAY1", "позиция/размер/maximized восстанавливаются без изменений");
        Check.True(WindowGeometry.TryResolve(new WindowPlacementSettings { Left = 1800, Top = 980, Width = 800, Height = 600, MonitorDevice = "\\\\.\\DISPLAY1" }, monitors, 480, 320, out var r2), "окно у края разрешается");
        Check.True(r2.Left == 1120 && r2.Top == 440 && r2.Width == 800 && r2.Height == 600, "окно clamp-ится внутрь рабочей области");
        Check.True(r2.Left >= primary.WorkArea.Left && r2.Left + r2.Width!.Value <= primary.WorkArea.Right + 0.01 && r2.Top >= primary.WorkArea.Top && r2.Top + r2.Height!.Value <= primary.WorkArea.Bottom + 0.01, "окно полностью видимо на мониторе");
        Check.True(WindowGeometry.TryResolve(new WindowPlacementSettings { Left = 300, Top = 200, Width = 100, Height = 80, MonitorDevice = "\\\\.\\DISPLAY1" }, monitors, 480, 320, out var r3), "маленькая геометрия терминала разрешается");
        Check.True(r3.Width == 480 && r3.Height == 320 && r3.Left == 300 && r3.Top == 200, "маленький размер увеличивается до минимума");

        // Смена/отключение монитора: центрирование на ближайшем/подключённом мониторе.
        Check.True(WindowGeometry.TryResolve(new WindowPlacementSettings { Left = 2100, Top = 100, Width = 800, Height = 600, MonitorDevice = "\\\\.\\DISPLAYGONE" }, monitors, 480, 320, out var r4), "отключённый монитор разрешается");
        Check.Equal("\\\\.\\DISPLAY2", r4.MonitorDevice, "выбран ближайший подключённый монитор");
        Check.True(r4.Left == 2480 && r4.Top == 220, "окно отключённого монитора центрируется на ближайшем");
        Check.True(WindowGeometry.TryResolve(new WindowPlacementSettings { Left = 4000, Top = 100, Width = 640, Height = 480, MonitorDevice = "\\\\.\\DISPLAY3OFF" }, monitors, 160, 160, out var r5), "монитор вне всех рабочих областей разрешается");
        Check.Equal("\\\\.\\DISPLAY2", r5.MonitorDevice, "для далёкого окна выбран ближайший монитор");
        Check.True(r5.Left == 2560 && r5.Top == 280, "далёкое окно центрируется на ближайшем мониторе");

        // Многомониторность и отрицательные координаты.
        Check.True(WindowGeometry.TryResolve(new WindowPlacementSettings { Left = -1500, Top = 100, Width = 640, Height = 480, MonitorDevice = "\\\\.\\DISPLAYLEFT" }, monitors, 160, 160, out var r6), "левый монитор с отрицательными координатами поддерживается");
        Check.True(r6.MonitorDevice == "\\\\.\\DISPLAYLEFT" && r6.Left == -1500 && r6.Top == 100 && r6.Width == 640 && r6.Height == 480, "позиция на левом мониторе сохраняется");
        Check.True(WindowGeometry.TryResolve(new WindowPlacementSettings { Left = 2000, Top = 150, Width = 640, Height = 480 }, monitors, 160, 160, out var r7), "scrcpy без имени монитора разрешается по координатам");
        Check.True(r7.MonitorDevice == "\\\\.\\DISPLAY2" && r7.Left == 2000 && r7.Top == 150 && r7.Width == 640 && r7.Height == 480, "окно scrcpy остаётся на своём мониторе");
        Check.True(WindowGeometry.TryResolve(new WindowPlacementSettings { Left = -500, Top = -1000, Width = 640, Height = 480 }, monitors, 160, 160, out var r8), "полностью невидимое окно scrcpy разрешается");
        Check.True(r8.Left == -1280 && r8.Top == 280 && r8.MonitorDevice == "\\\\.\\DISPLAYLEFT", "полностью невидимое окно центрируется на ближайшем мониторе");
        Check.True(WindowGeometry.TryResolve(new WindowPlacementSettings { Left = 0, Top = 0, Width = 5000, Height = 5000 }, monitors, 160, 160, out var r9), "огромный размер scrcpy разрешается");
        Check.True(r9.Width == 1920 && r9.Height == 1040 && r9.Left == 0 && r9.Top == 0, "размер ограничивается рабочей областью");
        Check.False(WindowGeometry.TryResolve(null, monitors, 480, 320, out _), "без сохранённой геометрии поведение по умолчанию");
        Check.False(WindowGeometry.TryResolve(raw, Array.Empty<MonitorArea>(), 480, 320, out _), "без мониторов восстановление невозможно");
        Check.False(WindowGeometry.TryResolve(new WindowPlacementSettings { Left = 1, Top = 2, Width = 0, Height = 300 }, monitors, 480, 320, out _), "битая геометрия не ломает восстановление");

        // Сериализация AppSettings и обратная совместимость.
        var settings = new AppSettings
        {
            LastSerial = "adb-SECRET-serial",
            TerminalPlacement = new WindowPlacementSettings { Left = 120, Top = 70, Width = 900, Height = 610, Maximized = true, MonitorDevice = "\\\\.\\DISPLAY2" },
            ScrcpyPlacement = new WindowPlacementSettings { Left = 220, Top = 140, Width = 640, Height = 480, Maximized = false },
        };
        settings.Normalize();
        var json = System.Text.Json.JsonSerializer.Serialize(settings);
        var roundtrip = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!;
        roundtrip.Normalize();
        Check.True(roundtrip.TerminalPlacement is { Left: 120, Top: 70, Width: 900, Height: 610, Maximized: true } && roundtrip.TerminalPlacement.MonitorDevice == "\\\\.\\DISPLAY2", "TerminalPlacement переживает JSON roundtrip");
        Check.True(roundtrip.ScrcpyPlacement is { Left: 220, Top: 140, Width: 640, Height: 480, Maximized: false }, "ScrcpyPlacement переживает JSON roundtrip");
        var placementJson = System.Text.Json.JsonSerializer.Serialize(settings.TerminalPlacement);
        Check.False(placementJson.Contains("SECRET", StringComparison.OrdinalIgnoreCase) || placementJson.Contains("Serial", StringComparison.OrdinalIgnoreCase), "в геометрии нет serial");
        Check.False(placementJson.Contains("adb-", StringComparison.OrdinalIgnoreCase), "в геометрии нет идентификатора устройства");
        var legacy = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"MaxSize\":720,\"ControlEnabled\":false}")!;
        legacy.Normalize();
        Check.True(legacy.TerminalPlacement is null && legacy.ScrcpyPlacement is null, "старый settings.json без геометрии читается с значениями по умолчанию");
        Check.False(legacy.AudioEnabled, "старый settings.json без звука читается с выключенным звуком");
        var broken = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"TerminalPlacement\":{\"Left\":0,\"Top\":0,\"Width\":0,\"Height\":100},\"ScrcpyPlacement\":{\"Left\":0,\"Top\":0,\"Width\":-5,\"Height\":-5}}")!;
        broken.Normalize();
        Check.True(broken.TerminalPlacement is null && broken.ScrcpyPlacement is null, "битые значения геометрии отбрасываются при загрузке");

        var work = Path.Combine(Path.GetTempPath(), "fancyadbmirror-geometry-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var store = new SettingsStore(Path.Combine(work, "settings.json"), Path.Combine(work, "fallback.json"));
            store.Save(settings);
            var loaded = store.Load();
            Check.True(loaded.TerminalPlacement is { Width: 900, Height: 610, Maximized: true } && loaded.ScrcpyPlacement is { Width: 640, Height: 480 }, "геометрия сохраняется в settings.json и переживает перезапуск");
            var legacyPath = Path.Combine(work, "legacy.json");
            File.WriteAllText(legacyPath, "{\"MaxSize\":720}");
            var legacyStore = new SettingsStore(legacyPath, Path.Combine(work, "fallback2.json"));
            var legacyLoaded = legacyStore.Load();
            Check.True(legacyLoaded.TerminalPlacement is null && legacyLoaded.ScrcpyPlacement is null, "SettingsStore читает старый файл без геометрии");
            var corruptPath = Path.Combine(work, "corrupt.json");
            File.WriteAllText(corruptPath, "{\"TerminalPlacement\":{\"Left\":\"bad\"}}");
            var corruptStore = new SettingsStore(corruptPath, Path.Combine(work, "fallback3.json"));
            var corruptLoaded = corruptStore.Load();
            Check.True(corruptLoaded.MaxSize == 1080 && corruptLoaded.TerminalPlacement is null, "повреждённые значения геометрии не мешают запуску");
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }

        // Аргументы scrcpy с сохранённой геометрией и без неё.
        var baseOptions = new ScrcpyOptions("USB123", 1080, 60, 8, false, "FancyADBMirror — Pixel 8");
        var without = string.Join("|", ScrcpyArguments.Build(baseOptions));
        Check.NotContains("--window-x", without, "без сохранённой геометрии --window-x не добавляется");
        Check.NotContains("--window-y", without, "без сохранённой геометрии --window-y не добавляется");
        Check.NotContains("--window-width", without, "без сохранённой геометрии --window-width не добавляется");
        Check.NotContains("--window-height", without, "без сохранённой геометрии --window-height не добавляется");
        var withPlacement = ScrcpyArguments.Build(baseOptions with
        {
            Placement = new WindowPlacementSettings { Left = 220, Top = 140, Width = 640, Height = 480, Maximized = true },
        });
        var joined = string.Join("|", withPlacement);
        Check.Contains("--window-x|220", joined, "scrcpy получает --window-x");
        Check.Contains("--window-y|140", joined, "scrcpy получает --window-y");
        Check.Contains("--window-width|640", joined, "scrcpy получает --window-width");
        Check.Contains("--window-height|480", joined, "scrcpy получает --window-height");
        Check.NotContains("--window-maximized", joined, "неподдерживаемый CLI-флаг maximized не передаётся");
        Check.Contains("--serial|USB123", joined, "остальные аргументы scrcpy сохранены");
        var brokenArgs = string.Join("|", ScrcpyArguments.Build(baseOptions with { Placement = new WindowPlacementSettings { Left = 10, Top = 10, Width = 0, Height = 100 } }));
        Check.NotContains("--window-x", brokenArgs, "битая геометрия не добавляет --window-x");
        Check.NotContains("--window-width", brokenArgs, "битая геометрия не добавляет --window-width");
        var tinyArgs = string.Join("|", ScrcpyArguments.Build(baseOptions with { Placement = new WindowPlacementSettings { Left = 10, Top = 10, Width = 20, Height = 30 } }));
        Check.Contains("--window-width|160", tinyArgs, "минимальная ширина scrcpy 160 передаётся");
        Check.Contains("--window-height|160", tinyArgs, "минимальная высота scrcpy 160 передаётся");
        return Task.CompletedTask;
    }

    private static Task TestLocalization()
    {
        var ruKeys = Loc.Russian.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        var enKeys = Loc.English.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        Check.True(ruKeys.SequenceEqual(enKeys), "наборы ключей RU и EN совпадают");
        Check.True(ruKeys.Count > 120, $"ключей достаточно ({ruKeys.Count})");
        var placeholder = new Regex(@"\{(\d+)\}");
        foreach (var key in ruKeys)
        {
            var ru = Loc.Russian[key];
            var en = Loc.English.GetValueOrDefault(key, string.Empty);
            Check.True(ru.Length > 0 && en.Length > 0, $"непустой перевод: {key}");
            var ruPh = placeholder.Matches(ru).Select(m => m.Value).Distinct().OrderBy(x => x).ToList();
            var enPh = placeholder.Matches(en).Select(m => m.Value).Distinct().OrderBy(x => x).ToList();
            Check.True(ruPh.SequenceEqual(enPh), $"плейсхолдеры совпадают: {key}");
            if (key is not ("lang.ru" or "language.tooltip" or "language.systemMenu"))
                Check.False(Regex.IsMatch(en, @"[А-Яа-яЁё]"), $"в EN нет кириллицы: {key}");
        }
        Check.True(Loc.Russian["main.open"] == "Открыть экран" && Loc.English["main.open"] == "Open screen", "кнопка запуска переведена");
        Check.True(Loc.Russian["panel.lockNotice"] == "Можно подключить только один телефон", "текст блокировки RU");
        Check.True(Loc.English["panel.lockNotice"] == "Only one phone can be connected at a time", "текст блокировки EN");
        Check.True(Loc.DetectSystemLanguage() is Loc.Ru or Loc.En, "определение языка системы возвращает ru/en");
        var old = Loc.Language;
        try
        {
            Loc.SetLanguage(Loc.En, notify: false);
            Check.Equal(Loc.English["main.stop"], Loc.T("main.stop"), "переключение на EN");
            Loc.SetLanguage(Loc.Ru, notify: false);
            Check.Equal(Loc.Russian["main.stop"], Loc.T("main.stop"), "переключение на RU");
        }
        finally
        {
            Loc.SetLanguage(old, notify: false);
        }
        return Task.CompletedTask;
    }

    private static async Task TestSingleInstance()
    {
        var name = @"Local\FancyADBMirror.Tests." + Guid.NewGuid().ToString("N");
        using var first = new SingleInstanceGuard(name);
        Check.True(first.IsFirstInstance, "первый экземпляр — владелец");
        using var activated = new ManualResetEventSlim(false);
        first.Activated += () => activated.Set();

        var secondIsFirst = true;
        await Task.Run(() =>
        {
            using var second = new SingleInstanceGuard(name);
            secondIsFirst = second.IsFirstInstance;
            SingleInstanceGuard.SignalExisting(name);
        });
        Check.False(secondIsFirst, "второй экземпляр не становится владельцем");
        Check.True(activated.Wait(3000), "первый экземпляр получает сигнал активации");
    }
}

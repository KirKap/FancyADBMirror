using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using FancyADBMirror.App.Controls;
using FancyADBMirror.Core;

namespace FancyADBMirror.App;

public partial class MainWindow : Window
{
    private enum MainMode { Idle, Launching, Running, Stopping }
    private enum ViewKind { Loading, Empty, Locked, Conflict, AdbError, MissingTools }
    private enum LinkAction { None, Refresh, Details, Reconnect, SpecifyPath }
    private enum ImageLayoutKind { Full, CompactSide, CompactBelow }

    private sealed record LostInfo(bool WasNetwork, bool CanReconnect, string Serial);
    private sealed record UiError(string Key, object?[]? Args, string? Detail);

    private sealed record BatteryPresentation(
        bool HasLevel,
        int? Level,
        BatteryStatus Status,
        bool Low,
        string? LabelKey,
        string ToneKey,
        string PercentBrushKey,
        bool ShowBolt,
        bool ShowQuestion,
        string Hint);

    private readonly App _app;
    private readonly AppSettings _settings;
    private readonly ScrcpySession _session = new();
    private readonly CancellationTokenSource _lifetime = new();

    private AdbClient? _adb;
    private ToolInfo? _adbInfo;
    private ToolInfo? _scrcpyInfo;
    private bool _installDialogOpen;
    private IReadOnlyList<AdbDevice> _devices = Array.Empty<AdbDevice>();
    private AdbDevice? _active;
    private string? _activeSerial;
    private ViewKind _view = ViewKind.Loading;
    private MainMode _mode = MainMode.Idle;
    private bool _sessionControl = true;
    private bool _refreshing;
    private bool _refreshAgain;
    private bool _disconnecting;
    private bool _loaded;
    private bool _startupStarted;
    private bool _userInteractedBeforeInitialFocus;
    private bool _closed;
    private bool _allowClose;
    private bool _closeConfirmOpen;
    private bool _initialFocusDone;
    private bool _wifiDialogVisited;
    private bool _narrow;
    private bool _syncingMode;

    private LostInfo? _lostInfo;
    private SessionStatus? _failure;
    private string? _failureDetail;
    private UiError? _disconnectError;
    private string? _disconnectErrorDetail;
    private AdbListError _listErrorKind;
    private string? _listErrorDetail;

    private BatteryInfo? _battery;
    private string? _batterySerial;
    private CancellationTokenSource? _batteryCts;
    private int _batteryGen;
    private bool _batteryInFlight;
    private bool _lowAnnounced;

    private TrayIcon? _tray;
    private bool _hiddenToTray;
    private bool _windowsShutdown;
    private bool _trayError;
    private WindowState _lastNonMinimizedState = WindowState.Normal;
    private WindowHelper.PlacementSnapshot? _hiddenPlacement;
    private SettingsWindow? _settingsWindow;
    private TerminalWindow? _terminalWindow;
    private CancellationTokenSource? _scrcpyTrackingCts;
    private int _scrcpyTrackGeneration;

    private LanguageMenu? _languageMenu;
    private WifiWindow? _wifiWindow;
    private DispatcherTimer? _copyTimer;
    private string? _copiedSerial;

    private Button? _statusLink1;
    private Button? _statusLink2;
    private LinkAction _link1Action;
    private LinkAction _link2Action;
    private string _statusSignature = "";
    private string _mainButtonSignature = "";
    private string _imageSignature = "";
    private ImageLayoutKind _imageLayout = ImageLayoutKind.Full;

    public MainWindow()
    {
        InitializeComponent();
        _app = (App)Application.Current;
        _settings = _app.Settings;
        _activeSerial = _settings.LastSerial;
        WindowHelper.PrepareWindow(this);
        WindowHelper.SetClientSize(this, 648, 504);
        SourceInitialized += (_, _) =>
        {
            WindowHelper.SetMinClientSize(this, 480, 344);
            WindowHelper.SetClientSize(this, 648, 504);
        };

        try
        {
            _tray = new TrayIcon();
            _tray.OpenRequested += () => Dispatcher.BeginInvoke(new Action(ShowAndActivate));
            _tray.SettingsRequested += () => Dispatcher.BeginInvoke(new Action(OpenSettingsFromTray));
            _tray.ExitRequested += () => Dispatcher.BeginInvoke(new Action(() => { _ = ExitFromTrayAsync(); }));
        }
        catch
        {
            _tray = null;
        }
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) _lastNonMinimizedState = WindowState;
        };

        _session.StatusChanged += OnSessionStatusFromThread;
        Loc.LanguageChanged += OnLanguageChanged;
        Loaded += OnLoaded;
        Closed += OnClosed;
        SizeChanged += OnWindowSizeChanged;
        PreviewKeyDown += OnPreviewKeyDown;
        // Любое действие пользователя до завершения первичной загрузки отменяет отложенную начальную фокусировку:
        // async-проверка инструментов не должна перехватывать фокус после клика мышью или Tab.
        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => _userInteractedBeforeInitialFocus = true), handledEventsToo: true);
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, _) => _userInteractedBeforeInitialFocus = true), handledEventsToo: true);
        WindowHelper.AttachLanguageSystemMenu(this, OpenLanguageMenuFromSystem);

        ApplyLanguage(initial: true);
        UpdateUi();
    }

    // ───────────────────────── трей и показ окна ─────────────────────────

    /// <summary>Показывает скрытое в трей окно на прежнем месте с прежними размерами/состоянием и активирует его.</summary>
    public void ShowAndActivate()
    {
        if (_closed) return;
        var wasHidden = !IsVisible;
        if (wasHidden)
        {
            if (_hiddenToTray && _hiddenPlacement is { } placement)
            {
                _hiddenToTray = false;
                var target = WindowHelper.ComputeRestoreDip(placement, this);
                Show();
                WindowState = WindowState.Normal;
                Width = Math.Max(MinWidth, target.Width);
                Height = Math.Max(MinHeight, target.Height);
                Left = target.Left;
                Top = target.Top;
                if (placement.State == WindowState.Maximized) WindowState = WindowState.Maximized;
            }
            else if (!IsVisible)
            {
                Show();
            }
        }
        if (WindowState == WindowState.Minimized)
            WindowState = _lastNonMinimizedState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        EnsureWindowPlacement();
        Activate();
        WindowHelper.ForceForeground(this);
        ActivateOpenDialog();
        if (wasHidden && _mode == MainMode.Idle && ToolsReady)
            _ = RefreshAsync(manual: false);
    }

    private void ActivateOpenDialog()
    {
        var dialog = OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.IsActive)
                     ?? OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible)
                     ?? (_settingsWindow is { IsVisible: true } sw ? sw : null);
        if (dialog is null) return;
        if (dialog.WindowState == WindowState.Minimized) dialog.WindowState = WindowState.Normal;
        dialog.Activate();
        WindowHelper.ForceForeground(dialog);
    }

    /// <summary>Повторный запуск приложения: показать скрытое окно (активацию выполняет App).</summary>
    public void ActivateFromExternal() => ShowAndActivate();

    private void HideToTray()
    {
        if (_closed || _hiddenToTray) return;
        _hiddenPlacement = WindowHelper.CapturePlacement(this);
        _hiddenToTray = true;
        Hide();
    }

    private void EnsureWindowPlacement()
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || WindowState != WindowState.Normal) return;
        if (WindowHelper.IsWindowOnAnyMonitor(hwnd)) return;
        // Прежний монитор отключён или конфигурация изменилась — возвращаем окно в рабочую область основного экрана.
        var work = SystemParameters.WorkArea;
        Width = Math.Min(Math.Max(MinWidth, Width), work.Width);
        Height = Math.Min(Math.Max(MinHeight, Height), work.Height);
        Left = work.Left + (work.Width - Width) / 2;
        Top = work.Top + (work.Height - Height) / 2;
    }

    /// <summary>Завершение Windows: не мешать выходу, сразу убрать значок и остановить только свой процесс.</summary>
    public void PrepareForWindowsShutdown()
    {
        _windowsShutdown = true;
        _allowClose = true;
        var tray = _tray;
        _tray = null;
        try { tray?.Dispose(); } catch { }
    }

    public void DisposeTraySafe()
    {
        var tray = _tray;
        _tray = null;
        try { tray?.Dispose(); } catch { }
    }

    /// <summary>Явный выход из меню трея: убрать значок, штатно остановить свою трансляцию и закрыть приложение.</summary>
    private async Task ExitFromTrayAsync()
    {
        if (_closed) return;
        var active = _session.IsActive || _mode is MainMode.Running or MainMode.Launching or MainMode.Stopping || _disconnecting;
        if (active)
        {
            // Общее подтверждение выхода; отмена сохраняет прежнюю видимость окна и сеанс.
            var confirm = CreateConfirm("confirm.exit", "confirm.exitOk");
            var ok = confirm.ShowDialog();
            if (_closed || ok != true) return;
        }
        _allowClose = true;
        _closeConfirmOpen = false;
        var tray = _tray;
        _tray = null;
        try { tray?.Dispose(); } catch { }
        try
        {
            if (_session.IsActive || _mode is MainMode.Running or MainMode.Launching or MainMode.Stopping)
            {
                _mode = MainMode.Stopping;
                await StopOwnSessionAsync();
            }
            if (_disconnecting)
            {
                for (var i = 0; i < 50 && _disconnecting; i++) await Task.Delay(100);
            }
        }
        catch { }
        _mode = MainMode.Idle;
        if (!_closed) Close();
        Application.Current?.Shutdown();
    }

    private ConfirmWindow CreateConfirm(string messageKey, string okKey)
    {
        var dialog = new ConfirmWindow(messageKey, okKey);
        if (IsVisible)
        {
            dialog.Owner = this;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        dialog.Loaded += (_, _) =>
        {
            if (!IsVisible)
            {
                dialog.Activate();
                WindowHelper.ForceForeground(dialog);
            }
        };
        return dialog;
    }

    private void OpenSettingsFromTray()
    {
        if (_closed) return;
        if (_settingsWindow is { IsVisible: true } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            WindowHelper.ForceForeground(existing);
            return;
        }
        // Главное окно остаётся скрытым; открывается только единственный диалог параметров.
        OpenSettings(0, null);
    }
    // ───────────────────────── жизненный цикл ─────────────────────────

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        // Обычный запуск выводит главное окно на передний план, даже если процесс стартовал из фона.
        WindowHelper.ForceForeground(this);
        Motion.WireTree(this);
        RecomputeNarrow();
        await StartRuntimeAsync();
        if (_closed) return;
        if (!_initialFocusDone)
        {
            _initialFocusDone = true;
            FocusInitial(initial: true);
        }
    }

    /// <summary>
    /// Запуск с --autostart после входа в Windows: главное окно не показывается,
    /// но значок в трее, опрос устройств и заряд работают как обычно.
    /// </summary>
    public void StartHiddenAtSignIn()
    {
        _ = StartRuntimeAsync();
    }

    private async Task StartRuntimeAsync()
    {
        if (_startupStarted || _closed) return;
        _startupStarted = true;
        try
        {
            RecomputeNarrow();
            UpdateUi();
            await ReloadToolsAsync();
            if (_closed) return;
            await RefreshAsync(manual: false);
            if (_closed) return;
            StartPolling();
            StartBatteryLoop();
        }
        catch (OperationCanceledException) { }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _terminalWindow?.CloseForShutdown();
        _terminalWindow = null;
        CaptureScrcpyPlacementNow();
        CancelScrcpyTracking();
        _closed = true;
        _lifetime.Cancel();
        CancelBatteryQuery();
        _session.StatusChanged -= OnSessionStatusFromThread;
        Loc.LanguageChanged -= OnLanguageChanged;
        _languageMenu?.Dispose();
        _languageMenu = null;
        _copyTimer?.Stop();
        _tray?.Dispose();
        _tray = null;
        _session.Dispose();
        _lifetime.Dispose();
    }

    private async void StartPolling()
    {
        var skipped = 0;
        try
        {
            while (!_lifetime.IsCancellationRequested && !_closed)
            {
                await Task.Delay(1100, _lifetime.Token);
                if (_closed) break;
                if (!ToolsReady || _disconnecting || _mode is MainMode.Launching or MainMode.Stopping) continue;
                // В трее без трансляции запускаем adb только на каждом пятом такте.
                if (!IsVisible && _mode == MainMode.Idle && ++skipped < 5) continue;
                skipped = 0;
                await RefreshAsync(manual: false, periodic: true);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async void StartBatteryLoop()
    {
        try
        {
            while (!_lifetime.IsCancellationRequested && !_closed)
            {
                await Task.Delay(15000, _lifetime.Token);
                if (_closed) break;
                if (_view == ViewKind.Locked && _active is { IsReady: true } && _adb is not null && _batterySerial == _active.Serial)
                    _ = QueryBatteryAsync(_active.Serial, periodic: true);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void OnSessionStatusFromThread(SessionStatus status)
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => OnSessionStatus(status)));
    }

    private async void OnSessionStatus(SessionStatus status)
    {
        if (_closed) return;
        if (_mode != MainMode.Running || status.State is not (SessionState.Stopped or SessionState.Failed)) return;
        CancelScrcpyTracking();
        if (status.State == SessionState.Stopped)
        {
            _mode = MainMode.Idle;
            UpdateUi();
            await RefreshAsync(manual: false);
            if (_closed) return;
            UpdateUi();
            FocusAfterShowEnded();
        }
        else
        {
            await HandleRunningCrashAsync(status);
        }
    }

    // ───────────────────────── инструменты и опрос ADB ─────────────────────────

    private async Task ReloadToolsAsync()
    {
        var appDir = AppContext.BaseDirectory;
        var adbPath = _settings.AdbPath;
        var scrcpyPath = _settings.ScrcpyPath;
        var ct = _lifetime.Token;
        var tools = await Task.WhenAll(
            Task.Run(() => ToolLocator.ResolveAsync(ToolKind.Adb, adbPath, appDir, ct: ct)),
            Task.Run(() => ToolLocator.ResolveAsync(ToolKind.Scrcpy, scrcpyPath, appDir, ct: ct)));
        if (_closed) return;
        _adbInfo = tools[0];
        _scrcpyInfo = tools[1];
        _adb = _adbInfo.NotFound
            ? null
            : new AdbClient(_adbInfo.Path!) { ListTimeout = TimeSpan.FromSeconds(4) };
    }

    private async Task RefreshAsync(bool manual, bool periodic = false)
    {
        if (_closed) return;
        if (_refreshing)
        {
            if (manual) _refreshAgain = true;
            return;
        }
        _refreshing = true;
        var updateUi = true;
        try
        {
            do
            {
                _refreshAgain = false;
                if (_closed) break;
                if (_disconnecting || _mode is MainMode.Launching or MainMode.Stopping) break;
                if (!ToolsReady)
                {
                    if (_mode == MainMode.Idle)
                    {
                        _view = ViewKind.MissingTools;
                        _devices = Array.Empty<AdbDevice>();
                        _active = null;
                    }
                    break;
                }
                if (_adb is null) break;
                var q = await _adb.ListDevicesAsync(_lifetime.Token);
                if (_closed) break;
                if (_disconnecting || _mode is MainMode.Launching or MainMode.Stopping) break;
                if (!q.Ok)
                {
                    if (q.ErrorKind == AdbListError.Canceled) break;
                    if (_mode == MainMode.Idle)
                    {
                        _listErrorKind = q.ErrorKind;
                        _listErrorDetail = string.IsNullOrWhiteSpace(q.ErrorDetail) ? null : q.ErrorDetail;
                        _view = ViewKind.AdbError;
                    }
                    break;
                }
                _listErrorKind = AdbListError.None;
                _listErrorDetail = null;

                if (periodic && !_refreshAgain && _wifiWindow is null &&
                    _view is ViewKind.Empty or ViewKind.Locked or ViewKind.Conflict &&
                    _activeSerial == _active?.Serial && (_active is null || _devices.Contains(_active)) &&
                    _devices.SequenceEqual(q.Devices))
                {
                    updateUi = false;
                    break;
                }
                periodic = false;

                if (_mode == MainMode.Running)
                {
                    var cur = _activeSerial is null ? null : q.Devices.FirstOrDefault(d => d.Serial == _activeSerial);
                    if (_activeSerial is not null && (cur is null || !cur.IsReady))
                    {
                        await HandleConnectionLostDuringShowAsync(q.Devices, cur);
                        break;
                    }
                    _devices = q.Devices;
                    _active = cur ?? _active;
                    NotifyWifiDialog();
                    break;
                }

                ApplyDevices(q.Devices, detectLost: true);
                NotifyWifiDialog();
            }
            while (_refreshAgain && !_closed);
        }
        finally
        {
            _refreshing = false;
            if (!_closed && updateUi) UpdateUi();
        }
    }

    private void ApplyDevices(IReadOnlyList<AdbDevice> devices, bool detectLost)
    {
        var previous = _activeSerial;
        var previousDevice = previous is null ? null : (_active != null && _active.Serial == previous ? _active : _devices.FirstOrDefault(d => d.Serial == previous));
        _devices = devices;
        if (detectLost && previous is not null && devices.All(d => d.Serial != previous))
        {
            var wasNetwork = previousDevice?.IsNetwork ?? AdbTransport.IsNetwork(previous);
            var canReconnect = previousDevice?.CanDisconnectNetwork ?? AdbTransport.IsManualHostPort(previous);
            if (_lostInfo is null) _lostInfo = new LostInfo(wasNetwork, canReconnect, previous);
            _failure = null;
            _failureDetail = null;
            _activeSerial = null;
        }

        var decision = PhonePolicy.Decide(devices, _activeSerial);
        switch (decision.View)
        {
            case PhoneView.Locked:
                _view = ViewKind.Locked;
                _active = decision.Active;
                if (_activeSerial != decision.Active!.Serial)
                {
                    _activeSerial = decision.Active.Serial;
                    PersistLastSerial(decision.Active.Serial);
                }
                break;
            case PhoneView.Empty:
                _view = ViewKind.Empty;
                _active = null;
                if (_activeSerial is not null || _settings.LastSerial is not null)
                {
                    _activeSerial = null;
                    PersistLastSerial(null);
                }
                break;
            default:
                _view = ViewKind.Conflict;
                _active = null;
                if (_activeSerial is not null || _settings.LastSerial is not null)
                {
                    _activeSerial = null;
                    PersistLastSerial(null);
                }
                break;
        }
    }

    private void PersistLastSerial(string? serial)
    {
        if (_settings.LastSerial == serial) return;
        _settings.LastSerial = serial;
        _app.SaveSettings();
    }

    private void NotifyWifiDialog() => _wifiWindow?.NotifyMainDevices(_devices);

    // ───────────────────────── заряд телефона ─────────────────────────

    private void CancelBatteryQuery()
    {
        _batteryGen++;
        _batteryInFlight = false;
        try { _batteryCts?.Cancel(); } catch { }
        _batteryCts?.Dispose();
        _batteryCts = null;
    }

    /// <summary>Сбрасывает заряд при смене/отключении устройства и запускает чтение при подключении.</summary>
    private void SyncBatteryState()
    {
        var serial = _view == ViewKind.Locked && _active is { IsReady: true } && _adb is not null ? _active.Serial : null;
        if (serial is null)
        {
            if (_batterySerial is not null || _battery is not null)
            {
                CancelBatteryQuery();
                _batterySerial = null;
                _battery = null;
                _lowAnnounced = false;
            }
            return;
        }
        if (_batterySerial != serial)
        {
            CancelBatteryQuery();
            _batterySerial = serial;
            _battery = null;
            _lowAnnounced = false;
            _ = QueryBatteryAsync(serial, periodic: false);
        }
    }

    private async Task QueryBatteryAsync(string serial, bool periodic)
    {
        var adb = _adb;
        if (adb is null || _closed) return;
        if (periodic && _batteryInFlight) return;
        CancelBatteryQuery();
        var gen = _batteryGen;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _batteryCts = cts;
        _batteryInFlight = true;
        BatteryInfo info;
        try { info = await adb.GetBatteryAsync(serial, cts.Token); }
        catch (OperationCanceledException) { info = BatteryInfo.Unavailable; }
        catch (Exception) { info = BatteryInfo.Unavailable; }
        if (_closed || gen != _batteryGen) return;
        _batteryInFlight = false;
        if (_batterySerial != serial || _view != ViewKind.Locked || _active?.Serial != serial || _active?.IsReady != true) return;
        _battery = info;
        var isLow = info.LevelPercent is int lowLevel && lowLevel <= 15;
        var announceLow = isLow && !_lowAnnounced && info.LevelPercent is not null;
        if (isLow) { if (announceLow) _lowAnnounced = true; }
        else _lowAnnounced = false;
        UpdateUi();
        if (announceLow) AnnounceBatteryLow();
    }

    private BatteryPresentation ComputeBatteryPresentation()
    {
        var info = _battery;
        int? level = info?.LevelPercent is >= 0 and <= 100 ? info.LevelPercent : null;
        var status = info?.Status ?? BatteryStatus.Unknown;
        var hasLevel = level is not null;
        var low = hasLevel && level <= 15;
        var showQuestion = !hasLevel;
        string labelKey;
        string toneKey;
        var showBolt = false;

        if (!hasLevel && status == BatteryStatus.Unknown)
        {
            labelKey = "battery.unavailable";
            toneKey = "TextSecondary";
            showQuestion = true;
        }
        else
        {
            switch (status)
            {
                case BatteryStatus.Charging:
                    labelKey = "battery.charging"; toneKey = "Success"; showBolt = true; break;
                case BatteryStatus.Full:
                    labelKey = "battery.full"; toneKey = "Success"; break;
                case BatteryStatus.NotCharging:
                    labelKey = "battery.notCharging"; toneKey = "TextSecondary"; break;
                case BatteryStatus.Discharging:
                    if (low && hasLevel) { labelKey = "battery.low"; toneKey = "Warning"; }
                    else { labelKey = "battery.discharging"; toneKey = "TextSecondary"; }
                    break;
                default:
                    if (hasLevel) { labelKey = "battery.statusUnknown"; toneKey = "TextSecondary"; }
                    else { labelKey = "battery.unavailable"; toneKey = "TextSecondary"; showQuestion = true; }
                    break;
            }
        }

        var percentBrush = hasLevel && low ? "Warning" : "TextPrimary";
        var hint = BuildBatteryHint(hasLevel, level, status, low);
        return new BatteryPresentation(hasLevel, level, status, low, labelKey, toneKey, percentBrush, showBolt, showQuestion, hint);
    }

    private string BuildBatteryHint(bool hasLevel, int? level, BatteryStatus status, bool low)
    {
        if (!hasLevel && status == BatteryStatus.Unknown) return Loc.T("battery.unavailable");
        var parts = new List<string>();
        if (hasLevel && level is int lvl)
            parts.Add(Loc.Language == Loc.En ? $"Phone battery: {lvl}%." : $"Заряд телефона: {lvl} {RuPercentWord(lvl)}.");
        else
            parts.Add(Loc.Language == Loc.En ? "Phone battery: level unknown." : "Заряд телефона: уровень неизвестен.");

        string? statusKey = status switch
        {
            BatteryStatus.Charging => "battery.charging",
            BatteryStatus.Discharging => "battery.discharging",
            BatteryStatus.NotCharging => "battery.notCharging",
            BatteryStatus.Full => "battery.full",
            _ => hasLevel ? "battery.statusUnknown" : null,
        };
        if (statusKey is not null) parts.Add(Loc.T(statusKey) + ".");
        if (low) parts.Add(Loc.T("battery.low") + ".");
        return string.Join(" ", parts);
    }

    private static string RuPercentWord(int value)
    {
        var mod100 = value % 100;
        if (mod100 is >= 11 and <= 14) return "процентов";
        return (value % 10) switch
        {
            1 => "процент",
            2 or 3 or 4 => "процента",
            _ => "процентов",
        };
    }

    private static void ApplyBatteryRow(BatteryGlyph glyph, TextBlock percent, Path bolt, TextBlock label, BatteryPresentation b)
    {
        glyph.LevelPercent = b.HasLevel && b.Level is int level ? level : -1;
        glyph.ShowQuestion = b.ShowQuestion;
        glyph.SetResourceReference(BatteryGlyph.ToneBrushProperty, b.ToneKey);
        percent.Text = b.HasLevel ? $"{b.Level}%" : string.Empty;
        percent.Visibility = b.HasLevel ? Visibility.Visible : Visibility.Collapsed;
        percent.SetResourceReference(TextBlock.ForegroundProperty, b.PercentBrushKey);
        bolt.Visibility = b.ShowBolt ? Visibility.Visible : Visibility.Collapsed;
        bolt.SetResourceReference(Shape.FillProperty, b.ToneKey);
        label.Text = b.LabelKey is null ? string.Empty : Loc.T(b.LabelKey);
        label.SetResourceReference(TextBlock.ForegroundProperty, b.ToneKey);
    }

    private void AnnounceBatteryLow()
    {
        try
        {
            var text = ComputeBatteryPresentation().Hint;
            var element = _narrow ? (FrameworkElement)NarrowBatteryRow : WideBatteryRow;
            var peer = UIElementAutomationPeer.FromElement(MainActionButton) ?? UIElementAutomationPeer.CreatePeerForElement(MainActionButton);
            if (peer is not null)
                peer.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text, "FancyADBMirrorBatteryLow");
        }
        catch { }
    }

    private void AnnounceMode(string text)
    {
        try
        {
            var peer = UIElementAutomationPeer.FromElement(ControlSegment) ?? UIElementAutomationPeer.CreatePeerForElement(ControlSegment);
            peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text, "FancyADBMirrorMode");
        }
        catch { }
    }

    // ───────────────────────── запуск и остановка scrcpy ─────────────────────────

    private async Task LaunchAsync()
    {
        if (_closed || _mode != MainMode.Idle || _disconnecting) return;
        if (_view != ViewKind.Locked || _active is null || !_active.IsReady) return;
        if (_adbInfo is null || _adbInfo.NotFound || _scrcpyInfo is null || _scrcpyInfo.NotFound) return;

        ClearTransientForAction();
        var device = _active;
        var launchControl = _settings.ControlEnabled;
        var scrcpyPlacement = ResolveScrcpyPlacementForLaunch();
        var options = _settings.ToScrcpyOptions(device) with { Placement = scrcpyPlacement };
        _mode = MainMode.Launching;
        UpdateUi();
        FocusIdentifier();
        try
        {
            var started = await _session.StartAsync(_scrcpyInfo.Path!, options, _adbInfo.Path);
            if (_closed) return;
            if (started)
            {
                if (_mode == MainMode.Launching)
                {
                    _sessionControl = launchControl;
                    _mode = MainMode.Running;
                    UpdateUi();
                    StartScrcpyTracking(_session.ProcessId, scrcpyPlacement?.Maximized == true);
                    FocusIdentifier();
                }
                return;
            }
            if (_mode != MainMode.Launching) return;
            var status = _session.Status;
            _mode = MainMode.Idle;
            if (status.State == SessionState.Failed)
            {
                _failure = status;
                _failureDetail = _session.LastErrorDetail;
            }
            UpdateUi();
            await RefreshAsync(manual: false);
            if (_closed) return;
            UpdateUi();
            EnsureFocusValid();
        }
        catch (InvalidOperationException)
        {
            _mode = MainMode.Idle;
            UpdateUi();
        }
    }

    private async Task StopOwnSessionAsync()
    {
        CaptureScrcpyPlacementNow();
        CancelScrcpyTracking();
        try { await _session.StopAsync(); }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or OperationCanceledException) { }
    }

    // ───────────────────────── геометрия окна scrcpy ─────────────────────────

    private WindowPlacementSettings? ResolveScrcpyPlacementForLaunch()
    {
        if (_settings.ScrcpyPlacement is null) return null;
        return WindowGeometry.TryResolve(_settings.ScrcpyPlacement, WindowHelper.GetPhysicalMonitorAreas(), 160, 160, out var resolved)
            ? resolved
            : null;
    }

    private void StartScrcpyTracking(int? pid, bool restoreMaximized)
    {
        CancelScrcpyTracking();
        if (pid is not int processId || processId <= 0) return;
        var generation = ++_scrcpyTrackGeneration;
        var cts = new CancellationTokenSource();
        _scrcpyTrackingCts = cts;
        _ = ScrcpyWindowTracker.TrackAsync(processId, restoreMaximized, placement =>
        {
            if (_closed) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed || generation != _scrcpyTrackGeneration) return;
                ApplyObservedScrcpyPlacement(placement);
            }));
        }, cts.Token);
    }

    private void CancelScrcpyTracking()
    {
        var cts = _scrcpyTrackingCts;
        _scrcpyTrackingCts = null;
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
    }

    private void CaptureScrcpyPlacementNow()
    {
        if (_closed) return;
        if (_session.ProcessId is not int pid || pid <= 0) return;
        if (ScrcpyWindowTracker.TryCapture(pid, out var placement, out _))
            ApplyObservedScrcpyPlacement(placement);
    }

    private void ApplyObservedScrcpyPlacement(WindowPlacementSettings placement)
    {
        if (_closed) return;
        _settings.ScrcpyPlacement = new WindowPlacementSettings
        {
            Left = placement.Left,
            Top = placement.Top,
            Width = placement.Width,
            Height = placement.Height,
            Maximized = placement.Maximized,
        };
        _app.SaveSettings();
    }

    private async Task StopFromButtonAsync()
    {
        if (_closed || _mode != MainMode.Running) return;
        _mode = MainMode.Stopping;
        UpdateUi();
        await StopOwnSessionAsync();
        if (_closed) return;
        _mode = MainMode.Idle;
        await RefreshAsync(manual: false);
        if (_closed) return;
        UpdateUi();
        FocusAfterShowEnded();
    }

    private async Task HandleRunningCrashAsync(SessionStatus status)
    {
        _mode = MainMode.Idle;
        var serial = _activeSerial;
        var devices = _devices;
        var listOk = false;
        if (_adb is not null)
        {
            var q = await _adb.ListDevicesAsync(_lifetime.Token);
            if (_closed) return;
            if (q.Ok)
            {
                listOk = true;
                devices = q.Devices;
            }
        }
        if (listOk)
        {
            _devices = devices;
            var cur = serial is null ? null : devices.FirstOrDefault(d => d.Serial == serial);
            if (serial is not null && (cur is null || !cur.IsReady))
            {
                _lostInfo = new LostInfo(
                    cur?.IsNetwork ?? AdbTransport.IsNetwork(serial),
                    cur?.CanDisconnectNetwork ?? AdbTransport.IsManualHostPort(serial),
                    serial);
                if (cur is null) _activeSerial = null;
                _failure = null;
                _failureDetail = null;
                ApplyDevices(devices, detectLost: false);
                UpdateUi();
                EnsureFocusValid();
                return;
            }
        }
        _failure = status;
        _failureDetail = _session.LastErrorDetail;
        UpdateUi();
        EnsureFocusValid();
    }

    private async Task HandleConnectionLostDuringShowAsync(IReadOnlyList<AdbDevice> devices, AdbDevice? current)
    {
        var serial = _activeSerial;
        _mode = MainMode.Stopping;
        UpdateUi();
        await StopOwnSessionAsync();
        if (_closed) return;
        _mode = MainMode.Idle;
        _lostInfo = new LostInfo(
            current?.IsNetwork ?? AdbTransport.IsNetwork(serial),
            current?.CanDisconnectNetwork ?? AdbTransport.IsManualHostPort(serial),
            serial ?? string.Empty);
        if (current is null) _activeSerial = null;
        _failure = null;
        _failureDetail = null;
        _disconnectError = null;
        ApplyDevices(devices, detectLost: false);
        UpdateUi();
        EnsureFocusValid();
    }

    private void OnMainActionClick(object sender, RoutedEventArgs e)
    {
        if (_mode == MainMode.Running) _ = StopFromButtonAsync();
        else if (_mode == MainMode.Idle) _ = LaunchAsync();
    }

    // ───────────────────────── режим показа ─────────────────────────

    private void ModeSegment_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
        e.Handled = true;
        if (_syncingMode || _closed) return;
        var enabled = !_disconnecting && _mode is MainMode.Idle or MainMode.Running;
        if (!enabled) return;
        var target = e.Key is Key.Left or Key.Up ? ControlSegment : ViewSegment;
        if (target.IsChecked != true) target.IsChecked = true;
        target.Focus();
    }
    private void ModeSegment_Checked(object sender, RoutedEventArgs e)
    {
        if (_closed || _syncingMode) return;
        if (sender is not RadioButton rb || rb.IsChecked != true) return;
        var wantControl = ReferenceEquals(sender, ControlSegment);
        if (_settings.ControlEnabled == wantControl) return;
        _settings.ControlEnabled = wantControl;
        _app.SaveSettings();
        UpdateUi();
        if (_mode == MainMode.Running)
            AnnounceMode(Loc.T(wantControl ? "mode.nextAnnounceControl" : "mode.nextAnnounceView"));
    }

    private void AudioToggleButton_Changed(object sender, RoutedEventArgs e)
    {
        if (_closed || _syncingMode) return;
        if (_disconnecting || _mode is not (MainMode.Idle or MainMode.Running))
        {
            _syncingMode = true;
            try { AudioToggleButton.IsChecked = _settings.AudioEnabled; }
            finally { _syncingMode = false; }
            return;
        }
        var wantAudio = AudioToggleButton.IsChecked == true;
        if (_settings.AudioEnabled == wantAudio) return;
        _settings.AudioEnabled = wantAudio;
        _app.SaveSettings();
        UpdateUi();
        if (_mode == MainMode.Running)
            AnnounceMode(Loc.T(wantAudio ? "mode.nextAnnounceAudioOn" : "mode.nextAnnounceAudioOff"));
    }

    private void ImageLinkButton_Click(object sender, RoutedEventArgs e) => OpenSettings(0, null);

    // ───────────────────────── командная строка Android ─────────────────────────

    private void UpdateCommandLineButton()
    {
        var ready = _view == ViewKind.Locked && _active is { IsReady: true } && _adb is not null && _adbInfo is { NotFound: false };
        CommandLineButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        CommandLineButton.IsEnabled = ready && !_disconnecting && _mode is not (MainMode.Launching or MainMode.Stopping);
        if (ready)
        {
            AutomationProperties.SetName(CommandLineButton, Loc.T("terminal.commandLine"));
            AutomationProperties.SetHelpText(CommandLineButton, Loc.T("terminal.commandLineTip"));
        }
    }

    private void SyncTerminal()
    {
        if (_terminalWindow is null) return;
        var active = _view == ViewKind.Locked ? _active : null;
        _terminalWindow.UpdateFromMain(active, _settings.ControlEnabled);
    }

    private void CommandLineButton_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _disconnecting || _mode is MainMode.Launching or MainMode.Stopping) return;
        if (_view != ViewKind.Locked || _active is not { IsReady: true } || _adb is null || _adbInfo is not { NotFound: false }) return;
        if (_terminalWindow is not null)
        {
            var existing = _terminalWindow;
            if (!existing.IsVisible) existing.Show();
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            WindowHelper.ForceForeground(existing);
            existing.FocusInput();
            return;
        }
        var dialog = new TerminalWindow(_adb, _active, _settings.ControlEnabled) { Owner = this };
        _terminalWindow = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_terminalWindow, dialog)) _terminalWindow = null;
            if (!_closed && IsVisible)
            {
                Activate();
                RestoreFocus(CommandLineButton);
            }
        };
        dialog.Show();
        dialog.Activate();
        WindowHelper.ForceForeground(dialog);
        dialog.FocusInput();
    }

    // ───────────────────────── подключение и Wi-Fi диалог ─────────────────────────

    private void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _disconnecting || _mode != MainMode.Idle) return;
        if (_view == ViewKind.Empty) OpenWifiDialog(reconnect: false, host: null, ConnectButton);
        else if (_view == ViewKind.Conflict) OpenDevicePicker();
    }

    private void OpenDevicePicker()
    {
        if (_closed || _disconnecting || _mode != MainMode.Idle || _view != ViewKind.Conflict || _devices.Count < 2) return;
        var initiator = ConnectButton;
        var dialog = new DevicePickerWindow(_devices) { Owner = this };
        var ok = dialog.ShowDialog();
        if (_closed) return;
        if (ok == true && !string.IsNullOrWhiteSpace(dialog.SelectedSerial))
        {
            var chosen = _devices.FirstOrDefault(d => d.Serial == dialog.SelectedSerial && d.IsReady);
            if (chosen is not null)
            {
                ClearTransientForAction();
                _activeSerial = chosen.Serial;
                PersistLastSerial(chosen.Serial);
                ApplyDevices(_devices, detectLost: false);
                UpdateUi();
                EnsureFocusValid();
                return;
            }
        }
        UpdateUi();
        RestoreFocus(initiator);
    }

    private void OpenWifiDialog(bool reconnect, string? host, UIElement? returnTo = null)
    {
        if (_closed || _adb is null || _adbInfo is null || _mode != MainMode.Idle || _disconnecting) return;
        if (!reconnect && _view != ViewKind.Empty) return;
        var initiator = returnTo ?? Keyboard.FocusedElement as UIElement ?? ConnectButton;
        ClearTransientForAction();
        var startTab = reconnect || _wifiDialogVisited ? 1 : 0;
        _wifiDialogVisited = true;
        var dialog = new WifiWindow(_adb, startTab, reconnect ? host : null);
        dialog.Owner = this;
        _wifiWindow = dialog;
        try
        {
            var ok = dialog.ShowDialog();
            if (_closed) return;
            if (ok == true && !string.IsNullOrEmpty(dialog.ConnectedSerial))
            {
                _ = OnWifiConnectedAsync(dialog.ConnectedSerial!);
                return;
            }
        }
        finally
        {
            _wifiWindow = null;
        }
        UpdateUi();
        RestoreFocus(initiator);
    }

    private async Task OnWifiConnectedAsync(string serial)
    {
        ClearTransientForAction();
        _activeSerial = serial;
        PersistLastSerial(serial);
        await RefreshAsync(manual: false);
        if (_closed) return;
        UpdateUi();
        FocusAfterWifiConnected();
    }

    private void Reconnect_Click()
    {
        if (_lostInfo is null || !_lostInfo.CanReconnect) return;
        var serial = _lostInfo.Serial;
        _lostInfo = null;
        if (InputValidator.TrySplitHostPort(serial, out var host, out _))
        {
            OpenWifiDialog(reconnect: true, host: host);
        }
        else
        {
            UpdateUi();
            ManualRefreshAsync();
        }
    }

    // ───────────────────────── явное отключение своего Wi-Fi ─────────────────────────

    private void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _disconnecting || _active is null || !_active.CanDisconnectNetwork) return;
        if (_mode is MainMode.Launching or MainMode.Stopping) return;
        if (_mode == MainMode.Running)
        {
            var confirm = new ConfirmWindow("confirm.disconnect", "confirm.disconnectOk") { Owner = this };
            var ok = confirm.ShowDialog();
            if (_closed || ok != true) { RestoreFocus(DisconnectButton); return; }
            _ = DisconnectFlowAsync(stopFirst: true);
        }
        else
        {
            _ = DisconnectFlowAsync(stopFirst: false);
        }
    }

    private async Task DisconnectFlowAsync(bool stopFirst)
    {
        if (_disconnecting || _active is null || !_active.CanDisconnectNetwork) return;
        var serial = _active.Serial;
        _disconnecting = true;
        ClearTransientForAction();
        try
        {
            if (stopFirst && _mode == MainMode.Running)
            {
                _mode = MainMode.Stopping;
                UpdateUi();
                await StopOwnSessionAsync();
                if (_closed) return;
                _mode = MainMode.Idle;
            }
            UpdateUi();
            if (!InputValidator.TrySplitHostPort(serial, out var host, out var port))
            {
                _activeSerial = null;
                ApplyDevices(_devices, detectLost: false);
                UpdateUi();
                return;
            }
            if (_adb is null) return;
            var result = await _adb.DisconnectAsync(host, port, _lifetime.Token);
            if (_closed) return;
            var q = await _adb.ListDevicesAsync(_lifetime.Token);
            if (_closed) return;
            var devices = q.Ok ? q.Devices : _devices;
            var stillPresent = !q.Ok || devices.Any(d => d.Serial == serial);
            if (result.Success || !stillPresent)
            {
                _activeSerial = null;
                _active = null;
                _lostInfo = null;
                _failure = null;
                _failureDetail = null;
                _disconnectError = null;
                _disconnectErrorDetail = null;
                ApplyDevices(devices, detectLost: false);
                UpdateUi();
                if (_view == ViewKind.Locked && _active?.IsReady == true && ToolsReady) FocusMainAction();
                else EnsureFocusValid();
            }
            else
            {
                _disconnectError = new UiError("err.disconnect", null, result.Detail);
                _disconnectErrorDetail = result.Detail;
                UpdateUi();
                DisconnectButton.Focus();
            }
        }
        finally
        {
            _disconnecting = false;
            if (!_closed)
            {
                UpdateUi();
                if (_initialFocusDone) EnsureFocusValid();
            }
        }
    }

    // ───────────────────────── параметры ─────────────────────────

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => OpenSettings(0, null);

    private async void OpenSettings(int startTab, ToolKind? focusTool)
    {
        if (_closed) return;
        var initiator = Keyboard.FocusedElement as UIElement ?? SettingsButton;
        if (_settingsWindow is { IsVisible: true } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            WindowHelper.ForceForeground(existing);
            return;
        }
        var work = _settings.Clone();
        var sessionActive = _mode is MainMode.Running or MainMode.Launching or MainMode.Stopping || _disconnecting;
        var dlg = new SettingsWindow(work, _app.Store, sessionActive, startTab, focusTool);
        if (IsVisible)
        {
            dlg.Owner = this;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.Loaded += (_, _) => { if (!IsVisible) { dlg.Activate(); WindowHelper.ForceForeground(dlg); } };
        }
        _settingsWindow = dlg;
        bool? ok;
        try { ok = dlg.ShowDialog(); }
        finally { _settingsWindow = null; }
        if (_closed) return;
        if (ok == true && dlg.Result is not null)
        {
            var currentControl = _settings.ControlEnabled;
            var currentAudio = _settings.AudioEnabled;
            CopySettings(dlg.Result, _settings);
            _settings.ControlEnabled = currentControl;
            _settings.AudioEnabled = currentAudio;
            _app.SaveSettings();
            await ReloadToolsAsync();
            if (_closed) return;
            _disconnectError = null;
            _disconnectErrorDetail = null;
            _failure = null;
            _failureDetail = null;
            await RefreshAsync(manual: false);
            if (_closed) return;
            UpdateUi();
        }
        else if (dlg.ToolsInstalled)
        {
            // Инструменты установлены из вкладки параметров, но диалог закрыт без сохранения: подхватываем их в главном окне.
            await ReloadToolsAsync();
            if (_closed) return;
            await RefreshAsync(manual: false);
            if (_closed) return;
            UpdateUi();
        }
        if (IsVisible) RestoreFocus(initiator); else UpdateUi();
    }

    private static void CopySettings(AppSettings from, AppSettings to)
    {
        to.AdbPath = from.AdbPath;
        to.ScrcpyPath = from.ScrcpyPath;
        to.LastSerial = to.LastSerial ?? from.LastSerial;
        to.Language = from.Language;
        to.MaxSize = from.MaxSize;
        to.MaxFps = from.MaxFps;
        to.BitRateMbps = from.BitRateMbps;
        to.ControlEnabled = from.ControlEnabled;
        to.AudioEnabled = from.AudioEnabled;
        to.Theme = from.Theme;
        to.CloseAction = from.CloseAction;
    }

    private void MissingToolsSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var missing = MissingToolKinds();
        ToolKind? focus = missing.Contains(ToolKind.Adb) ? ToolKind.Adb
            : missing.Contains(ToolKind.Scrcpy) ? ToolKind.Scrcpy
            : null;
        OpenSettings(1, focus);
    }

    private List<ToolKind> MissingToolKinds()
    {
        var list = new List<ToolKind>();
        if (_adbInfo is null || _adbInfo.NotFound) list.Add(ToolKind.Adb);
        if (_scrcpyInfo is null || _scrcpyInfo.NotFound) list.Add(ToolKind.Scrcpy);
        return list;
    }

    private void UpdateMissingToolsPanel()
    {
        var adbMissing = _adbInfo is not { NotFound: false };
        var scrcpyMissing = _scrcpyInfo is not { NotFound: false };
        var suffix = adbMissing && scrcpyMissing ? "Both" : adbMissing ? "Adb" : "Scrcpy";
        MissingToolsTitle.Text = Loc.T("state.toolsMissingTitle" + suffix);
        MissingToolsText.Text = Loc.T("state.toolsMissingText" + suffix);

        MissingAdbStateRow.Visibility = adbMissing ? Visibility.Visible : Visibility.Collapsed;
        MissingScrcpyStateRow.Visibility = scrcpyMissing ? Visibility.Visible : Visibility.Collapsed;
        if (adbMissing)
        {
            MissingAdbStateText.Text = Loc.T(_adbInfo is { ManualInvalid: true }
                ? (_adbInfo.Error == ToolError.ManualFileMissing ? "state.toolAdbManualMissing" : "state.toolAdbInvalid")
                : "state.toolAdbAutoMissing");
        }
        if (scrcpyMissing)
        {
            MissingScrcpyStateText.Text = Loc.T(_scrcpyInfo is { ManualInvalid: true }
                ? (_scrcpyInfo.Error == ToolError.ManualFileMissing ? "state.toolScrcpyManualMissing" : "state.toolScrcpyInvalid")
                : "state.toolScrcpyAutoMissing");
        }

        InstallToolsButton.Content = Loc.T("install.auto");
        AutomationProperties.SetName(InstallToolsButton, Loc.T("install.auto"));
        var settingsKey = adbMissing && scrcpyMissing ? "state.specifyPathsBoth" : adbMissing ? "state.specifyAdb" : "state.specifyScrcpy";
        MissingToolsSettingsButton.Content = Loc.T(settingsKey);
        AutomationProperties.SetName(MissingToolsSettingsButton, Loc.T(settingsKey));
    }

    private async void InstallToolsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _installDialogOpen) return;
        var missing = MissingToolKinds();
        if (missing.Count == 0) return;
        _installDialogOpen = true;
        var installedAny = false;
        var openSettings = false;
        try
        {
            var dlg = new InstallWindow(missing) { Owner = this };
            dlg.ShowDialog();
            if (_closed) return;
            installedAny = dlg.InstalledAny;
            openSettings = dlg.OpenSettingsRequested;
            if (installedAny)
            {
                var cleared = false;
                foreach (var kind in dlg.InstalledTools)
                {
                    var auto = await ToolLocator.ResolveAsync(kind, null, AppContext.BaseDirectory);
                    if (auto.NotFound) continue;
                    if (kind == ToolKind.Adb && _settings.AdbPath is not null) { _settings.AdbPath = null; cleared = true; }
                    if (kind == ToolKind.Scrcpy && _settings.ScrcpyPath is not null) { _settings.ScrcpyPath = null; cleared = true; }
                }
                if (cleared) _app.SaveSettings();
                await ReloadToolsAsync();
                if (_closed) return;
                await RefreshAsync(manual: false);
                if (_closed) return;
                UpdateUi();
            }
            if (openSettings)
            {
                var remaining = MissingToolKinds();
                ToolKind? focus = remaining.Contains(ToolKind.Adb) ? ToolKind.Adb
                    : remaining.Contains(ToolKind.Scrcpy) ? ToolKind.Scrcpy
                    : installedAny ? ToolKind.Scrcpy : null;
                OpenSettings(1, focus);
                return;
            }
        }
        finally
        {
            _installDialogOpen = false;
        }
        if (!_closed && installedAny) EnsureFocusValid();
    }
    private void StatusSpecifyPath() => OpenSettings(1, ToolKind.Scrcpy);

    // ───────────────────────── обновление и ссылки ─────────────────────────

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => ManualRefreshAsync();

    private async void ManualRefreshAsync()
    {
        if (_closed || _refreshing) return;
        ClearTransientForAction();
        // Ручное обновление заново проверяет инструменты: установка рядом с exe или в PATH подхватывается без перезапуска.
        await ReloadToolsAsync();
        if (_closed) return;
        await RefreshAsync(manual: true);
        if (_closed) return;
        UpdateUi();
        if (!_initialFocusDone)
        {
            _initialFocusDone = true;
            FocusInitial(initial: true);
        }
        else EnsureFocusValid();
    }

    private void ClearTransientForAction()
    {
        _trayError = false;
        _lostInfo = null;
        _failure = null;
        _failureDetail = null;
        _disconnectError = null;
        _disconnectErrorDetail = null;
    }

    private void InvokeLink(LinkAction action)
    {
        switch (action)
        {
            case LinkAction.Refresh: ManualRefreshAsync(); break;
            case LinkAction.Reconnect: Reconnect_Click(); break;
            case LinkAction.SpecifyPath: StatusSpecifyPath(); break;
            case LinkAction.Details:
                if (_disconnectError is not null)
                    ShowDetails(_disconnectError.Key, _disconnectError.Args, _disconnectErrorDetail ?? Loc.T(_disconnectError.Key));
                else if (_failure is not null)
                {
                    var d = DescribeFailure(_failure);
                    ShowDetails(d.Key, d.Args, _failureDetail ?? Loc.T("details.heading"));
                }
                else if (_view == ViewKind.AdbError)
                    ShowDetails("state.adbListError", null, _listErrorDetail ?? Loc.T("state.adbListError"));
                break;
        }
    }

    private void ShowDetails(string titleKey, object?[]? args, string detail)
    {
        var initiator = Keyboard.FocusedElement as UIElement ?? MainActionButton;
        var title = args is { Length: > 0 } ? Loc.F(titleKey, args) : Loc.T(titleKey);
        var dlg = new DetailsWindow(title, detail) { Owner = this };
        dlg.ShowDialog();
        if (!_closed) RestoreFocus(initiator);
    }

    // ───────────────────────── язык ─────────────────────────

    private void LangButton_Click(object sender, RoutedEventArgs e) => ToggleLanguageMenu();

    private void ToggleLanguageMenu()
    {
        if (_languageMenu is not null) { _languageMenu.Close(); return; }
        OpenLanguageMenuFromSystem();
    }

    private void OpenLanguageMenuFromSystem()
    {
        if (_closed) return;
        if (_languageMenu is not null) { _languageMenu.Close(); return; }
        var returnTarget = Keyboard.FocusedElement as UIElement ?? LangButton;
        LangButton.IsOpen = true;
        var menu = new LanguageMenu(LangButton, dialogCorner: false, PickLanguage, () =>
        {
            LangButton.IsOpen = false;
            _languageMenu?.Dispose();
            _languageMenu = null;
            if (!_closed) RestoreFocus(returnTarget);
        });
        _languageMenu = menu;
        menu.Open();
    }

    private void PickLanguage(string code)
    {
        ((App)Application.Current).ChangeLanguage(code);
    }

    private void OnLanguageChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnLanguageChanged)); return; }
        if (_closed) return;
        ApplyLanguage(initial: false);
        UpdateUi();
        _tray?.RefreshLanguage();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_closed) return;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            if (RefreshButton.IsEnabled) ManualRefreshAsync();
            return;
        }
        if (ctrl && e.Key == Key.OemComma)
        {
            e.Handled = true;
            OpenSettings(0, null);
            return;
        }
        if (ctrl && shift && e.Key == Key.L)
        {
            e.Handled = true;
            ToggleLanguageMenu();
        }
    }

    private void RestoreFocus(UIElement? initiator)
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_closed) return;
            if (TryFocus(initiator)) return;
            EnsureFocusValid();
        }));
    }

    private static bool TryFocus(UIElement? element)
    {
        if (element is Control c && c.IsVisible && c.IsEnabled && c.Focusable) return c.Focus();
        if (element is UIElement u && u.IsVisible && u.IsEnabled && u.Focusable) return u.Focus();
        return false;
    }

    private void EnsureFocusValid()
    {
        if (_closed) return;
        if (Keyboard.FocusedElement is UIElement current && current.IsVisible && current.IsEnabled && PresentationSource.FromVisual(current) is not null)
            return;
        if (!_initialFocusDone) return;
        FocusInitial();
    }

    private void FocusInitial(bool initial = false)
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_closed) return;
            if (initial && _userInteractedBeforeInitialFocus) return;
            // Не перехватываем фокус, если пользователь уже кликнул/перешёл на другой видимый элемент
            // (например, нажал «Обновить», пока шла асинхронная проверка инструментов).
            if (Keyboard.FocusedElement is UIElement current && !ReferenceEquals(current, this) && current.IsVisible && current.IsEnabled)
                return;
            switch (_view)
            {
                case ViewKind.Locked when _active is not null:
                    if (_active.IsReady)
                    {
                        if (ToolsReady && MainActionButton.IsEnabled) FocusMainAction();
                        else if (_statusLink1 is not null) FocusElement(_statusLink1);
                        else FocusElement(DisconnectButton.IsVisible && DisconnectButton.IsEnabled ? DisconnectButton : IdentifierButton);
                    }
                    else if (_active.CanDisconnectNetwork && DisconnectButton.IsEnabled) FocusElement(DisconnectButton);
                    else FocusElement(IdentifierButton);
                    break;
                case ViewKind.Empty:
                case ViewKind.Conflict:
                    FocusElement(ConnectButton);
                    break;
                case ViewKind.MissingTools:
                    FocusElement(InstallToolsButton);
                    break;
                case ViewKind.AdbError:
                    FocusElement(ErrorDetailsButton);
                    break;
                default:
                    if (_mode is MainMode.Running && MainActionButton.IsEnabled) FocusElement(MainActionButton);
                    else FocusElement(RefreshButton);
                    break;
            }
        }));
    }

    private static void FocusElement(UIElement? element)
    {
        if (element is Control c && c.IsVisible && c.IsEnabled) c.Focus();
        else if (element is UIElement u && u.IsVisible && u.IsEnabled) u.Focus();
    }

    private void FocusMainAction() => FocusElement(MainActionButton);

    private void FocusAfterWifiConnected()
    {
        if (_view == ViewKind.Locked && _active?.IsReady == true && ToolsReady && MainActionButton.IsEnabled) FocusMainAction();
        else EnsureFocusValid();
    }

    private void FocusAfterShowEnded()
    {
        if (MainActionButton.IsEnabled) FocusMainAction();
        else EnsureFocusValid();
    }

    private void FocusIdentifier()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_closed && PanelPhone.IsVisible && IdentifierButton.IsVisible) FocusElement(IdentifierButton);
        }));
    }

    // ───────────────────────── копирование идентификатора ─────────────────────────

    private void IdentifierButton_Click(object sender, RoutedEventArgs e)
    {
        if (_active is null) return;
        var serial = _active.Serial;
        try { Clipboard.SetText(serial); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException or InvalidOperationException) { }
        _copiedSerial = serial;
        UpdatePhonePanel();
        _copyTimer?.Stop();
        _copyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _copyTimer.Tick += (_, _) => { _copyTimer?.Stop(); _copiedSerial = null; if (!_closed) UpdateUi(); };
        _copyTimer.Start();
        RestoreFocus(IdentifierButton);
    }

    // ───────────────────────── закрытие окна ─────────────────────────

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_closed || _allowClose || _windowsShutdown) { base.OnClosing(e); return; }
        // Крестик при настройке «Скрыть в трей»: окно скрывается, трансляция и подключение сохраняются.
        if (string.Equals(_settings.CloseAction, "tray", StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
            if (_tray is null) { _trayError = true; UpdateUi(); return; }
            HideToTray();
            return;
        }
        var active = _session.IsActive || _mode is MainMode.Running or MainMode.Launching or MainMode.Stopping || _disconnecting;
        if (!active) { base.OnClosing(e); return; }
        e.Cancel = true;
        if (_closeConfirmOpen) return;
        _closeConfirmOpen = true;
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                var dlg = CreateConfirm("confirm.exit", "confirm.exitOk");
                var ok = dlg.ShowDialog();
                if (_closed || ok != true) return;
                _allowClose = true;
                if (_mode is MainMode.Running or MainMode.Launching)
                {
                    _mode = MainMode.Stopping;
                    UpdateUi();
                }
                await StopOwnSessionAsync();
                if (_disconnecting)
                {
                    for (var i = 0; i < 60 && _disconnecting; i++) await Task.Delay(100);
                }
                if (!_closed) Close();
            }
            finally
            {
                _closeConfirmOpen = false;
            }
        }));
    }

    // ───────────────────────── текст интерфейса ─────────────────────────

    private void ApplyLanguage(bool initial)
    {
        Title = Loc.T("app.title");
        TitleText.Text = Loc.T("main.title");

        RefreshButton.ToolTip = Loc.T("main.refreshTip");
        AutomationProperties.SetName(RefreshButton, Loc.T("main.refreshTip"));
        SettingsButton.ToolTip = Loc.T("main.settingsTip");
        AutomationProperties.SetName(SettingsButton, Loc.T("main.settingsTip"));
        LangButton.ToolTip = Loc.T("language.tooltip");
        AutomationProperties.SetName(LangButton, Loc.T("language.tooltip"));
        AutomationProperties.SetHelpText(LangButton, Loc.Language == Loc.En ? Loc.T("lang.en") : Loc.T("lang.ru"));
        LangButton.Code = Loc.Language == Loc.En ? "EN" : "RU";

        LoadingText.Text = Loc.T("state.searching");
        EmptyTitle.Text = Loc.T("empty.title");
        SetParagraph(EmptyUsbText, "empty.usbLead", "empty.usbText");
        SetWiFiParagraph();
        EmptyConflictText.Text = Loc.T("state.conflictText");
        CommandLineText.Text = Loc.T("terminal.commandLine");
        CommandLineButton.ToolTip = Loc.T("terminal.commandLineTip");
        AutomationProperties.SetName(CommandLineButton, Loc.T("terminal.commandLine"));
        AutomationProperties.SetHelpText(CommandLineButton, Loc.T("terminal.commandLineTip"));
        UpdateEmptyPanel();
        AdbErrorTitle.Text = Loc.T("state.adbListError");
        AdbErrorText.Text = Loc.T("state.adbListErrorText");
        ErrorDetailsButton.Content = Loc.T("common.details");
        MissingToolsTitle.Text = Loc.T("state.toolsMissingTitleBoth");
        MissingToolsText.Text = Loc.T("state.toolsMissingTextBoth");
        UpdateMissingToolsPanel();
        _statusSignature = "";
        _mainButtonSignature = "";
        _imageSignature = "";
        if (!initial) ApplyResponsiveLayout();
    }

    private void SetWiFiParagraph()
    {
        SetParagraph(EmptyWifiText, "empty.wifiLead", "empty.wifiText", Loc.T("state.connect"));
    }

    /// <summary>Единая карточка без активного телефона: 0 устройств (подсказки USB/Wi-Fi) или несколько без выбора.</summary>
    private void UpdateEmptyPanel()
    {
        var conflict = _view == ViewKind.Conflict;
        EmptyTitle.Text = Loc.T(conflict ? "state.conflictTitle" : "empty.title");
        EmptyUsbText.Visibility = conflict ? Visibility.Collapsed : Visibility.Visible;
        EmptyWifiText.Visibility = conflict ? Visibility.Collapsed : Visibility.Visible;
        EmptyConflictText.Visibility = conflict ? Visibility.Visible : Visibility.Collapsed;
        if (conflict)
        {
            EmptyConflictText.Text = Loc.T("state.conflictText");
        }
        else
        {
            SetParagraph(EmptyUsbText, "empty.usbLead", "empty.usbText");
            SetWiFiParagraph();
        }
        var connect = Loc.T("state.connect");
        ConnectButton.Content = connect;
        AutomationProperties.SetName(ConnectButton, connect);
        var batteryName = Loc.T("battery.noData");
        AutomationProperties.SetName(EmptyBatteryDash, batteryName);
        AutomationProperties.SetName(EmptyBatteryRow, batteryName);
    }

    private static void SetParagraph(TextBlock block, string leadKey, string bodyKey, params object[] args)
    {
        block.Inlines.Clear();
        block.Inlines.Add(new System.Windows.Documents.Run(Loc.T(leadKey)) { FontWeight = FontWeights.SemiBold });
        block.Inlines.Add(new System.Windows.Documents.Run(args.Length > 0 ? Loc.F(bodyKey, args) : Loc.T(bodyKey)));
    }

    private bool ToolsReady => _adbInfo is { NotFound: false } && _scrcpyInfo is { NotFound: false };

    private (string? IconKey, double IconWidth, double IconHeight, string TextKey, string BrushKey, bool Bold) DescribePanelStatus(AdbDevice device, bool showing)
    {
        if (showing) return ("IconTick", 16, 16, "panel.screenOpen", "Success", true);
        switch (device.State)
        {
            case DeviceState.Online: return ("IconTick", 16, 16, "panel.connected", "Success", true);
            case DeviceState.Unauthorized: return ("IconKey", 20, 16, "panel.stateUnauthorized", "Warning", false);
            case DeviceState.Offline: return ("IconBrokenLink", 20, 20, "panel.stateOffline", "Error", false);
            case DeviceState.Authorizing:
            case DeviceState.Connecting: return (null, 0, 0, "panel.stateConnecting", "TextSecondary", false);
            case DeviceState.NoPermissions: return (null, 0, 0, "panel.stateNoAccess", "Warning", false);
            case DeviceState.Recovery: return (null, 0, 0, "panel.stateRecovery", "Warning", false);
            case DeviceState.Sideload: return (null, 0, 0, "panel.stateSideload", "Warning", false);
            case DeviceState.Bootloader: return (null, 0, 0, "panel.stateBootloader", "Warning", false);
            default: return (null, 0, 0, "panel.stateUnavailable", "Warning", false);
        }
    }

    private static string StateHintKey(AdbDevice device) => device.State switch
    {
        DeviceState.Unauthorized => "hint.unauthorized",
        DeviceState.Offline => device.IsNetwork ? "hint.offlineWifi" : "hint.offlineUsb",
        DeviceState.Authorizing or DeviceState.Connecting => "hint.connecting",
        DeviceState.NoPermissions => "hint.noAccess",
        DeviceState.Recovery or DeviceState.Sideload or DeviceState.Bootloader => "hint.restartNormal",
        _ => "hint.unknownState",
    };

    private (string Key, object?[]? Args) DescribeFailure(SessionStatus st) => st.Reason switch
    {
        SessionEnd.Unauthorized => ("err.scrcpyUnauthorized", null),
        SessionEnd.DeviceNotFound => ("err.scrcpyNotFound", null),
        SessionEnd.Offline => ("err.scrcpyOffline", null),
        SessionEnd.NetworkFailed => ("err.scrcpyNetwork", null),
        SessionEnd.PortInUse => ("err.scrcpyPort", null),
        SessionEnd.ScrcpyError => ("err.scrcpyMessage", new object?[] { st.Raw ?? string.Empty }),
        SessionEnd.ExitCode => ("err.scrcpyExit", new object?[] { st.ExitCode ?? -1 }),
        SessionEnd.StartFailed => ("err.scrcpyStart", null),
        SessionEnd.StopTimeout => ("err.scrcpyStop", null),
        _ => ("err.scrcpyExit", new object?[] { st.ExitCode ?? -1 }),
    };

    // ───────────────────────── отрисовка ─────────────────────────

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_loaded || _closed) return;
        var wasNarrow = _narrow;
        RecomputeNarrow();
        if (wasNarrow != _narrow) SetWiFiParagraph();
        UpdateUi();
    }

    private void RecomputeNarrow()
    {
        var w = Root.ActualWidth > 0 ? Root.ActualWidth : Width;
        _narrow = w < 560;
    }

    private void ApplyResponsiveLayout()
    {
        Column.Margin = _narrow ? new Thickness(16, 0, 16, 0) : new Thickness(24, 0, 24, 0);
        BottomBar.Padding = _narrow ? new Thickness(16, 23, 16, 24) : new Thickness(24, 23, 24, 24);

        var contentWidth = Column.ActualWidth > 0 ? Column.ActualWidth : (Root.ActualWidth > 0 ? Root.ActualWidth : 648) - (_narrow ? 32 : 48);

        // Статус и заряд: в узком окне под идентификатором
        PhoneRightColumn.Visibility = _narrow ? Visibility.Collapsed : Visibility.Visible;
        NarrowExtras.Visibility = _narrow ? Visibility.Visible : Visibility.Collapsed;

        var actionsWidth = contentWidth - (_narrow ? 74 : 96);
        var wrapActions = actionsWidth < 364;
        PhoneActions.ColumnDefinitions.Clear();
        PhoneActions.RowDefinitions.Clear();
        if (wrapActions)
        {
            PhoneActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            PhoneActions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            PhoneActions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(CommandLineButton, 0);
            Grid.SetColumn(CommandLineButton, 0);
            CommandLineButton.HorizontalAlignment = HorizontalAlignment.Left;
            CommandLineButton.Margin = new Thickness(0);
            Grid.SetRow(DisconnectButton, 1);
            Grid.SetColumn(DisconnectButton, 0);
            DisconnectButton.HorizontalAlignment = HorizontalAlignment.Left;
            DisconnectButton.Margin = new Thickness(0, 8, 0, 0);
        }
        else
        {
            PhoneActions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            PhoneActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            PhoneActions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            PhoneActions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(CommandLineButton, 0);
            Grid.SetColumn(CommandLineButton, 0);
            CommandLineButton.HorizontalAlignment = HorizontalAlignment.Left;
            CommandLineButton.Margin = new Thickness(0);
            Grid.SetRow(DisconnectButton, 0);
            Grid.SetColumn(DisconnectButton, 2);
            DisconnectButton.HorizontalAlignment = HorizontalAlignment.Left;
            DisconnectButton.Margin = new Thickness(0);
        }
        PhoneDetails.Margin = _narrow ? new Thickness(20, 16, 20, 16) : new Thickness(23, 16, 23, 16);

        var side = _narrow ? 20 : 32;
        var gap = _narrow ? 16 : 24;
        EmptyGroup.Margin = new Thickness(side, 20, side, 20);
        AdbErrorGroup.Margin = new Thickness(side, 20, side, 20);
        MissingToolsGroup.Margin = new Thickness(side, 16, side, 16);
        EmptyGroup.ColumnDefinitions[1].Width = new GridLength(gap);
        AdbErrorGroup.ColumnDefinitions[1].Width = new GridLength(gap);
        MissingToolsGroup.ColumnDefinitions[1].Width = new GridLength(gap);

        LayoutModeRow(contentWidth);
    }

    private void LayoutModeRow(double contentWidth)
    {
        ImageLayoutKind kind;
        const double groupWidth = 328;
        const double audioWidth = 80;
        const double groupAudioGap = 12;
        if (!_narrow && contentWidth >= 600 + groupAudioGap + audioWidth - 0.5)
        {
            kind = ImageLayoutKind.Full;
        }
        else
        {
            var compactWidth = WindowHelper.MeasureText(Loc.T("image.label"), 14, FontWeights.Normal) + 12 + 7 + 18;
            var available = contentWidth - groupWidth - groupAudioGap - audioWidth - 16;
            kind = compactWidth <= available + 0.5 ? ImageLayoutKind.CompactSide : ImageLayoutKind.CompactBelow;
        }
        _imageLayout = kind;
    }

    private void UpdateUi()
    {
        if (_closed) return;
        ApplyResponsiveLayout();
        SyncBatteryState();

        // Заголовок и команды
        ConnectButton.IsEnabled = !_disconnecting && _mode == MainMode.Idle;
        RefreshButton.IsEnabled = !_disconnecting && _mode is not (MainMode.Launching or MainMode.Stopping);
        SettingsButton.IsEnabled = !_disconnecting && _mode is not (MainMode.Launching or MainMode.Stopping);
        LangButton.IsEnabled = true;

        // Панель
        PanelLoading.Visibility = _view == ViewKind.Loading ? Visibility.Visible : Visibility.Collapsed;
        PanelEmpty.Visibility = _view is ViewKind.Empty or ViewKind.Conflict ? Visibility.Visible : Visibility.Collapsed;
        if (_view is ViewKind.Empty or ViewKind.Conflict) UpdateEmptyPanel();
        PanelAdbError.Visibility = _view == ViewKind.AdbError ? Visibility.Visible : Visibility.Collapsed;
        PanelMissingTools.Visibility = _view == ViewKind.MissingTools ? Visibility.Visible : Visibility.Collapsed;
        if (_view == ViewKind.MissingTools) UpdateMissingToolsPanel();
        PanelPhone.Visibility = _view == ViewKind.Locked ? Visibility.Visible : Visibility.Collapsed;
        if (_view == ViewKind.Locked) UpdatePhonePanel();
        UpdateCommandLineButton();
        SyncTerminal();

        UpdateModeControls();
        UpdateImageLink();

        UpdateMainButton();
        UpdateStatus();
    }

    private void UpdateModeControls()
    {
        var sessionActive = _mode is MainMode.Running or MainMode.Stopping;
        ModeGroupLabel.Text = Loc.T(sessionActive ? "mode.next" : "mode.label");
        _syncingMode = true;
        try
        {
            var control = _settings.ControlEnabled;
            ControlSegmentText.Text = Loc.T("mode.control");
            ViewSegmentText.Text = Loc.T("mode.view");
            ControlSegment.IsChecked = control;
            ViewSegment.IsChecked = !control;
            ControlSegmentTick.Visibility = control ? Visibility.Visible : Visibility.Collapsed;
            ViewSegmentTick.Visibility = control ? Visibility.Collapsed : Visibility.Visible;
            var controlTip = Loc.T("mode.controlTip");
            var viewTip = Loc.T("mode.viewTip");
            ControlSegment.ToolTip = controlTip;
            ViewSegment.ToolTip = viewTip;
            AutomationProperties.SetName(ControlSegment, Loc.T("mode.control"));
            AutomationProperties.SetHelpText(ControlSegment, controlTip);
            AutomationProperties.SetName(ViewSegment, Loc.T("mode.view"));
            AutomationProperties.SetHelpText(ViewSegment, viewTip);
            var enabled = !_disconnecting && _mode is MainMode.Idle or MainMode.Running;
            ControlSegment.IsEnabled = enabled;
            ViewSegment.IsEnabled = enabled;
            ControlSegment.IsTabStop = control;
            ViewSegment.IsTabStop = !control;
            var audio = _settings.AudioEnabled;
            AudioToggleButton.IsChecked = audio;
            var audioTip = Loc.T(audio ? "mode.audioOnTip" : "mode.audioOffTip");
            AudioToggleButton.ToolTip = audioTip;
            AutomationProperties.SetName(AudioToggleButton, Loc.T("mode.audio"));
            AutomationProperties.SetHelpText(AudioToggleButton, audioTip);
            AudioToggleButton.IsEnabled = enabled;
        }
        finally
        {
            _syncingMode = false;
        }
    }

    private void UpdateImageLink()
    {
        var values = BuildSummaryValues();
        var signature = string.Join("|", _imageLayout, Loc.Language, values);
        ImageBlockButtonStyleLayout();
        if (signature == _imageSignature) return;
        _imageSignature = signature;

        if (_imageLayout == ImageLayoutKind.Full)
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(21) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock { Text = Loc.T("image.label"), Style = (Style)FindResource("TextSmall") };
            Grid.SetRow(label, 0);
            Grid.SetColumn(label, 0);
            grid.Children.Add(label);

            var valueText = new TextBlock
            {
                Text = values,
                FontFamily = (FontFamily)FindResource("UiFont"),
                FontSize = 14,
                LineHeight = 20,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            valueText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            Grid.SetRow(valueText, 1);
            Grid.SetColumn(valueText, 0);
            grid.Children.Add(valueText);

            var chevron = new Path
            {
                Data = Geometry.Parse("M0 0L5 5L0 10"),
                Width = 7,
                Height = 10,
                Stretch = Stretch.None,
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 7, 0),
                IsHitTestVisible = false,
            };
            chevron.SetResourceReference(Shape.StrokeProperty, "TextSecondary");
            Grid.SetRow(chevron, 1);
            Grid.SetColumn(chevron, 1);
            grid.Children.Add(chevron);

            ImageLinkButton.Content = grid;
            AutomationProperties.SetName(ImageLinkButton, Loc.T("image.label") + ", " + values);
            ImageLinkButton.ToolTip = Loc.T("main.settingsTip");
        }
        else
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var text = new TextBlock
            {
                Text = Loc.T("image.label"),
                FontFamily = (FontFamily)FindResource("UiFont"),
                FontSize = 14,
                LineHeight = 20,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                VerticalAlignment = VerticalAlignment.Center,
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            panel.Children.Add(text);
            var chevron = new Path
            {
                Data = Geometry.Parse("M0 0L5 5L0 10"),
                Width = 7,
                Height = 10,
                Stretch = Stretch.None,
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
                IsHitTestVisible = false,
            };
            chevron.SetResourceReference(Shape.StrokeProperty, "TextSecondary");
            panel.Children.Add(chevron);
            ImageLinkButton.Content = panel;
            AutomationProperties.SetName(ImageLinkButton, Loc.T("image.label") + ", " + values);
            ImageLinkButton.ToolTip = Loc.T("main.settingsTip");
        }
    }

    private void ImageBlockButtonStyleLayout()
    {
        ModeRow.RowDefinitions[1].Height = GridLength.Auto;
        switch (_imageLayout)
        {
            case ImageLayoutKind.Full:
                ModeCol0.Width = new GridLength(328);
                ModeCol1.Width = new GridLength(12);
                ModeColGap.Width = new GridLength(22);
                ModeCol2.Width = new GridLength(1, GridUnitType.Star);
                Grid.SetRow(ImageLinkButton, 0);
                Grid.SetColumn(ImageLinkButton, 4);
                ImageLinkButton.Height = 57;
                ImageLinkButton.Width = double.NaN;
                ImageLinkButton.HorizontalAlignment = HorizontalAlignment.Stretch;
                ImageLinkButton.VerticalAlignment = VerticalAlignment.Top;
                ImageLinkButton.Margin = new Thickness(0);
                ImageLinkButton.Padding = new Thickness(0);
                break;
            case ImageLayoutKind.CompactSide:
                ModeCol0.Width = new GridLength(328);
                ModeCol1.Width = new GridLength(12);
                ModeColGap.Width = new GridLength(16);
                ModeCol2.Width = new GridLength(1, GridUnitType.Star);
                Grid.SetRow(ImageLinkButton, 0);
                Grid.SetColumn(ImageLinkButton, 4);
                ImageLinkButton.Height = 36;
                ImageLinkButton.Width = double.NaN;
                ImageLinkButton.HorizontalAlignment = HorizontalAlignment.Right;
                ImageLinkButton.VerticalAlignment = VerticalAlignment.Bottom;
                ImageLinkButton.Margin = new Thickness(0);
                ImageLinkButton.Padding = new Thickness(8, 0, 10, 0);
                break;
            default:
                ModeCol0.Width = new GridLength(328);
                ModeCol1.Width = new GridLength(12);
                ModeColGap.Width = new GridLength(0);
                ModeCol2.Width = new GridLength(0);
                Grid.SetRow(ImageLinkButton, 1);
                Grid.SetColumn(ImageLinkButton, 0);
                Grid.SetColumnSpan(ImageLinkButton, 5);
                ImageLinkButton.Height = 32;
                ImageLinkButton.Width = double.NaN;
                ImageLinkButton.HorizontalAlignment = HorizontalAlignment.Left;
                ImageLinkButton.VerticalAlignment = VerticalAlignment.Top;
                ImageLinkButton.Margin = new Thickness(0, 4, 0, 0);
                ImageLinkButton.Padding = new Thickness(0, 0, 8, 0);
                break;
        }
    }

    private string BuildSummaryValues()
    {
        var size = _settings.MaxSize == 0 ? Loc.T("main.summarySizeUnlimited") : Loc.F("main.summarySizeLimited", _settings.MaxSize);
        var fps = _settings.MaxFps == 0 ? Loc.T("main.summaryFpsUnlimited") : Loc.F("main.summaryFps", _settings.MaxFps);
        var bitrate = Loc.F("main.summaryBitrate", _settings.BitRateMbps);
        return $"{size}, {fps}, {bitrate}";
    }

    private void UpdateStatusPair(Path icon, TextBlock text, AdbDevice a, bool showing)
    {
        var st = DescribePanelStatus(a, showing);
        if (st.IconKey is null)
        {
            icon.Visibility = Visibility.Collapsed;
        }
        else
        {
            icon.Visibility = Visibility.Visible;
            icon.Data = (Geometry)FindResource(st.IconKey);
            icon.Width = st.IconWidth;
            icon.Height = st.IconHeight;
            icon.Margin = new Thickness(0, 0, Math.Max(0, 24 - st.IconWidth), 0);
            icon.SetResourceReference(Shape.StrokeProperty, st.BrushKey);
        }
        text.Text = Loc.T(st.TextKey);
        text.SetResourceReference(TextBlock.ForegroundProperty, st.BrushKey);
        text.FontWeight = st.Bold ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void UpdatePhonePanel()
    {
        if (_active is null) return;
        var a = _active;
        var showing = _mode is MainMode.Running or MainMode.Stopping;

        var iconBrush = a.IsReady ? "Accent" : a.State switch
        {
            DeviceState.Unauthorized => "Warning",
            DeviceState.Offline => "Error",
            _ => "TextSecondary",
        };
        PhoneSingleIconPath.SetResourceReference(Shape.StrokeProperty, iconBrush);

        PhoneModelText.Text = a.DisplayName;
        PhoneTransportText.Text = a.IsNetwork ? "Wi-Fi" : "USB";
        PhoneTransportIcon.Data = (Geometry)FindResource(a.IsNetwork ? "IconWifi" : "IconUsb");
        if (IdentifierText.FullText != a.Serial) IdentifierText.FullText = a.Serial;

        UpdateStatusPair(WideStatusIcon, WideStatusText, a, showing);
        UpdateStatusPair(NarrowStatusIcon, NarrowStatusText, a, showing);

        var battery = ComputeBatteryPresentation();
        ApplyBatteryRow(WideBatteryGlyph, WideBatteryPercent, WideBatteryBolt, WideBatteryLabel, battery);
        ApplyBatteryRow(NarrowBatteryGlyph, NarrowBatteryPercent, NarrowBatteryBolt, NarrowBatteryLabel, battery);
        var hint = battery.Hint;
        WideBatteryRow.ToolTip = hint;
        AutomationProperties.SetName(WideBatteryRow, hint);
        NarrowBatteryRow.ToolTip = hint;
        AutomationProperties.SetName(NarrowBatteryRow, hint);
        AutomationProperties.SetHelpText(IdentifierButton, hint);
        IdentifierButton.ToolTip = _copiedSerial == a.Serial
            ? Loc.F("panel.copiedTip", a.Serial)
            : string.IsNullOrEmpty(hint) ? a.Serial : a.Serial + "\n" + hint;
        var copyKey = a.IsManualHostPort ? "panel.copyAddress" : a.IsMdns ? "panel.copyId" : "panel.copySerial";
        AutomationProperties.SetName(IdentifierButton, Loc.F(copyKey, a.Serial));

        LockNoticeText.Text = Loc.T("panel.lockNotice");
        var hintKey = a.IsNetwork ? (a.CanDisconnectNetwork ? "panel.wifiHint" : "panel.wifiMdnsHint") : "panel.usbHint";
        PhoneHintText.Text = Loc.T(hintKey);
        DisconnectButton.Visibility = a.CanDisconnectNetwork ? Visibility.Visible : Visibility.Collapsed;
        DisconnectButton.Content = MakeButtonText(Loc.T(_disconnecting ? "panel.disconnecting" : "panel.disconnect"));
        DisconnectButton.IsEnabled = !_disconnecting && _mode is MainMode.Idle or MainMode.Running;
        AutomationProperties.SetName(DisconnectButton, Loc.T("panel.disconnect"));
        UpdatePhoneIcon();
    }

    private void UpdatePhoneIcon()
    {
        var showing = _mode is MainMode.Running or MainMode.Stopping;
        PhonePairMark.Visibility = showing ? Visibility.Visible : Visibility.Collapsed;
        PhoneSingleIcon.Visibility = showing ? Visibility.Collapsed : Visibility.Visible;
        var fallback = Loc.T("panel.phoneIcon");
        AutomationProperties.SetName(PhoneSingleIcon, fallback);
        AutomationProperties.SetHelpText(PhoneSingleIcon, fallback);
    }

    private static TextBlock MakeButtonText(string text) => new()
    {
        Text = text,
        FontSize = 14,
        LineHeight = 20,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private void UpdateMainButton()
    {
        bool primary;
        bool enabled;
        string labelKey;
        bool play;
        switch (_mode)
        {
            case MainMode.Running:
                primary = false; enabled = true; labelKey = "main.stop"; play = false;
                break;
            case MainMode.Launching:
                primary = true; enabled = false; labelKey = "main.opening"; play = true;
                break;
            case MainMode.Stopping:
                primary = false; enabled = false; labelKey = "main.stopping"; play = false;
                break;
            default:
                primary = true; play = true; labelKey = "main.open";
                enabled = !_disconnecting && _view == ViewKind.Locked && _active is { IsReady: true } && ToolsReady;
                break;
        }
        var style = (Style)FindResource(primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle");
        if (!ReferenceEquals(MainActionButton.Style, style)) MainActionButton.Style = style;
        MainActionButton.Width = 184;
        MainActionButton.Height = 40;
        MainActionButton.Padding = new Thickness(0);
        MainActionButton.FontWeight = FontWeights.SemiBold;
        MainActionButton.IsEnabled = enabled;
        var label = Loc.T(labelKey);
        AutomationProperties.SetName(MainActionButton, label);
        var signature = label + "|" + primary + "|" + play;
        if (_mainButtonSignature != signature)
        {
            _mainButtonSignature = signature;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var icon = new Path
            {
                Data = (Geometry)FindResource(play ? "IconPlay" : "IconStop"),
                Width = play ? 11 : 12,
                Height = play ? 14 : 12,
                Stretch = Stretch.None,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, play ? 12 : 13, 0),
                IsHitTestVisible = false,
            };
            icon.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding(nameof(Foreground))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1),
            });
            panel.Children.Add(icon);
            panel.Children.Add(MakeButtonText(label));
            MainActionButton.Content = panel;
        }
    }

    private void UpdateStatus()
    {
        var hadFocus1 = _statusLink1 is not null && _statusLink1.IsKeyboardFocused;
        var hadFocus2 = _statusLink2 is not null && _statusLink2.IsKeyboardFocused;

        var sig = string.Join("|",
            _mode, _view, _narrow, Loc.Language, _settings.ControlEnabled, _sessionControl,
            _disconnecting,
            _lostInfo is null ? "-" : $"lost:{_lostInfo.WasNetwork}:{_lostInfo.CanReconnect}:{_lostInfo.Serial}",
            _failure is null ? "-" : $"fail:{_failure.Reason}:{_failure.ExitCode}:{_failure.Raw}",
            _disconnectError is null ? "-" : $"derr:{_disconnectError.Key}:{_disconnectErrorDetail}",
            _adbInfo?.NotFound, _scrcpyInfo?.NotFound, _activeSerial, _trayError,
            _active is null ? "-" : $"{_active.State}:{_active.Transport}:{_active.DisplayName}");

        if (sig != _statusSignature)
        {
            _statusSignature = sig;
            StatusRow1.Children.Clear();
            StatusRow2.Children.Clear();
            _statusLink1 = null;
            _statusLink2 = null;
            _link1Action = LinkAction.None;
            _link2Action = LinkAction.None;
            BuildStatus();
        }

        if (hadFocus1 && _statusLink1 is not null) _statusLink1.Focus();
        else if (hadFocus2 && _statusLink2 is not null) _statusLink2.Focus();
    }

    private void BuildStatus()
    {
        void Row1(UIElement e) => StatusRow1.Children.Add(e);
        void Row2(UIElement e) => StatusRow2.Children.Add(e);
        TextBlock Txt(string text, string styleKey, string? brushKey = null, FontWeight? weight = null)
        {
            var tb = new TextBlock { Text = text, Style = (Style)FindResource(styleKey), VerticalAlignment = VerticalAlignment.Center };
            if (brushKey is not null) tb.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            if (weight is not null) tb.FontWeight = weight.Value;
            return tb;
        }
        Button Link(string text, LinkAction action, bool second = false)
        {
            var b = new Button
            {
                Content = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center },
                Style = (Style)FindResource("InlineLinkButtonStyle"),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (second) b.Margin = new Thickness(14, 0, 0, 0);
            b.Click += (_, _) => InvokeLink(action);
            AutomationProperties.SetName(b, text);
            return b;
        }

        // 1. Сообщение о потере связи (до следующего действия)
        if (_lostInfo is not null && _mode == MainMode.Idle)
        {
            Row1(Txt(Loc.T("lost.title"), "TextBase", "Error"));
            _statusLink1 = Link(Loc.T("common.refresh"), LinkAction.Refresh);
            _link1Action = LinkAction.Refresh;
            Row2(_statusLink1);
            if (_lostInfo.CanReconnect)
            {
                _statusLink2 = Link(Loc.T("lost.reconnectWifi"), LinkAction.Reconnect, second: true);
                _link2Action = LinkAction.Reconnect;
                Row2(_statusLink2);
            }
            else if (!_lostInfo.WasNetwork)
            {
                Row2(Txt(Loc.T("lost.usbSuffix"), "TextSmall"));
            }
            return;
        }

        // 2. Активные режимы
        if (_mode == MainMode.Launching)
        {
            Row1(Txt(Loc.T("main.opening"), "TextBase"));
            return;
        }
        if (_mode is MainMode.Running or MainMode.Stopping && _active is not null)
        {
            Row1(Txt(Loc.T(_sessionControl ? "mode.nowControl" : "mode.nowView"), "TextBold"));
            Row2(Txt(Loc.T(_sessionControl ? "mode.nowControlHint" : "mode.nowViewHint"), "TextSmall"));
            return;
        }

        // 3. Ошибки действий
        if (_trayError && _tray is null)
        {
            Row1(Txt(Loc.T("tray.failed"), "TextBase", "Error"));
            return;
        }
        if (_disconnectError is not null)
        {
            var text = _disconnectError.Args is { Length: > 0 } ? Loc.F(_disconnectError.Key, _disconnectError.Args) : Loc.T(_disconnectError.Key);
            Row1(Txt(text, "TextBase", "Error"));
            if (!string.IsNullOrWhiteSpace(_disconnectErrorDetail))
            {
                _statusLink1 = Link(Loc.T("common.details"), LinkAction.Details);
                _link1Action = LinkAction.Details;
                Row2(_statusLink1);
            }
            return;
        }
        if (_failure is not null && _mode == MainMode.Idle)
        {
            var d = DescribeFailure(_failure);
            var text = d.Args is { Length: > 0 } ? Loc.F(d.Key, d.Args) : Loc.T(d.Key);
            Row1(Txt(text, "TextBase", "Error"));
            if (!string.IsNullOrWhiteSpace(_failureDetail))
            {
                _statusLink1 = Link(Loc.T("common.details"), LinkAction.Details);
                _link1Action = LinkAction.Details;
                Row2(_statusLink1);
            }
            return;
        }

        // 4. Состояния обнаружения
        switch (_view)
        {
            case ViewKind.Loading:
                Row1(Txt(Loc.T("state.searching"), "TextBase", "TextSecondary"));
                return;
            case ViewKind.MissingTools:
                Row1(Txt(Loc.T("state.toolsMissingStatus"), "TextBase", "Warning"));
                return;
            case ViewKind.AdbError:
                Row1(Txt(Loc.T("state.adbListError"), "TextBase", "Error"));
                _statusLink1 = Link(Loc.T("common.refresh"), LinkAction.Refresh);
                _link1Action = LinkAction.Refresh;
                _statusLink2 = Link(Loc.T("common.details"), LinkAction.Details, second: true);
                _link2Action = LinkAction.Details;
                Row2(_statusLink1);
                Row2(_statusLink2);
                return;
            case ViewKind.Conflict:
            case ViewKind.Empty:
                Row1(Txt(Loc.T("state.hintScreenWindow"), "TextBase", "TextSecondary"));
                return;
        }

        // 5. Заблокированный телефон
        if (_active is null) return;
        if (_active.IsReady)
        {
            if (_scrcpyInfo is { NotFound: true })
            {
                Row1(Txt(Loc.T("state.scrcpyNotFound"), "TextBase", "Warning"));
                _statusLink1 = Link(Loc.T("common.pathLink"), LinkAction.SpecifyPath, second: true);
                _link1Action = LinkAction.SpecifyPath;
                Row1(_statusLink1);
            }
            else
            {
                Row1(Txt(Loc.T("state.hintScreenWindow"), "TextBase", "TextSecondary"));
            }
        }
        else
        {
            Row1(Txt(Loc.T(StateHintKey(_active)), "TextBase", "TextSecondary"));
        }
    }

    // ───────────────────────── локальные обработчики ─────────────────────────

    private void ErrorDetailsButton_Click(object sender, RoutedEventArgs e) => InvokeLink(LinkAction.Details);
}

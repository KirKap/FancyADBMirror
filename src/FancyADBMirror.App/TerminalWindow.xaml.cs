using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FancyADBMirror.App.Controls;
using FancyADBMirror.Core;
using Path = System.Windows.Shapes.Path;

namespace FancyADBMirror.App;

/// <summary>Немодальная консоль Android Shell для выбранного Online-телефона.</summary>
public partial class TerminalWindow : Window
{
    private enum StopReason { None, User, DeviceLost, Closing }
    private enum FeedbackTone { Secondary, Accent, Error, Warning, Success }

    private sealed record Target(string Serial, string DisplayName, bool IsNetwork);

    private sealed class SavedRowRefs
    {
        public required Border Row { get; init; }
        public required Button ItemButton { get; init; }
        public required Button TrashButton { get; init; }
        public TextBlock? CommandText { get; init; }
        public Button? ConfirmDeleteButton { get; init; }
        public Button? ConfirmCancelButton { get; init; }
        public int Index { get; set; }
    }

    private readonly string _adbPath;
    private readonly AppSettings _settings;
    private readonly SavedCommandStore _savedStore;
    private readonly TerminalOutputBuffer _buffer = new();
    private readonly DispatcherTimer _timer;
    private readonly List<SavedRowRefs> _savedRows = new();
    private readonly List<Button> _historyButtons = new();
    private readonly Dictionary<string, CommandHistory> _histories = new(StringComparer.Ordinal);

    private Target _target;
    private CommandHistory _currentHistory;
    private CommandHistoryNavigator _historyNavigator;
    private Target? _pendingSwitch;
    private bool _deviceOnline;
    private bool _controlEnabled;

    private bool _loaded;
    private bool _closed;
    private bool _running;
    private bool _allowClose;
    private bool _closeConfirmOpen;
    private bool _restoreMaximized;
    private WindowState _lastNonMinimizedState = WindowState.Normal;
    private CancellationTokenSource? _runCts;
    private StopReason _stopReason = StopReason.None;
    private DateTime _runStartedUtc;

    private bool _compact;
    private bool _small;
    private bool _settingInput;
    private bool _previewingHistory;
    private bool _suppressEnterRun;
    private bool _viewOnlyWarned;

    private int _selectedSavedIndex = -1;
    private int? _confirmDeleteIndex;

    private bool _historyPopupOpen;
    private string _historyPopupDraft = string.Empty;
    private int _historyPopupIndex = -1;
    private string? _replaceUndoText;

    private string? _feedbackKey;
    private object?[]? _feedbackArgs;
    private FeedbackTone _feedbackTone = FeedbackTone.Secondary;

    private LanguageMenu? _menu;
    private ContextMenu? _moreMenu;
    private MenuItem? _moreCopyItem;
    private MenuItem? _moreClearItem;

    public TerminalWindow(AdbClient adb, AdbDevice active, bool controlEnabled)
    {
        _adbPath = adb.AdbPath;
        _settings = (Application.Current as App)?.Settings ?? new AppSettings();
        _target = new Target(active.Serial, active.DisplayName, active.IsNetwork);
        _deviceOnline = active.IsReady;
        _controlEnabled = controlEnabled;
        _savedStore = SavedCommandStore.ForApp();
        _savedStore.Load();
        _currentHistory = GetHistory(_target.Serial);
        _historyNavigator = new CommandHistoryNavigator(_currentHistory);

        InitializeComponent();
        WindowHelper.PrepareWindow(this);
        WindowHelper.AttachLanguageSystemMenu(this, OpenMenu);

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => { if (_running) UpdateTimerText(); };

        _buffer.LineAdded += OnLineAdded;
        _buffer.LinesRemoved += OnLinesRemoved;
        _buffer.Cleared += OnBufferCleared;
        Loc.LanguageChanged += OnLanguageChanged;

        DataObject.AddPastingHandler(InputBox, OnInputPasting);
        InputBox.PreviewTextInput += (_, _) => _replaceUndoText = null;
        InputBox.GotKeyboardFocus += (_, _) => UpdateInputChrome();
        InputBox.LostKeyboardFocus += (_, _) => UpdateInputChrome();
        InputBox.IsEnabledChanged += (_, _) => UpdateInputChrome();
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        SizeChanged += (_, _) => { if (_loaded && !_closed) ApplyLayout(); };
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) _lastNonMinimizedState = WindowState;
        };
        SourceInitialized += (_, _) =>
        {
            WindowHelper.SetMinClientSize(this, 480, 320);
            var minW = Math.Max(480, MinWidth);
            var minH = Math.Max(320, MinHeight);
            if (WindowGeometry.TryResolve(_settings.TerminalPlacement, WindowHelper.GetDipMonitorAreas(), minW, minH, out var saved))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Width = Math.Max(MinWidth, saved.Width!.Value);
                Height = Math.Max(MinHeight, saved.Height!.Value);
                Left = saved.Left!.Value;
                Top = saved.Top!.Value;
                _restoreMaximized = saved.Maximized;
                _lastNonMinimizedState = saved.Maximized ? WindowState.Maximized : WindowState.Normal;
            }
            else
            {
                WindowHelper.SetClientSize(this, 880, 544);
            }
        };
        Loaded += (_, _) =>
        {
            _loaded = true;
            Motion.WireTree(this);
            ApplyLayout();
            ApplyLanguage();
            UpdateDeviceBar();
            UpdateOutputVisibility();
            UpdateActionButtons();
            UpdateToolbarStatus();
            UpdateInputDependentUi();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (!_closed) InputBox.Focus(); }));
        };
        ContentRendered += (_, _) =>
        {
            if (!_restoreMaximized || _closed) return;
            _restoreMaximized = false;
            // Show() выставляет обычное состояние после Loaded; разворачиваем после первого рендера.
            if (WindowState != WindowState.Maximized) WindowState = WindowState.Maximized;
        };
        Closed += OnClosed;

        BuildExamples();
        BuildMoreMenu();
        RebuildSavedList();
        ApplyLayout();
        ApplyLanguage();
    }

    // ───────────────────────── устройство и синхронизация с главным окном ─────────────────────────

    public void UpdateFromMain(AdbDevice? active, bool controlEnabled)
    {
        if (_closed) return;
        _controlEnabled = controlEnabled;
        var wasOnline = _deviceOnline;
        if (active is not null && active.IsReady && active.Serial == _target.Serial)
        {
            _target = new Target(active.Serial, active.DisplayName, active.IsNetwork);
            _deviceOnline = true;
            _pendingSwitch = null;
        }
        else
        {
            _deviceOnline = false;
            _pendingSwitch = active is { IsReady: true } && active.Serial != _target.Serial
                ? new Target(active.Serial, active.DisplayName, active.IsNetwork)
                : null;
            if (wasOnline && _running)
            {
                _stopReason = StopReason.DeviceLost;
                CancelRun();
            }
            if (wasOnline)
            {
                _feedbackKey = null;
                _feedbackArgs = null;
            }
        }
        UpdateDeviceBar();
        UpdateInputDependentUi();
        UpdateToolbarStatus();
        UpdateActionButtons();
    }

    public void FocusInput()
    {
        if (_closed) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_closed) return;
            if (InputBox.IsEnabled) InputBox.Focus();
            else if (_running) StopButton.Focus();
        }));
    }

    private void SwitchDevice_Click(object sender, RoutedEventArgs e) => SwitchToPendingDevice();

    private void SwitchToPendingDevice()
    {
        if (_pendingSwitch is null || _running) return;
        _target = _pendingSwitch;
        _pendingSwitch = null;
        _deviceOnline = true;
        _currentHistory = GetHistory(_target.Serial);
        _historyNavigator = new CommandHistoryNavigator(_currentHistory);
        CloseHistoryPopup(restoreDraft: false);
        _confirmDeleteIndex = null;
        _feedbackKey = null;
        _feedbackArgs = null;
        _setInput(string.Empty, resetHistory: true);
        _buffer.Clear();
        RebuildSavedList();
        UpdateDeviceBar();
        UpdateOutputVisibility();
        UpdateActionButtons();
        UpdateInputDependentUi();
        UpdateToolbarStatus();
        if (InputBox.IsEnabled) InputBox.Focus();
    }

    private CommandHistory GetHistory(string serial)
    {
        if (!_histories.TryGetValue(serial, out var history))
        {
            history = new CommandHistory();
            _histories[serial] = history;
        }
        return history;
    }

    private void UpdateDeviceBar()
    {
        DeviceModelText.Text = _target.DisplayName;
        DeviceTransportIcon.Data = (Geometry)FindResource(_target.IsNetwork ? "IconWifi" : "IconUsb");
        DeviceTransportText.Text = Loc.T(_target.IsNetwork ? "picker.wifi" : "picker.usb");
        DeviceIdentifierText.FullText = _target.Serial;
        DeviceIdentifierText.ToolTip = _target.Serial;
        AutomationProperties.SetName(DeviceIdentifierText, _target.Serial);
        AutomationProperties.SetHelpText(DeviceIdentifierText, _target.Serial);
        AutomationProperties.SetName(DeviceModelText, _target.DisplayName);
        ToolTip = _target.Serial;
        UpdateTitle();
        if (_deviceOnline)
        {
            DeviceStatusIcon.Data = (Geometry)FindResource("IconTick");
            DeviceStatusIcon.SetResourceReference(Shape.StrokeProperty, "Success");
            DeviceStatusIcon.Width = 17;
            DeviceStatusIcon.Height = 17;
            DeviceStatusText.SetResourceReference(TextBlock.ForegroundProperty, "Success");
            DeviceStatusText.Text = Loc.T("panel.connected");
        }
        else
        {
            DeviceStatusIcon.Data = (Geometry)FindResource("IconErrorCircle");
            DeviceStatusIcon.SetResourceReference(Shape.StrokeProperty, "Error");
            DeviceStatusIcon.Width = 16;
            DeviceStatusIcon.Height = 16;
            DeviceStatusText.SetResourceReference(TextBlock.ForegroundProperty, "Error");
            DeviceStatusText.Text = Loc.T("terminal.deviceLost");
        }
        AutomationProperties.SetName(DeviceStatusText, DeviceStatusText.Text);
        UpdateSwitchButton();
    }

    private void UpdateTitle()
    {
        Title = Loc.F("terminal.titleFormat", _target.DisplayName);
    }

    private void UpdateSwitchButton()
    {
        var show = !_deviceOnline && _pendingSwitch is not null && !_running;
        SwitchDeviceButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SwitchDeviceButton.Content = Loc.T("terminal.switchDevice");
        SwitchDeviceButton.ToolTip = Loc.T("terminal.switchDeviceTip");
        AutomationProperties.SetName(SwitchDeviceButton, Loc.T("terminal.switchDevice"));
        AutomationProperties.SetHelpText(SwitchDeviceButton, Loc.T("terminal.switchDeviceTip"));
    }

    // ───────────────────────── ввод и сохранение ─────────────────────────

    private void BuildExamples()
    {
        var buildTarget = QuickExamplesPanel;
        buildTarget.Children.Clear();
        foreach (var command in ShellCommand.Examples)
        {
            var text = new TextBlock
            {
                Text = command,
                FontFamily = (FontFamily)FindResource("MonoFont"),
                FontSize = 14,
                LineHeight = 21,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                VerticalAlignment = VerticalAlignment.Center,
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            var arrow = new Path
            {
                Data = (Geometry)FindResource("IconArrowRight"),
                Width = 16,
                Height = 16,
                Stretch = Stretch.Uniform,
                StrokeThickness = 1.7,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                IsHitTestVisible = false,
            };
            arrow.SetResourceReference(Shape.StrokeProperty, "Accent");
            var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(arrow);
            content.Children.Add(text);
            var button = new Button
            {
                Style = (Style)FindResource("TerminalExampleButtonStyle"),
                Content = content,
                Tag = command,
            };
            AutomationProperties.SetAutomationId(button, "QuickExampleItem");
            AutomationProperties.SetName(button, command);
            AutomationProperties.SetHelpText(button, Loc.T("terminal.insertExample"));
            button.Click += (_, _) =>
            {
                if (_running) return;
                if (Keyboard.IsKeyDown(Key.Enter)) _suppressEnterRun = true;
                InsertExample(command);
            };
            buildTarget.Children.Add(button);
        }
    }

    private void BuildMoreMenu()
    {
        _moreCopyItem = new MenuItem();
        _moreClearItem = new MenuItem();
        AutomationProperties.SetAutomationId(_moreCopyItem, "CopyMenuItem");
        AutomationProperties.SetAutomationId(_moreClearItem, "ClearMenuItem");
        _moreCopyItem.Click += (_, _) => CopyJournal();
        _moreClearItem.Click += (_, _) => ClearJournal();
        _moreMenu = new ContextMenu { Placement = PlacementMode.Top, PlacementTarget = MoreButton };
        _moreMenu.Items.Add(_moreCopyItem);
        _moreMenu.Items.Add(_moreClearItem);
        _moreMenu.SetResourceReference(Control.BackgroundProperty, "SurfaceBg");
        _moreMenu.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        _moreMenu.SetResourceReference(Control.BorderBrushProperty, "SeparatorBrush");
        _moreMenu.BorderThickness = new Thickness(1);
    }

    private void OnInputPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText) && !e.DataObject.GetDataPresent(DataFormats.Text)) return;
        var text = e.DataObject.GetData(DataFormats.UnicodeText) as string ?? e.DataObject.GetData(DataFormats.Text) as string;
        if (!string.IsNullOrEmpty(text) && (text.Contains('\r') || text.Contains('\n')))
        {
            e.CancelCommand();
            SetFeedback("terminal.multilineRejected", null, FeedbackTone.Error);
            UpdateToolbarStatus();
        }
    }

    private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_closed) return;
        if (!_settingInput && !_previewingHistory)
        {
            _feedbackKey = null;
            _feedbackArgs = null;
        }
        UpdateInputDependentUi();
        if (!_running) UpdateToolbarStatus();
    }

    private void _setInput(string text, bool resetHistory)
    {
        _settingInput = true;
        try
        {
            InputBox.SelectAll();
            InputBox.SelectedText = text;
            InputBox.CaretIndex = InputBox.Text.Length;
        }
        finally
        {
            _settingInput = false;
        }
        if (resetHistory) _historyNavigator.Reset();
        UpdateInputDependentUi();
    }

    private void ReplaceInput(string text, bool resetHistory = true, bool trackUndo = true, string? undoText = null)
    {
        if (trackUndo) _replaceUndoText = undoText ?? InputBox.Text;
        else if (resetHistory) _replaceUndoText = null;
        _previewingHistory = true;
        try { _setInput(text, resetHistory); }
        finally { _previewingHistory = false; }
    }

    private void UpdateInputDependentUi()
    {
        if (_closed) return;
        var valid = ShellCommand.TryNormalize(InputBox.Text, out var normalized);
        var hasText = InputBox.Text.Length > 0;
        InputPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        InputPlaceholder.Text = Loc.T(_small ? "terminal.placeholderCompact" : "terminal.placeholder");
        InputBox.IsEnabled = !_running;
        UpdateInputChrome();

        var saved = valid && _savedStore.Contains(normalized);
        var canSave = valid && !_running;
        SaveCommandButton.IsEnabled = canSave;
        if (saved)
        {
            SaveStarPath.SetResourceReference(Shape.FillProperty, "Accent");
            SaveStarPath.SetResourceReference(Shape.StrokeProperty, "Accent");
        }
        else if (valid)
        {
            SaveStarPath.Fill = Brushes.Transparent;
            SaveStarPath.SetResourceReference(Shape.StrokeProperty, "Accent");
        }
        else
        {
            SaveStarPath.Fill = Brushes.Transparent;
            SaveStarPath.SetResourceReference(Shape.StrokeProperty, "InputBorder");
        }
        var nameKey = saved ? "terminal.showSaved" : "terminal.saveCommand";
        var tip = canSave ? Loc.T("terminal.saveCommandTip") : Loc.T("terminal.saveCommand");
        SaveCommandButton.ToolTip = tip;
        AutomationProperties.SetName(SaveCommandButton, Loc.T(nameKey));
        AutomationProperties.SetHelpText(SaveCommandButton, tip);

        var canRun = valid && _deviceOnline && !_running;
        RunButton.IsEnabled = canRun;
        RunButtonText.Text = Loc.T("terminal.run");
        AutomationProperties.SetName(RunButton, Loc.T("terminal.run"));
        AutomationProperties.SetHelpText(RunButton, valid ? Loc.T("terminal.run") : Loc.T("terminal.inputHelp"));
        if (!_deviceOnline) AutomationProperties.SetHelpText(RunButton, Loc.T("terminal.deviceLost"));
    }

    private void UpdateInputChrome()
    {
        if (_closed) return;
        InputFocusBorder.Visibility = InputBox.IsKeyboardFocused && InputBox.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (InputFrame is null) return;
        InputFrame.SetResourceReference(Border.BackgroundProperty, InputBox.IsEnabled ? "SurfaceBg" : "DisabledBg");
        InputFrame.SetResourceReference(Border.BorderBrushProperty, InputBox.IsEnabled ? "InputBorder" : "SeparatorBrush");
    }

    private void Run_Click(object sender, RoutedEventArgs e) => TryRunCurrent();

    private void Stop_Click(object sender, RoutedEventArgs e) => StopCurrentByUser();

    private void TryRunCurrent()
    {
        if (_closed || _running || !_deviceOnline) return;
        if (!ShellCommand.TryNormalize(InputBox.Text, out var command)) return;
        if (!_controlEnabled && !_viewOnlyWarned)
        {
            var confirm = new ConfirmWindow("terminal.viewOnlyWarning", "terminal.viewOnlyOk")
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };
            var ok = confirm.ShowDialog();
            if (_closed) return;
            if (ok != true)
            {
                RestoreInputFocus();
                return;
            }
            _viewOnlyWarned = true;
        }
        StartCommand(command);
    }

    private async void StartCommand(string command)
    {
        if (_closed || _running || !_deviceOnline) return;
        if (!ShellCommand.TryNormalize(command, out var normalized)) return;
        CloseHistoryPopup(restoreDraft: false);
        _historyNavigator.Reset();
        _currentHistory.Add(normalized);
        _replaceUndoText = null;
        _feedbackKey = null;
        _feedbackArgs = null;
        _confirmDeleteIndex = null;

        _running = true;
        _stopReason = StopReason.None;
        var cts = new CancellationTokenSource();
        _runCts = cts;
        _runStartedUtc = DateTime.UtcNow;
        _setInput(string.Empty, resetHistory: true);
        UpdateOutputForNewRun();
        _buffer.AppendLine(new TerminalLine(TerminalLineKind.Echo, normalized));
        UpdateRunState();
        UpdateToolbarStatus();
        Announce(Loc.T("terminal.commandRunning"));
        _timer.Start();

        var serial = _target.Serial;
        ShellCommandResult result;
        try
        {
            result = await ShellCommandRunner.RunAsync(_adbPath, serial, normalized, chunk =>
            {
                if (_closed) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closed || !ReferenceEquals(_runCts, cts)) return;
                    _buffer.AppendOutput(chunk.IsError, chunk.Text);
                }));
            }, cts.Token);
        }
        catch (Exception ex)
        {
            result = new ShellCommandResult(ShellOutcome.StartFailed, null, TimeSpan.Zero, ex.Message);
        }

        if (_closed) return;
        if (!ReferenceEquals(_runCts, cts)) return;
        _runCts = null;
        cts.Dispose();
        _timer.Stop();
        _buffer.FlushPending();

        var duration = FormatDuration(result.Duration);
        string? announcement = null;
        if (result.Outcome == ShellOutcome.Completed && result.ExitCode is int code)
        {
            var ok = code == 0;
            var text = Loc.F("terminal.exitCode", code);
            _buffer.AppendLine(new TerminalLine(ok ? TerminalLineKind.StatusSuccess : TerminalLineKind.StatusError, text, duration));
            announcement = text;
        }
        else if (result.Outcome == ShellOutcome.Canceled)
        {
            if (_stopReason == StopReason.DeviceLost)
            {
                var text = Loc.T("terminal.deviceLost");
                _buffer.AppendLine(new TerminalLine(TerminalLineKind.StatusWarning, text, duration));
                announcement = text;
            }
            else
            {
                var text = Loc.T("terminal.stoppedByUser");
                _buffer.AppendLine(new TerminalLine(TerminalLineKind.StatusWarning, text, duration));
                announcement = text;
            }
        }
        else
        {
            var detail = result.ErrorDetail;
            var text = string.IsNullOrWhiteSpace(detail) ? Loc.T("terminal.adbErrorGeneric") : Loc.F("terminal.adbError", detail);
            _buffer.AppendLine(new TerminalLine(TerminalLineKind.StatusError, text, duration));
            announcement = text;
        }

        _running = false;
        _stopReason = StopReason.None;
        UpdateRunState();
        UpdateInputDependentUi();
        UpdateToolbarStatus();
        UpdateActionButtons();
        if (announcement is not null) Announce(announcement);
        if (InputBox.IsEnabled && IsActive && string.IsNullOrEmpty(OutputBox.Selection.Text)) RestoreInputFocus();
    }

    private bool _outputBoxHadFocus() => OutputBox.IsKeyboardFocusWithin || StopButton.IsKeyboardFocusWithin || ReferenceEquals(Keyboard.FocusedElement, this);

    private void UpdateOutputForNewRun()
    {
        WelcomePanel.Visibility = Visibility.Collapsed;
        OutputBox.Visibility = Visibility.Visible;
        TruncatedNotice.Visibility = Visibility.Collapsed;
    }

    private void UpdateRunState()
    {
        RunButton.Visibility = _running ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = _running ? Visibility.Visible : Visibility.Collapsed;
        StopButton.IsEnabled = _running;
        StopButtonText.Text = Loc.T("terminal.stop");
        AutomationProperties.SetName(StopButton, Loc.T("terminal.stop"));
        AutomationProperties.SetHelpText(StopButton, Loc.T("terminal.stop"));
        InputBox.IsEnabled = !_running;
        ApplyLayout();
    }

    private void StopCurrentByUser()
    {
        if (!_running || _runCts is null) return;
        _stopReason = StopReason.User;
        StopButton.IsEnabled = false;
        CancelRun();
    }

    private void CancelRun()
    {
        try { _runCts?.Cancel(); } catch { }
    }

    private void RestoreInputFocus()
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_closed) return;
            if (InputBox.IsEnabled) InputBox.Focus();
            else if (_running) StopButton.Focus();
        }));
    }

    // ───────────────────────── сохранённые команды ─────────────────────────

    private void Save_Click(object sender, RoutedEventArgs e) => TrySaveCurrentCommand();

    private void TrySaveCurrentCommand()
    {
        if (_closed || _running) return;
        if (!ShellCommand.TryNormalize(InputBox.Text, out var command)) return;
        if (_savedStore.Contains(command))
        {
            ShowAlreadySaved(command);
            return;
        }
        if (ShellCommand.LooksSensitive(command))
        {
            var confirm = new ConfirmWindow("terminal.sensitiveConfirm", "terminal.sensitiveOk")
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };
            var ok = confirm.ShowDialog();
            if (_closed) return;
            if (ok != true)
            {
                RestoreInputFocus();
                return;
            }
        }
        var result = _savedStore.Add(command);
        if (result == SavedCommandAddResult.Added)
        {
            _selectedSavedIndex = 0;
            _confirmDeleteIndex = null;
            RebuildSavedList();
            if (_compact && SavedPanel.Visibility == Visibility.Visible)
                SavedScroll.ScrollToTop();
            SetFeedback("terminal.commandSaved", null, FeedbackTone.Accent);
            Announce(Loc.T("terminal.commandSaved"));
        }
        else if (result == SavedCommandAddResult.Duplicate)
        {
            ShowAlreadySaved(command);
        }
        else
        {
            SetFeedback("terminal.savedUpdateFailed", null, FeedbackTone.Error);
            Announce(Loc.T("terminal.savedUpdateFailed"));
        }
        UpdateSavedLabels();
        UpdateInputDependentUi();
        UpdateToolbarStatus();
        UpdateActionButtons();
        // Фокус остаётся во вводе; черновик не меняется.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_closed && InputBox.IsEnabled && !_confirmDeleteIndex.HasValue) InputBox.Focus();
        }));
    }

    private void ShowAlreadySaved(string command)
    {
        var items = _savedStore.Items;
        var index = -1;
        for (var i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i], command, StringComparison.Ordinal)) { index = i; break; }
        }
        if (index >= 0) _selectedSavedIndex = index;
        _confirmDeleteIndex = null;
        if (index >= 0) RebuildSavedList();
        if (_compact && index >= 0 && SavedPanel.Visibility == Visibility.Collapsed)
        {
            SavedTab.IsChecked = true;
            SavedTab.Focus();
            FocusSavedRow(index, focusRow: true);
        }
        SetFeedback("terminal.alreadySaved", null, FeedbackTone.Secondary);
        Announce(Loc.T("terminal.alreadySaved"));
        UpdateToolbarStatus();
        UpdateInputDependentUi();
        RestoreInputFocus();
    }

    private void RebuildSavedList()
    {
        if (_closed) return;
        var keepOffset = SavedScroll.VerticalOffset;
        var items = _savedStore.Items;
        if (items.Count == 0) _selectedSavedIndex = -1;
        else if (_selectedSavedIndex >= items.Count) _selectedSavedIndex = items.Count - 1;
        else if (_selectedSavedIndex < -1) _selectedSavedIndex = -1;

        SavedListItems.Children.Clear();
        _savedRows.Clear();

        for (var i = 0; i < items.Count; i++)
        {
            var rowIndex = i;
            var command = items[i];
            var confirming = _confirmDeleteIndex == rowIndex;
            var row = new Border
            {
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(-8, 0, -8, 0),
                Padding = new Thickness(8, 0, 8, 0),
                Background = Brushes.Transparent,
            };
            row.SetResourceReference(Border.BackgroundProperty, rowIndex == _selectedSavedIndex ? "SelectionBg" : "RowHover");
            if (rowIndex != _selectedSavedIndex) row.Background = Brushes.Transparent;

            var content = new Grid();
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var commandText = new TextBlock
            {
                Text = command,
                FontFamily = (FontFamily)FindResource("MonoFont"),
                FontSize = 13,
                LineHeight = 18,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 36,
                TextAlignment = TextAlignment.Left,
                ToolTip = command,
                VerticalAlignment = VerticalAlignment.Center,
            };
            commandText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");

            var itemButton = new Button
            {
                Style = (Style)FindResource("TerminalSavedItemButtonStyle"),
                Content = commandText,
                Tag = rowIndex,
                ToolTip = command,
            };
            AutomationProperties.SetAutomationId(itemButton, "SavedItem");
            AutomationProperties.SetName(itemButton, command);
            AutomationProperties.SetHelpText(itemButton, Loc.T("terminal.savedEnterHint"));
            Grid.SetRow(itemButton, 0);
            Grid.SetColumn(itemButton, 0);
            itemButton.Click += (_, _) =>
            {
                if (_closed || _running) return;
                InsertSavedCommand(rowIndex, fromKeyboard: false);
            };
            itemButton.GotKeyboardFocus += (_, _) => SelectSavedRow(rowIndex);
            itemButton.PreviewKeyDown += (s, args) =>
            {
                if (args.Key == Key.Enter)
                {
                    args.Handled = true;
                    if (_running) return;
                    _suppressEnterRun = true;
                    InsertSavedCommand(rowIndex, fromKeyboard: true);
                }
            };
            content.Children.Add(itemButton);

            var trash = new Button
            {
                Style = (Style)FindResource("IconButtonStyle"),
                Width = 32,
                Height = 32,
                Padding = new Thickness(0),
                Margin = new Thickness(4, 0, -4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Tag = rowIndex,
                ToolTip = Loc.F("terminal.removeSaved", command),
                Content = MakeIcon("IconTrash", 16, "TextSecondary"),
            };
            AutomationProperties.SetAutomationId(trash, "SavedDeleteButton");
            AutomationProperties.SetName(trash, Loc.F("terminal.removeSaved", command));
            AutomationProperties.SetHelpText(trash, Loc.F("terminal.removeSaved", command));
            Grid.SetRow(trash, 0);
            Grid.SetColumn(trash, 1);
            trash.Click += (_, e) =>
            {
                e.Handled = true;
                OpenDeleteConfirm(rowIndex);
            };
            content.Children.Add(trash);

            Button? confirmDelete = null;
            Button? confirmCancel = null;
            if (confirming)
            {
                var confirmBorder = new AccessibleBorder { Background = Brushes.Transparent };
                AutomationProperties.SetAutomationId(confirmBorder, "SavedDeleteConfirm");
                AutomationProperties.SetName(confirmBorder, Loc.T("terminal.removeConfirm"));
                var confirmPanel = new StackPanel { Margin = new Thickness(0, 2, 0, 10) };
                confirmBorder.Child = confirmPanel;
                var question = new TextBlock
                {
                    Text = Loc.T("terminal.removeConfirm"),
                    FontFamily = (FontFamily)FindResource("UiFont"),
                    FontSize = 14,
                    LineHeight = 20,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                };
                question.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                AutomationProperties.SetName(confirmPanel, Loc.T("terminal.removeConfirm"));
                confirmPanel.Children.Add(question);

                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                confirmDelete = new Button
                {
                    Style = (Style)FindResource("SecondaryButtonStyle"),
                    Width = 100,
                    Height = 36,
                    MinWidth = 100,
                    Padding = new Thickness(8, 0, 8, 0),
                    Content = Loc.T("terminal.delete"),
                    Tag = rowIndex,
                };
                confirmDelete.SetResourceReference(Control.ForegroundProperty, "Error");
                AutomationProperties.SetAutomationId(confirmDelete, "SavedDeleteConfirmButton");
                AutomationProperties.SetName(confirmDelete, Loc.T("terminal.delete"));
                confirmDelete.Click += (_, _) => ConfirmDelete(rowIndex);

                confirmCancel = new Button
                {
                    Style = (Style)FindResource("SecondaryButtonStyle"),
                    Width = 96,
                    Height = 36,
                    MinWidth = 96,
                    Padding = new Thickness(8, 0, 8, 0),
                    Margin = new Thickness(12, 0, 0, 0),
                    Content = Loc.T("common.cancel"),
                    Tag = rowIndex,
                };
                AutomationProperties.SetAutomationId(confirmCancel, "SavedDeleteCancelButton");
                AutomationProperties.SetName(confirmCancel, Loc.T("common.cancel"));
                confirmCancel.Click += (_, _) => CancelDeleteConfirm(rowIndex);

                buttons.Children.Add(confirmDelete);
                buttons.Children.Add(confirmCancel);
                confirmPanel.Children.Add(buttons);
                Grid.SetRow(confirmBorder, 1);
                Grid.SetColumn(confirmBorder, 0);
                Grid.SetColumnSpan(confirmBorder, 2);
                content.Children.Add(confirmBorder);
            }

            row.Child = content;
            var refs = new SavedRowRefs
            {
                Row = row,
                ItemButton = itemButton,
                TrashButton = trash,
                CommandText = commandText,
                ConfirmDeleteButton = confirmDelete,
                ConfirmCancelButton = confirmCancel,
                Index = rowIndex,
            };
            if (!confirming)
            {
                row.MouseEnter += (_, _) =>
                {
                    if (refs.Index != _selectedSavedIndex) row.SetResourceReference(Border.BackgroundProperty, "RowHover");
                };
                row.MouseLeave += (_, _) =>
                {
                    if (refs.Index != _selectedSavedIndex) row.Background = Brushes.Transparent;
                };
            }
            _savedRows.Add(refs);
            SavedListItems.Children.Add(row);
        }

        UpdateSavedLabels();
        UpdateSavedRowVisuals();
        if (SavedScroll.VerticalOffset != keepOffset)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!_closed) SavedScroll.ScrollToVerticalOffset(keepOffset);
            }));
    }

    private void UpdateSavedLabels()
    {
        var count = _savedStore.Items.Count;
        SavedCountText.Text = count.ToString(CultureInfo.InvariantCulture);
        SavedTitleText.Text = Loc.T("terminal.saved");
        var tabText = Loc.F("terminal.savedTab", count);
        SavedTab.Content = tabText;
        AutomationProperties.SetName(SavedTab, tabText);
        AutomationProperties.SetName(SavedTitleText, Loc.T("terminal.saved"));
        SavedEmptyPanel.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SavedScroll.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static Path MakeIcon(string geometryKey, double size, string brushKey)
    {
        var path = new Path
        {
            Data = (Geometry)Application.Current.TryFindResource(geometryKey),
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.7,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        path.SetResourceReference(Shape.StrokeProperty, brushKey);
        return path;
    }

    private void UpdateSavedRowVisuals()
    {
        foreach (var row in _savedRows)
        {
            if (row.Index == _selectedSavedIndex) row.Row.SetResourceReference(Border.BackgroundProperty, "SelectionBg");
            else row.Row.Background = Brushes.Transparent;
            var confirming = _confirmDeleteIndex == row.Index;
            row.TrashButton.Visibility = confirming ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void SelectSavedRow(int index)
    {
        if (index < 0 || index >= _savedRows.Count) return;
        if (_selectedSavedIndex == index)
        {
            UpdateSavedRowVisuals();
            return;
        }
        _selectedSavedIndex = index;
        UpdateSavedRowVisuals();
    }

    private void FocusSavedRow(int index, bool focusRow)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_closed || index < 0 || index >= _savedRows.Count) return;
            var row = _savedRows[index];
            if (focusRow) row.ItemButton.Focus();
        }));
    }

    private void InsertSavedCommand(int index, bool fromKeyboard)
    {
        var items = _savedStore.Items;
        if (index < 0 || index >= items.Count) return;
        if (fromKeyboard) _suppressEnterRun = true;
        CloseHistoryPopup(restoreDraft: false);
        _selectedSavedIndex = index;
        if (_confirmDeleteIndex.HasValue)
        {
            _confirmDeleteIndex = null;
            RebuildSavedList();
        }
        ReplaceInput(items[index], resetHistory: true);
        _feedbackKey = null;
        _feedbackArgs = null;
        if (_compact && SavedTab.IsChecked == true)
        {
            OutputTab.IsChecked = true;
        }
        UpdateSavedRowVisuals();
        UpdateToolbarStatus();
        InputBox.Focus();
    }

    private void OpenDeleteConfirm(int index)
    {
        if (_closed || index < 0 || index >= _savedStore.Items.Count) return;
        _selectedSavedIndex = index;
        _confirmDeleteIndex = index;
        RebuildSavedList();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_closed) return;
            if (index < _savedRows.Count) _savedRows[index].ConfirmCancelButton?.Focus();
        }));
    }

    private void CancelDeleteConfirm(int index)
    {
        if (_confirmDeleteIndex != index) return;
        _confirmDeleteIndex = null;
        RebuildSavedList();
        FocusSavedRow(index, focusRow: true);
    }

    private void ConfirmDelete(int index)
    {
        var items = _savedStore.Items;
        if (index < 0 || index >= items.Count) return;
        var command = items[index];
        var result = _savedStore.Remove(command);
        if (result == SavedCommandRemoveResult.Failed)
        {
            _confirmDeleteIndex = null;
            RebuildSavedList();
            SetFeedback("terminal.savedUpdateFailed", null, FeedbackTone.Error);
            Announce(Loc.T("terminal.savedUpdateFailed"));
            UpdateToolbarStatus();
            FocusSavedRow(index, focusRow: true);
            return;
        }
        _confirmDeleteIndex = null;
        var newCount = _savedStore.Items.Count;
        _selectedSavedIndex = newCount == 0 ? -1 : Math.Min(index, newCount - 1);
        RebuildSavedList();
        SetFeedback("terminal.commandRemoved", null, FeedbackTone.Accent);
        Announce(Loc.T("terminal.commandRemoved"));
        UpdateToolbarStatus();
        UpdateInputDependentUi();
        if (_selectedSavedIndex < 0)
        {
            RestoreInputFocus();
        }
        else
        {
            FocusSavedRow(_selectedSavedIndex, focusRow: true);
        }
    }

    private void UpdateSavedSelectionByKey(int delta)
    {
        var count = _savedStore.Items.Count;
        if (count == 0) return;
        var current = _selectedSavedIndex < 0 ? (delta > 0 ? -1 : count) : _selectedSavedIndex;
        var next = Math.Max(0, Math.Min(count - 1, current + delta));
        _selectedSavedIndex = next;
        UpdateSavedRowVisuals();
        FocusSavedRow(next, focusRow: true);
    }

    private void FocusDeleteFocus()
    {
        if (_confirmDeleteIndex is int index && index < _savedRows.Count)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (!_closed) _savedRows[index].ConfirmCancelButton?.Focus(); }));
    }

    // ───────────────────────── вывод, журнал и прокрутка ─────────────────────────

    private void OnLineAdded(TerminalLine line)
    {
        if (_closed) return;
        var follow = ShouldFollowOutput();
        var paragraph = BuildParagraph(line);
        OutputBox.Document.Blocks.Add(paragraph);
        UpdateOutputVisibility();
        UpdateActionButtons();
        if (follow) OutputBox.ScrollToEnd();
        UpdateJumpButton();
    }

    private void OnLinesRemoved(int count)
    {
        if (_closed) return;
        for (var i = 0; i < count; i++)
        {
            var first = OutputBox.Document.Blocks.FirstBlock;
            if (first is null) break;
            OutputBox.Document.Blocks.Remove(first);
        }
        UpdateOutputVisibility();
        UpdateActionButtons();
        UpdateJumpButton();
    }

    private void OnBufferCleared()
    {
        if (_closed) return;
        OutputBox.Document.Blocks.Clear();
        UpdateOutputVisibility();
        UpdateActionButtons();
        UpdateJumpButton();
    }

    private Paragraph BuildParagraph(TerminalLine line)
    {
        var p = new Paragraph { Margin = new Thickness(0), LineHeight = 21, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
        switch (line.Kind)
        {
            case TerminalLineKind.Echo:
            {
                if (OutputBox.Document.Blocks.Count > 0)
                {
                    p.Margin = new Thickness(0, 10, 0, 0);
                    p.Padding = new Thickness(0, 10, 0, 0);
                    p.BorderThickness = new Thickness(0, 1, 0, 0);
                    p.SetResourceReference(Block.BorderBrushProperty, "SeparatorBrush");
                }
                var prompt = new Run("$ ") { FontWeight = FontWeights.Bold };
                prompt.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                var command = new Run(line.Text) { FontWeight = FontWeights.Bold };
                command.SetResourceReference(TextElement.ForegroundProperty, "TextPrimary");
                p.Inlines.Add(prompt);
                p.Inlines.Add(command);
                break;
            }
            case TerminalLineKind.Stderr:
            {
                var prefix = new Run("stderr: ");
                prefix.SetResourceReference(TextElement.ForegroundProperty, "Error");
                var text = new Run(line.Text);
                text.SetResourceReference(TextElement.ForegroundProperty, "Error");
                p.Inlines.Add(prefix);
                p.Inlines.Add(text);
                break;
            }
            case TerminalLineKind.Stdout:
            {
                var text = new Run(line.Text);
                text.SetResourceReference(TextElement.ForegroundProperty, "TextPrimary");
                p.Inlines.Add(text);
                break;
            }
            default:
            {
                var (brushKey, iconKey) = line.Kind switch
                {
                    TerminalLineKind.StatusSuccess => ("Success", "IconTick"),
                    TerminalLineKind.StatusError => ("Error", "IconErrorCircle"),
                    TerminalLineKind.StatusWarning => ("Warning", "IconErrorCircle"),
                    _ => ("TextSecondary", "IconHistory"),
                };
                var icon = new Path
                {
                    Data = (Geometry)FindResource(iconKey),
                    Width = 16,
                    Height = 16,
                    Stretch = Stretch.Uniform,
                    StrokeThickness = 1.7,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                icon.SetResourceReference(Shape.StrokeProperty, brushKey);
                var container = new InlineUIContainer(icon) { BaselineAlignment = BaselineAlignment.Center };
                p.Inlines.Add(container);
                var text = new Run(line.Text)
                {
                    FontFamily = (FontFamily)FindResource("UiFont"),
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                };
                text.SetResourceReference(TextElement.ForegroundProperty, brushKey);
                p.Inlines.Add(text);
                if (!string.IsNullOrEmpty(line.RightText))
                {
                    var sep = new Run("  ·  ")
                    {
                        FontFamily = (FontFamily)FindResource("UiFont"),
                        FontSize = 13,
                        FontWeight = FontWeights.Normal,
                    };
                    sep.SetResourceReference(TextElement.ForegroundProperty, "TextSecondary");
                    p.Inlines.Add(sep);
                    var right = new Run(line.RightText)
                    {
                        FontFamily = (FontFamily)FindResource("UiFont"),
                        FontSize = 13,
                        FontWeight = FontWeights.Normal,
                    };
                    right.SetResourceReference(TextElement.ForegroundProperty, "TextSecondary");
                    p.Inlines.Add(right);
                }
                break;
            }
        }
        return p;
    }

    private void UpdateOutputVisibility()
    {
        if (_closed) return;
        var empty = _buffer.LineCount == 0;
        var welcome = empty && !_running;
        WelcomePanel.Visibility = welcome ? Visibility.Visible : Visibility.Collapsed;
        OutputBox.Visibility = welcome ? Visibility.Collapsed : Visibility.Visible;
        TruncatedNotice.Visibility = _buffer.Truncated && !welcome ? Visibility.Visible : Visibility.Collapsed;
        TruncatedNotice.Text = Loc.T("terminal.linesTrimmed");
    }

    private bool ShouldFollowOutput()
    {
        if (OutputBox.Visibility != Visibility.Visible) return true;
        if (!string.IsNullOrEmpty(OutputBox.Selection.Text)) return false;
        if (OutputBox.ExtentHeight <= 0) return true;
        return OutputBox.VerticalOffset + OutputBox.ViewportHeight >= OutputBox.ExtentHeight - 4;
    }

    private void UpdateJumpButton()
    {
        if (_closed) return;
        var hasOutput = OutputBox.Visibility == Visibility.Visible && _buffer.LineCount > 0;
        var paused = hasOutput && (!ShouldFollowOutput() || !string.IsNullOrEmpty(OutputBox.Selection.Text));
        JumpLatestButton.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        JumpLatestText.Text = Loc.T("terminal.jumpLatest");
        AutomationProperties.SetName(JumpLatestButton, Loc.T("terminal.jumpLatest"));
    }

    private void JumpLatest_Click(object sender, RoutedEventArgs e)
    {
        OutputBox.Selection.Select(OutputBox.Document.ContentEnd, OutputBox.Document.ContentEnd);
        OutputBox.ScrollToEnd();
        if (InputBox.IsEnabled) InputBox.Focus();
        UpdateJumpButton();
    }

    private void ClearJournal()
    {
        if (_closed || _buffer.LineCount == 0) return;
        _feedbackKey = null;
        _feedbackArgs = null;
        _buffer.Clear();
        UpdateJumpButton();
        UpdateToolbarStatus();
    }

    private void CopyJournal()
    {
        if (_closed) return;
        var text = _buffer.PlainText();
        if (text.Length == 0) return;
        CopyText(text);
        SetFeedback("common.copied", null, FeedbackTone.Accent);
        UpdateToolbarStatus();
    }

    private void CopySelection()
    {
        if (_closed || string.IsNullOrEmpty(OutputBox.Selection.Text)) return;
        try { OutputBox.Copy(); } catch { }
    }

    private static void CopyText(string text)
    {
        try { Clipboard.SetDataObject(text, true); } catch { }
    }

    private void UpdateActionButtons()
    {
        if (_closed) return;
        var hasOutput = _buffer.LineCount > 0;
        CopyButton.IsEnabled = hasOutput;
        ClearButton.IsEnabled = hasOutput;
        HistoryButton.IsEnabled = !_running;
        _moreCopyItem?.SetCurrentValue(MenuItem.IsEnabledProperty, hasOutput);
        _moreClearItem?.SetCurrentValue(MenuItem.IsEnabledProperty, hasOutput);
        CopyButton.ToolTip = Loc.T("terminal.copyTip");
        ClearButton.ToolTip = Loc.T("terminal.clearTip");
        MoreButton.ToolTip = Loc.T("terminal.more");
        HistoryButton.ToolTip = Loc.T("terminal.historyTip");
        AutomationProperties.SetName(CopyButton, Loc.T("common.copy"));
        AutomationProperties.SetHelpText(CopyButton, Loc.T("terminal.copyTip"));
        AutomationProperties.SetName(ClearButton, Loc.T("common.clear"));
        AutomationProperties.SetHelpText(ClearButton, Loc.T("terminal.clearTip"));
        AutomationProperties.SetName(MoreButton, Loc.T("terminal.more"));
        AutomationProperties.SetHelpText(MoreButton, Loc.T("terminal.more"));
        AutomationProperties.SetName(HistoryButton, Loc.T("terminal.history"));
        AutomationProperties.SetHelpText(HistoryButton, Loc.T("terminal.historyTip"));
        if (_moreCopyItem is not null) _moreCopyItem.Header = Loc.T("common.copy");
        if (_moreClearItem is not null) _moreClearItem.Header = Loc.T("common.clear");
        if (_moreMenu is not null) _moreMenu.MinWidth = 160;
    }

    // ───────────────────────── действия и история команд ─────────────────────────

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyJournal();
    private void Clear_Click(object sender, RoutedEventArgs e) => ClearJournal();
    private void More_Click(object sender, RoutedEventArgs e)
    {
        UpdateActionButtons();
        if (_moreMenu is not null) _moreMenu.IsOpen = true;
    }
    private void History_Click(object sender, RoutedEventArgs e) => ToggleHistoryPopup();

    private void InsertExample(string command)
    {
        if (_running) return;
        CloseHistoryPopup(restoreDraft: false);
        ReplaceInput(command, resetHistory: true);
        _feedbackKey = null;
        _feedbackArgs = null;
        UpdateToolbarStatus();
        InputBox.Focus();
    }

    private void ToggleHistoryPopup()
    {
        if (_closed || _running) return;
        if (_historyPopupOpen)
        {
            CloseHistoryPopup(restoreDraft: true);
            return;
        }
        _historyPopupOpen = true;
        _historyPopupDraft = InputBox.Text;
        var items = _currentHistory.Items;
        _historyPopupIndex = items.Count - 1;
        HistoryPanel.Visibility = Visibility.Visible;
        RebuildHistoryPopup();
        if (_historyPopupIndex >= 0) PreviewHistory(items[_historyPopupIndex]);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_closed && _historyPopupOpen) InputBox.Focus();
        }));
    }

    private void PreviewHistory(string text)
    {
        ReplaceInput(text, resetHistory: false, trackUndo: false);
    }

    private void RebuildHistoryPopup()
    {
        HistoryTitleText.Text = Loc.T("terminal.historyTitle");
        HistoryHintText.Text = Loc.T("terminal.historyHint");
        HistoryEmptyText.Text = Loc.T("terminal.historyEmpty");
        AutomationProperties.SetName(HistoryPanel, Loc.T("terminal.historyTitle"));
        HistoryItems.Children.Clear();
        _historyButtons.Clear();
        var items = _currentHistory.Items;
        if (items.Count == 0)
        {
            HistoryEmptyText.Visibility = Visibility.Visible;
            HistoryScroll.Visibility = Visibility.Collapsed;
            _historyPopupIndex = -1;
            return;
        }
        HistoryEmptyText.Visibility = Visibility.Collapsed;
        HistoryScroll.Visibility = Visibility.Visible;
        if (_historyPopupIndex < 0 || _historyPopupIndex >= items.Count) _historyPopupIndex = items.Count - 1;
        for (var i = 0; i < items.Count; i++)
        {
            var command = items[i];
            var button = new Button
            {
                Style = (Style)FindResource("TerminalHistoryItemStyle"),
                Content = new TextBlock
                {
                    Text = command,
                    FontFamily = (FontFamily)FindResource("MonoFont"),
                    FontSize = 13,
                    LineHeight = 18,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                Tag = i,
                ToolTip = command,
            };
            button.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
            AutomationProperties.SetAutomationId(button, "HistoryItem");
            AutomationProperties.SetName(button, command);
            if (i == _historyPopupIndex) button.SetResourceReference(Control.BackgroundProperty, "SelectionBg");
            var index = i;
            button.Click += (_, _) => ConfirmHistorySelection(index);
            _historyButtons.Add(button);
            HistoryItems.Children.Add(button);
        }
        ScrollHistorySelectionIntoView();
    }

    private void ScrollHistorySelectionIntoView()
    {
        if (_historyPopupIndex < 0 || _historyPopupIndex >= _historyButtons.Count) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!_closed && _historyPopupOpen && _historyPopupIndex >= 0 && _historyPopupIndex < _historyButtons.Count)
                _historyButtons[_historyPopupIndex].BringIntoView();
        }));
    }

    private void UpdateHistoryPopupSelection()
    {
        for (var i = 0; i < _historyButtons.Count; i++)
        {
            if (i == _historyPopupIndex) _historyButtons[i].SetResourceReference(Control.BackgroundProperty, "SelectionBg");
            else _historyButtons[i].Background = Brushes.Transparent;
        }
    }

    private void MoveHistoryPopupSelection(int delta)
    {
        var items = _currentHistory.Items;
        if (items.Count == 0) return;
        _historyPopupIndex = Math.Max(0, Math.Min(items.Count - 1, _historyPopupIndex + delta));
        UpdateHistoryPopupSelection();
        PreviewHistory(items[_historyPopupIndex]);
        ScrollHistorySelectionIntoView();
    }

    private void ConfirmHistorySelection(int? index = null)
    {
        var items = _currentHistory.Items;
        if (items.Count == 0)
        {
            CloseHistoryPopup(restoreDraft: false);
            return;
        }
        var choose = index ?? _historyPopupIndex;
        choose = Math.Max(0, Math.Min(items.Count - 1, choose));
        _historyPopupOpen = false;
        HistoryPanel.Visibility = Visibility.Collapsed;
        ReplaceInput(items[choose], resetHistory: true, trackUndo: true, undoText: _historyPopupDraft);
        _feedbackKey = null;
        _feedbackArgs = null;
        UpdateToolbarStatus();
        RestoreInputFocus();
    }

    private void CloseHistoryPopup(bool restoreDraft)
    {
        if (!_historyPopupOpen) return;
        _historyPopupOpen = false;
        HistoryPanel.Visibility = Visibility.Collapsed;
        if (restoreDraft)
        {
            ReplaceInput(_historyPopupDraft, resetHistory: true, trackUndo: false);
            _replaceUndoText = null;
        }
    }

    private void UpdateInputHistoryByKey(bool up)
    {
        if (_running || !InputBox.IsEnabled) return;
        var wasBrowsing = _historyNavigator.IsBrowsing;
        var before = InputBox.Text;
        var next = up ? _historyNavigator.Up(InputBox.Text) : _historyNavigator.Down(InputBox.Text);
        if (next is null) return;
        ReplaceInput(next, resetHistory: false, trackUndo: up && !wasBrowsing, undoText: before);
        if (wasBrowsing && !_historyNavigator.IsBrowsing) _replaceUndoText = null;
    }

    // ───────────────────────── ввод с клавиатуры ─────────────────────────

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_closed) return;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (ctrl && shift && e.Key == Key.L)
        {
            e.Handled = true;
            if (_menu is not null) _menu.Close(); else OpenMenu();
            return;
        }

        if (_historyPopupOpen)
        {
            if (e.Key == Key.Escape) { e.Handled = true; CloseHistoryPopup(restoreDraft: true); return; }
            if (e.Key == Key.Up) { e.Handled = true; MoveHistoryPopupSelection(-1); return; }
            if (e.Key == Key.Down) { e.Handled = true; MoveHistoryPopupSelection(1); return; }
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _suppressEnterRun = true;
                ConfirmHistorySelection();
                return;
            }
            if (e.Key is not (Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin))
                CloseHistoryPopup(restoreDraft: false);
        }

        if (_confirmDeleteIndex.HasValue)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelDeleteConfirm(_confirmDeleteIndex.Value);
                return;
            }
        }

        if (ctrl && e.Key == Key.Z && InputBox.IsKeyboardFocusWithin && _replaceUndoText is not null)
        {
            e.Handled = true;
            var undo = _replaceUndoText;
            _replaceUndoText = null;
            _previewingHistory = true;
            try { _setInput(undo, resetHistory: true); }
            finally { _previewingHistory = false; }
            UpdateToolbarStatus();
            return;
        }
        if (ctrl && e.Key == Key.S)
        {
            e.Handled = true;
            if (!e.IsRepeat) TrySaveCurrentCommand();
            return;
        }
        if (ctrl && e.Key == Key.L)
        {
            e.Handled = true;
            ClearJournal();
            return;
        }
        if (ctrl && e.Key == Key.R)
        {
            e.Handled = true;
            if (!e.IsRepeat) ToggleHistoryPopup();
            return;
        }
        if (ctrl && e.Key == Key.C)
        {
            if (InputBox.IsKeyboardFocusWithin && InputBox.SelectionLength > 0) return;
            if (!string.IsNullOrEmpty(OutputBox.Selection.Text)) { CopySelection(); e.Handled = true; return; }
            if (_running)
            {
                e.Handled = true;
                if (!e.IsRepeat) StopCurrentByUser();
                return;
            }
            if (OutputBox.IsKeyboardFocusWithin) { e.Handled = true; return; }
        }

        var focused = Keyboard.FocusedElement as DependencyObject;
        var inSaved = focused is DependencyObject && SavedPanel.IsVisible && SavedListItems.IsKeyboardFocusWithin;
        if (inSaved)
        {
            var focusedButton = focused as Button;
            var isRowButton = _savedRows.Any(r => ReferenceEquals(r.ItemButton, focusedButton));
            var isConfirmButton = _savedRows.Any(r => ReferenceEquals(r.ConfirmDeleteButton, focusedButton) || ReferenceEquals(r.ConfirmCancelButton, focusedButton));
            if (!isConfirmButton && e.Key is Key.Up or Key.Down)
            {
                e.Handled = true;
                UpdateSavedSelectionByKey(e.Key == Key.Up ? -1 : 1);
                return;
            }
            if (!isConfirmButton && e.Key == Key.Delete && !_confirmDeleteIndex.HasValue && _selectedSavedIndex >= 0)
            {
                e.Handled = true;
                OpenDeleteConfirm(_selectedSavedIndex);
                return;
            }
            if (isRowButton && e.Key == Key.Enter && !_confirmDeleteIndex.HasValue)
            {
                e.Handled = true;
                var row = _savedRows.FirstOrDefault(r => ReferenceEquals(r.ItemButton, focusedButton));
                if (row is null) return;
                _selectedSavedIndex = row.Index;
                _suppressEnterRun = true;
                InsertSavedCommand(row.Index, fromKeyboard: true);
                return;
            }
            if (isRowButton && e.Key == Key.Space)
            {
                return;
            }
        }

        if (ReferenceEquals(Keyboard.FocusedElement, InputBox))
        {
            if (e.Key is Key.Back or Key.Delete) _replaceUndoText = null;
            if (e.Key == Key.Up) { e.Handled = true; UpdateInputHistoryByKey(up: true); return; }
            if (e.Key == Key.Down) { e.Handled = true; UpdateInputHistoryByKey(up: false); return; }
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (_suppressEnterRun) return;
                if (!e.IsRepeat) TryRunCurrent();
                return;
            }
        }

        if (e.Key == Key.Escape && !_historyPopupOpen && !_confirmDeleteIndex.HasValue)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _suppressEnterRun = false;
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _closed) return;
        ApplyLayout();
    }

    // ───────────────────────── тема, язык, раскладка ─────────────────────────

    private void OpenMenu()
    {
        if (_closed || _menu is not null) return;
        var returnTarget = Keyboard.FocusedElement as UIElement ?? InputBox;
        var menu = new LanguageMenu(Root, dialogCorner: true, code => ((App)Application.Current).ChangeLanguage(code), () =>
        {
            _menu?.Dispose();
            _menu = null;
            if (_closed) return;
            if (returnTarget is FrameworkElement fe && fe.IsVisible && fe.IsEnabled && fe.Focusable) fe.Focus();
            else if (InputBox.IsEnabled) InputBox.Focus();
        });
        _menu = menu;
        menu.Open();
    }

    private void OnLanguageChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnLanguageChanged)); return; }
        if (!_closed) ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        if (_closed) return;
        UpdateTitle();
        WelcomeTitle.Text = Loc.T("terminal.title");
        WelcomeSubtitle.Text = Loc.T("terminal.subtitle");
        WelcomeInputHelp.Text = Loc.T("terminal.inputHelp");
        ExamplesTitle.Text = Loc.T("terminal.insertExample");
        CopyButtonText.Text = Loc.T("common.copy");
        ClearButtonText.Text = Loc.T("common.clear");
        HistoryButtonText.Text = Loc.T("terminal.history");
        AutomationProperties.SetName(WelcomePanel, Loc.T("terminal.title"));
        AutomationProperties.SetName(ExamplesTitle, Loc.T("terminal.insertExample"));
        AutomationProperties.SetName(QuickExamples, Loc.T("terminal.insertExample"));
        foreach (var child in QuickExamplesPanel.Children.OfType<Button>())
        {
            AutomationProperties.SetHelpText(child, Loc.T("terminal.insertExample"));
            child.ToolTip = Loc.T("terminal.insertExample");
        }

        DeviceStatusText.Text = _deviceOnline ? Loc.T("panel.connected") : Loc.T("terminal.deviceLost");
        AutomationProperties.SetName(DeviceStatusText, DeviceStatusText.Text);
        UpdateSwitchButton();

        OutputTab.Content = Loc.T("terminal.outputTab");
        AutomationProperties.SetName(OutputTab, Loc.T("terminal.outputTab"));
        UpdateSavedLabels();
        SavedEmptyTitle.Text = Loc.T("terminal.savedEmpty");
        SavedEmptyHint.Text = Loc.T("terminal.savedEmptyHint");
        SavedEmptyStay.Text = Loc.T("terminal.savedStay");
        SavedCompactHint.Text = Loc.T("terminal.savedEnterHint");
        SavedEmptyPanel.ToolTip = Loc.T("terminal.savedEmptyHint");
        AutomationProperties.SetName(SavedPanel, Loc.T("terminal.saved"));
        AutomationProperties.SetName(SavedScroll, Loc.T("terminal.saved"));
        AutomationProperties.SetName(SavedEmptyPanel, Loc.T("terminal.savedEmpty"));

        HistoryTitleText.Text = Loc.T("terminal.historyTitle");
        HistoryHintText.Text = Loc.T("terminal.historyHint");
        HistoryEmptyText.Text = Loc.T("terminal.historyEmpty");
        AutomationProperties.SetName(HistoryPanel, Loc.T("terminal.historyTitle"));

        JumpLatestText.Text = Loc.T("terminal.jumpLatest");
        AutomationProperties.SetName(JumpLatestButton, Loc.T("terminal.jumpLatest"));
        TruncatedNotice.Text = Loc.T("terminal.linesTrimmed");

        RunButtonText.Text = Loc.T("terminal.run");
        StopButtonText.Text = Loc.T("terminal.stop");
        AutomationProperties.SetName(StopButton, Loc.T("terminal.stop"));
        AutomationProperties.SetName(RunButton, Loc.T("terminal.run"));
        AutomationProperties.SetName(InputBox, Loc.T("terminal.inputName"));
        AutomationProperties.SetHelpText(InputBox, Loc.T("terminal.inputHelp"));
        AutomationProperties.SetName(OutputBox, Loc.T("terminal.outputName"));
        AutomationProperties.SetHelpText(OutputBox, Loc.T("terminal.inputHelp"));
        AutomationProperties.SetName(StatusText, Loc.T("terminal.ready"));
        AutomationProperties.SetName(DeviceModelText, _target.DisplayName);
        AutomationProperties.SetName(DeviceTransportText, DeviceTransportText.Text);
        AutomationProperties.SetName(this, Loc.T("terminal.title"));

        BuildExamples();
        RebuildSavedList();
        if (_historyPopupOpen) RebuildHistoryPopup();
        UpdateActionButtons();
        UpdateRunState();
        UpdateInputDependentUi();
        UpdateToolbarStatus();
        ApplyLayout();
    }

    private void ApplyLayout()
    {
        if (_closed) return;
        var width = Root.ActualWidth > 0 ? Root.ActualWidth : 880;
        _compact = width < 760;
        _small = width < 560;
        var margin = _small ? 16 : 24;
        DeviceBar.Margin = new Thickness(margin, 0, margin, 0);
        Body.Margin = new Thickness(margin, 0, margin, 0);
        BottomPanel.Padding = new Thickness(margin, 16, margin, 20);
        HistoryPanel.Margin = new Thickness(margin, 0, 0, 77);
        HistoryPanel.Width = Math.Min(536, Math.Max(220, width - margin * 2));
        InputPlaceholder.Text = Loc.T(_small ? "terminal.placeholderCompact" : "terminal.placeholder");

        if (_compact)
        {
            TabsRow.Height = new GridLength(32);
            TabsRowPanel.Visibility = Visibility.Visible;
            GapCol.Width = new GridLength(0);
            SavedCol.Width = new GridLength(0);
            if (SavedTab.IsChecked == true)
            {
                OutputPanel.Visibility = Visibility.Collapsed;
                SavedPanel.Visibility = Visibility.Visible;
                Grid.SetColumn(SavedPanel, 0);
                Grid.SetColumnSpan(SavedPanel, 3);
                Grid.SetRow(SavedPanel, 1);
                SavedCompactHintPanel.Visibility = Visibility.Visible;
            }
            else
            {
                SavedPanel.Visibility = Visibility.Collapsed;
                OutputPanel.Visibility = Visibility.Visible;
                Grid.SetColumn(OutputPanel, 0);
                Grid.SetColumnSpan(OutputPanel, 3);
                Grid.SetRow(OutputPanel, 1);
                SavedCompactHintPanel.Visibility = Visibility.Collapsed;
            }
            MoreButton.Visibility = Visibility.Visible;
            CopyButton.Visibility = Visibility.Collapsed;
            ClearButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            TabsRow.Height = new GridLength(0);
            TabsRowPanel.Visibility = Visibility.Collapsed;
            GapCol.Width = new GridLength(16);
            SavedCol.Width = new GridLength(280);
            OutputPanel.Visibility = Visibility.Visible;
            Grid.SetColumn(OutputPanel, 0);
            Grid.SetColumnSpan(OutputPanel, 1);
            Grid.SetRow(OutputPanel, 1);
            SavedPanel.Visibility = Visibility.Visible;
            Grid.SetColumn(SavedPanel, 2);
            Grid.SetColumnSpan(SavedPanel, 1);
            Grid.SetRow(SavedPanel, 1);
            SavedCompactHintPanel.Visibility = Visibility.Collapsed;
            MoreButton.Visibility = Visibility.Collapsed;
            CopyButton.Visibility = Visibility.Visible;
            ClearButton.Visibility = Visibility.Visible;
        }
    }

    // ───────────────────────── статус и таймер ─────────────────────────

    private void SetFeedback(string key, object?[]? args, FeedbackTone tone)
    {
        _feedbackKey = key;
        _feedbackArgs = args;
        _feedbackTone = tone;
    }

    private void Announce(string text)
    {
        StatusAnnounce.Text = text;
        AutomationProperties.SetName(StatusAnnounce, text);
    }

    private void UpdateTimerText()
    {
        if (!_running) return;
        var elapsed = DateTime.UtcNow - _runStartedUtc;
        var time = string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}");
        StatusText.Text = Loc.T("terminal.running") + " " + time;
        AutomationProperties.SetName(StatusText, StatusText.Text);
    }

    private void UpdateToolbarStatus()
    {
        if (_closed) return;
        SwitchDeviceButton.Visibility = Visibility.Collapsed;
        if (_running)
        {
            StatusIcon.Visibility = Visibility.Visible;
            StatusIcon.Data = (Geometry)FindResource("IconClock");
            StatusIcon.SetResourceReference(Shape.StrokeProperty, "Accent");
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            UpdateTimerText();
            return;
        }
        if (!_deviceOnline)
        {
            StatusIcon.Visibility = Visibility.Visible;
            StatusIcon.Data = (Geometry)FindResource("IconErrorCircle");
            StatusIcon.SetResourceReference(Shape.StrokeProperty, "Error");
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Error");
            StatusText.Text = Loc.T("terminal.deviceLost");
            AutomationProperties.SetName(StatusText, StatusText.Text);
            UpdateSwitchButton();
            return;
        }
        if (_feedbackKey is not null)
        {
            StatusIcon.Visibility = Visibility.Collapsed;
            var text = _feedbackArgs is null ? Loc.T(_feedbackKey) : Loc.F(_feedbackKey, _feedbackArgs);
            var brush = _feedbackTone switch
            {
                FeedbackTone.Accent => "Accent",
                FeedbackTone.Error => "Error",
                FeedbackTone.Warning => "Warning",
                FeedbackTone.Success => "Success",
                _ => "TextSecondary",
            };
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, brush);
            StatusText.Text = text;
            AutomationProperties.SetName(StatusText, text);
            return;
        }
        StatusIcon.Visibility = Visibility.Collapsed;
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        StatusText.Text = Loc.T("terminal.ready");
        AutomationProperties.SetName(StatusText, StatusText.Text);
    }

    private static string FormatDuration(TimeSpan duration) =>
        Loc.F("terminal.duration", duration.TotalSeconds.ToString("0.00", CultureInfo.CurrentCulture));

    // ───────────────────────── закрытие ─────────────────────────

    /// <summary>Сохраняет фактическую нормальную геометрию и maximized в пользовательские настройки (без serial и команд).</summary>
    private void SaveWindowPlacement()
    {
        try
        {
            var app = Application.Current as App;
            if (app is null || _closed) return;
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var maximized = WindowState == WindowState.Maximized
                || (WindowState == WindowState.Minimized && _lastNonMinimizedState == WindowState.Maximized);
            var bounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height)
                : RestoreBounds;
            if (bounds.IsEmpty || !double.IsFinite(bounds.Left) || !double.IsFinite(bounds.Top)
                || !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height)
                || bounds.Width <= 0 || bounds.Height <= 0) return;
            var placement = new WindowPlacementSettings
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Width = bounds.Width,
                Height = bounds.Height,
                Maximized = maximized,
                MonitorDevice = WindowHelper.GetMonitorDevice(this),
            };
            app.Settings.TerminalPlacement = placement;
            app.SaveSettings();
        }
        catch { }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_closed) { base.OnClosing(e); return; }
        if (!_allowClose && _running)
        {
            e.Cancel = true;
            if (_closeConfirmOpen) return;
            _closeConfirmOpen = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                var dlg = new ConfirmWindow("terminal.closeRunningConfirm", "terminal.stopAndClose")
                {
                    Owner = this,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                };
                var ok = dlg.ShowDialog();
                _closeConfirmOpen = false;
                if (_closed) return;
                if (ok == true)
                {
                    _allowClose = true;
                    _stopReason = StopReason.Closing;
                    CancelRun();
                    Close();
                }
                else if (StopButton.IsEnabled)
                {
                    StopButton.Focus();
                }
            }));
            return;
        }
        SaveWindowPlacement();
        base.OnClosing(e);
    }

    /// <summary>Закрытие владельцем при завершении приложения: сохранить геометрию и остановить свой вызов без диалога.</summary>
    public void CloseForShutdown()
    {
        if (_closed) return;
        _allowClose = true;
        _stopReason = StopReason.Closing;
        try { _runCts?.Cancel(); } catch { }
        Close();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        _timer.Stop();
        try { _runCts?.Cancel(); } catch { }
        Loc.LanguageChanged -= OnLanguageChanged;
        _buffer.LineAdded -= OnLineAdded;
        _buffer.LinesRemoved -= OnLinesRemoved;
        _buffer.Cleared -= OnBufferCleared;
        _menu?.Dispose();
        _menu = null;
        _moreMenu?.Items.Clear();
        _moreMenu = null;
    }
}

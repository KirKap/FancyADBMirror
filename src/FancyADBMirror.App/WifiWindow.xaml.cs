using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FancyADBMirror.App.Controls;
using FancyADBMirror.Core;

namespace FancyADBMirror.App;

/// <summary>Подключить по Wi-Fi: сопряжение по коду (код только в stdin) и подключение по порту из экрана телефона.</summary>
public partial class WifiWindow : Window
{
    private enum MessageKind { None, Success, Error }
    private enum VerifyResult { Ready, NotReady, Canceled }

    private readonly AdbClient _adb;
    private readonly int _startTab;
    private readonly string? _initialHost;

    private bool _closed;
    private bool _loaded;
    private bool _requesting;
    private bool _suppressTabEvents;
    private bool _suppressText;
    private bool _blocked;
    private int _blockKind; // 0 — нет, 1 — USB, 2 — другое подключение
    private bool _succeeded;

    private CancellationTokenSource? _cts;
    private string? _verifySerial;

    private string? _pairIpErrorKey;
    private string? _pairPortErrorKey;
    private string? _pairCodeErrorKey;
    private string? _connectIpErrorKey;
    private string? _connectPortErrorKey;
    private string? _pairServerErrorKey;
    private MessageKind _connectMessageKind;
    private string? _connectMessageKey;

    private LanguageMenu? _menu;

    public string? ConnectedSerial { get; private set; }

    public WifiWindow(AdbClient adb, int startTab, string? prefillHost)
    {
        _adb = adb;
        _startTab = startTab;
        _initialHost = prefillHost;
        InitializeComponent();
        if (_initialHost is not null)
        {
            _suppressText = true;
            ConnectIpBox.Text = _initialHost;
            _suppressText = false;
        }
        WindowHelper.PrepareWindow(this);
        WindowHelper.AttachLanguageSystemMenu(this, OpenMenu);
        SourceInitialized += (_, _) => WindowHelper.SetClientSize(this, 504, 420);

        DataObject.AddPastingHandler(PairIpBox, Ip_Pasting);
        DataObject.AddPastingHandler(ConnectIpBox, Ip_Pasting);
        DataObject.AddPastingHandler(PairPortBox, Digits_Pasting);
        DataObject.AddPastingHandler(ConnectPortBox, Digits_Pasting);
        DataObject.AddPastingHandler(PairCodeBox, Digits_Pasting);

        Loaded += OnLoaded;
        Closed += OnClosed;
        Loc.LanguageChanged += OnLanguageChanged;
        PreviewKeyDown += OnPreviewKeyDown;

        ApplyLanguage();
        ActivateTab(_startTab == 1 ? 1 : 0);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        Motion.WireTree(this);
        ApplyLanguage();
        if (_startTab == 1 && _initialHost is not null)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (!_closed) FocusBox(ConnectPortBox); }));
        else
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (_closed) return;
                if (ParseTab() == 1)
                {
                    if (string.IsNullOrWhiteSpace(ConnectIpBox.Text)) FocusBox(ConnectIpBox);
                    else FocusBox(ConnectPortBox);
                }
                else FocusBox(PairIpBox);
            }));
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        _cts = null;
        Loc.LanguageChanged -= OnLanguageChanged;
        _menu?.Dispose();
        _menu = null;
    }

    private void OnLanguageChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnLanguageChanged)); return; }
        if (!_closed) ApplyLanguage();
    }

    // ───────────────────────── язык и оформление ─────────────────────────

    private void ApplyLanguage()
    {
        Title = Loc.T("wifi.title");
        Intro1.Text = Loc.T("wifi.intro1");
        Intro2a.Text = Loc.T("wifi.intro2a");
        Intro2b.Text = Loc.T("wifi.intro2b");

        var pairText = Loc.T("wifi.tabPair");
        var connectText = Loc.T("wifi.tabConnect");
        PairTab.Content = new TextBlock { Text = pairText };
        ConnectTab.Content = new TextBlock { Text = connectText };
        PairTab.Width = WindowHelper.MeasureText(pairText, 14, FontWeights.SemiBold) + 4;
        ConnectTab.Width = WindowHelper.MeasureText(connectText, 14, FontWeights.SemiBold) + 4;
        ConnectTab.Margin = new Thickness(36, 0, 0, 0);

        PairInstr1.Text = Loc.T("wifi.pairInstr1");
        PairInstr2.Text = Loc.T("wifi.pairInstr2");
        PairIpLabel.Text = Loc.T("wifi.ip");
        PairPortLabel.Text = Loc.T("wifi.pairPort");
        PairCodeLabel.Text = Loc.T("wifi.code");
        PairHint1.Text = Loc.T("wifi.alreadyPaired");
        PairGoConnectLink.Content = new TextBlock { Text = Loc.T("wifi.goConnect") };
        AutomationProperties.SetName(PairGoConnectLink, Loc.T("wifi.goConnect"));

        ConnectInstr1.Text = Loc.T("wifi.connectInstr1");
        ConnectInstr2.Text = Loc.T("wifi.connectInstr2");
        ConnectIpLabel.Text = Loc.T("wifi.ip");
        ConnectPortLabel.Text = Loc.T("wifi.connectPort");
        ConnectHint.Text = Loc.T("wifi.connectHint");

        CancelButton.Content = Loc.T("common.cancel");
        AutomationProperties.SetName(CancelButton, Loc.T("common.cancel"));
        AutomationProperties.SetName(PairIpBox, Loc.T("wifi.ip"));
        AutomationProperties.SetName(PairPortBox, Loc.T("wifi.pairPort"));
        AutomationProperties.SetName(PairCodeBox, Loc.T("wifi.code"));
        AutomationProperties.SetName(ConnectIpBox, Loc.T("wifi.ip"));
        AutomationProperties.SetName(ConnectPortBox, Loc.T("wifi.connectPort"));

        RenderErrors();
        RenderPairHint();
        RenderConnectMessage();
        UpdatePrimaryButton();
    }

    private void OpenMenu()
    {
        if (_closed || _menu is not null) return;
        var returnTarget = Keyboard.FocusedElement as UIElement ?? (ParseTab() == 0 ? (UIElement)PairIpBox : ConnectIpBox);
        var menu = new LanguageMenu(Root, dialogCorner: true, code => ((App)Application.Current).ChangeLanguage(code), () =>
        {
            _menu?.Dispose();
            _menu = null;
            if (_closed) return;
            if (returnTarget is FrameworkElement fe && fe.IsVisible && fe.IsEnabled && fe.Focusable) fe.Focus();
            else if (PrimaryActionButton.IsEnabled) PrimaryActionButton.Focus();
            else CancelButton.Focus();
        });
        _menu = menu;
        menu.Open();
    }

    // ───────────────────────── вкладки ─────────────────────────

    private int ParseTab() => ConnectTab.IsChecked == true ? 1 : 0;

    private void ActivateTab(int index)
    {
        _suppressTabEvents = true;
        try
        {
            PairTab.IsChecked = index == 0;
            ConnectTab.IsChecked = index == 1;
            PairPanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
            ConnectPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _suppressTabEvents = false;
        }
        RenderErrors();
        RenderPairHint();
        RenderConnectMessage();
        UpdateInputsEnabled();
        UpdatePrimaryButton();
    }

    private void SwitchToTab(int index, bool userInitiated, bool moveFocus)
    {
        _suppressTabEvents = true;
        try
        {
            PairTab.IsChecked = index == 0;
            ConnectTab.IsChecked = index == 1;
            PairPanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
            ConnectPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _suppressTabEvents = false;
        }

        if (index == 1 && userInitiated)
        {
            // Переносим только IP-адрес; порт подключения остаётся своим.
            var ip = PairIpBox.Text.Trim();
            if (InputValidator.IsValidHost(ip))
            {
                _suppressText = true;
                ConnectIpBox.Text = ip;
                ConnectIpBox.CaretIndex = ip.Length;
                _suppressText = false;
                _connectIpErrorKey = null;
            }
            if (_connectMessageKind == MessageKind.Error)
            {
                _connectMessageKind = MessageKind.None;
                _connectMessageKey = null;
            }
        }

        RenderErrors();
        RenderPairHint();
        RenderConnectMessage();
        UpdateInputsEnabled();
        UpdatePrimaryButton();

        if (moveFocus && _loaded && !_closed)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (_closed || _blocked || _requesting) return;
                if (index == 1)
                {
                    if (string.IsNullOrWhiteSpace(ConnectIpBox.Text)) FocusBox(ConnectIpBox);
                    else FocusBox(ConnectPortBox);
                }
                else FocusBox(PairIpBox);
            }));
        }
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressTabEvents || !_loaded) return;
        var toConnect = ReferenceEquals(sender, ConnectTab);
        SwitchToTab(toConnect ? 1 : 0, userInitiated: true, moveFocus: true);
    }

    private void PairGoConnectLink_Click(object sender, RoutedEventArgs e)
    {
        if (_requesting || _closed) return;
        SwitchToTab(1, userInitiated: true, moveFocus: true);
    }

    // ───────────────────────── поля: фильтры и вставка ─────────────────────────

    private static bool IsIpChar(char c) => char.IsAsciiDigit(c) || char.IsAsciiLetter(c) || c == '.' || c == '-';

    private void Ip_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        foreach (var c in e.Text)
        {
            if (!IsIpChar(c)) { e.Handled = true; return; }
        }
    }

    private void Digits_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        foreach (var c in e.Text)
        {
            if (!char.IsAsciiDigit(c)) { e.Handled = true; return; }
        }
    }

    private void Ip_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        e.CancelCommand();
        if (_requesting || _blocked || _closed) return;
        var box = (TextBox)sender;
        var raw = e.DataObject.GetData(DataFormats.UnicodeText) as string ?? string.Empty;
        var trimmed = raw.Trim();

        if (InputValidator.TrySplitHostPort(trimmed, out var host, out var port))
        {
            _suppressText = true;
            box.Text = host;
            box.CaretIndex = host.Length;
            var portBox = ReferenceEquals(box, PairIpBox) ? PairPortBox : ConnectPortBox;
            portBox.Text = port;
            portBox.CaretIndex = port.Length;
            _suppressText = false;
            ClearFieldError(box);
            ClearFieldError(portBox);
            ClearTransientErrorForEdit(box);
            RenderAllAfterEdit();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (_closed) return;
                portBox.Focus();
                portBox.CaretIndex = portBox.Text.Length;
            }));
            return;
        }

        var filtered = new string(trimmed.Where(IsIpChar).ToArray());
        InsertFiltered(box, filtered);
        ClearFieldError(box);
        ClearTransientErrorForEdit(box);
        RenderAllAfterEdit();
    }

    private void Digits_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        e.CancelCommand();
        if (_requesting || _blocked || _closed) return;
        var box = (TextBox)sender;
        var raw = e.DataObject.GetData(DataFormats.UnicodeText) as string ?? string.Empty;
        var digits = new string(raw.Where(char.IsAsciiDigit).ToArray());
        InsertFiltered(box, digits);
        ClearFieldError(box);
        ClearTransientErrorForEdit(box);
        RenderAllAfterEdit();
    }

    private void InsertFiltered(TextBox box, string value)
    {
        var start = Math.Clamp(box.SelectionStart, 0, box.Text.Length);
        var length = Math.Clamp(box.SelectionLength, 0, box.Text.Length - start);
        var prefix = box.Text[..start];
        var suffix = box.Text[(start + length)..];
        var max = box.MaxLength > 0 ? box.MaxLength : int.MaxValue;
        var room = Math.Max(0, max - prefix.Length - suffix.Length);
        var insert = value.Length > room ? value[..room] : value;
        _suppressText = true;
        box.Text = prefix + insert + suffix;
        box.CaretIndex = prefix.Length + insert.Length;
        box.SelectionLength = 0;
        _suppressText = false;
    }

    private void AnyBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressText) return;
        ClearFieldError(sender);
        ClearTransientErrorForEdit(sender);
        RenderAllAfterEdit();
    }

    private void ClearFieldError(object box)
    {
        if (ReferenceEquals(box, PairIpBox)) _pairIpErrorKey = null;
        else if (ReferenceEquals(box, PairPortBox)) _pairPortErrorKey = null;
        else if (ReferenceEquals(box, PairCodeBox)) _pairCodeErrorKey = null;
        else if (ReferenceEquals(box, ConnectIpBox)) _connectIpErrorKey = null;
        else if (ReferenceEquals(box, ConnectPortBox)) _connectPortErrorKey = null;
    }

    private void ClearTransientErrorForEdit(object box)
    {
        var isPair = ReferenceEquals(box, PairIpBox) || ReferenceEquals(box, PairPortBox) || ReferenceEquals(box, PairCodeBox);
        if (isPair)
        {
            if (_pairServerErrorKey is not null) _pairServerErrorKey = null;
        }
        else if (_connectMessageKind == MessageKind.Error)
        {
            _connectMessageKind = MessageKind.None;
            _connectMessageKey = null;
        }
    }

    private void RenderAllAfterEdit()
    {
        RenderErrors();
        RenderPairHint();
        RenderConnectMessage();
        UpdatePrimaryButton();
    }

    // ───────────────────────── валидация и сообщения ─────────────────────────

    private void RenderErrors()
    {
        void Err(PlaceholderTextBox box, TextBlock block, string? key)
        {
            block.Text = key is null ? string.Empty : Loc.T(key);
            block.Visibility = key is null ? Visibility.Collapsed : Visibility.Visible;
            box.IsInvalid = key is not null;
        }
        Err(PairIpBox, PairIpError, _pairIpErrorKey);
        Err(PairPortBox, PairPortError, _pairPortErrorKey);
        Err(PairCodeBox, PairCodeError, _pairCodeErrorKey);
        Err(ConnectIpBox, ConnectIpError, _connectIpErrorKey);
        Err(ConnectPortBox, ConnectPortError, _connectPortErrorKey);
    }

    private void RenderPairHint()
    {
        string? errorKey = _blocked
            ? (_blockKind == 1 ? "wifi.blockedUsb" : "wifi.blockedOther")
            : _pairServerErrorKey;
        if (errorKey is not null)
        {
            PairHint1.Visibility = Visibility.Collapsed;
            PairGoConnectLink.Visibility = Visibility.Collapsed;
            PairServerError.Text = Loc.T(errorKey);
            PairServerError.Visibility = Visibility.Visible;
        }
        else
        {
            PairServerError.Visibility = Visibility.Collapsed;
            PairHint1.Visibility = Visibility.Visible;
            PairGoConnectLink.Visibility = Visibility.Visible;
            PairGoConnectLink.IsEnabled = !_requesting;
        }
    }

    private void RenderConnectMessage()
    {
        MessageKind kind;
        string? key;
        if (_blocked)
        {
            kind = MessageKind.Error;
            key = _blockKind == 1 ? "wifi.blockedUsb" : "wifi.blockedOther";
        }
        else
        {
            kind = _connectMessageKind;
            key = _connectMessageKey;
        }

        if (kind == MessageKind.None || key is null)
        {
            ConnectMessageRow.Visibility = Visibility.Collapsed;
            return;
        }
        ConnectMessageRow.Visibility = Visibility.Visible;
        ConnectMessageText.Text = Loc.T(key);
        var success = kind == MessageKind.Success;
        ConnectMessageIcon.Visibility = Visibility.Visible;
        ConnectMessageIcon.Data = (Geometry)FindResource(success ? "IconTick" : "IconError");
        ConnectMessageIcon.StrokeThickness = success ? 1.8 : 1.5;
        ConnectMessageIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, success ? "Success" : "Error");
        ConnectMessageText.SetResourceReference(TextBlock.ForegroundProperty, success ? "Success" : "Error");
        AutomationProperties.SetName(ConnectMessageRow, ConnectMessageText.Text);
    }

    private void SetConnectMessage(MessageKind kind, string? key)
    {
        _connectMessageKind = kind;
        _connectMessageKey = key;
        RenderConnectMessage();
    }

    private void ClearPairServerError()
    {
        _pairServerErrorKey = null;
    }

    private bool ValidatePair(out TextBox? firstInvalid)
    {
        firstInvalid = null;
        _pairIpErrorKey = InputValidator.IsValidHost(PairIpBox.Text.Trim()) ? null : "wifi.errIp";
        if (_pairIpErrorKey is not null) firstInvalid ??= PairIpBox;
        _pairPortErrorKey = InputValidator.IsValidPort(PairPortBox.Text.Trim(), out _) ? null : "wifi.errPort";
        if (_pairPortErrorKey is not null) firstInvalid ??= PairPortBox;
        _pairCodeErrorKey = InputValidator.IsValidPairingCode(PairCodeBox.Text.Trim()) ? null : "wifi.errCode";
        if (_pairCodeErrorKey is not null) firstInvalid ??= PairCodeBox;
        RenderErrors();
        return firstInvalid is null;
    }

    private bool ValidateConnect(out TextBox? firstInvalid)
    {
        firstInvalid = null;
        _connectIpErrorKey = InputValidator.IsValidHost(ConnectIpBox.Text.Trim()) ? null : "wifi.errIp";
        if (_connectIpErrorKey is not null) firstInvalid ??= ConnectIpBox;
        _connectPortErrorKey = InputValidator.IsValidPort(ConnectPortBox.Text.Trim(), out _) ? null : "wifi.errPort";
        if (_connectPortErrorKey is not null) firstInvalid ??= ConnectPortBox;
        RenderErrors();
        return firstInvalid is null;
    }

    private void UpdateInputsEnabled()
    {
        var enabled = !_requesting && !_blocked;
        PairIpBox.IsEnabled = enabled;
        PairPortBox.IsEnabled = enabled;
        PairCodeBox.IsEnabled = enabled;
        ConnectIpBox.IsEnabled = enabled;
        ConnectPortBox.IsEnabled = enabled;
        PairTab.IsEnabled = !_requesting;
        ConnectTab.IsEnabled = !_requesting;
    }

    private void UpdatePrimaryButton()
    {
        var pair = ParseTab() == 0;
        string labelKey;
        bool enabled;
        if (_requesting)
        {
            labelKey = pair ? "wifi.pairing" : "wifi.connecting";
            enabled = false;
        }
        else
        {
            labelKey = pair ? "wifi.pairAction" : "wifi.connectAction";
            enabled = !_blocked && (pair || (!string.IsNullOrWhiteSpace(ConnectIpBox.Text) && !string.IsNullOrWhiteSpace(ConnectPortBox.Text)));
        }
        var label = Loc.T(labelKey);
        PrimaryActionButton.Content = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        PrimaryActionButton.MinWidth = pair ? 206 : 132;
        PrimaryActionButton.IsEnabled = enabled;
        AutomationProperties.SetName(PrimaryActionButton, label);
    }

    // ───────────────────────── запросы ─────────────────────────

    private CancellationTokenSource BeginRequest()
    {
        _requesting = true;
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        UpdateInputsEnabled();
        UpdatePrimaryButton();
        RenderPairHint();
        RenderConnectMessage();
        return _cts;
    }

    private void EndRequest()
    {
        _requesting = false;
        var cts = _cts;
        _cts = null;
        try { cts?.Dispose(); } catch { }
        if (_closed) return;
        UpdateInputsEnabled();
        UpdatePrimaryButton();
    }

    private async void PrimaryAction_Click(object sender, RoutedEventArgs e) => await SubmitAsync();

    private async Task SubmitAsync()
    {
        if (_closed || _requesting || _blocked) return;
        if (ParseTab() == 0) await PairAsync();
        else await ConnectAsync();
    }

    private async Task PairAsync()
    {
        if (!ValidatePair(out var firstInvalid))
        {
            if (firstInvalid is not null) FocusBox(firstInvalid);
            return;
        }
        ClearPairServerError();
        RenderPairHint();

        var host = PairIpBox.Text.Trim();
        var port = PairPortBox.Text.Trim();
        var code = PairCodeBox.Text.Trim();
        var cts = BeginRequest();
        OperationResult result;
        try { result = await _adb.PairAsync(host, port, code, cts.Token); }
        catch (OperationCanceledException) { result = new OperationResult(OperationOutcome.Canceled); }
        catch (Exception) { result = new OperationResult(OperationOutcome.StartFailed); }
        if (_closed || !ReferenceEquals(_cts, cts)) return;
        EndRequest();

        if (_blocked)
        {
            RenderAllAfterEdit();
            return;
        }
        if (result.Outcome == OperationOutcome.Canceled) return;

        if (result.Success)
        {
            _suppressText = true;
            PairCodeBox.Text = string.Empty;
            ConnectIpBox.Text = host;
            ConnectPortBox.Text = string.Empty;
            ConnectIpBox.CaretIndex = host.Length;
            _suppressText = false;
            _pairIpErrorKey = _pairPortErrorKey = _pairCodeErrorKey = null;
            _connectIpErrorKey = _connectPortErrorKey = null;
            ClearPairServerError();
            _connectMessageKind = MessageKind.Success;
            _connectMessageKey = "wifi.pairedBanner";
            SwitchToTab(1, userInitiated: false, moveFocus: false);
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!_closed && !_blocked && !_requesting) FocusBox(ConnectPortBox);
            }));
        }
        else
        {
            _pairServerErrorKey = result.Outcome == OperationOutcome.StartFailed ? "err.adbStart" : "wifi.failPair";
            RenderPairHint();
            UpdatePrimaryButton();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (_closed) return;
                PairCodeBox.Focus();
                PairCodeBox.SelectAll();
            }));
        }
    }

    private async Task ConnectAsync()
    {
        if (!ValidateConnect(out var firstInvalid))
        {
            if (firstInvalid is not null) FocusBox(firstInvalid);
            return;
        }
        var host = ConnectIpBox.Text.Trim();
        var port = ConnectPortBox.Text.Trim();
        var serial = host + ":" + port;
        _connectMessageKind = MessageKind.None;
        _connectMessageKey = null;
        RenderConnectMessage();

        var cts = BeginRequest();
        _verifySerial = serial;
        OperationResult result;
        try { result = await _adb.ConnectAsync(host, port, cts.Token); }
        catch (OperationCanceledException) { result = new OperationResult(OperationOutcome.Canceled); }
        catch (Exception) { result = new OperationResult(OperationOutcome.StartFailed); }
        if (_closed || !ReferenceEquals(_cts, cts)) return;

        if (result.Success)
        {
            var ready = await WaitForDeviceReadyAsync(serial, cts);
            if (_closed || !ReferenceEquals(_cts, cts)) return;
            _verifySerial = null;
            EndRequest();
            if (_blocked)
            {
                RenderAllAfterEdit();
                return;
            }
            if (ready == VerifyResult.Ready)
            {
                _succeeded = true;
                ConnectedSerial = serial;
                Close();
                return;
            }
            if (ready == VerifyResult.NotReady)
                SetConnectMessage(MessageKind.Error, "wifi.failConnect");
            return;
        }

        _verifySerial = null;
        EndRequest();
        if (_blocked)
        {
            RenderAllAfterEdit();
            return;
        }
        if (result.Outcome == OperationOutcome.Canceled) return;
        SetConnectMessage(MessageKind.Error, result.Outcome == OperationOutcome.StartFailed ? "err.adbStart" : "wifi.failConnect");
    }

    private async Task<VerifyResult> WaitForDeviceReadyAsync(string serial, CancellationTokenSource cts)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3.5);
        while (DateTime.UtcNow < deadline)
        {
            if (_closed || cts.IsCancellationRequested) return VerifyResult.Canceled;
            try
            {
                var q = await _adb.ListDevicesAsync(cts.Token);
                if (_closed || cts.IsCancellationRequested) return VerifyResult.Canceled;
                if (q.Ok)
                {
                    var device = q.Devices.FirstOrDefault(d => d.Serial == serial);
                    if (device?.IsReady == true) return VerifyResult.Ready;
                }
            }
            catch (OperationCanceledException) { return VerifyResult.Canceled; }
            try { await Task.Delay(220, cts.Token); }
            catch (OperationCanceledException) { return VerifyResult.Canceled; }
        }
        return VerifyResult.NotReady;
    }

    /// <summary>Главное окно сообщает о текущем списке ADB: посторонний телефон блокирует форму.</summary>
    public void NotifyMainDevices(IReadOnlyList<AdbDevice> devices)
    {
        if (_closed) return;
        AdbDevice? blocker = null;
        foreach (var d in devices)
        {
            if (_verifySerial is not null && d.Serial == _verifySerial) continue;
            blocker = d;
            break;
        }

        if (blocker is not null)
        {
            var kind = blocker.IsNetwork ? 2 : 1;
            if (_blocked && _blockKind == kind) return;
            _blocked = true;
            _blockKind = kind;
            try { _cts?.Cancel(); } catch { }
            OnBlockedChanged();
        }
        else if (_blocked)
        {
            _blocked = false;
            _blockKind = 0;
            OnBlockedChanged();
        }
    }

    private void OnBlockedChanged()
    {
        if (_closed) return;
        UpdateInputsEnabled();
        UpdatePrimaryButton();
        RenderErrors();
        RenderPairHint();
        RenderConnectMessage();
        if (!_loaded || _menu is not null) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_closed || _menu is not null) return;
            if (_blocked)
            {
                if (IsActive) CancelButton.Focus();
            }
            else if (IsActive && !_requesting)
            {
                if (ParseTab() == 1)
                {
                    if (string.IsNullOrWhiteSpace(ConnectIpBox.Text)) FocusBox(ConnectIpBox);
                    else FocusBox(ConnectPortBox);
                }
                else FocusBox(PairIpBox);
            }
        }));
    }

    // ───────────────────────── отмена и клавиатура ─────────────────────────

    private void Cancel_Click(object sender, RoutedEventArgs e) => CancelAndClose();

    private void CancelAndClose()
    {
        if (_closed) return;
        try { _cts?.Cancel(); } catch { }
        Close();
    }

    private static void FocusBox(TextBox box)
    {
        if (!box.IsVisible || !box.IsEnabled) return;
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_closed) return;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelAndClose();
            return;
        }
        if (e.Key == Key.Enter && Keyboard.FocusedElement is not Button)
        {
            e.Handled = true;
            _ = SubmitAsync();
            return;
        }
        if (ctrl && e.Key == Key.Tab)
        {
            e.Handled = true;
            if (_requesting) return;
            var toConnect = ParseTab() == 0;
            SwitchToTab(toConnect ? 1 : 0, userInitiated: true, moveFocus: true);
            return;
        }
        if (ctrl && shift && e.Key == Key.L)
        {
            e.Handled = true;
            if (_menu is not null) _menu.Close(); else OpenMenu();
        }
    }
}

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using FancyADBMirror.App.Controls;
using FancyADBMirror.Core;

namespace FancyADBMirror.App;

/// <summary>Параметры: изображение (три списка), подсказка о режиме в главном окне, инструменты с проверкой путей.</summary>
public partial class SettingsWindow : Window
{
    public sealed class ComboOption
    {
        public int Value { get; init; }
        public string Label { get; init; } = string.Empty;
        public override string ToString() => Label;
    }

    private readonly AppSettings _work;
    private readonly SettingsStore _store;
    private readonly bool _sessionActive;
    private readonly int _startTab;
    private readonly ToolKind? _focusTool;
    private readonly DispatcherTimer _debounce;

    private LanguageMenu? _menu;
    private bool _closed;
    private bool _loaded;
    private bool _busy;
    private bool _suppressBox;
    private bool _suppressCombo;
    private bool _syncingTabs;
    private bool _syncingClose;
    private bool _pendingAdb;
    private bool _pendingScrcpy;

    private ToolInfo? _adbInfo;
    private ToolInfo? _scrcpyInfo;
    private bool _adbAuto;
    private bool _scrcpyAuto;
    private bool _installDialogOpen;
    private string? _saveError;

    public AppSettings? Result { get; private set; }
    /// <summary>В этом диалоге автоматическая установка хотя бы одного инструмента завершилась успешно.</summary>
    public bool ToolsInstalled { get; private set; }

    public SettingsWindow(AppSettings work, SettingsStore store, bool sessionActive, int startTab, ToolKind? focusTool)
    {
        _work = work;
        _store = store;
        _sessionActive = sessionActive;
        _startTab = startTab;
        _focusTool = focusTool;
        InitializeComponent();
        WindowHelper.PrepareWindow(this);
        WindowHelper.AttachLanguageSystemMenu(this, OpenMenu);
        SourceInitialized += (_, _) => WindowHelper.SetClientSize(this, 552, 448);

        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            await RunPendingAsync();
        };

        _suppressBox = true;
        AdbBox.Text = _work.AdbPath ?? string.Empty;
        ScrcpyBox.Text = _work.ScrcpyPath ?? string.Empty;
        _suppressBox = false;

        ThemePicker.SetSelected(_work.Theme ?? "system");
        ThemePicker.ThemePicked += OnThemePicked;
        SessionNote.Visibility = _sessionActive ? Visibility.Visible : Visibility.Collapsed;
        AutostartCheck.IsChecked = ReadAutostartActual(false);
        var initialTab = focusTool is not null ? 1 : startTab;
        SetTab(initialTab);

        Loaded += OnLoaded;
        Closed += OnClosed;
        Loc.LanguageChanged += OnLanguageChanged;
        PreviewKeyDown += OnPreviewKeyDown;

        _suppressCombo = true;
        BuildComboOptions();
        _suppressCombo = false;
        ApplyLanguage();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        Motion.WireTree(this);
        ApplyLanguage();
        _ = ResolveInitialAsync();
    }

    private async Task ResolveInitialAsync()
    {
        await Task.WhenAll(ResolveToolAsync(ToolKind.Adb), ResolveToolAsync(ToolKind.Scrcpy));
        if (_closed) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_closed) return;
            switch (_focusTool)
            {
                case ToolKind.Adb: FocusBox(AdbBox); break;
                case ToolKind.Scrcpy: FocusBox(ScrcpyBox); break;
                default:
                    if (ToolsTab.IsChecked == true) FocusBox(AdbBox);
                    else if (TrayTab.IsChecked == true) (TrayExitOption.IsChecked == true ? TrayExitOption : TrayBackOption).Focus();
                    else SizeCombo.Focus();
                    break;
            }
        }));
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        _debounce.Stop();
        ThemePicker.ThemePicked -= OnThemePicked;
        Loc.LanguageChanged -= OnLanguageChanged;
        _menu?.Dispose();
        _menu = null;
    }

    private void OnLanguageChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnLanguageChanged)); return; }
        if (!_closed) ApplyLanguage();
    }

    // ───────────────────────── язык ─────────────────────────

    private void ApplyLanguage()
    {
        Title = Loc.T("settings.title");
        var displayText = Loc.T("settings.tabDisplay");
        var toolsText = Loc.T("settings.tabTools");
        var trayText = Loc.T("settings.tabWindow");
        DisplayTab.Content = new TextBlock { Text = displayText };
        ToolsTab.Content = new TextBlock { Text = toolsText };
        TrayTab.Content = new TextBlock { Text = trayText };
        DisplayTab.Width = WindowHelper.MeasureText(displayText, 14, FontWeights.SemiBold) + 6;
        ToolsTab.Width = WindowHelper.MeasureText(toolsText, 14, FontWeights.SemiBold) + 6;
        TrayTab.Width = WindowHelper.MeasureText(trayText, 14, FontWeights.SemiBold) + 6;
        ToolsTab.Margin = new Thickness(34, 0, 0, 0);
        TrayTab.Margin = new Thickness(34, 0, 0, 0);
        AutomationProperties.SetName(DisplayTab, displayText);
        AutomationProperties.SetName(ToolsTab, toolsText);
        AutomationProperties.SetName(TrayTab, trayText);

        LongestSideLabel.Text = Loc.T("settings.longestSide");
        FrameRateLabel.Text = Loc.T("settings.frameRate");
        BitrateLabel.Text = Loc.T("settings.bitrate");
        LagHint.Text = Loc.T("settings.lagHint");
        ControlHeading.Text = Loc.T("settings.controlHeading");
        ControlHint.Text = Loc.T("settings.controlHint");
        ThemeLabel.Text = Loc.T("settings.theme");
        ThemeHint.Text = Loc.T("settings.themeHint");
        ThemePicker.RefreshLanguage();
        SessionNote.Text = Loc.T("settings.nextLaunch");
        SessionNote.Visibility = _sessionActive ? Visibility.Visible : Visibility.Collapsed;

        AdbLabel.Text = "ADB (adb.exe)";
        ScrcpyLabel.Text = "scrcpy (scrcpy.exe)";
        AdbBox.Placeholder = Loc.T("settings.autoPlaceholder");
        ScrcpyBox.Placeholder = Loc.T("settings.autoPlaceholder");
        AdbBrowseButton.Content = Loc.T("settings.browse");
        ScrcpyBrowseButton.Content = Loc.T("settings.browse");
        CheckPathsButton.Content = Loc.T("settings.checkPaths");
        InstallToolsButton.Content = Loc.T("install.auto");
        AutomationProperties.SetName(InstallToolsButton, Loc.T("install.auto"));
        SaveButton.Content = Loc.T("settings.save");
        CancelButton.Content = Loc.T("common.cancel");
        AutomationProperties.SetName(SizeCombo, LongestSideLabel.Text);
        AutomationProperties.SetName(FpsCombo, FrameRateLabel.Text);
        AutomationProperties.SetName(BitrateCombo, BitrateLabel.Text);
        AutomationProperties.SetName(AdbBox, "ADB (adb.exe): " + Loc.T("settings.autoPlaceholder"));
        AutomationProperties.SetName(ScrcpyBox, "scrcpy (scrcpy.exe): " + Loc.T("settings.autoPlaceholder"));

        _suppressCombo = true;
        BuildComboOptions();
        _suppressCombo = false;

        FooterError.Visibility = _saveError is null ? Visibility.Collapsed : Visibility.Visible;
        if (_saveError is not null) FooterError.Text = Loc.T(_saveError);

        TrayHeading.Text = Loc.T("tray.closeHeading");
        TrayBackTitle.Text = Loc.T("tray.backTitle");
        TrayBackDesc1.Text = Loc.T("tray.backDesc1");
        TrayBackDesc2.Text = Loc.T("tray.backDesc2");
        TrayExitTitle.Text = Loc.T("tray.exitTitle");
        TrayExitDesc.Text = Loc.T("tray.exitDesc");
        TrayReminderHeading.Text = Loc.T("tray.reminderHeading");
        TrayReminder1.Text = Loc.T("tray.reminder1");
        TrayReminder2.Text = Loc.T("tray.reminder2");
        AutostartCheck.Content = Loc.T("settings.autostart");
        AutostartCheck.ToolTip = Loc.T("settings.autostartTooltip");
        AutomationProperties.SetName(AutostartCheck, Loc.T("settings.autostart"));
        AutomationProperties.SetHelpText(AutostartCheck, Loc.T("settings.autostartTooltip"));
        SyncCloseOptions();

        RenderTool(ToolKind.Adb);
        RenderTool(ToolKind.Scrcpy);
    }

    private void OpenMenu()
    {
        if (_closed || _menu is not null) return;
        var returnTarget = Keyboard.FocusedElement as UIElement ?? DisplayTab;
        var menu = new LanguageMenu(Root, dialogCorner: true, code => ((App)Application.Current).ChangeLanguage(code), () =>
        {
            _menu?.Dispose();
            _menu = null;
            if (_closed) return;
            if (returnTarget is FrameworkElement fe && fe.IsVisible && fe.IsEnabled && fe.Focusable) fe.Focus();
            else DisplayTab.Focus();
        });
        _menu = menu;
        menu.Open();
    }

    // ───────────────────────── вкладки ─────────────────────────

    private void SetTab(int index)
    {
        _syncingTabs = true;
        try
        {
            DisplayTab.IsChecked = index == 0;
            ToolsTab.IsChecked = index == 1;
            TrayTab.IsChecked = index == 2;
            DisplayPanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
            ToolsPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
            TrayPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _syncingTabs = false;
        }
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _syncingTabs) return;
        var index = ReferenceEquals(sender, DisplayTab) ? 0 : ReferenceEquals(sender, ToolsTab) ? 1 : 2;
        SetTab(index);
    }

    // ───────────────────────── списки ─────────────────────────

    private void BuildComboOptions()
    {
        var sizes = new List<ComboOption>();
        foreach (var v in new[] { 720, 1080, 1440 })
            sizes.Add(new ComboOption { Value = v, Label = Loc.F("unit.px", v) });
        sizes.Add(new ComboOption { Value = 0, Label = Loc.T("settings.unlimited") });
        SizeCombo.ItemsSource = sizes;
        SizeCombo.SelectedItem = sizes.FirstOrDefault(o => o.Value == _work.MaxSize) ?? sizes[1];

        var fps = new List<ComboOption>();
        foreach (var v in new[] { 30, 60 })
            fps.Add(new ComboOption { Value = v, Label = Loc.F("unit.fps", v) });
        fps.Add(new ComboOption { Value = 0, Label = Loc.T("settings.unlimited") });
        FpsCombo.ItemsSource = fps;
        FpsCombo.SelectedItem = fps.FirstOrDefault(o => o.Value == _work.MaxFps) ?? fps[1];

        var bitrates = new List<ComboOption>();
        foreach (var v in new[] { 2, 4, 8, 16 })
            bitrates.Add(new ComboOption { Value = v, Label = Loc.F("unit.mbps", v) });
        BitrateCombo.ItemsSource = bitrates;
        BitrateCombo.SelectedItem = bitrates.FirstOrDefault(o => o.Value == _work.BitRateMbps) ?? bitrates[2];
    }


    private void Combo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCombo) return;
        if (sender is not ComboBox cb || cb.SelectedItem is not ComboOption option) return;
        if (ReferenceEquals(cb, SizeCombo)) _work.MaxSize = option.Value;
        else if (ReferenceEquals(cb, FpsCombo)) _work.MaxFps = option.Value;
        else if (ReferenceEquals(cb, BitrateCombo)) _work.BitRateMbps = option.Value;
    }

    private void SyncCloseOptions()
    {
        _syncingClose = true;
        try
        {
            var exit = !string.Equals(_work.CloseAction, "tray", StringComparison.OrdinalIgnoreCase);
            TrayBackOption.IsChecked = !exit;
            TrayExitOption.IsChecked = exit;
            TrayBackOption.IsTabStop = !exit;
            TrayExitOption.IsTabStop = exit;
        }
        finally
        {
            _syncingClose = false;
        }
    }

    private void TrayOption_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
        e.Handled = true;
        var target = e.Key is Key.Left or Key.Up ? TrayBackOption : TrayExitOption;
        if (target.IsChecked != true) target.IsChecked = true;
        target.Focus();
    }
    private void CloseOption_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingClose || !_loaded) return;
        if (sender is not RadioButton rb || rb.IsChecked != true) return;
        _work.CloseAction = ReferenceEquals(sender, TrayBackOption) ? "tray" : "exit";
        TrayBackOption.IsTabStop = _work.CloseAction == "tray";
        TrayExitOption.IsTabStop = _work.CloseAction == "exit";
    }

    private void OnThemePicked(string code)
    {
        _work.Theme = code;
        // Тема применяется и сохраняется сразу; прочие несохранённые поля и трансляция не затрагиваются.
        if (_loaded && !_closed) ((App)Application.Current).ChangeThemePreference(code);
    }


    // ───────────────────────── инструменты ─────────────────────────

    private void SetBoxText(PlaceholderTextBox box, string text)
    {
        _suppressBox = true;
        box.Text = text;
        box.CaretIndex = text.Length;
        _suppressBox = false;
    }

    private static void FocusBox(PlaceholderTextBox box)
    {
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    private async Task ResolveToolAsync(ToolKind kind)
    {
        var isAdb = kind == ToolKind.Adb;
        var box = isAdb ? AdbBox : ScrcpyBox;
        var wasAuto = isAdb ? _adbAuto || string.IsNullOrWhiteSpace(box.Text) : _scrcpyAuto || string.IsNullOrWhiteSpace(box.Text);
        var textAtStart = box.Text;
        var configured = wasAuto ? null : textAtStart.Trim();

        ToolInfo info;
        try
        {
            info = await ToolLocator.ResolveAsync(kind, configured, AppContext.BaseDirectory);
        }
        catch (Exception)
        {
            info = new ToolInfo(kind, ToolLocator.ExeName(kind), null, null, wasAuto ? null : "manual", wasAuto ? ToolError.None : ToolError.ManualNotRunnable);
        }
        if (_closed) return;
        if (!wasAuto && !string.Equals(box.Text.Trim(), textAtStart.Trim(), StringComparison.Ordinal)) return;

        if (wasAuto)
        {
            if (!info.NotFound)
            {
                SetBoxText(box, info.Path!);
                if (isAdb) _adbAuto = true; else _scrcpyAuto = true;
            }
            else
            {
                if (box.Text.Length > 0) SetBoxText(box, string.Empty);
                if (isAdb) _adbAuto = false; else _scrcpyAuto = false;
            }
        }
        else
        {
            if (isAdb) _adbAuto = false; else _scrcpyAuto = false;
        }

        if (isAdb) _adbInfo = info; else _scrcpyInfo = info;
        RenderTool(kind);
        UpdateInstallOffer();
    }

    private void UpdateInstallOffer()
    {
        if (_closed) return;
        var missing = _adbInfo is { NotFound: true } || _scrcpyInfo is { NotFound: true };
        InstallToolsButton.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(InstallToolsButton, Loc.T("install.auto"));
    }

    private async void InstallTools_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _busy || _installDialogOpen) return;
        var missing = new List<ToolKind>();
        if (_adbInfo is null || _adbInfo.NotFound) missing.Add(ToolKind.Adb);
        if (_scrcpyInfo is null || _scrcpyInfo.NotFound) missing.Add(ToolKind.Scrcpy);
        if (missing.Count == 0) return;
        _installDialogOpen = true;
        try
        {
            var dlg = new InstallWindow(missing) { Owner = this };
            dlg.ShowDialog();
            if (_closed) return;
            var installed = dlg.InstalledTools;
            if (installed.Count > 0)
            {
                ToolsInstalled = true;
                _pendingAdb = _pendingScrcpy = false;
                _debounce.Stop();
                foreach (var kind in installed)
                {
                    if (kind == ToolKind.Adb)
                    {
                        _work.AdbPath = null;
                        _adbAuto = false;
                        SetBoxText(AdbBox, string.Empty);
                    }
                    else
                    {
                        _work.ScrcpyPath = null;
                        _scrcpyAuto = false;
                        SetBoxText(ScrcpyBox, string.Empty);
                    }
                }
                _busy = true;
                try { await Task.WhenAll(installed.Select(ResolveToolAsync)); }
                finally { _busy = false; }
                if (_closed) return;
                UpdateInstallOffer();
            }
            if (dlg.OpenSettingsRequested && !_closed)
            {
                if (_adbInfo is null || _adbInfo.NotFound) FocusBox(AdbBox);
                else if (_scrcpyInfo is null || _scrcpyInfo.NotFound) FocusBox(ScrcpyBox);
            }
        }
        finally
        {
            _installDialogOpen = false;
        }
    }

    private void RenderTool(ToolKind kind)
    {
        var isAdb = kind == ToolKind.Adb;
        var box = isAdb ? AdbBox : ScrcpyBox;
        var icon = isAdb ? AdbResultIcon : ScrcpyResultIcon;
        var text = isAdb ? AdbResultText : ScrcpyResultText;
        var clear = isAdb ? AdbClearLink : ScrcpyClearLink;
        var info = isAdb ? _adbInfo : _scrcpyInfo;
        var exe = ToolLocator.ExeName(kind);

        if (info is null)
        {
            icon.Visibility = Visibility.Collapsed;
            text.Text = Loc.T("settings.checking");
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            clear.Visibility = Visibility.Collapsed;
            box.IsInvalid = false;
            return;
        }

        if (!info.NotFound)
        {
            icon.Visibility = Visibility.Visible;
            icon.Data = (Geometry)FindResource("IconTick");
            icon.StrokeThickness = 1.8;
            icon.SetResourceReference(Shape.StrokeProperty, "Success");
            text.Text = info.Version ?? string.Empty;
            text.SetResourceReference(TextBlock.ForegroundProperty, "Success");
            clear.Visibility = Visibility.Collapsed;
            box.IsInvalid = false;
            return;
        }

        icon.Visibility = Visibility.Visible;
        icon.Data = (Geometry)FindResource("IconError");
        icon.StrokeThickness = 1.5;
        icon.SetResourceReference(Shape.StrokeProperty, "Error");
        text.SetResourceReference(TextBlock.ForegroundProperty, "Error");
        if (info.ManualInvalid)
        {
            text.Text = Loc.F(info.Error == ToolError.ManualFileMissing ? "settings.manualMissing" : "settings.manualNotRunnable", exe);
            clear.Content = new TextBlock { Text = Loc.T("settings.clearField") };
            clear.Visibility = Visibility.Visible;
            box.IsInvalid = true;
        }
        else
        {
            text.Text = Loc.F("settings.notFoundAuto", exe);
            clear.Visibility = Visibility.Collapsed;
            box.IsInvalid = false;
        }
    }

    private void ToolBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressBox || !_loaded) return;
        if (ReferenceEquals(sender, AdbBox)) { _adbAuto = false; _pendingAdb = true; }
        else if (ReferenceEquals(sender, ScrcpyBox)) { _scrcpyAuto = false; _pendingScrcpy = true; }
        else return;
        _debounce.Stop();
        _debounce.Start();
    }

    private async Task RunPendingAsync()
    {
        if (_busy || _closed) return;
        _busy = true;
        try
        {
            while (_pendingAdb || _pendingScrcpy)
            {
                var adb = _pendingAdb;
                var scrcpy = _pendingScrcpy;
                _pendingAdb = false;
                _pendingScrcpy = false;
                if (adb) await ResolveToolAsync(ToolKind.Adb);
                if (_closed) return;
                if (scrcpy) await ResolveToolAsync(ToolKind.Scrcpy);
                if (_closed) return;
            }
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task BrowseAsync(ToolKind kind)
    {
        var isAdb = kind == ToolKind.Adb;
        var box = isAdb ? AdbBox : ScrcpyBox;
        var exe = ToolLocator.ExeName(kind);
        var dialog = new OpenFileDialog
        {
            Title = Loc.F("settings.browseTitle", exe),
            Filter = Loc.T("settings.fileFilter"),
            CheckFileExists = true,
            Multiselect = false,
        };
        var current = box.Text.Trim();
        try
        {
            if (current.Length > 0)
            {
                var dir = System.IO.Path.GetDirectoryName(current);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dialog.InitialDirectory = dir;
            }
            if (string.IsNullOrEmpty(dialog.InitialDirectory)) dialog.InitialDirectory = AppContext.BaseDirectory;
        }
        catch { }
        if (dialog.ShowDialog(this) != true) return;
        _pendingAdb = _pendingScrcpy = false;
        _debounce.Stop();
        SetBoxText(box, dialog.FileName);
        if (isAdb) _adbAuto = false; else _scrcpyAuto = false;
        await ResolveToolAsync(kind);
        if (!_closed) FocusBox(box);
    }

    private async void AdbBrowse_Click(object sender, RoutedEventArgs e) => await BrowseAsync(ToolKind.Adb);
    private async void ScrcpyBrowse_Click(object sender, RoutedEventArgs e) => await BrowseAsync(ToolKind.Scrcpy);

    private async void AdbClear_Click(object sender, RoutedEventArgs e) => await ClearAsync(ToolKind.Adb);
    private async void ScrcpyClear_Click(object sender, RoutedEventArgs e) => await ClearAsync(ToolKind.Scrcpy);

    private async Task ClearAsync(ToolKind kind)
    {
        var isAdb = kind == ToolKind.Adb;
        var box = isAdb ? AdbBox : ScrcpyBox;
        _pendingAdb = _pendingScrcpy = false;
        _debounce.Stop();
        SetBoxText(box, string.Empty);
        if (isAdb) _adbAuto = false; else _scrcpyAuto = false;
        await ResolveToolAsync(kind);
        if (!_closed) FocusBox(box);
    }

    private async void CheckPaths_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _pendingAdb = _pendingScrcpy = false;
        _debounce.Stop();
        CheckPathsButton.IsEnabled = false;
        try
        {
            _busy = true;
            await Task.WhenAll(ResolveToolAsync(ToolKind.Adb), ResolveToolAsync(ToolKind.Scrcpy));
        }
        finally
        {
            _busy = false;
            if (!_closed)
            {
                CheckPathsButton.IsEnabled = true;
                CheckPathsButton.Focus();
            }
        }
    }

    // ───────────────────────── сохранение / отмена ─────────────────────────

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    private async Task SaveAsync()
    {
        if (_busy || _closed) return;
        _busy = true;
        SaveButton.IsEnabled = false;
        _saveError = null;
        FooterError.Visibility = Visibility.Collapsed;
        try
        {
            _pendingAdb = _pendingScrcpy = false;
            _debounce.Stop();
            await Task.WhenAll(ResolveToolAsync(ToolKind.Adb), ResolveToolAsync(ToolKind.Scrcpy));
            if (_closed) return;

            if (_adbInfo?.ManualInvalid == true || _scrcpyInfo?.ManualInvalid == true)
            {
                SetTab(1);
                FocusBox(_adbInfo?.ManualInvalid == true ? AdbBox : ScrcpyBox);
                return;
            }

            // Автозапуск применяется только по «Сохранить»; при ошибке переключатель возвращается к фактическому состоянию.
            var wantAutostart = AutostartCheck.IsChecked == true;
            try
            {
                var autostart = ((App)Application.Current).Autostart;
                autostart.SetEnabled(wantAutostart);
                var actual = autostart.Read();
                if (wantAutostart ? (!actual.Registered || !actual.UpToDate) : actual.Registered)
                    throw new IOException("Autostart registry value was not updated.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or ObjectDisposedException or ArgumentException)
            {
                AutostartCheck.IsChecked = ReadAutostartActual(!wantAutostart);
                _saveError = "err.saveAutostart";
                FooterError.Text = Loc.T(_saveError);
                FooterError.Visibility = Visibility.Visible;
                return;
            }

            var result = _work.Clone();
            result.AdbPath = _adbInfo is { NotFound: false } && !_adbAuto && !string.IsNullOrWhiteSpace(AdbBox.Text) ? AdbBox.Text.Trim() : null;
            result.ScrcpyPath = _scrcpyInfo is { NotFound: false } && !_scrcpyAuto && !string.IsNullOrWhiteSpace(ScrcpyBox.Text) ? ScrcpyBox.Text.Trim() : null;
            result.MaxSize = _work.MaxSize;
            result.MaxFps = _work.MaxFps;
            result.BitRateMbps = _work.BitRateMbps;
            result.ControlEnabled = _work.ControlEnabled;
            result.Theme = _work.Theme;
            result.CloseAction = _work.CloseAction;
            result.Language = _work.Language;
            result.LastSerial = _work.LastSerial;
            var live = ((App)Application.Current).Settings;
            result.TerminalPlacement = live.TerminalPlacement?.Clone();
            result.ScrcpyPlacement = live.ScrcpyPlacement?.Clone();

            try
            {
                _store.Save(result);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _saveError = "err.saveSettings";
                FooterError.Text = Loc.T(_saveError);
                FooterError.Visibility = Visibility.Visible;
                return;
            }
            Result = result;
            DialogResult = true;
        }
        finally
        {
            _busy = false;
            if (!_closed) SaveButton.IsEnabled = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        DialogResult = false;
    }

    private bool ReadAutostartActual(bool fallback)
    {
        try
        {
            return ((App)Application.Current).Autostart.Read().Registered;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or ObjectDisposedException or ArgumentException)
        {
            return fallback;
        }
    }

    // ───────────────────────── клавиатура ─────────────────────────

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_closed) return;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var comboOpen = SizeCombo.IsDropDownOpen || FpsCombo.IsDropDownOpen || BitrateCombo.IsDropDownOpen;
        if (e.Key == Key.Escape)
        {
            if (comboOpen) return;
            e.Handled = true;
            Cancel_Click(sender, e);
            return;
        }
        if (ctrl && e.Key == Key.Tab)
        {
            e.Handled = true;
            if (_busy) return;
            var current = DisplayTab.IsChecked == true ? 0 : ToolsTab.IsChecked == true ? 1 : 2;
            var next = (current + (shift ? 2 : 1)) % 3;
            SetTab(next);
            if (next == 1) FocusBox(AdbBox);
            else if (next == 2) (TrayExitOption.IsChecked == true ? (UIElement)TrayExitOption : TrayBackOption).Focus();
            else SizeCombo.Focus();
            return;
        }
        if (ctrl && shift && e.Key == Key.L)
        {
            e.Handled = true;
            if (_menu is not null) _menu.Close(); else OpenMenu();
            return;
        }
        if (e.Key == Key.Enter && !comboOpen)
        {
            if (Keyboard.FocusedElement is ComboBox || Keyboard.FocusedElement is TextBox)
            {
                e.Handled = true;
                _ = SaveAsync();
            }
        }
    }
}

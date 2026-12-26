using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FancyADBMirror.Core;

namespace FancyADBMirror.App;

/// <summary>
/// Подтверждение, загрузка и установка отсутствующих ADB/scrcpy в пользовательскую папку.
/// Сетевые операции асинхронны; отмена и закрытие во время загрузки сначала останавливают установку и очищают временные файлы.
/// </summary>
public partial class InstallWindow : Window
{
    private enum UiState { Confirm, Progress, Success, Error, Cancelled }

    private readonly List<ToolKind> _missing;
    private readonly Func<ToolInstaller> _installerFactory;
    private readonly List<ToolKind> _installed = new();
    private readonly List<ToolKind> _remaining = new();

    private CancellationTokenSource? _cts;
    private bool _installing;
    private bool _closed;
    private bool _cancelRequested;
    private bool _openSettings;
    private UiState _state = UiState.Confirm;
    private int _totalSteps;
    private int _completedInRun;
    private ToolInstallProgress? _lastProgress;
    private ToolInstallException? _lastException;

    public IReadOnlyList<ToolKind> InstalledTools => _installed.ToArray();
    public bool InstalledAny => _installed.Count > 0;
    public bool OpenSettingsRequested => _openSettings;

    public InstallWindow(IReadOnlyList<ToolKind> missing, Func<ToolInstaller>? installerFactory = null)
    {
        _missing = missing.Distinct().OrderBy(k => k == ToolKind.Adb ? 0 : 1).ToList();
        if (_missing.Count == 0) throw new ArgumentException("At least one tool is required.", nameof(missing));
        _installerFactory = installerFactory ?? (() => new ToolInstaller());
        InitializeComponent();
        WindowHelper.PrepareWindow(this);

        PrimaryButton.Click += Primary_Click;
        SecondaryButton.Click += Secondary_Click;
        CloseButton.Click += (_, _) => Close();
        Loaded += (_, _) =>
        {
            Motion.WireTree(this);
            ApplyLanguage();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (!_closed && _state == UiState.Confirm) SecondaryButton.Focus(); }));
        };
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _closed = true;
            Loc.LanguageChanged -= OnLanguageChanged;
            _cts?.Cancel();
        };
        Loc.LanguageChanged += OnLanguageChanged;
        PreviewKeyDown += OnPreviewKeyDown;
        ApplyLanguage();
    }

    private void OnLanguageChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnLanguageChanged)); return; }
        if (!_closed) ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        Title = Loc.T("install.dialogTitle");
        ConfirmTitle.Text = Loc.T("install.confirmTitle");
        ConfirmLead.Text = Loc.T("install.confirmLead");
        ComponentsLabel.Text = Loc.T("install.confirmComponents");
        SourceAdbText.Text = Loc.T("install.sourceAdb");
        SourceScrcpyText.Text = Loc.T("install.sourceScrcpy");
        SourceAdbText.Visibility = _missing.Contains(ToolKind.Adb) ? Visibility.Visible : Visibility.Collapsed;
        SourceScrcpyText.Visibility = _missing.Contains(ToolKind.Scrcpy) ? Visibility.Visible : Visibility.Collapsed;
        DestinationText.Text = Loc.T("install.destination");
        NoAdminText.Text = Loc.T("install.noAdmin");
        ProgressTitle.Text = Loc.T("install.progressTitle");
        ProgressLead.Text = Loc.T("install.progressLead");

        ComponentsList.Children.Clear();
        foreach (var tool in _missing)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            var bullet = new TextBlock { Text = "•", FontSize = 14, Width = 16 };
            bullet.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            row.Children.Add(bullet);
            var nameBlock = new TextBlock
            {
                Text = Loc.T(ToolComponentKey(tool)),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
            };
            nameBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            row.Children.Add(nameBlock);
            ComponentsList.Children.Add(row);
        }
        RefreshStateUi();
    }

    private static string ToolComponentKey(ToolKind tool) => tool == ToolKind.Adb ? "install.componentAdb" : "install.componentScrcpy";
    private static string ToolShortName(ToolKind tool) => tool == ToolKind.Adb ? "ADB" : "scrcpy";

    private string ToolList(IEnumerable<ToolKind> tools) =>
        string.Join(", ", tools.Distinct().OrderBy(k => k == ToolKind.Adb ? 0 : 1).Select(t => Loc.T(ToolComponentKey(t))));

    private void RefreshStateUi()
    {
        ConfirmPanel.Visibility = _state == UiState.Confirm ? Visibility.Visible : Visibility.Collapsed;
        ProgressPanel.Visibility = _state == UiState.Progress ? Visibility.Visible : Visibility.Collapsed;
        ResultPanel.Visibility = _state is UiState.Success or UiState.Error or UiState.Cancelled ? Visibility.Visible : Visibility.Collapsed;

        PrimaryButton.Visibility = _state is UiState.Confirm or UiState.Success or UiState.Error or UiState.Cancelled ? Visibility.Visible : Visibility.Collapsed;
        SecondaryButton.Visibility = _state is UiState.Confirm or UiState.Progress or UiState.Error or UiState.Cancelled ? Visibility.Visible : Visibility.Collapsed;
        CloseButton.Visibility = _state is UiState.Error or UiState.Cancelled ? Visibility.Visible : Visibility.Collapsed;
        CloseButton.Content = Loc.T("install.close");

        switch (_state)
        {
            case UiState.Confirm:
                PrimaryButton.Content = Loc.T("install.downloadAndInstall");
                AutomationProperties.SetName(PrimaryButton, Loc.T("install.downloadAndInstall"));
                PrimaryButton.IsEnabled = !_installing;
                SecondaryButton.Content = Loc.T("common.cancel");
                AutomationProperties.SetName(SecondaryButton, Loc.T("common.cancel"));
                SecondaryButton.IsEnabled = !_installing;
                break;

            case UiState.Progress:
                PrimaryButton.Content = Loc.T("install.downloadAndInstall");
                SecondaryButton.Content = Loc.T(_cancelRequested ? "install.canceling" : "common.cancel");
                AutomationProperties.SetName(SecondaryButton, Loc.T(_cancelRequested ? "install.canceling" : "common.cancel"));
                SecondaryButton.IsEnabled = !_cancelRequested && _installing;
                UpdateProgressContent();
                break;

            case UiState.Success:
                ResultTitle.Text = Loc.T("install.successTitle");
                ResultText.Text = Loc.F("install.successText", ToolList(_installed));
                PartialText.Visibility = Visibility.Collapsed;
                PrimaryButton.Content = Loc.T("install.done");
                AutomationProperties.SetName(PrimaryButton, Loc.T("install.done"));
                PrimaryButton.IsEnabled = true;
                break;

            case UiState.Error:
            case UiState.Cancelled:
                ResultTitle.Text = Loc.T(_state == UiState.Cancelled ? "install.cancelledTitle" : "install.errorTitle");
                ResultText.Text = DescribeError(_lastException);
                if (_installed.Count > 0)
                {
                    PartialText.Text = Loc.F("install.partial", ToolList(_installed));
                    PartialText.Visibility = Visibility.Visible;
                }
                else
                {
                    PartialText.Visibility = Visibility.Collapsed;
                }
                PrimaryButton.Content = Loc.T("install.retry");
                AutomationProperties.SetName(PrimaryButton, Loc.T("install.retry"));
                PrimaryButton.IsEnabled = !_installing;
                SecondaryButton.Content = Loc.T("install.openSettings");
                AutomationProperties.SetName(SecondaryButton, Loc.T("install.openSettings"));
                SecondaryButton.IsEnabled = !_installing;
                break;
        }
    }

    private void UpdateProgressContent()
    {
        var p = _lastProgress;
        if (p is null)
        {
            StepText.Text = string.Empty;
            StageText.Text = string.Empty;
            InstallProgress.Value = 0;
            return;
        }
        var total = Math.Max(1, _totalSteps);
        var step = p.Stage == ToolInstallStage.Completed
            ? Math.Max(1, Math.Min(total, _completedInRun))
            : Math.Max(1, Math.Min(total, _completedInRun + 1));
        StepText.Text = Loc.F("install.stepOf", step, total);

        string stage;
        double value;
        switch (p.Stage)
        {
            case ToolInstallStage.ResolvingRelease:
                stage = Loc.T("install.resolvingRelease");
                value = 8;
                break;
            case ToolInstallStage.Downloading:
                var bytes = FormatBytes(p.BytesReceived);
                if (p.TotalBytes is > 0)
                {
                    stage = Loc.F("install.downloading", bytes, FormatBytes(p.TotalBytes.Value));
                    value = 10 + 80 * (p.Fraction ?? 0.5);
                }
                else
                {
                    stage = Loc.F("install.downloadingUnknown", bytes);
                    value = 50;
                }
                break;
            case ToolInstallStage.Extracting:
                stage = Loc.T("install.extracting");
                value = 92;
                break;
            case ToolInstallStage.Verifying:
                stage = Loc.T("install.verifying");
                value = 96;
                break;
            case ToolInstallStage.Installing:
                stage = Loc.T("install.installing");
                value = 99;
                break;
            case ToolInstallStage.Completed:
                stage = Loc.T("install.completed");
                value = 100;
                break;
            default:
                stage = _cancelRequested ? Loc.T("install.canceling") : Loc.T("install.preparing");
                value = 5;
                break;
        }
        StageText.Text = ToolShortName(p.Tool) + ": " + stage;
        InstallProgress.Value = value;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024 * 1024)
            return (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " " + Loc.T("install.unitKb");
        return (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " " + Loc.T("install.unitMb");
    }

    private string DescribeError(ToolInstallException? ex)
    {
        if (ex is null) return Loc.T("install.err.io");
        return ex.Error switch
        {
            ToolInstallError.Cancelled => Loc.T("install.err.cancelled"),
            ToolInstallError.Network => Loc.T("install.err.network"),
            ToolInstallError.Timeout => Loc.T("install.err.timeout"),
            ToolInstallError.HttpStatus => Loc.F("install.err.http", ex.StatusCode ?? 0),
            ToolInstallError.ApiUnavailable => Loc.F("install.err.api", ex.StatusCode ?? 0),
            ToolInstallError.ApiInvalid => Loc.T("install.err.apiInvalid"),
            ToolInstallError.ApiAssetMissing => Loc.T("install.err.asset"),
            ToolInstallError.TooLarge => Loc.T("install.err.tooLarge"),
            ToolInstallError.ArchiveInvalid => Loc.T("install.err.archive"),
            ToolInstallError.ArchiveUnsafe => Loc.T("install.err.unsafe"),
            ToolInstallError.RequiredFilesMissing => Loc.F("install.err.files", ex.Detail ?? string.Empty),
            ToolInstallError.VerificationFailed => Loc.F("install.err.verify", ex.Detail ?? string.Empty),
            _ => Loc.T("install.err.io"),
        };
    }

    private void EnterState(UiState state)
    {
        _state = state;
        RefreshStateUi();
        var target = state switch
        {
            UiState.Confirm => SecondaryButton,
            UiState.Progress => SecondaryButton,
            _ => PrimaryButton,
        };
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_closed && target.IsVisible && target.IsEnabled) target.Focus();
        }));
    }

    private async void Primary_Click(object sender, RoutedEventArgs e)
    {
        switch (_state)
        {
            case UiState.Confirm:
            case UiState.Error:
            case UiState.Cancelled:
                await StartInstallAsync();
                break;
            case UiState.Success:
                DialogResult = true;
                break;
        }
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        switch (_state)
        {
            case UiState.Confirm:
                Close();
                break;
            case UiState.Progress:
                RequestCancel();
                break;
            case UiState.Error:
            case UiState.Cancelled:
                _openSettings = true;
                Close();
                break;
        }
    }

    private void RequestCancel()
    {
        if (!_installing || _cancelRequested) return;
        _cancelRequested = true;
        _cts?.Cancel();
        RefreshStateUi();
    }

    private async Task StartInstallAsync()
    {
        if (_installing || _closed) return;
        _remaining.Clear();
        foreach (var tool in _missing)
            if (!_installed.Contains(tool)) _remaining.Add(tool);
        if (_remaining.Count == 0)
        {
            EnterState(UiState.Success);
            return;
        }
        _installing = true;
        _cancelRequested = false;
        _lastException = null;
        _completedInRun = 0;
        _totalSteps = _remaining.Count;
        _lastProgress = new ToolInstallProgress(_remaining[0], ToolInstallStage.Preparing);
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        EnterState(UiState.Progress);

        try
        {
            using var installer = _installerFactory();
            var progress = new Progress<ToolInstallProgress>(OnProgress);
            var result = await installer.InstallAsync(_remaining, progress, _cts.Token);
            if (_closed) return;
            foreach (var tool in result.Installed)
                if (!_installed.Contains(tool)) _installed.Add(tool);
            _lastProgress = new ToolInstallProgress(result.Installed.LastOrDefault(), ToolInstallStage.Completed);
            _state = UiState.Success;
            _installing = false;
            EnterState(UiState.Success);
        }
        catch (ToolInstallException ex)
        {
            foreach (var tool in ex.Installed)
                if (!_installed.Contains(tool)) _installed.Add(tool);
            _lastException = ex;
            _state = ex.Error == ToolInstallError.Cancelled ? UiState.Cancelled : UiState.Error;
            _installing = false;
            EnterState(_state);
        }
        catch (Exception ex)
        {
            _lastException = new ToolInstallException(ToolInstallError.Io, detail: ex.GetType().Name, inner: ex);
            _state = UiState.Error;
            _installing = false;
            EnterState(UiState.Error);
        }
        finally
        {
            _installing = false;
            _cts?.Dispose();
            _cts = null;
            if (!_closed) RefreshStateUi();
        }
    }

    private void OnProgress(ToolInstallProgress progress)
    {
        if (_closed || !_installing) return;
        _lastProgress = progress;
        if (progress.Stage == ToolInstallStage.Completed) _completedInRun++;
        if (_state == UiState.Progress) UpdateProgressContent();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_installing) return;
        e.Cancel = true;
        RequestCancel();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        switch (_state)
        {
            case UiState.Confirm:
                Close();
                break;
            case UiState.Progress:
                RequestCancel();
                break;
            case UiState.Success:
                DialogResult = true;
                break;
            case UiState.Error:
            case UiState.Cancelled:
                Close();
                break;
        }
    }
}

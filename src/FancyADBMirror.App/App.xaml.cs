using System.IO;
using System.Windows;
using System.Windows.Threading;
using FancyADBMirror.Core;

namespace FancyADBMirror.App;

public partial class App : Application
{
    private SingleInstanceGuard? _guard;
    private MainWindow? _main;

    public SettingsStore Store { get; private set; } = null!;
    public AppSettings Settings { get; private set; } = null!;
    public AutostartService Autostart { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var autostartRequest = AutostartService.IsAutostartRequest(e.Args);
        _guard = new SingleInstanceGuard();
        if (!_guard.IsFirstInstance)
        {
            // Автозапуск при уже работающем экземпляре не должен показывать окно; обычный повторный запуск показывает его.
            if (!autostartRequest) SingleInstanceGuard.SignalExisting();
            Shutdown(0);
            return;
        }
        _guard.Activated += () => Dispatcher.BeginInvoke(ActivateFirstWindow, DispatcherPriority.Send);
        // Завершение Windows не блокируем: только помечаем и сразу убираем значок трея.
        SessionEnding += (_, _) => _main?.PrepareForWindowsShutdown();

        Store = SettingsStore.ForApp(AppContext.BaseDirectory);
        Settings = Store.Load();
        ThemeManager.Init(ThemeManager.ParsePreference(Settings.Theme));
        Loc.SetLanguage(Settings.Language ?? Loc.DetectSystemLanguage(), notify: false);

        var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "FancyADBMirror.exe");
        Autostart = new AutostartService(new WindowsRunStore(), exePath);
        try { Autostart.ApplyOnStartup(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or ObjectDisposedException) { }

        _main = new MainWindow();
        MainWindow = _main;
        if (autostartRequest) _main.StartHiddenAtSignIn();
        else _main.Show();
    }

    public void SaveSettings()
    {
        try { Store.Save(Settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Тема применяется и сохраняется сразу, не затрагивая несохранённые поля диалогов и трансляцию.</summary>
    public void ChangeThemePreference(string preference)
    {
        var pref = ThemeManager.ParsePreference(preference);
        var name = ThemeManager.PreferenceName(pref);
        if (Settings.Theme != name)
        {
            Settings.Theme = name;
            SaveSettings();
        }
        ThemeManager.SetPreference(pref);
    }

    /// <summary>Немедленная смена языка во всех окнах с сохранением выбора.</summary>
    public void ChangeLanguage(string language)
    {
        var normalized = language == Loc.En ? Loc.En : Loc.Ru;
        if (Settings.Language != normalized)
        {
            Settings.Language = normalized;
            SaveSettings();
        }
        Loc.SetLanguage(normalized);
    }

    private void ActivateFirstWindow()
    {
        if (_main is null) return;
        // Повторный запуск возвращает окно из трея/свёрнутого состояния и активирует его.
        _main.ShowAndActivate();
        var dialog = _main.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.IsActive)
                     ?? _main.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible);
        if (dialog is not null)
        {
            if (dialog.WindowState == WindowState.Minimized) dialog.WindowState = WindowState.Normal;
            dialog.Activate();
            WindowHelper.ForceForeground(dialog);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _main?.DisposeTraySafe();
        ThemeManager.Shutdown();
        _guard?.Dispose();
        base.OnExit(e);
    }
}

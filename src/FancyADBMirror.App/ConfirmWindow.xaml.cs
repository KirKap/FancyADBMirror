using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;
using FancyADBMirror.Core;

namespace FancyADBMirror.App;

/// <summary>Подтверждение действия: фокус на «Отмена», Esc отменяет, вкладки языка доступны через Ctrl+Shift+L и системное меню.</summary>
public partial class ConfirmWindow : Window
{
    private readonly string _messageKey;
    private readonly string _okKey;
    private LanguageMenu? _menu;
    private bool _closed;

    public ConfirmWindow(string messageKey, string okKey)
    {
        _messageKey = messageKey;
        _okKey = okKey;
        InitializeComponent();
        WindowHelper.PrepareWindow(this);
        WindowHelper.AttachLanguageSystemMenu(this, () => OpenMenu());
        Loaded += (_, _) =>
        {
            Motion.WireTree(this);
            ApplyLanguage();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (!_closed) CancelButton.Focus(); }));
        };
        Closed += (_, _) =>
        {
            _closed = true;
            Loc.LanguageChanged -= OnLanguageChanged;
            _menu?.Dispose();
            _menu = null;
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
        Title = Loc.T("app.title");
        MessageText.Text = Loc.T(_messageKey);
        OkButton.Content = Loc.T(_okKey);
        CancelButton.Content = Loc.T("common.cancel");
        AutomationProperties.SetName(OkButton, Loc.T(_okKey));
        AutomationProperties.SetName(CancelButton, Loc.T("common.cancel"));
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Cancel();
        }
        else if (ctrl && shift && e.Key == Key.L)
        {
            e.Handled = true;
            if (_menu is not null) _menu.Close(); else OpenMenu();
        }
    }

    private void OpenMenu()
    {
        if (_closed || _menu is not null) return;
        var returnTarget = Keyboard.FocusedElement as UIElement ?? CancelButton;
        var menu = new LanguageMenu(Root, dialogCorner: true, code =>
        {
            ((App)Application.Current).ChangeLanguage(code);
        }, () =>
        {
            _menu?.Dispose();
            _menu = null;
            if (_closed) return;
            if (!TryFocus(returnTarget)) CancelButton.Focus();
        });
        _menu = menu;
        menu.Open();
    }

    private static bool TryFocus(UIElement? element)
    {
        if (element is FrameworkElement fe && fe.IsVisible && fe.IsEnabled && fe.Focusable) return fe.Focus();
        return false;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Cancel();

    private void Cancel()
    {
        DialogResult = false;
    }
}

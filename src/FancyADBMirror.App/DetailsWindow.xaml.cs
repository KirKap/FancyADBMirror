using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;
using FancyADBMirror.Core;

namespace FancyADBMirror.App;

/// <summary>Копируемый диалог технических подробностей (сырой вывод инструментов не переводится).</summary>
public partial class DetailsWindow : Window
{
    private readonly string _title;
    private readonly string _detail;
    private LanguageMenu? _menu;
    private bool _closed;
    private bool _copied;

    public DetailsWindow(string title, string detail)
    {
        _title = title;
        _detail = detail;
        InitializeComponent();
        WindowHelper.PrepareWindow(this);
        DetailBox.Text = detail;
        WindowHelper.AttachLanguageSystemMenu(this, OpenMenu);
        SourceInitialized += (_, _) => WindowHelper.SetClientSize(this, 560, 380);
        Loaded += (_, _) =>
        {
            Motion.WireTree(this);
            ApplyLanguage();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (_closed) return;
                DetailBox.Focus();
                DetailBox.CaretIndex = 0;
            }));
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
        Title = Loc.T("details.title");
        HeadingText.Text = string.IsNullOrWhiteSpace(_title) || _title == Loc.T("state.adbListError") ? Loc.T("details.heading") : Loc.T("details.heading") + " — " + _title;
        CopyButton.Content = Loc.T(_copied ? "common.copied" : "common.copy");
        CloseButton.Content = Loc.T("common.close");
        AutomationProperties.SetName(CopyButton, Loc.T("common.copy"));
        AutomationProperties.SetName(CloseButton, Loc.T("common.close"));
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && Keyboard.FocusedElement is not System.Windows.Controls.Button)
        {
            e.Handled = true;
            Close();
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
        var returnTarget = Keyboard.FocusedElement as UIElement ?? DetailBox;
        var menu = new LanguageMenu(Root, dialogCorner: true, code => ((App)Application.Current).ChangeLanguage(code), () =>
        {
            _menu?.Dispose();
            _menu = null;
            if (_closed) return;
            if (returnTarget is FrameworkElement fe && fe.IsVisible && fe.IsEnabled && fe.Focusable) fe.Focus();
            else DetailBox.Focus();
        });
        _menu = menu;
        menu.Open();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(_detail); } catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException or InvalidOperationException) { }
        _copied = true;
        ApplyLanguage();
        CopyButton.Focus();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

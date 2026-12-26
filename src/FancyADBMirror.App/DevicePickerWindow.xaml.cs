using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FancyADBMirror.App.Controls;
using FancyADBMirror.Core;

namespace FancyADBMirror.App;

/// <summary>
/// Компактный модальный выбор телефона из нескольких устройств ADB.
/// Готовые (Online) строки доступны для выбора, неготовые видны с причиной и недоступны.
/// </summary>
public partial class DevicePickerWindow : Window
{
    private sealed class RowRefs
    {
        public required AdbDevice Device { get; init; }
        public required RadioButton Radio { get; init; }
        public required TextBlock Model { get; init; }
        public required TextBlock State { get; init; }
        public required Path TransportIcon { get; init; }
        public required TextBlock Transport { get; init; }
        public required ElidedTextBlock Identifier { get; init; }
    }

    private readonly List<AdbDevice> _devices;
    private readonly List<RowRefs> _rows = new();
    private AdbDevice? _selected;
    private bool _closed;

    public string? SelectedSerial { get; private set; }

    public DevicePickerWindow(IReadOnlyList<AdbDevice> devices)
    {
        _devices = devices.ToList();
        InitializeComponent();
        WindowHelper.PrepareWindow(this);
        MaxHeight = Math.Max(260, SystemParameters.WorkArea.Height * 0.8);
        ListScroll.MaxHeight = Math.Max(64, Math.Min(320, MaxHeight - 160));
        BuildRows();
        ApplyLanguage();
        Loaded += (_, _) =>
        {
            Motion.WireTree(this);
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (_closed) return;
                var firstReady = _rows.FirstOrDefault(r => r.Device.IsReady);
                if (firstReady is not null) firstReady.Radio.Focus();
                else DevicePickerCancel.Focus();
            }));
        };
        Closed += (_, _) =>
        {
            _closed = true;
            Loc.LanguageChanged -= OnLanguageChanged;
        };
        Loc.LanguageChanged += OnLanguageChanged;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void BuildRows()
    {
        for (var i = 0; i < _devices.Count; i++)
        {
            var device = _devices[i];
            var model = new TextBlock
            {
                Text = device.DisplayName,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var state = new TextBlock
            {
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(12, 0, 0, 0),
            };
            var transportIcon = new Path
            {
                Data = (Geometry)FindResource(device.IsNetwork ? "IconWifi" : "IconUsb"),
                Width = 20,
                Height = 20,
                Stretch = Stretch.Uniform,
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                IsHitTestVisible = false,
            };
            transportIcon.SetResourceReference(Shape.StrokeProperty, "TextSecondary");
            var transport = new TextBlock
            {
                FontSize = 13,
                LineHeight = 18,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                IsHitTestVisible = false,
            };
            transport.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            var identifier = new ElidedTextBlock
            {
                FullText = device.Serial,
                FontFamily = (FontFamily)FindResource("MonoFont"),
                FontSize = 13,
                LineHeight = 18,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(10, 0, 0, 0),
                ToolTip = device.Serial,
            };
            identifier.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

            var secondLine = new Grid
            {
                Margin = new Thickness(0, 3, 0, 0),
            };
            secondLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            secondLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            secondLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            secondLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            secondLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(transportIcon, 0);
            Grid.SetColumn(transport, 2);
            Grid.SetColumn(identifier, 4);
            secondLine.Children.Add(transportIcon);
            secondLine.Children.Add(transport);
            secondLine.Children.Add(identifier);

            var content = new Grid();
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetRow(model, 0);
            Grid.SetColumn(model, 0);
            Grid.SetRow(state, 0);
            Grid.SetColumn(state, 1);
            Grid.SetRow(secondLine, 1);
            Grid.SetColumnSpan(secondLine, 2);
            content.Children.Add(model);
            content.Children.Add(state);
            content.Children.Add(secondLine);

            var radio = new RadioButton
            {
                Style = (Style)FindResource("DevicePickRadioStyle"),
                GroupName = "devicePicker",
                Content = content,
                Tag = device,
                IsEnabled = PhonePolicy.IsSelectable(device),
                IsHitTestVisible = true,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            radio.SetResourceReference(Control.ForegroundProperty, device.IsReady ? "TextPrimary" : "TextSecondary");
            radio.SetResourceReference(ToolTipProperty, device.Serial);
            AutomationProperties.SetAutomationId(radio, "DevicePickerItem");
            radio.Checked += (_, _) =>
            {
                if (!device.IsReady) return;
                _selected = device;
                UpdateChooseButton();
            };
            radio.MouseDoubleClick += (_, e) =>
            {
                if (!device.IsReady) return;
                e.Handled = true;
                radio.IsChecked = true;
                _selected = device;
                Accept();
            };

            var row = new RowRefs
            {
                Device = device,
                Radio = radio,
                Model = model,
                State = state,
                TransportIcon = transportIcon,
                Transport = transport,
                Identifier = identifier,
            };
            _rows.Add(row);
            DevicePickerList.Children.Add(radio);
        }
    }

    private void OnLanguageChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnLanguageChanged)); return; }
        if (!_closed) ApplyLanguage();
    }

    private static string StateKey(DeviceState state) => state switch
    {
        DeviceState.Online => "picker.ready",
        DeviceState.Unauthorized => "panel.stateUnauthorized",
        DeviceState.Offline => "panel.stateOffline",
        DeviceState.Authorizing or DeviceState.Connecting => "panel.stateConnecting",
        DeviceState.NoPermissions => "panel.stateNoAccess",
        DeviceState.Recovery => "panel.stateRecovery",
        DeviceState.Sideload => "panel.stateSideload",
        DeviceState.Bootloader => "panel.stateBootloader",
        _ => "panel.stateUnavailable",
    };

    private void ApplyLanguage()
    {
        var title = Loc.T("picker.title");
        Title = title;
        HeadingText.Text = title;
        SelectButton.Content = Loc.T("picker.choose");
        DevicePickerCancel.Content = Loc.T("common.cancel");
        AutomationProperties.SetName(SelectButton, Loc.T("picker.choose"));
        AutomationProperties.SetName(DevicePickerCancel, Loc.T("common.cancel"));
        foreach (var row in _rows)
        {
            var d = row.Device;
            var stateText = Loc.T(StateKey(d.State));
            var transportText = Loc.T(d.IsNetwork ? "picker.wifi" : "picker.usb");
            row.State.Text = stateText;
            row.State.SetResourceReference(TextBlock.ForegroundProperty, d.IsReady ? "Success" : "Warning");
            row.Transport.Text = transportText;
            row.Model.SetResourceReference(TextBlock.ForegroundProperty, d.IsReady ? "TextPrimary" : "TextSecondary");
            AutomationProperties.SetName(row.Radio, $"{d.DisplayName}, {transportText}, {d.Serial}, {stateText}");
            AutomationProperties.SetHelpText(row.Radio, $"{d.DisplayName}, {transportText}, {d.Serial}, {stateText}");
            row.Radio.ToolTip = $"{d.DisplayName}\n{transportText}: {d.Serial}\n{stateText}";
            row.Identifier.ToolTip = d.Serial;
        }
        UpdateChooseButton();
    }

    private void UpdateChooseButton()
    {
        SelectButton.IsEnabled = _selected is { IsReady: true };
        AutomationProperties.SetHelpText(SelectButton, _selected is null ? string.Empty : _selected.Serial);
    }

    private void Choose_Click(object sender, RoutedEventArgs e) => Accept();

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void Accept()
    {
        if (_selected is not { IsReady: true } device) return;
        SelectedSerial = device.Serial;
        DialogResult = true;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (e.Key != Key.Enter) return;
        if (Keyboard.FocusedElement is RadioButton rb && rb.Tag is AdbDevice d && d.IsReady && rb.IsEnabled)
        {
            e.Handled = true;
            rb.IsChecked = true;
            _selected = d;
            Accept();
        }
        else if (ReferenceEquals(Keyboard.FocusedElement, SelectButton) && SelectButton.IsEnabled)
        {
            e.Handled = true;
            Accept();
        }
        else if (ReferenceEquals(Keyboard.FocusedElement, DevicePickerCancel))
        {
            e.Handled = true;
            Close();
        }
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FancyADBMirror.Core;

namespace FancyADBMirror.App.Controls;

/// <summary>
/// Выбор темы 172×36: выпадающее меню вверх 172×142 (Системная/Светлая/Тёмная).
/// Выбор применяется сразу; Alt+↓/F4 открывают, стрелки двигают фокус, Esc закрывает список.
/// </summary>
public sealed class ThemePicker : Grid
{
    private static readonly string[] Codes = { "system", "light", "dark" };

    private readonly ToggleButton _selector;
    private readonly TextBlock _selectorText;
    private readonly Popup _popup;
    private readonly Border _menu;
    private readonly Button[] _items = new Button[3];
    private readonly Border[] _hovers = new Border[3];
    private readonly Border[] _rings = new Border[3];
    private readonly Path[] _ticks = new Path[3];
    private readonly TextBlock[] _texts = new TextBlock[3];

    private string _selected = "system";
    private int _focusIndex;
    private bool _open;
    private bool _loaded;


    public event Action<string>? ThemePicked;

    public string SelectedTheme => _selected;

    public ThemePicker()
    {
        Width = 172;
        Height = 36;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;

        _selectorText = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        // Явная динамическая кисть: выбранное значение читаемо в обеих темах и при смене темы на лету.
        _selectorText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        _selector = new ToggleButton
        {
            Style = (Style)Application.Current.FindResource("ThemeSelectorButtonStyle"),
            Content = _selectorText,
            Focusable = true,
        };
        AutomationProperties.SetAutomationId(_selector, "ThemePicker");
        _selector.Click += (_, _) => OnSelectorClick();
        _selector.PreviewKeyDown += OnSelectorKeyDown;
        Children.Add(_selector);

        _menu = BuildMenu();
        _popup = new Popup
        {
            PlacementTarget = _selector,
            Placement = PlacementMode.Relative,
            HorizontalOffset = 0,
            VerticalOffset = -149,
            StaysOpen = false,
            AllowsTransparency = true,
            Focusable = false,
            PopupAnimation = PopupAnimation.None,
            Child = _menu,
        };
        _popup.Closed += (_, _) =>
        {
            if (_open)
            {
                _open = false;
                _selector.IsChecked = false;
            }
        };
        _menu.PreviewKeyDown += OnMenuKeyDown;
        _popup.PreviewKeyDown += OnMenuKeyDown;

        Loaded += (_, _) =>
        {
            _loaded = true;
            ThemeManager.ThemeChanged += OnThemeChanged;
            FocusInputMode.Current.PropertyChanged += OnFocusInputModeChanged;
            RefreshLanguage();
        };
        Unloaded += (_, _) =>
        {
            _loaded = false;
            ThemeManager.ThemeChanged -= OnThemeChanged;
            FocusInputMode.Current.PropertyChanged -= OnFocusInputModeChanged;
        };
        RefreshLanguage();
    }

    private Border BuildMenu()
    {
        var menu = new Border
        {
            Width = 172,
            Height = 142,
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
        };
        menu.SetResourceReference(Border.BackgroundProperty, "SurfaceBg");
        menu.SetResourceReference(Border.BorderBrushProperty, "InputBorder");
        var panel = new StackPanel();
        menu.Child = panel;

        for (var i = 0; i < 3; i++)
        {
            var index = i;
            var inner = new Grid();
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var hover = new Border { CornerRadius = new CornerRadius(4), Opacity = 0, IsHitTestVisible = false };
            hover.SetResourceReference(Border.BackgroundProperty, "RowHover");
            Grid.SetColumnSpan(hover, 4);
            inner.Children.Add(hover);
            _hovers[i] = hover;

            var tick = new Path
            {
                Data = (Geometry)Application.Current.FindResource("IconTick"),
                Width = 16,
                Height = 16,
                Stretch = Stretch.None,
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
            };
            tick.SetResourceReference(Shape.StrokeProperty, "Accent");
            Grid.SetColumn(tick, 1);
            inner.Children.Add(tick);
            _ticks[i] = tick;

            var text = new TextBlock
            {
                FontFamily = (FontFamily)Application.Current.FindResource("UiFont"),
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            Grid.SetColumn(text, 3);
            inner.Children.Add(text);
            _texts[i] = text;

            var ring = new Border
            {
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(-2),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
            };
            ring.SetResourceReference(Border.BorderBrushProperty, "FocusBrush");
            Grid.SetColumnSpan(ring, 4);
            inner.Children.Add(ring);
            _rings[i] = ring;

            var item = new Button
            {
                Height = 44,
                Style = (Style)Application.Current.FindResource("MenuItemButtonStyle"),
                Content = inner,
                Focusable = true,
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
            };
            AutomationProperties.SetAutomationId(item, "ThemeItem_" + Codes[i]);
            item.MouseEnter += (_, _) => Motion.Animate(_hovers[index], 1);
            item.MouseLeave += (_, _) => Motion.Animate(_hovers[index], 0);
            item.Click += (_, _) => Pick(index);
            item.GotKeyboardFocus += (_, _) => { _focusIndex = index; ApplyVisualState(); };
            _items[i] = item;
            panel.Children.Add(item);
        }
        return menu;
    }

    public void SetSelected(string? theme, bool raise = false)
    {
        var normalized = Normalize(theme);
        _selected = normalized;
        RefreshLanguage();
        if (raise) ThemePicked?.Invoke(normalized);
    }

    private static string Normalize(string? theme) => theme?.Trim().ToLowerInvariant() switch
    {
        "light" => "light",
        "dark" => "dark",
        _ => "system",
    };

    private static string ThemeLabelKey(string code) => code switch
    {
        "light" => "theme.light",
        "dark" => "theme.dark",
        _ => "theme.system",
    };

    /// <summary>Обновляет подписи и доступные имена на текущем языке, не меняя выбор и фокус.</summary>
    public void RefreshLanguage()
    {
        var label = Loc.T(ThemeLabelKey(_selected));
        _selectorText.Text = label;
        _selectorText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        _selectorText.FontFamily = (FontFamily)FindResource("UiFont");
        _selectorText.FontSize = 14;
        _selectorText.LineHeight = 20;
        _selectorText.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        for (var i = 0; i < 3; i++)
        {
            var text = Loc.T(ThemeLabelKey(Codes[i]));
            _texts[i].Text = text;
            AutomationProperties.SetName(_items[i], text);
        }
        var desc = Loc.T("settings.theme") + ": " + label + ". " + Loc.T("settings.themeHint");
        AutomationProperties.SetName(_selector, desc);
        _selector.ToolTip = null;
        AutomationProperties.SetHelpText(_selector, Loc.T("settings.themeHint"));
        AutomationProperties.SetHelpText(_menu, Loc.T("settings.themeHint"));
        ApplyVisualState();
    }

    private void ApplyVisualState()
    {
        for (var i = 0; i < 3; i++)
        {
            var selected = _selected == Codes[i];
            _items[i].Background = selected ? ThemeManager.GetBrush("SelectionBg") : Brushes.Transparent;
            _texts[i].FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            _ticks[i].Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            _rings[i].Visibility = i == _focusIndex && FocusInputMode.Current.IsKeyboard ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnFocusInputModeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_loaded) ApplyVisualState();
    }

    private void OnThemeChanged()
    {
        if (_menu is null) return;
        _menu.SetResourceReference(Border.BackgroundProperty, "SurfaceBg");
        _menu.SetResourceReference(Border.BorderBrushProperty, "InputBorder");
        foreach (var hover in _hovers) hover.SetResourceReference(Border.BackgroundProperty, "RowHover");
        ApplyVisualState();
    }

    private void OpenMenu()
    {
        if (_open) return;
        _open = true;
        _focusIndex = Array.IndexOf(Codes, _selected);
        if (_focusIndex < 0) _focusIndex = 0;
        _selector.IsChecked = true;
        OnThemeChanged();
        ApplyVisualState();
        _popup.IsOpen = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_popup.IsOpen) Keyboard.Focus(_items[_focusIndex]);
        }));
    }

    private void CloseMenu(bool restoreFocus)
    {
        if (!_open)
        {
            if (restoreFocus && _loaded) _selector.Focus();
            return;
        }
        _open = false;
        _selector.IsChecked = false;
        _popup.IsOpen = false;
        if (restoreFocus && _loaded)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (!_open && _loaded) _selector.Focus(); }));
    }

    private void OnSelectorClick()
    {
        if (_open) CloseMenu(restoreFocus: true);
        else OpenMenu();
    }

    private void OnSelectorKeyDown(object sender, KeyEventArgs e)
    {
        var alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        var open = (e.Key == Key.F4)
                   || (e.Key == Key.Down && alt)
                   || (e.Key == Key.System && e.SystemKey == Key.Down && alt);
        if (open)
        {
            e.Handled = true;
            if (!_open) OpenMenu();
        }
    }

    private void OnMenuKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseMenu(restoreFocus: true);
            return;
        }
        if (e.Key == Key.Tab)
        {
            e.Handled = true;
            CloseMenu(restoreFocus: true);
            return;
        }
        if ((e.Key == Key.System && e.SystemKey == Key.Up) || e.Key == Key.Up) { MoveFocus(-1); e.Handled = true; return; }
        if ((e.Key == Key.System && e.SystemKey == Key.Down) || e.Key == Key.Down) { MoveFocus(1); e.Handled = true; return; }
        switch (e.Key)
        {
            case Key.Home: SetFocus(0); e.Handled = true; break;
            case Key.End: SetFocus(2); e.Handled = true; break;
            case Key.Enter:
            case Key.Space:
                e.Handled = true;
                Pick(_focusIndex);
                break;
        }
    }

    private void MoveFocus(int delta) => SetFocus((_focusIndex + delta + 3) % 3);

    private void SetFocus(int index)
    {
        _focusIndex = index;
        ApplyVisualState();
        Keyboard.Focus(_items[index]);
    }

    private void Pick(int index)
    {
        var code = Codes[index];
        _open = false;
        _selector.IsChecked = false;
        _popup.IsOpen = false;
        _selected = code;
        RefreshLanguage();
        // Сообщаем до возврата фокуса: окно применит и сохранит тему, фокус останется на селекторе.
        ThemePicked?.Invoke(code);
        if (_loaded)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (_loaded) _selector.Focus(); }));
    }

}

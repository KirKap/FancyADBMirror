using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using FancyADBMirror.Core;

namespace FancyADBMirror.App;

/// <summary>Меню языка 182×104: Русский / English, отметка текущего, стрелки/Enter/Esc, клик вне меню отменяет.</summary>
public sealed class LanguageMenu : IDisposable
{
    private readonly Popup _popup = new();
    private readonly Border _menu;
    private readonly Button[] _items = new Button[2];
    private readonly Border[] _hovers = new Border[2];
    private readonly Border[] _rings = new Border[2];
    private readonly TextBlock[] _texts = new TextBlock[2];
    private readonly Path[] _ticks = new Path[2];
    private readonly string[] _codes = { Loc.Ru, Loc.En };
    private readonly Action<string> _onPick;
    private readonly Action _onClosed;
    private readonly bool _dialogCorner;
    private int _focusIndex;
    private bool _closedNotified;
    private bool _disposed;

    public LanguageMenu(UIElement anchor, bool dialogCorner, Action<string> onPick, Action onClosed)
    {
        _dialogCorner = dialogCorner;
        _onPick = onPick;
        _onClosed = onClosed;
        _menu = BuildMenu();
        var host = new Grid { Margin = new Thickness(10), Width = 202, Height = 124 };
        host.Children.Add(_menu);
        _popup.Child = host;
        _popup.PlacementTarget = anchor;
        _popup.Placement = dialogCorner ? PlacementMode.Relative : PlacementMode.Bottom;
        _popup.AllowsTransparency = true;
        _popup.StaysOpen = false;
        _popup.PopupAnimation = PopupAnimation.None;
        _popup.Closed += (_, _) => NotifyClosed();
        _menu.PreviewKeyDown += OnMenuKeyDown;
        _popup.PreviewKeyDown += OnMenuKeyDown;
        ThemeManager.ThemeChanged += OnThemeChanged;
        Controls.FocusInputMode.Current.PropertyChanged += OnInputModeChanged;
    }

    private void OnInputModeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_disposed) ApplyVisualState();
    }

    private Border BuildMenu()
    {
        var menu = new Border
        {
            Width = 182,
            Height = 104,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 6, 6, 10),
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Direction = 270, Opacity = 0.22, Color = Colors.Black },
        };
        menu.SetResourceReference(Border.BackgroundProperty, "SurfaceBg");
        menu.SetResourceReference(Border.BorderBrushProperty, "InputBorder");
        AutomationProperties.SetName(menu, Loc.T("language.tooltip"));
        var panel = new StackPanel();
        menu.Child = panel;

        for (var i = 0; i < 2; i++)
        {
            var index = i;
            var inner = new Grid();
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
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
                Text = Loc.T(index == 0 ? "lang.ru" : "lang.en"),
                FontSize = 14,
                FontFamily = (FontFamily)Application.Current.FindResource("UiFont"),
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
            AutomationProperties.SetName(item, Loc.T(index == 0 ? "lang.ru" : "lang.en"));
            AutomationProperties.SetAutomationId(item, index == 0 ? "LangItem_ru" : "LangItem_en");
            item.MouseEnter += (_, _) => Motion.Animate(_hovers[index], 1);
            item.MouseLeave += (_, _) => Motion.Animate(_hovers[index], 0);
            item.Click += (_, _) => Pick(index);
            item.GotKeyboardFocus += (_, _) => { _focusIndex = index; UpdateVisuals(); };
            _items[i] = item;
            panel.Children.Add(item);
        }
        return menu;
    }

    private void OnThemeChanged()
    {
        if (_disposed) return;
        _menu.SetResourceReference(Border.BackgroundProperty, "SurfaceBg");
        _menu.SetResourceReference(Border.BorderBrushProperty, "InputBorder");
        foreach (var hover in _hovers) hover.SetResourceReference(Border.BackgroundProperty, "RowHover");
        ApplyVisualState();
    }

    private void ApplyVisualState()
    {
        for (var i = 0; i < 2; i++)
        {
            var selected = Loc.Language == _codes[i];
            _items[i].Background = selected ? ThemeManager.GetBrush("SelectionBg") : Brushes.Transparent;
            _texts[i].FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            _ticks[i].Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            _rings[i].Visibility = i == _focusIndex && Controls.FocusInputMode.Current.IsKeyboard ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void UpdateVisuals() => ApplyVisualState();

    public void Open()
    {
        if (_disposed) return;
        _closedNotified = false;
        _focusIndex = Loc.Language == Loc.En ? 1 : 0;
        OnThemeChanged();

        if (_dialogCorner)
        {
            var anchorWidth = _popup.PlacementTarget is FrameworkElement fe && fe.ActualWidth > 0 ? fe.ActualWidth : 504;
            _popup.HorizontalOffset = anchorWidth - 24 - 182 - 10;
            _popup.VerticalOffset = 12 - 10;
        }
        else
        {
            var anchorWidth = _popup.PlacementTarget is FrameworkElement fe && fe.ActualWidth > 0 ? fe.ActualWidth : 88;
            _popup.HorizontalOffset = anchorWidth - 4 - 182 - 10;
            _popup.VerticalOffset = -10;
        }

        _popup.IsOpen = true;
        _menu.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_popup.IsOpen) Keyboard.Focus(_items[_focusIndex]);
        }));
    }

    public void Close()
    {
        if (_popup.IsOpen) _popup.IsOpen = false;
    }

    private void OnMenuKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (e.Key == Key.Tab)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (e.Key == Key.System && e.SystemKey == Key.Up) { MoveFocus(-1); e.Handled = true; return; }
        if (e.Key == Key.System && e.SystemKey == Key.Down) { MoveFocus(1); e.Handled = true; return; }
        switch (e.Key)
        {
            case Key.Up: MoveFocus(-1); e.Handled = true; break;
            case Key.Down: MoveFocus(1); e.Handled = true; break;
            case Key.Home: SetFocus(0); e.Handled = true; break;
            case Key.End: SetFocus(1); e.Handled = true; break;
            case Key.Enter:
            case Key.Space:
                e.Handled = true;
                Pick(_focusIndex);
                break;
        }
    }

    private void MoveFocus(int delta) => SetFocus((_focusIndex + delta + 2) % 2);

    private void SetFocus(int index)
    {
        _focusIndex = index;
        ApplyVisualState();
        Keyboard.Focus(_items[index]);
    }

    private void Pick(int index)
    {
        if (_closedNotified) return;
        var code = _codes[index];
        _popup.IsOpen = false;
        _onPick(code);
        NotifyClosed();
    }

    private void NotifyClosed()
    {
        if (_closedNotified) return;
        _closedNotified = true;
        _onClosed();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ThemeManager.ThemeChanged -= OnThemeChanged;
        Controls.FocusInputMode.Current.PropertyChanged -= OnInputModeChanged;
        _popup.IsOpen = false;
    }
}

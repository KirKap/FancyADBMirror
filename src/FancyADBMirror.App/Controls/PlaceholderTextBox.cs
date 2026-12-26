using System.Windows;
using System.Windows.Controls;

namespace FancyADBMirror.App.Controls;

/// <summary>Поле ввода с подсказкой-заполнителем и признаком ошибки у поля.</summary>
public class PlaceholderTextBox : TextBox
{
    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
        nameof(Placeholder), typeof(string), typeof(PlaceholderTextBox),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsInvalidProperty = DependencyProperty.Register(
        nameof(IsInvalid), typeof(bool), typeof(PlaceholderTextBox),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    public bool IsInvalid
    {
        get => (bool)GetValue(IsInvalidProperty);
        set => SetValue(IsInvalidProperty, value);
    }

    private TextBlock? _placeholder;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _placeholder = GetTemplateChild("Placeholder") as TextBlock;
        UpdatePlaceholder();
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);
        UpdatePlaceholder();
    }

    protected override void OnGotKeyboardFocus(System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        UpdatePlaceholder();
    }

    protected override void OnLostKeyboardFocus(System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        UpdatePlaceholder();
    }

    private void UpdatePlaceholder()
    {
        if (_placeholder is null) return;
        _placeholder.Visibility = string.IsNullOrEmpty(Text) && !IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
    }
}

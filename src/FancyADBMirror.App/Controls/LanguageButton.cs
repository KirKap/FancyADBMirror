using System.Windows;
using System.Windows.Controls;

namespace FancyADBMirror.App.Controls;

/// <summary>Кнопка языка 88×44: глобус, код RU/EN и шеврон. IsOpen показывает рамку открытого меню.</summary>
public sealed class LanguageButton : Button
{
    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen), typeof(bool), typeof(LanguageButton), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty CodeProperty = DependencyProperty.Register(
        nameof(Code), typeof(string), typeof(LanguageButton), new FrameworkPropertyMetadata("RU"));

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public string Code
    {
        get => (string)GetValue(CodeProperty);
        set => SetValue(CodeProperty, value);
    }
}

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FancyADBMirror.App.Controls;

/// <summary>Текст с сокращением середины: начало и конец идентификатора остаются видимыми.</summary>
public sealed class ElidedTextBlock : TextBlock
{
    public static readonly DependencyProperty FullTextProperty = DependencyProperty.Register(
        nameof(FullText), typeof(string), typeof(ElidedTextBlock),
        new FrameworkPropertyMetadata(string.Empty, OnFullTextChanged));

    public string FullText
    {
        get => (string)GetValue(FullTextProperty);
        set => SetValue(FullTextProperty, value);
    }

    private bool _updating;

    private static void OnFullTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((ElidedTextBlock)d).UpdateElision();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateElision();
    }

    private void UpdateElision()
    {
        if (_updating) return;
        var full = FullText ?? string.Empty;
        var available = ActualWidth;
        if (available <= 0 || string.IsNullOrEmpty(full))
        {
            SetText(full);
            return;
        }

        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double Measure(string s) => new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, FontSize, Brushes.Black, dpi).WidthIncludingTrailingWhitespace;

        if (Measure(full) <= available + 0.5)
        {
            SetText(full);
            return;
        }

        for (var total = full.Length - 1; total >= 2; total--)
        {
            var prefix = (int)Math.Ceiling(total * 0.55);
            var suffix = total - prefix;
            if (suffix <= 0) suffix = 1;
            if (prefix + suffix > full.Length) continue;
            var candidate = full[..prefix] + "…" + full[^suffix..];
            if (Measure(candidate) <= available + 0.5)
            {
                SetText(candidate);
                return;
            }
        }
        SetText("…");
    }

    private void SetText(string value)
    {
        _updating = true;
        if (Text != value) Text = value;
        _updating = false;
    }
}

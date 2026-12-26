using System.Windows;
using System.Windows.Media;

namespace FancyADBMirror.App.Controls;

/// <summary>Фирменный знак «отражение»: два контура телефона 12×22 на сетке 32×32. У значка 16×16 штрихи убираются.</summary>
public sealed class BrandMark : FrameworkElement
{
    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(BrandMark),
        new FrameworkPropertyMetadata(Brushes.Teal, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryBrushProperty = DependencyProperty.Register(
        nameof(SecondaryBrush), typeof(Brush), typeof(BrandMark),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush AccentBrush
    {
        get => (Brush)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public Brush SecondaryBrush
    {
        get => (Brush)GetValue(SecondaryBrushProperty);
        set => SetValue(SecondaryBrushProperty, value);
    }

    public BrandMark()
    {
        SetResourceReference(AccentBrushProperty, "Accent");
        SetResourceReference(SecondaryBrushProperty, "TextSecondary");
        IsHitTestVisible = false;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = double.IsNaN(Width) ? (double.IsInfinity(availableSize.Width) ? 32 : availableSize.Width) : Width;
        var h = double.IsNaN(Height) ? (double.IsInfinity(availableSize.Height) ? 32 : availableSize.Height) : Height;
        return new Size(w, h);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var s = size / 32.0;
        // Выравниваем по центру доступной области
        var offsetX = (ActualWidth - size) / 2;
        var offsetY = (ActualHeight - size) / 2;
        dc.PushTransform(new TranslateTransform(offsetX, offsetY));
        dc.PushTransform(new ScaleTransform(s, s));

        var thickness = 2.0;
        var accentPen = new Pen(AccentBrush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var secondaryPen = new Pen(SecondaryBrush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

        // Геометрия совпадает с макетом: контуры 12×22 с радиусом 3 в точках (3, 3) и (17, 7).
        dc.DrawRoundedRectangle(null, accentPen, new Rect(3, 3, 12, 22), 3, 3);
        dc.DrawRoundedRectangle(null, secondaryPen, new Rect(17, 7, 12, 22), 3, 3);

        if (size > 20)
        {
            dc.DrawLine(accentPen, new Point(7.6, 6.8), new Point(10.4, 6.8));
            dc.DrawLine(secondaryPen, new Point(21.6, 25.2), new Point(24.4, 25.2));
        }
        dc.Pop();
        dc.Pop();
    }
}

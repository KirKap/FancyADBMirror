using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace FancyADBMirror.App.Controls;

/// <summary>Значок батареи 27×14: контур, заполнение по достоверному уровню и вопросительный знак без данных.</summary>
public sealed class BatteryGlyph : FrameworkElement
{
    public static readonly DependencyProperty ToneBrushProperty = DependencyProperty.Register(
        nameof(ToneBrush), typeof(Brush), typeof(BatteryGlyph),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LevelPercentProperty = DependencyProperty.Register(
        nameof(LevelPercent), typeof(int), typeof(BatteryGlyph),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowQuestionProperty = DependencyProperty.Register(
        nameof(ShowQuestion), typeof(bool), typeof(BatteryGlyph),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush ToneBrush
    {
        get => (Brush)GetValue(ToneBrushProperty);
        set => SetValue(ToneBrushProperty, value);
    }

    /// <summary>0–100 или -1, если уровень неизвестен.</summary>
    public int LevelPercent
    {
        get => (int)GetValue(LevelPercentProperty);
        set => SetValue(LevelPercentProperty, value);
    }

    public bool ShowQuestion
    {
        get => (bool)GetValue(ShowQuestionProperty);
        set => SetValue(ShowQuestionProperty, value);
    }

    public BatteryGlyph()
    {
        Width = 27;
        Height = 14;
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var tone = ToneBrush;
        var outline = new Pen(tone, 1.5) { LineJoin = PenLineJoin.Round };
        // Контур 22.5×12.5 (x=0.75..23.25, y=0.75..13.25), скругление 2.5, и выступ справа 2×6.
        dc.DrawRoundedRectangle(null, outline, new Rect(0.75, 0.75, 23.4, 12.5), 2.5, 2.5);
        dc.DrawRoundedRectangle(tone, null, new Rect(25.5, 4, 1.9, 6), 0.95, 0.95);

        if (LevelPercent is >= 0 and <= 100)
        {
            var width = 18.0 * LevelPercent / 100.0;
            if (width > 0)
            {
                var radius = Math.Min(1.0, width / 2.0);
                dc.DrawRoundedRectangle(tone, null, new Rect(3, 3, width, 8), radius, radius);
            }
        }

        if (ShowQuestion)
        {
            var typeface = new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var text = new FormattedText("?", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 11.5, tone, dpi);
            // Базовая линия y=10.8, центр по x=12 — как в макете (text x=12 anchor middle y=11).
            dc.DrawText(text, new Point(12 - text.WidthIncludingTrailingWhitespace / 2, 10.8 - text.Baseline));
        }
    }
}

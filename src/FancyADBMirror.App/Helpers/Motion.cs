using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FancyADBMirror.App;

/// <summary>Плавное проявление слоя наведения за 90 мс с замедлением к концу; при отключённых анимациях Windows — мгновенно.</summary>
public static class Motion
{
    private static readonly HashSet<FrameworkElement> Wired = new();

    public static void WireTree(DependencyObject root)
    {
        if (root is ButtonBase button) WireButton(button);
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++) WireTree(VisualTreeHelper.GetChild(root, i));
    }

    public static void WireButton(ButtonBase button)
    {
        if (!Wired.Add(button)) return;
        if (button.Template?.FindName("HoverLayer", button) is not UIElement layer) return;
        button.MouseEnter += (_, _) => Animate(layer, button.IsEnabled ? 1 : 0);
        button.MouseLeave += (_, _) => Animate(layer, 0);
        button.IsEnabledChanged += (_, _) => { if (!button.IsEnabled) Animate(layer, 0); };
    }

    public static void Animate(UIElement layer, double to, int milliseconds = 90)
    {
        if (!ThemeManager.AnimationsEnabled || milliseconds <= 0)
        {
            layer.BeginAnimation(UIElement.OpacityProperty, null);
            layer.Opacity = to;
            return;
        }
        var animation = new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(milliseconds)))
        {
            DecelerationRatio = 1.0,
            FillBehavior = FillBehavior.HoldEnd,
        };
        layer.BeginAnimation(UIElement.OpacityProperty, animation);
    }
}

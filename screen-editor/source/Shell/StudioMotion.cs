using System.Windows;
using System.Windows.Media.Animation;

namespace JungleScreen;

// Only opacity changes. Text, controls and hit targets keep their size and position.
public static class StudioMotion
{
    public static readonly DependencyProperty LitProperty = DependencyProperty.RegisterAttached(
        "Lit", typeof(bool), typeof(StudioMotion), new PropertyMetadata(false, OnLitChanged));

    public static bool GetLit(DependencyObject target) => (bool)target.GetValue(LitProperty);
    public static void SetLit(DependencyObject target, bool value) => target.SetValue(LitProperty, value);

    private static void OnLitChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        var layer = (FrameworkElement)target;
        double from = layer.Opacity;
        bool on = (bool)args.NewValue;
        layer.Opacity = on ? 1 : 0;
        Fade(layer, from, on ? 95 : 135);
    }

    internal static void Fade(FrameworkElement element, double from, int milliseconds)
    {
        double to = (double)element.GetAnimationBaseValue(UIElement.OpacityProperty);
        DoubleAnimation? animation = null;
        if (element.IsVisible && SystemParameters.ClientAreaAnimation && from != to)
        {
            animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
            {
                DecelerationRatio = .8, FillBehavior = FillBehavior.Stop
            };
        }
        // Keep at most one clock per element as the pointer crosses the gallery.
        element.BeginAnimation(UIElement.OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }
}

internal partial class AtlasWindow
{
    private static void Reveal(FrameworkElement element) =>
        StudioMotion.Fade(element, .68 * (double)element.GetAnimationBaseValue(UIElement.OpacityProperty), 145);
}

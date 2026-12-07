using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WherePath;

public sealed class FolderDisclosure : ToggleButton
{
    private RotateTransform? rotation;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        rotation = null;
        if (GetTemplateChild("Chevron") is UIElement chevron)
            chevron.RenderTransform = rotation = new RotateTransform(IsChecked == true ? 90 : 0);
    }

    protected override void OnChecked(RoutedEventArgs e)
    {
        RotateChevron(90);
        base.OnChecked(e);
    }

    protected override void OnUnchecked(RoutedEventArgs e)
    {
        RotateChevron(0);
        base.OnUnchecked(e);
    }

    private void RotateChevron(double angle)
    {
        if (rotation is null) return;
        double start = rotation.Angle;
        rotation.BeginAnimation(RotateTransform.AngleProperty, null);
        rotation.Angle = angle;
        if (start == angle || !IsVisible || TryFindResource("WpTreeMotion") is not true) return;

        var turn = UiMotion.To(angle, UiMotion.TreeDuration, start);
        turn.FillBehavior = FillBehavior.Stop;
        rotation.BeginAnimation(RotateTransform.AngleProperty, turn);
    }
}

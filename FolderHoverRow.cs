using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WherePath;

public sealed class FolderHoverRow : Grid
{
    private static readonly TimeSpan HoverDuration = TimeSpan.FromMilliseconds(155);

    public static readonly DependencyProperty MotionEnabledProperty =
        DependencyProperty.Register(nameof(MotionEnabled), typeof(bool), typeof(FolderHoverRow));

    public bool MotionEnabled
    {
        get => (bool)GetValue(MotionEnabledProperty);
        set => SetValue(MotionEnabledProperty, value);
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        SetHover(true);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!IsMouseOver) SetHover(false);
    }

    private void SetHover(bool hovered)
    {
        if (TemplatedParent is not TreeViewItem { Tag: not null } item ||
            item.Template.FindName("PART_Header", item) is not ContentPresenter caption) return;

        SetCaptionColor(item, caption, hovered, MotionEnabled);
    }

    private void SetCaptionColor(TreeViewItem item, ContentPresenter caption, bool hovered, bool animate)
    {
        if (item.Foreground is not SolidColorBrush normal ||
            TryFindResource("WpAccent") is not SolidColorBrush accent) return;

        Color start = (TextElement.GetForeground(caption) as SolidColorBrush)?.Color ?? normal.Color;
        Color destination = hovered || item.IsKeyboardFocused ? accent.Color : normal.Color;
        if (!hovered && (!animate || start == destination))
        {
            caption.ClearValue(TextElement.ForegroundProperty);
            return;
        }

        // The base color is already the destination when the transition stops.
        var brush = new SolidColorBrush(destination);
        TextElement.SetForeground(caption, brush);
        if (!animate || start == destination) return;

        var transition = UiMotion.To(destination, HoverDuration, start);
        transition.FillBehavior = FillBehavior.Stop;
        if (!hovered)
        {
            transition.Completed += (_, _) =>
            {
                if (ReferenceEquals(TextElement.GetForeground(caption), brush))
                    caption.ClearValue(TextElement.ForegroundProperty);
            };
        }

        brush.BeginAnimation(SolidColorBrush.ColorProperty, transition);
    }

}

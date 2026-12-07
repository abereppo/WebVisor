using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WherePath;

public sealed partial class Explorer
{
    private sealed class TreeLayoutMotion(TreeView tree)
    {
        private readonly record struct PartPosition(double Top, double Height);

        private Dictionary<FrameworkElement, PartPosition>? before;
        private readonly List<(FrameworkElement Header, double Height)> collapsed = new();

        public void Capture(FolderBranch branch, bool collapsing = false)
        {
            if (!branch.IsVisible || !branch.IsDescendantOf(tree) ||
                tree.TryFindResource("WpTreeMotion") is not true) return;

            if (collapsing && branch.Template?.FindName("Row", branch) is FrameworkElement header &&
                branch.Template.FindName("Subtree", branch) is FrameworkElement { ActualHeight: > 0 } subtree)
                collapsed.Add((header, subtree.ActualHeight));
            if (before is not null) return;

            double scrollOffset = Descendants<ScrollViewer>(tree).FirstOrDefault()?.VerticalOffset ?? 0;
            before = new Dictionary<FrameworkElement, PartPosition>();
            foreach (var part in RealizedParts())
            {
                double top = part.TranslatePoint(new Point(), tree).Y;
                double height = part.ActualHeight * part.RenderTransform.Value.M22;
                before.Add(part, new PartPosition(top + scrollOffset, height));
            }
            tree.LayoutUpdated += Apply;
            tree.Unloaded += Cancel;
        }

        private void Apply(object? sender, EventArgs args)
        {
            if (before is not { } previous) return;
            var entrances = collapsed.Where(branch => branch.Header.IsVisible && branch.Header.IsDescendantOf(tree))
                .Select(branch => new PartPosition(branch.Header.TranslatePoint(new Point(), tree).Y, branch.Height)).ToArray();
            Cancel(sender, args);
            if (!tree.IsVisible || tree.TryFindResource("WpTreeMotion") is not true) return;

            double scrollOffset = Descendants<ScrollViewer>(tree).FirstOrDefault()?.VerticalOffset ?? 0;
            foreach (var part in RealizedParts())
            {
                bool guide = part is Border;
                bool existed = previous.TryGetValue(part, out var old);
                double top = part.TranslatePoint(new Point(), tree).Y;
                double oldOnScreen = old.Top - scrollOffset;
                if ((top >= tree.ActualHeight || top + part.ActualHeight <= 0) &&
                    (!existed || oldOnScreen >= tree.ActualHeight || oldOnScreen + old.Height <= 0)) continue;

                // Compare the old painted location with the new layout position, excluding native scrolling.
                double shift = existed
                    ? old.Top - (top + scrollOffset - part.RenderTransform.Value.OffsetY)
                    : Math.Min(tree.ActualHeight, entrances.Where(branch => branch.Top < top).Sum(branch => branch.Height));
                double stretch = guide && part.ActualHeight > 0 ? old.Height / part.ActualHeight : 1;
                if (Math.Abs(shift) < .5 && Math.Abs(stretch - 1) < .01 && part.RenderTransform.Value.IsIdentity) continue;

                var slide = new TranslateTransform();
                if (guide)
                {
                    var scale = new ScaleTransform();
                    part.RenderTransform = new TransformGroup { Children = { scale, slide } };
                    UiMotion.Animate(scale, ScaleTransform.ScaleYProperty, stretch, 1, UiMotion.TreeDuration);
                }
                else part.RenderTransform = slide;
                UiMotion.Animate(slide, TranslateTransform.YProperty, shift, 0, UiMotion.TreeDuration);
            }
        }

        private IEnumerable<FrameworkElement> RealizedParts() =>
            Descendants<FrameworkElement>(tree).Where(part => part.IsVisible &&
                part is FolderHoverRow or Border { Name: "BranchGuide" });

        private void Cancel(object? sender, EventArgs args)
        {
            tree.LayoutUpdated -= Apply;
            tree.Unloaded -= Cancel;
            before = null;
            collapsed.Clear();
        }

    }
}

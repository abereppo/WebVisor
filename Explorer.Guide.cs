using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WherePath;

public sealed partial class Explorer
{
    private ListBox? folderGuide;
    private IReadOnlyList<Entry>? guideFolders;
    private readonly RenderMotion guideFrames = new();
    private MotionSpring guideScroll;
    private ScrollViewer? guideViewer;

    private ListBox CreateFolderGuide()
    {
        var guide = new ListBox
        {
            Width = 21, MaxHeight = 360, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(6, 5, 0, 9), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Padding = new Thickness(0), ItemContainerStyle = GuideMarkerStyle()
        };
        AutomationProperties.SetName(guide, "Guia de subpastas da Teia");
        ScrollViewer.SetHorizontalScrollBarVisibility(guide, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(guide, ScrollBarVisibility.Hidden);
        ScrollViewer.SetCanContentScroll(guide, true);
        VirtualizingPanel.SetIsVirtualizing(guide, true);
        VirtualizingPanel.SetVirtualizationMode(guide, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(guide, ScrollUnit.Pixel);
        AddGuideHint(guide);
        AddGuideEdgeFade(guide);
        guide.SelectionChanged += (_, _) =>
        {
            if (guide.SelectedItem is Entry entry) RevealGuideFolder(entry);
        };
        guide.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject hit && ItemsControl.ContainerFromElement(guide, hit) is ListBoxItem
                { IsSelected: true, Content: Entry entry }) RevealGuideFolder(entry);
        };
        guide.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || guide.SelectedItem is not Entry entry) return;
            RevealGuideFolder(entry);
            e.Handled = true;
        };
        return guide;
    }

    private Style GuideMarkerStyle()
    {
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding(nameof(Entry.Name))));
        var target = new FrameworkElementFactory(typeof(Grid));
        target.SetValue(Grid.BackgroundProperty, Brushes.Transparent);
        target.SetValue(MinHeightProperty, 17d);
        var mark = new FrameworkElementFactory(typeof(Border), "Mark");
        mark.SetValue(WidthProperty, 8d);
        mark.SetValue(HeightProperty, 2d);
        mark.SetValue(Border.CornerRadiusProperty, new CornerRadius(1));
        mark.SetValue(Border.BackgroundProperty, muted);
        mark.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        mark.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        mark.SetValue(RenderTransformOriginProperty, new Point(.5, .5));
        mark.SetValue(RenderTransformProperty, new ScaleTransform());
        target.AppendChild(mark);
        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = target };
        var highlight = new Trigger { Property = IsMouseOverProperty, Value = true };
        if (CanMove)
        {
            highlight.EnterActions.Add(GuideMarkerScale(2));
            highlight.ExitActions.Add(GuideMarkerScale(1));
        }
        else highlight.Setters.Add(new Setter(RenderTransformProperty, new ScaleTransform(2, 1), "Mark"));
        template.Triggers.Add(highlight);
        foreach (var property in new[] { ListBoxItem.IsSelectedProperty, IsKeyboardFocusedProperty })
        {
            var active = new Trigger { Property = property, Value = true };
            active.Setters.Add(new Setter(Border.BackgroundProperty, accent, "Mark"));
            template.Triggers.Add(active);
        }
        style.Setters.Add(new Setter(TemplateProperty, template));
        return style;
    }

    private void AddGuideHint(ListBox guide)
    {
        var caption = Label("", 13, foreground);
        caption.Margin = new Thickness(0);
        var card = new Border
        {
            Child = caption, Background = panel, BorderBrush = SubtleOutline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 5, 8, 5), MaxWidth = 280,
            IsHitTestVisible = false
        };
        AutomationProperties.SetName(card, "Nome da pasta na guia");
        var popup = new Popup
        {
            Child = card, AllowsTransparency = true, Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = (size, target, _) =>
            [
                new(new Point(target.Width + 5, (target.Height - size.Height) / 2), PopupPrimaryAxis.Vertical),
                new(new Point(-size.Width - 5, (target.Height - size.Height) / 2), PopupPrimaryAxis.Vertical)
            ],
            IsHitTestVisible = false, Focusable = false
        };
        var duration = TimeSpan.FromMilliseconds(135);
        ListBoxItem? active = null;

        void CloseHint()
        {
            popup.IsOpen = false;
            popup.PlacementTarget = null;
        }

        void HideHint()
        {
            if (active is null) return;
            active = null;
            if (CanMove && popup.IsOpen)
                UiMotion.Fade(card, card.Opacity, 0, duration, () => { if (active is null) CloseHint(); });
            else CloseHint();
        }

        void ShowHint(ListBoxItem marker)
        {
            if (ReferenceEquals(active, marker) || !guide.IsVisible || !guide.IsEnabled ||
                marker.Content is not Entry entry) return;
            double start = popup.IsOpen ? card.Opacity : 0;
            active = marker;
            caption.Text = entry.Name;
            popup.PlacementTarget = marker;
            card.BeginAnimation(OpacityProperty, null);
            popup.IsOpen = true;
            if (CanMove) UiMotion.Fade(card, start, 1, duration);
        }

        guide.ItemContainerStyle.Setters.Add(new EventSetter(MouseEnterEvent,
            new MouseEventHandler((sender, _) => ShowHint((ListBoxItem)sender))));
        guide.ItemContainerStyle.Setters.Add(new EventSetter(MouseLeaveEvent,
            new MouseEventHandler((sender, _) => { if (ReferenceEquals(active, sender)) HideHint(); })));
        guide.MouseLeave += (_, _) => HideHint();
        guide.MouseMove += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject hit && ItemsControl.ContainerFromElement(guide, hit) is ListBoxItem marker)
                ShowHint(marker);
        };
        guide.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.VerticalChange != 0) HideHint();
        }));
        guide.IsEnabledChanged += (_, _) => { if (!guide.IsEnabled) HideHint(); };
        guide.IsVisibleChanged += (_, _) =>
        {
            if (guide.IsVisible) return;
            active = null;
            CloseHint();
        };
    }

    private static void AddGuideEdgeFade(ListBox guide)
    {
        guide.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.OriginalSource is not ScrollViewer scroll) return;
            bool fadeTop = scroll.VerticalOffset > .5;
            bool fadeBottom = scroll.VerticalOffset < scroll.ScrollableHeight - .5;
            double edge = Math.Min(.25, 26 / Math.Max(1, scroll.ViewportHeight));
            if (guide.OpacityMask is LinearGradientBrush mask && mask.GradientStops[1].Offset == edge &&
                (mask.GradientStops[0].Color.A == 0) == fadeTop && (mask.GradientStops[3].Color.A == 0) == fadeBottom) return;
            if (!fadeTop && !fadeBottom)
            {
                guide.OpacityMask = null;
                return;
            }
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(.5, 0), EndPoint = new Point(.5, 1),
                GradientStops = new GradientStopCollection
                {
                    new(fadeTop ? Colors.Transparent : Colors.Black, 0), new(Colors.Black, edge),
                    new(Colors.Black, 1 - edge), new(fadeBottom ? Colors.Transparent : Colors.Black, 1)
                }
            };
            brush.Freeze();
            guide.OpacityMask = brush;
        }));
    }

    private static BeginStoryboard GuideMarkerScale(double target)
    {
        var animation = UiMotion.To(target, TimeSpan.FromMilliseconds(135));
        Storyboard.SetTargetName(animation, "Mark");
        Storyboard.SetTargetProperty(animation, new PropertyPath("(0).(1)", RenderTransformProperty, ScaleTransform.ScaleXProperty));
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        return new BeginStoryboard { Storyboard = storyboard };
    }

    private void RefreshFolderGuide()
    {
        if (folderGuide is null) return;
        IReadOnlyList<Entry>? folders = current is not null && !loading ? snapshot?.Folders : null;
        folderGuide.IsEnabled = !treeHidden;
        folderGuide.Visibility = (!treeHidden || drawerMoving) && folders?.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        if (ReferenceEquals(guideFolders, folders)) return;
        guideFolders = folders;
        folderGuide.ItemsSource = folders is null ? null : OrderEntries(folders).ToArray();
    }

    private void RevealGuideFolder(Entry entry)
    {
        if (treeHidden || folderTree is not { IsVisible: true } tree) return;
        var scroll = Descendants<ScrollViewer>(tree).FirstOrDefault();
        if (scroll is null) return;
        bool retarget = guideFrames.IsRunning && ReferenceEquals(scroll, guideViewer);
        double start = retarget ? Math.Clamp(guideScroll.Value, 0, scroll.ScrollableHeight) : scroll.VerticalOffset;
        if (RealizeTreeBranch(tree, entry.Path) is not { } branch) return;
        branch.IsSelected = true;
        var header = branch.Template?.FindName("PART_Header", branch) as FrameworkElement ?? branch;
        if (!header.IsDescendantOf(scroll) || scroll.ViewportHeight <= 0) return;
        var y = header.TranslatePoint(new Point(0, 0), scroll).Y;
        double end = scroll.VerticalOffset + y;
        if (y >= 0 && y + header.ActualHeight <= scroll.ViewportHeight) end = scroll.VerticalOffset;
        else if (y >= 0) end -= scroll.ViewportHeight - header.ActualHeight;
        end = Math.Clamp(end, 0, scroll.ScrollableHeight);
        if (!CanMove || Math.Abs(end - start) < 1)
        {
            StopGuideScroll();
            scroll.ScrollToVerticalOffset(end);
            return;
        }

        scroll.ScrollToVerticalOffset(start);
        if (!retarget) guideScroll.Reset(start);
        guideViewer = scroll;
        guideFrames.Start(elapsed =>
        {
            bool moving = guideScroll.Step(end, elapsed, .40);
            scroll.ScrollToVerticalOffset(Math.Clamp(guideScroll.Value, 0, scroll.ScrollableHeight));
            if (!moving) guideViewer = null;
            return moving;
        });
    }

    private static FolderBranch? RealizeTreeBranch(ItemsControl parent, string target)
    {
        var branch = parent.Items.OfType<FolderBranch>().FirstOrDefault(item => item.Path == target ||
            Storage.Within(target, item.Path) && FindBranch(item.Items, target) is not null);
        if (branch is null) return null;
        parent.ApplyTemplate();
        parent.UpdateLayout();
        if (!branch.IsDescendantOf(parent))
        {
            var panel = Descendants<VirtualizingPanel>(parent)
                .FirstOrDefault(panel => ItemsControl.GetItemsOwner(panel) == parent);
            panel?.BringIndexIntoViewPublic(parent.Items.IndexOf(branch));
            parent.UpdateLayout();
        }
        if (branch.Path == target) return branch;
        branch.IsExpanded = true;
        return RealizeTreeBranch(branch, target);
    }

    private void StopGuideScroll()
    {
        guideFrames.Stop();
        guideViewer = null;
    }
}

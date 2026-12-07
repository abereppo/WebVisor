using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace WherePath;

public sealed partial class Explorer
{
    private double TreeWidth => ViewMode == "Teia" ? 208 : 225;
    private const int SidebarIndentLevels = 8;
    private Border? treeDrawer;
    private Border? treeSlot;
    private TreeView? folderTree;
    private TreeLayoutMotion? folderTreeMotion;
    private CancellationTokenSource? folderTreeRead;
    private string? treeRoot;
    private string[] treeScopes = [];
    private ScanFilter? treeFilter;
    private TreeFormat? treeFormat;
    private long treeReadVersion;
    private bool treeHidden;
    private bool drawerMoving;
    private readonly RenderMotion drawerFrames = new();
    private MotionSpring drawerSpring;
    private TranslateTransform? drawerOffset;
    private TranslateTransform? drawerHeaderOffset;
    private TranslateTransform? drawerChartOffset;
    private ScaleTransform? drawerChartScale;
    private Button? treeToggle;
    private Button? viewSelector;
    private Button? treeDepthToggle;
    private bool focusViewSelector;
    private static readonly Thickness HeaderMenuItemMargin = new(0, 2, 0, 2);
    private readonly Stack<Location> historyBack = new();
    private readonly Stack<Location> historyForward = new();
    private sealed record Location(string? Path, string? Root);

    private FrameworkElement NavigatorBar()
    {
        drawerMoving = false;
        drawerHeaderOffset = null;
        drawerChartOffset = null;
        drawerChartScale = null;
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        treeToggle = ToolIcon(bar, FrameIcon.Sidebar, TreeToggleLabel(), ToggleTree);
        treeToggle.IsEnabled = ViewMode != "Árvore";
        var back = ToolIcon(bar, FrameIcon.Left, "Voltar no histórico", () => UseHistory(historyBack, historyForward));
        back.IsEnabled = historyBack.Any(HistoryAllowed);
        if (!back.IsEnabled) back.ToolTip = "Nenhuma localização anterior";
        var forward = ToolIcon(bar, FrameIcon.Right, "Avançar no histórico", () => UseHistory(historyForward, historyBack));
        forward.IsEnabled = historyForward.Any(HistoryAllowed);
        if (!forward.IsEnabled) forward.ToolTip = "Nenhuma localização seguinte";
        var search = ToolIcon(bar, FrameIcon.Search, "Buscar pasta", () => { if (settings is null && current is not null) FindFolder(); });
        search.IsEnabled = current is not null;
        foreach (var (name, createMenu) in new (string, Func<ContextMenu>)[] { ("Arquivo", ArchiveMenu), ("Editar", EditMenu) })
        {
            Button? trigger = null;
            trigger = AddButton(bar, name, () => ShowMenu(trigger!, createMenu()));
            trigger.Foreground = muted;
            ApplyToolbarHover(trigger);
            trigger.Padding = new Thickness(8, 3, 8, 3);
        }
        if (topBarInk is not null)
            foreach (var button in bar.Children.OfType<Button>()) button.Foreground = topBarInk;
        return bar;
    }

    private static bool SameLocation(string? first, string? second) => first is null || second is null ? first == second : Storage.SameTarget(first, second);

    private bool HistoryAllowed(Location item) => item.Path is null || Storage.Allowed(item.Path, preferences.Drives);

    private void RememberLocation()
    {
        historyBack.Push(new(current, navigatorRoot));
        historyForward.Clear();
    }

    private void UseHistory(Stack<Location> route, Stack<Location> opposite)
    {
        if (settings is not null) return;
        while (route.TryPop(out var item))
        {
            if (!HistoryAllowed(item)) continue;
            opposite.Push(new(current, navigatorRoot));
            _ = NavigateCore(item.Path, item.Root, remember: false);
            return;
        }
    }

    private Button ToolIcon(Panel parent, FrameIcon icon, string label, Action click)
    {
        var control = AddButton(parent, "", click);
        control.Padding = new Thickness(6, 5, 6, 5);
        control.Margin = new Thickness(2, 2, 2, 2);
        ApplyToolbarHover(control);
        WindowFrame.SetIcon(control, icon, label);
        return control;
    }

    private void ApplyToolbarHover(Button control)
    {
        // The window caption also receives native mouse input. Give each control its own client hit target.
        WindowChrome.SetIsHitTestVisibleInChrome(control, true);
        ToolTipService.SetShowOnDisabled(control, true);
        control.Template = RoundedTemplate(7, dimOnHover: false);
        var hover = Mix(background, foreground, .14);
        control.Background = Brushes.Transparent;
        control.MouseEnter += (_, _) => { if (control.IsEnabled) control.Background = hover; };
        control.MouseLeave += (_, _) => control.Background = Brushes.Transparent;
    }

    private Button HeaderMenuButton(string caption, string name, Action<ContextMenu> populate)
    {
        var rotation = new RotateTransform();
        void TurnArrow(double angle)
        {
            double start = rotation.Angle;
            rotation.BeginAnimation(RotateTransform.AngleProperty, null);
            rotation.Angle = angle;
            if (CanMove) UiMotion.Animate(rotation, RotateTransform.AngleProperty, start, angle, UiMotion.SurfaceDuration);
        }

        Button? button = null;
        button = Button("", () =>
        {
            var menu = new ContextMenu { BorderBrush = SubtleOutline, FontSize = button!.FontSize };
            populate(menu);
            foreach (var item in menu.Items.OfType<MenuItem>())
            {
                item.Margin = HeaderMenuItemMargin;
                item.FontSize = menu.FontSize;
            }
            menu.Opened += (_, _) => TurnArrow(180);
            menu.Closed += (_, _) => TurnArrow(0);
            ShowMenu(button, menu);
        });
        WindowFrame.AddChevron(button, caption, rotation);
        button.Background = Brushes.Transparent;
        AutomationProperties.SetName(button, name);
        return button;
    }

    private Button LocationButton()
    {
        var location = HeaderMenuButton(CurrentName(), "Localização atual", menu =>
        {
            MenuAction(menu, "Este PC", () => _ = Navigate(null));
            var ancestors = new Stack<string>();
            for (string? item = current; item is not null; item = AtNavigatorRoot(item) ? null : ParentOf(item)) ancestors.Push(item);
            foreach (string item in ancestors) MenuAction(menu, SourceName(item), () => _ = Navigate(item), !SameLocation(item, current));
            if (current is string path)
            {
                AddMenuSeparator(menu);
                MenuAction(menu, "Copiar caminho atual", () => Clipboard.SetText(path));
            }
        });
        location.MaxWidth = 240;
        location.HorizontalAlignment = HorizontalAlignment.Left;
        location.Foreground = muted;
        return location;
    }

    private FrameworkElement ViewMenu()
    {
        string label = ViewMode switch { "Colunas" => "Gráfico", "Árvore" => "Apenas árvore", "Mapa" => "Mapa", _ => "Teia" };
        string captionText = ViewMode == "Árvore" ? label : $"Visualização em {label.ToLowerInvariant()}";
        viewSelector = HeaderMenuButton(captionText, $"Visualização atual: {label}", menu =>
        {
            foreach (var (caption, mode) in new[] { ("Teia", "Teia"), ("Gráfico", "Colunas"), ("Apenas árvore", "Árvore") })
            {
                MenuAction(menu, caption, () =>
                {
                    menu.IsOpen = false;
                    focusViewSelector = true;
                    SetMode(mode);
                }, enabled: ViewMode != mode);
            }
        });
        return viewSelector;
    }

    private Border TreeDrawer()
    {
        var pane = TreePane();
        drawerSpring.Reset(treeHidden ? 0 : TreeWidth);
        drawerOffset = new TranslateTransform(treeHidden ? -TreeWidth : 0, 0);
        var drawer = new Border { Background = background, Width = TreeWidth, Child = pane,
            HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = drawerOffset,
            ClipToBounds = true, Visibility = treeHidden ? Visibility.Collapsed : Visibility.Visible };
        Grid.SetColumnSpan(drawer, 2);
        System.Windows.Controls.Panel.SetZIndex(drawer, 1);
        AutomationProperties.SetName(drawer, "Painel da árvore");
        return drawer;
    }

    private Border TreePane()
    {
        var layout = new DockPanel();
        var title = Label(Title, 18, foreground);
        title.FontFamily = new FontFamily("Segoe UI");
        title.FontWeight = FontWeights.Bold;
        title.Margin = new Thickness(13, 9, 8, 0);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        DockPanel.SetDock(title, Dock.Top);
        layout.Children.Add(title);
        var toolbar = FolderToolbar();
        DockPanel.SetDock(toolbar, Dock.Top);
        layout.Children.Add(toolbar);
        var footer = FolderFooter();
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        treeSlot = new Border { Margin = new Thickness(7, 3, 7, 3) };
        layout.Children.Add(treeSlot);
        RefreshFolderTree();
        return new Border { Child = layout, Background = background, ClipToBounds = true, BorderBrush = themeBorder,
            BorderThickness = ViewMode is "Teia" or "Colunas" ? new Thickness(0) : new Thickness(0, 0, 1, 0) };
    }

    private string TreeToggleLabel() => ViewMode == "Árvore" ? "Painel da árvore" :
        treeHidden ? "Mostrar árvore" : "Recolher árvore";

    private void ToggleTree()
    {
        if (treeDrawer is not Border drawer || explorerLayout is null || settings is not null) return;
        StopGuideScroll();
        bool restoreFocus = drawer.IsKeyboardFocusWithin || folderGuide?.IsKeyboardFocusWithin == true;
        treeHidden = !treeHidden;
        if (treeToggle is not null)
        {
            string label = TreeToggleLabel();
            treeToggle.ToolTip = label;
            AutomationProperties.SetName(treeToggle, label);
        }
        drawer.Visibility = Visibility.Visible;
        if (restoreFocus) treeToggle?.Focus();
        drawer.IsEnabled = !treeHidden;
        drawerMoving = CanMove;
        RefreshFolderGuide();
        double target = treeHidden ? 0 : TreeWidth;
        explorerLayout.ColumnDefinitions[0].Width = new GridLength(target);
        if (!drawerMoving)
        {
            FinishDrawerSlide();
            return;
        }
        explorerLayout.UpdateLayout();
        PositionDrawer();
        drawerFrames.Start(elapsed =>
        {
            if (drawerSpring.Step(treeHidden ? 0 : TreeWidth, elapsed, .25))
            {
                PositionDrawer();
                return true;
            }
            FinishDrawerSlide();
            return false;
        });
    }

    private void PositionDrawer()
    {
        double visible = Math.Clamp(drawerSpring.Value, 0, TreeWidth);
        double movement = visible - (treeHidden ? 0 : TreeWidth);
        if (drawerOffset is not null) drawerOffset.X = visible - TreeWidth;
        if (webPanelFrame is { ActualWidth: > 0, RenderTransform: ScaleTransform frameScale } frame)
            frameScale.ScaleX = Math.Max(1, frame.ActualWidth - movement) / frame.ActualWidth;
        if (drawerHeaderOffset is not null) drawerHeaderOffset.X = movement;
        if (drawerChartOffset is not null) drawerChartOffset.X = movement;
        if (drawerChartScale is not null && chartCanvas is { ActualWidth: > 0 } canvas)
        {
            drawerChartScale.ScaleX = Math.Max(1, canvas.ActualWidth - movement) / canvas.ActualWidth;
            if (webRoot is { } root)
                root.Scale.ScaleX = root.Scale.ScaleY / drawerChartScale.ScaleX;
        }
    }

    private void FinishDrawerSlide()
    {
        drawerFrames.Stop();
        drawerSpring.Reset(treeHidden ? 0 : TreeWidth);
        PositionDrawer();
        if (treeDrawer is not null) treeDrawer.Visibility = treeHidden ? Visibility.Collapsed : Visibility.Visible;
        drawerMoving = false;
        RefreshFolderGuide();
        if (chartCanvas is Canvas canvas) Draw(canvas);
    }

    private void ResizeChart(Canvas canvas)
    {
        if (!ReferenceEquals(canvas, chartCanvas)) return;
        if (drawerMoving) PositionDrawer();
        Draw(canvas);
    }

    private sealed class FolderBranch(string path, int depth, TreeLayoutMotion layoutMotion) : TreeViewItem
    {
        private FrameworkElement? subtree;
        private bool closingSubtree;
        private bool CanAnimate => IsVisible && TryFindResource("WpTreeMotion") is true;
        public string Path { get; } = path;
        public int Depth { get; } = depth;
        public Snapshot? Listing { get; set; }
        public bool Reading { get; set; }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            subtree = GetTemplateChild("Subtree") as FrameworkElement;
            closingSubtree = false;
            if (subtree is not null) subtree.Visibility = IsExpanded ? Visibility.Visible : Visibility.Collapsed;
        }

        protected override void OnExpanded(RoutedEventArgs e)
        {
            layoutMotion.Capture(this);
            if (subtree is not null)
            {
                subtree.IsEnabled = true;
                subtree.Visibility = Visibility.Visible;
                if (closingSubtree && CanAnimate)
                    UiMotion.Reveal(subtree, new Vector(), UiMotion.TreeDuration, resume: true);
                else if (closingSubtree) ResetSubtree(subtree);
                else if (Listing is not null) RevealChildren();
            }
            closingSubtree = false;
            base.OnExpanded(e);
        }

        protected override void OnCollapsed(RoutedEventArgs e)
        {
            if (subtree is { } children)
            {
                if (CanAnimate && children.ActualHeight > 0)
                {
                    closingSubtree = true;
                    children.IsEnabled = false;
                    UiMotion.Dismiss(children, new Vector(0, -7), UiMotion.SurfaceDuration, () => FinishCollapse(children));
                }
                else FinishCollapse(children);
            }
            base.OnCollapsed(e);
        }

        private void FinishCollapse(FrameworkElement children)
        {
            if (IsExpanded || !ReferenceEquals(subtree, children)) return;
            closingSubtree = false;
            layoutMotion.Capture(this, collapsing: true);
            children.Visibility = Visibility.Collapsed;
            ResetSubtree(children);
        }

        private static void ResetSubtree(FrameworkElement children)
        {
            children.BeginAnimation(OpacityProperty, null);
            children.RenderTransform = Transform.Identity;
        }

        public void RevealChildren()
        {
            if (IsExpanded && CanAnimate && subtree is not null)
                UiMotion.Reveal(subtree, -5, UiMotion.TreeDuration);
        }
    }

    private sealed record TreeFormat(string Sort, bool Reverse, Metric Metric, string Unit, int Precision);
    private sealed record TreeCaption(string Name, string Size)
    {
        public override string ToString() => Size.Length == 0 ? Name : $"{Name}, {Size}";
    }

    private void RefreshFolderTree()
    {
        if (treeSlot is null) return;
        long version = storage.ReadVersion;
        bool pinnedTree = treeRoot is not null && AtNavigatorRoot(treeRoot);
        bool sameTree = (treeReadVersion == version || pinnedTree) && folderTree is not null &&
            current is not null && treeRoot is not null && (pinnedTree || !AtNavigatorRoot(current)) &&
            Storage.Allowed(treeRoot, preferences.Drives) && FindBranch(folderTree.Items, current) is not null;
        string? root = sameTree ? treeRoot : current;
        bool reloadTree = treeReadVersion != version && !(pinnedTree && sameTree);
        treeReadVersion = version;
        if (folderTree is null || root != treeRoot || reloadTree || treeFilter != filter ||
            !treeScopes.SequenceEqual(preferences.Drives))
        {
            folderTreeRead?.Cancel();
            folderTreeRead?.Dispose();
            folderTreeRead = new();
            treeRoot = root;
            treeFilter = filter;
            treeScopes = preferences.Drives.ToArray();
            folderTree = new TreeView { Style = (Style)Resources["FolderTree"] };
            folderTreeMotion = new TreeLayoutMotion(folderTree);
            AutomationProperties.SetName(folderTree, "Árvore de pastas");
            folderTree.AddHandler(TreeViewItem.ExpandedEvent, new RoutedEventHandler((_, _) => UpdateTreeDepthToggle()));
            folderTree.AddHandler(TreeViewItem.CollapsedEvent, new RoutedEventHandler((_, _) => UpdateTreeDepthToggle()));
            VirtualizingPanel.SetIsVirtualizing(folderTree, true);
            VirtualizingPanel.SetVirtualizationMode(folderTree, VirtualizationMode.Recycling);
            ScrollViewer.SetCanContentScroll(folderTree, true);
            VirtualizingPanel.SetScrollUnit(folderTree, ScrollUnit.Pixel);
            folderTree.PreviewMouseWheel += (_, _) => StopGuideScroll();
            folderTree.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter || folderTree.SelectedItem is not FolderBranch branch) return;
                e.Handled = true;
                _ = Navigate(branch.Path);
            };
            if (root is not null) folderTree.Items.Add(CreateFolderBranch(root, SourceName(root), "", 0));
        }
        folderTree.FontSize = 13 * preferences.TextScale;
        if (treeSlot.Child != folderTree) treeSlot.Child = folderTree;
        if (root is null)
        {
            var volumes = VisibleVolumes();
            if (!folderTree.Items.OfType<FolderBranch>().Select(item => item.Path).SequenceEqual(volumes.Select(volume => volume.Path)))
            {
                folderTree.Items.Clear();
                foreach (var volume in volumes)
                    folderTree.Items.Add(CreateFolderBranch(volume.Path, volume.Name, "", 1));
            }
        }
        else if (!loading && snapshot is not null && current is not null && FindBranch(folderTree.Items, current) is { } focused &&
            !ReferenceEquals(focused.Listing, snapshot))
        {
            FillBranch(focused, snapshot);
            focused.IsSelected = true;
        }
        var format = new TreeFormat(sortBy, reverseSort, preferences.Metric, preferences.Unit, preferences.Precision);
        if (treeFormat != format)
        {
            treeFormat = format;
            ReformatTree(folderTree.Items);
        }
        UpdateTreeDepthToggle();
    }

    private void ReformatTree(ItemCollection items)
    {
        foreach (var branch in items.OfType<FolderBranch>())
        {
            if (branch.Listing is Snapshot listing) FillBranch(branch, listing);
            ReformatTree(branch.Items);
        }
    }

    private static FolderBranch? FindBranch(ItemCollection items, string path)
    {
        foreach (var branch in items.OfType<FolderBranch>())
        {
            if (branch.Path == path) return branch;
            if (Storage.Within(path, branch.Path) && FindBranch(branch.Items, path) is { } nested) return nested;
        }
        return null;
    }

    private FolderBranch CreateFolderBranch(string path, string name, string size, int depth)
    {
        var item = new FolderBranch(path, depth, folderTreeMotion!)
        {
            Header = new TreeCaption(name, size),
            HeaderTemplate = (DataTemplate)Resources["FolderTreeCaption"],
            ItemContainerStyle = (Style)Resources["FolderTreeRow"],
            Tag = path
        };
        // Keep the toggle and name reachable even in a deeply nested tree.
        if (depth >= SidebarIndentLevels) item.Padding = new Thickness(0);
        AutomationProperties.SetHelpText(item, "Abra a pasta com Enter ou clique duplo.");
        item.Items.Add("…");
        if (depth == 0)
        {
            item.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (e.OriginalSource is not Visual hit ||
                    item.Template?.FindName("PART_Header", item) is not Visual header ||
                    (!ReferenceEquals(hit, header) && !hit.IsDescendantOf(header))) return;
                e.Handled = true;
                item.Focus();
                item.IsSelected = true;
                if (e.ClickCount == 1) item.IsExpanded = !item.IsExpanded;
                else if (e.ClickCount == 2) _ = Navigate(path);
            };
        }
        item.MouseDoubleClick += (_, e) =>
        {
            if (!item.IsSelected || e.Handled) return;
            e.Handled = true;
            _ = Navigate(path);
        };
        var token = folderTreeRead!.Token;
        item.Expanded += async (_, e) =>
        {
            if (e.OriginalSource == item) await ReadBranch(item, token);
        };
        item.ContextMenu = FileMenu(() => new Entry(path, name, true, 0));
        if (depth <= treeDepth)
        {
            void ExpandOnLoad(object sender, RoutedEventArgs args)
            {
                item.Loaded -= ExpandOnLoad;
                if (depth <= treeDepth) item.IsExpanded = true;
            }
            item.Loaded += ExpandOnLoad;
        }
        return item;
    }

    private async Task ReadBranch(FolderBranch item, CancellationToken token)
    {
        if (item.Listing is not null || item.Reading || token.IsCancellationRequested) return;
        if (current is not null && Storage.SameTarget(current, item.Path))
        {
            if (!loading && snapshot is not null) FillBranch(item, snapshot);
            return;
        }
        var allowed = preferences.Drives.ToArray();
        ScanFilter selectedFilter = filter;
        long version = storage.ReadVersion;
        item.Reading = true;
        Snapshot? listing = null;
        try
        {
            await treeReads.WaitAsync(token).ConfigureAwait(false);
            try { listing = await Task.Run(() => storage.Scan(item.Path, allowed, selectedFilter, null, token), token).ConfigureAwait(false); }
            finally { treeReads.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (Storage.IsReadError(error) || error is ArgumentException
            or System.Text.RegularExpressions.RegexMatchTimeoutException) { }

        try
        {
            await Dispatcher.InvokeAsync(() =>
            {
                item.Reading = false;
                if (item.Listing is not null || version != storage.ReadVersion) return;
                if (listing is not null) FillBranch(item, listing);
                else
                {
                    item.Items.Clear();
                    item.Items.Add("Pasta inacessível");
                }
            }, DispatcherPriority.Background, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || Dispatcher.HasShutdownStarted) { }
    }

    private void FillBranch(FolderBranch item, Snapshot listing)
    {
        bool firstListing = item.Listing is null;
        if (firstListing && item.IsExpanded) folderTreeMotion?.Capture(item);
        item.Listing = listing;
        var existing = item.Items.OfType<FolderBranch>().ToDictionary(child => child.Path, StringComparer.Ordinal);
        item.Items.Clear();
        foreach (Entry entry in OrderEntries(listing.Folders))
        {
            string size = MeasureLabel(entry);
            if (existing.TryGetValue(entry.Path, out var branch)) branch.Header = new TreeCaption(entry.Name, size);
            else branch = CreateFolderBranch(entry.Path, entry.Name, size, item.Depth + 1);
            item.Items.Add(branch);
        }
        foreach (Entry entry in OrderEntries(listing.Files)) item.Items.Add(TreeFile(entry));
        item.ToolTip = listing.Skipped > 0 ? "Leitura parcial" : null;
        AutomationProperties.SetHelpText(item, listing.Skipped > 0 ? "Leitura parcial" : "");
        if (item.Items.Count == 0 && listing.Skipped == 0) item.Items.Add("Pasta vazia");
        if (firstListing) item.RevealChildren();
    }

    private bool CanCollapseSubfolders() => treeDepth > 0 || folderTree?.Items.OfType<FolderBranch>().Any(root =>
        root.IsExpanded && (root.Depth > 0 || root.Items.OfType<FolderBranch>().Any(child => child.IsExpanded))) == true;

    private void UpdateTreeDepthToggle()
    {
        if (treeDepthToggle is null) return;
        bool collapse = CanCollapseSubfolders();
        string label = collapse ? "Recolher subpastas" : "Expandir subpastas";
        if (AutomationProperties.GetName(treeDepthToggle) != label)
            WindowFrame.SetIcon(treeDepthToggle, collapse ? FrameIcon.Collapse : FrameIcon.Expand, label);
    }

    private void SetFolderTreeDepth(int depth)
    {
        StopGuideScroll();
        treeDepth = depth;
        if (folderTree is not null) ApplyFolderTreeDepth(folderTree.Items);
        UpdateTreeDepthToggle();
    }

    private void ApplyFolderTreeDepth(ItemCollection items)
    {
        foreach (var branch in items.OfType<FolderBranch>())
        {
            branch.IsExpanded = branch.Depth <= treeDepth;
            ApplyFolderTreeDepth(branch.Items);
        }
    }
}

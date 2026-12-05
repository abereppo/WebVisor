using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace WherePath;

public sealed partial class Explorer
{
    private const double TreeWidth = 225;
    private Border? treeDrawer;
    private Border? treeSlot;
    private TreeView? folderTree;
    private CancellationTokenSource? folderTreeRead;
    private string? treeRoot;
    private string[] treeScopes = [];
    private ScanFilter? treeFilter;
    private TreeFormat? treeFormat;
    private long treeReadVersion;
    private bool treeHidden;
    private bool drawerMoving;
    private double chartWidthBeforeSlide;
    private Button? treeToggle;
    private Button? reopenTree;
    private Button? viewSelector;
    private bool focusViewSelector;
    private readonly Stack<Location> historyBack = new();
    private readonly Stack<Location> historyForward = new();
    private sealed record Location(string? Path, string? Root);

    private FrameworkElement NavigatorBar()
    {
        drawerMoving = false;
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        treeToggle = null;
        reopenTree = null;
        if (ViewMode != "Árvore")
        {
            reopenTree = ToolIcon(bar, FrameIcon.Sidebar, "Mostrar árvore", ToggleTree);
            reopenTree.Visibility = treeHidden ? Visibility.Visible : Visibility.Collapsed;
        }
        var back = ToolIcon(bar, FrameIcon.Left, "Voltar no histórico", () => UseHistory(historyBack, historyForward));
        back.IsEnabled = historyBack.Any(HistoryAllowed);
        var forward = ToolIcon(bar, FrameIcon.Right, "Avançar no histórico", () => UseHistory(historyForward, historyBack));
        forward.IsEnabled = historyForward.Any(HistoryAllowed);
        var search = ToolIcon(bar, FrameIcon.Search, "Buscar pasta", () => { if (settings is null && current is not null) FindFolder(); });
        search.IsEnabled = current is not null;
        foreach (string name in new[] { "Arquivo", "Editar" })
        {
            var placeholder = AddButton(bar, name, () => { });
            placeholder.IsEnabled = false;
            placeholder.Foreground = muted;
            placeholder.Background = Brushes.Transparent;
            placeholder.Padding = new Thickness(8, 3, 8, 3);
        }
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
        control.Background = Brushes.Transparent;
        control.MouseEnter += (_, _) => control.Background = panel;
        control.MouseLeave += (_, _) => control.Background = Brushes.Transparent;
        WindowFrame.SetIcon(control, icon, label);
        return control;
    }

    private FrameworkElement LocationButton()
    {
        Button? location = null;
        location = Button("", () =>
        {
            var menu = new ContextMenu();
            MenuAction(menu, "Este PC", () => _ = Navigate(null));
            var ancestors = new Stack<string>();
            for (string? item = current; item is not null; item = AtNavigatorRoot(item) ? null : ParentOf(item)) ancestors.Push(item);
            foreach (string item in ancestors) MenuAction(menu, SourceName(item), () => _ = Navigate(item), !SameLocation(item, current));
            if (current is string path)
            {
                menu.Items.Add(new Separator());
                MenuAction(menu, "Copiar caminho atual", () => Clipboard.SetText(path));
            }
            ShowMenu(location!, menu);
        });
        WindowFrame.AddChevron(location, CurrentName());
        location.MaxWidth = 240;
        location.HorizontalAlignment = HorizontalAlignment.Left;
        location.Background = Brushes.Transparent;
        location.Foreground = muted;
        location.ToolTip = current ?? "Escolher localização";
        AutomationProperties.SetName(location, "Localização atual");
        return location;
    }

    private FrameworkElement ViewMenu()
    {
        string label = ViewMode switch { "Colunas" => "Gráfico", "Árvore" => "Apenas árvore", "Mapa" => "Mapa", _ => "Teia" };
        string captionText = ViewMode == "Árvore" ? label : $"Visualização em {label.ToLowerInvariant()}";
        var (host, menu, choices) = NavigatorDropdown(captionText, $"Visualização atual: {label}");
        viewSelector = (Button)host.Children[0];
        WindowFrame.AddChevron(viewSelector, captionText);
        foreach (var (caption, mode) in new[] { ("Teia", "Teia"), ("Gráfico", "Colunas"), ("Apenas árvore", "Árvore") })
        {
            var option = AddButton(choices, caption, () =>
            {
                menu.IsOpen = false;
                focusViewSelector = true;
                SetMode(mode);
            }, ViewMode == mode);
            option.HorizontalContentAlignment = HorizontalAlignment.Left;
        }
        return host;
    }

    private Border TreeDrawer()
    {
        var pane = TreePane();
        var strip = new DockPanel { Width = TreeWidth, HorizontalAlignment = HorizontalAlignment.Right, Background = background };
        if (ViewMode == "Teia")
        {
            folderGuide = CreateFolderGuide();
            DockPanel.SetDock(folderGuide, Dock.Right);
            strip.Children.Add(folderGuide);
            RefreshFolderGuide();
        }
        strip.Children.Add(pane);
        var drawer = new Border { Background = background, Width = treeHidden ? 0 : TreeWidth, Child = strip,
            ClipToBounds = true, Visibility = treeHidden ? Visibility.Collapsed : Visibility.Visible };
        AutomationProperties.SetName(drawer, "Painel da árvore");
        return drawer;
    }

    private Border TreePane()
    {
        var layout = new DockPanel { Background = panel };
        var toolbar = FolderToolbar();
        DockPanel.SetDock(toolbar, Dock.Top);
        layout.Children.Add(toolbar);
        var footer = FolderFooter();
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        treeSlot = new Border { Margin = new Thickness(7, 0, 7, 0) };
        layout.Children.Add(treeSlot);
        RefreshFolderTree();
        return new Border { Child = layout, Background = panel, ClipToBounds = true, BorderBrush = themeBorder,
            BorderThickness = new Thickness(0, 0, 1, 0) };
    }

    private void UpdateTreeToggle()
    {
        if (reopenTree is not null) reopenTree.Visibility = treeHidden ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleTree()
    {
        if (treeDrawer is not Border drawer || settings is not null) return;
        StopGuideScroll();
        bool restoreFocus = reopenTree?.IsKeyboardFocused == true || treeDrawer.IsKeyboardFocusWithin;
        double start = drawer.Width;
        treeHidden = !treeHidden;
        UpdateTreeToggle();
        drawer.Visibility = Visibility.Visible;
        drawer.IsEnabled = !treeHidden;
        if (restoreFocus) (treeHidden ? reopenTree : treeToggle)?.Focus();
        double target = treeHidden ? 0 : TreeWidth;
        if (!CanMove)
        {
            FinishSlide(drawer, target);
            return;
        }

        if (!drawerMoving) chartWidthBeforeSlide = chartCanvas?.ActualWidth ?? 0;
        drawerMoving = true;
        var slide = new DoubleAnimation(start, target, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        slide.Completed += (_, _) =>
        {
            if (ReferenceEquals(drawer, treeDrawer) && treeHidden == (target == 0)) FinishSlide(drawer, target);
        };
        drawer.BeginAnimation(WidthProperty, slide);
    }

    private void FinishSlide(Border drawer, double width)
    {
        drawer.Width = width;
        drawer.BeginAnimation(WidthProperty, null);
        drawer.Visibility = treeHidden ? Visibility.Collapsed : Visibility.Visible;
        drawerMoving = false;
        if (chartCanvas is not Canvas canvas) return;
        canvas.RenderTransform = Transform.Identity;
        Draw(canvas);
    }

    private void ResizeChart(Canvas canvas)
    {
        if (!ReferenceEquals(canvas, chartCanvas)) return;
        if (!drawerMoving) { Draw(canvas); return; }
        if (canvas.RenderTransform is not TranslateTransform offset)
            canvas.RenderTransform = offset = new TranslateTransform();
        offset.X = (canvas.ActualWidth - chartWidthBeforeSlide) / 2;
    }

    private sealed class FolderBranch(string path, int depth) : TreeViewItem
    {
        public string Path { get; } = path;
        public int Depth { get; } = depth;
        public Snapshot? Listing { get; set; }
        public bool Reading { get; set; }
    }

    private sealed record TreeFormat(string Sort, bool Reverse, Metric Metric, string Unit, int Precision);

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
            folderTree = new TreeView { BorderThickness = new Thickness(0) };
            AutomationProperties.SetName(folderTree, "Árvore de pastas");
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
        if (!ReferenceEquals(folderTree.Background, panel)) ApplyFolderTreeTheme(folderTree);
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
    }

    private void ApplyFolderTreeTheme(TreeView tree)
    {
        tree.Background = panel;
        tree.Foreground = foreground;
        tree.FontSize = 13 * preferences.TextScale;
        var resources = tree.Resources;
        resources[SystemColors.ControlTextBrushKey] = foreground;
        resources[SystemColors.WindowTextBrushKey] = foreground;
        resources[SystemColors.HighlightBrushKey] = accent;
        resources[SystemColors.HighlightTextBrushKey] = ContrastText(accent);
        resources[SystemColors.InactiveSelectionHighlightBrushKey] = surface;
        resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = foreground;
        resources[SystemColors.ControlBrushKey] = surface;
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
        var item = new FolderBranch(path, depth) { Header = TreeCaption(name, size), Tag = path };
        AutomationProperties.SetHelpText(item, "Abra a pasta com Enter ou clique duplo.");
        item.Items.Add("…");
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

    private static string TreeCaption(string name, string size) => size.Length == 0 ? name : $"{name}   {size}";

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
        item.Listing = listing;
        var existing = item.Items.OfType<FolderBranch>().ToDictionary(child => child.Path, StringComparer.Ordinal);
        item.Items.Clear();
        foreach (Entry entry in OrderEntries(listing.Folders))
        {
            string size = MeasureLabel(entry);
            if (existing.TryGetValue(entry.Path, out var branch)) branch.Header = TreeCaption(entry.Name, size);
            else branch = CreateFolderBranch(entry.Path, entry.Name, size, item.Depth + 1);
            item.Items.Add(branch);
        }
        foreach (Entry entry in OrderEntries(listing.Files)) item.Items.Add(TreeFile(entry));
        if (listing.Skipped > 0) item.Items.Add("Leitura parcial");
        if (item.Items.Count == 0) item.Items.Add("Pasta vazia");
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

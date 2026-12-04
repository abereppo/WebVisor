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
    private const double TreeWidth = 244;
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
    private Button? viewSelector;
    private bool focusViewSelector;

    private FrameworkElement NavigatorBar()
    {
        drawerMoving = false;
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Background = surface };
        treeToggle = null;
        if (settings is null && ViewMode != "Árvore")
        {
            treeToggle = AddButton(bar, "", ToggleTree);
            UpdateTreeToggle();
        }
        foreach (string name in new[] { "Arquivo", "Editar" })
        {
            var placeholder = AddButton(bar, name, () => { });
            placeholder.IsEnabled = false;
            placeholder.Foreground = muted;
        }
        return bar;
    }

    private FrameworkElement ViewMenu()
    {
        string label = ViewMode switch { "Colunas" => "Gráfico", "Árvore" => "Apenas árvore", "Mapa" => "Mapa", _ => "Teia" };
        var host = new StackPanel();
        var menu = new Popup { AllowsTransparency = true, Placement = PlacementMode.Bottom, StaysOpen = false };
        string captionText = ViewMode == "Árvore" ? label : $"Visualização em {label.ToLowerInvariant()}";
        var trigger = AddButton(host, $"{captionText}  ▾", () => menu.IsOpen = !menu.IsOpen);
        viewSelector = trigger;
        AutomationProperties.SetName(trigger, $"Visualização atual: {label}");
        menu.PlacementTarget = trigger;
        var choices = new StackPanel { Margin = new Thickness(4) };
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
        menu.Child = new Border { Child = choices, MinWidth = 165, Background = panel,
            BorderBrush = muted, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9) };
        menu.PopupAnimation = CanMove ? PopupAnimation.Slide : PopupAnimation.None;
        menu.Opened += (_, _) => { if (trigger.IsKeyboardFocused) ((Button)choices.Children[0]).Focus(); };
        choices.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            menu.IsOpen = false;
            trigger.Focus();
            e.Handled = true;
        };
        host.Unloaded += (_, _) => menu.IsOpen = false;
        host.Children.Add(menu);
        return host;
    }

    private Border TreeDrawer()
    {
        var pane = TreePane();
        pane.Width = TreeWidth;
        pane.HorizontalAlignment = HorizontalAlignment.Right;
        return new Border { Background = panel, Width = treeHidden ? 0 : TreeWidth, Child = pane,
            ClipToBounds = true, Visibility = treeHidden ? Visibility.Collapsed : Visibility.Visible };
    }

    private Border TreePane()
    {
        var layout = new DockPanel { Background = panel };
        var heading = Label("Pastas", 15, foreground, true);
        heading.Margin = new Thickness(14, 12, 8, 8);
        DockPanel.SetDock(heading, Dock.Top);
        layout.Children.Add(heading);
        var footer = Button("Configurações", () => { mapWork?.Cancel(); settings = "Aparência"; Render(); });
        footer.Margin = new Thickness(10, 8, 10, 10);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        treeSlot = new Border { Margin = new Thickness(7, 0, 7, 0) };
        layout.Children.Add(treeSlot);
        RefreshFolderTree();
        return new Border { Child = layout, Background = panel, CornerRadius = new CornerRadius(9), ClipToBounds = true };
    }

    private void UpdateTreeToggle()
    {
        if (treeToggle is null) return;
        string caption = treeHidden ? "Mostrar árvore" : "Recolher árvore";
        treeToggle.Content = treeHidden ? "▸" : "◂";
        treeToggle.ToolTip = caption;
        AutomationProperties.SetName(treeToggle, caption);
    }

    private void ToggleTree()
    {
        if (treeDrawer is not Border drawer) return;
        if (!treeHidden && folderTree?.IsKeyboardFocusWithin == true) treeToggle?.Focus();
        double start = drawer.Width;
        treeHidden = !treeHidden;
        UpdateTreeToggle();
        drawer.Visibility = Visibility.Visible;
        drawer.IsEnabled = !treeHidden;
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
        bool sameTree = treeReadVersion == version && folderTree is not null && current is not null && treeRoot is not null &&
            Storage.Allowed(treeRoot, preferences.Drives) && FindBranch(folderTree.Items, current) is not null;
        string? root = sameTree ? treeRoot : current;
        if (folderTree is null || root != treeRoot || treeReadVersion != version || treeFilter != filter ||
            !treeScopes.SequenceEqual(preferences.Drives))
        {
            folderTreeRead?.Cancel();
            folderTreeRead?.Dispose();
            folderTreeRead = new();
            treeRoot = root;
            treeFilter = filter;
            treeReadVersion = version;
            treeScopes = preferences.Drives.ToArray();
            folderTree = new TreeView { BorderThickness = new Thickness(0) };
            AutomationProperties.SetName(folderTree, "Árvore de pastas");
            VirtualizingPanel.SetIsVirtualizing(folderTree, true);
            VirtualizingPanel.SetVirtualizationMode(folderTree, VirtualizationMode.Recycling);
            ScrollViewer.SetCanContentScroll(folderTree, true);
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
                item.IsExpanded = true;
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
                if (item.Listing is not null) return;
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

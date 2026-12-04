using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace WherePath;

public sealed partial class Explorer
{
    private string sortBy = "Métrica";
    private bool reverseSort;
    private CancellationTokenSource? mapWork;
    private string? mapLocation;
    private Snapshot? mapBase;
    private Canvas? mapCanvas;
    private readonly Dictionary<string, Snapshot> mapChildren = [];
    private readonly SemaphoreSlim treeReads = new(2);
    private int treeDepth;
    private Snapshot? percentageBasis;
    private long currentBytes;

    private string MetricName() => preferences.Metric switch
    {
        Metric.Allocated => "Alocado", Metric.Files => "Arquivos", Metric.Percentage => "% do total", _ => "Tamanho"
    };

    private long Measure(Entry entry) => preferences.Metric switch
    {
        Metric.Allocated => entry.Allocated ?? 0,
        Metric.Files => entry.FileCount,
        Metric.Percentage => Percentage(entry),
        _ => entry.Size
    };

    private long Percentage(Entry entry)
    {
        if (snapshot is null) return 0;
        if (!ReferenceEquals(percentageBasis, snapshot))
        {
            percentageBasis = snapshot;
            currentBytes = snapshot.Files.Sum(e => e.Size) + snapshot.Folders.Sum(e => e.Size);
        }
        return currentBytes <= 0 ? 0 : (long)(entry.Size * 10_000d / currentBytes);
    }

    private string MeasureLabel(Entry entry)
    {
        if (preferences.Metric == Metric.Allocated && entry.Allocated is null) return entry.Complete ? "—" : "…";
        if (!entry.Complete && entry.Size == 0) return "…";
        return FormatMetric(Measure(entry)) + (!entry.Complete ? " · parcial" : "");
    }

    private string FormatMetric(long value) => preferences.Metric switch
    {
        Metric.Files => value.ToString("N0"),
        Metric.Percentage => $"{value / 100d:F1}%",
        _ => FormatBytes(value)
    };

    private string FormatBytes(long value)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int selectedUnit = Array.IndexOf(units, preferences.Unit);
        if (selectedUnit < 0)
        {
            selectedUnit = 0;
            while (selectedUnit < 4 && value >= Math.Pow(1024, selectedUnit + 1)) selectedUnit++;
        }
        return (value / Math.Pow(1024, selectedUnit)).ToString("N" + Math.Clamp(preferences.Precision, 0, 3)) + " " + units[selectedUnit];
    }

    private IEnumerable<Entry> OrderEntries(IEnumerable<Entry> items)
    {
        Func<Entry, IComparable> key = sortBy switch
        {
            "Nome" => entry => entry.Name,
            "Última alteração" => entry => entry.Modified,
            "Último acesso" => entry => entry.Accessed,
            "Arquivos" => entry => entry.FileCount,
            _ => entry => Measure(entry)
        };
        return (reverseSort ? items.OrderBy(key) : items.OrderByDescending(key)).ThenBy(entry => entry.Name);
    }

    private FrameworkElement DiskLegend()
    {
        var container = new WrapPanel();
        foreach (var (tone, text) in new[] { (comfortable, "Espaço confortável"), (low, "Pouco espaço"), (critical, "Espaço crítico") })
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 0) };
            item.Children.Add(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = tone, VerticalAlignment = VerticalAlignment.Center });
            item.Children.Add(Label(text, 11, muted));
            container.Children.Add(item);
        }
        return container;
    }

    private void DrawTree(Canvas canvas)
    {
        var tree = new TreeView
        {
            Width = canvas.ActualWidth - 16, Height = canvas.ActualHeight - 20,
            Background = surface, Foreground = foreground, BorderThickness = new Thickness(0), Padding = new Thickness(9)
        };
        AutomationProperties.SetName(tree, "Árvore de pastas");
        VirtualizingPanel.SetIsVirtualizing(tree, true);
        VirtualizingPanel.SetVirtualizationMode(tree, VirtualizationMode.Recycling);
        var root = new TreeViewItem { Header = CurrentName(), IsExpanded = true, Foreground = foreground };
        tree.Items.Add(root);
        if (current is null)
        {
            foreach (var volume in VisibleVolumes()) root.Items.Add(TreeFolder(volume.Path, volume.Name, volume.Total > 0 ? Storage.Format(volume.Used) : "—", 1));
        }
        else
        {
            foreach (Entry folder in OrderEntries(snapshot?.Folders ?? [])) root.Items.Add(TreeFolder(folder.Path, folder.Name, MeasureLabel(folder), 1));
            foreach (Entry file in OrderEntries(snapshot?.Files ?? [])) root.Items.Add(TreeFile(file));
            if (loading && root.Items.Count == 0) root.Items.Add(Label("Listando pastas…", 13, muted));
        }
        Put(canvas, tree, 8, 8);
    }

    private TreeViewItem TreeFolder(string path, string name, string size, int depth)
    {
        var item = new TreeViewItem { Header = $"{name}   {size}", Foreground = foreground, Tag = path };
        bool loaded = false;
        item.Items.Add("…");
        item.MouseDoubleClick += (_, e) =>
        {
            if (item.IsSelected) { e.Handled = true; _ = Navigate(path); }
        };
        item.Expanded += async (_, e) =>
        {
            if (e.OriginalSource != item || loaded) return;
            loaded = true;
            using var token = new CancellationTokenSource();
            void Stop(object sender, RoutedEventArgs args) => token.Cancel();
            item.Unloaded += Stop;
            bool entered = false;
            try
            {
                await treeReads.WaitAsync(token.Token);
                entered = true;
                var allowed = preferences.Drives.ToArray();
                ScanFilter selectedFilter = filter;
                var listing = await Task.Run(() => storage.Scan(path, allowed, selectedFilter, null, token.Token), token.Token);
                if (token.IsCancellationRequested) return;
                item.Items.Clear();
                foreach (var child in OrderEntries(listing.Folders)) item.Items.Add(TreeFolder(child.Path, child.Name, MeasureLabel(child), depth + 1));
                foreach (var file in OrderEntries(listing.Files)) item.Items.Add(TreeFile(file));
                if (listing.Skipped > 0) item.Items.Add(Label("Leitura parcial", 12, muted));
                if (item.Items.Count == 0) item.Items.Add(Label("Pasta vazia", 12, muted));
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (Storage.IsReadError(error) || error is ArgumentException
                or System.Text.RegularExpressions.RegexMatchTimeoutException)
            { item.Items.Clear(); item.Items.Add(Label("Pasta inacessível", 12, muted)); }
            finally { if (entered) treeReads.Release(); item.Unloaded -= Stop; }
        };
        item.ContextMenu = FileMenu(() => new Entry(path, name, true, 0));
        if (depth <= treeDepth)
            item.Loaded += (_, _) => { if (!loaded) item.IsExpanded = true; };
        return item;
    }

    private TreeViewItem TreeFile(Entry file)
    {
        var item = new TreeViewItem { Header = $"{file.Name}   {MeasureLabel(file)}", Foreground = foreground, Tag = file };
        item.Selected += (_, e) =>
        {
            if (e.OriginalSource == item) _ = SelectEntry(file);
        };
        item.ContextMenu = FileMenu(() => file);
        return item;
    }

    private sealed record Tile(string Name, long Weight, Brush Color, Action? Open, string Value, Entry? Entry = null);

    private void DrawTreemap(Canvas canvas)
    {
        mapCanvas = canvas;
        if (!ReferenceEquals(mapBase, snapshot) || mapLocation != current)
        {
            mapWork?.Cancel();
            mapBase = snapshot;
            mapLocation = current;
            mapChildren.Clear();
        }

        IEnumerable<Tile> source;
        if (current is null)
            source = VisibleVolumes().OrderByDescending(d => d.Used)
                .Select(d => new Tile(d.Name, Math.Max(1, d.Used), StatusColor(d.Status), () => _ = Navigate(d.Path),
                    d.Total > 0 ? Storage.Format(d.Used) : "—"));
        else
        {
            IEnumerable<Entry> entries = snapshot?.Folders ?? [];
            if (preferences.ShowTreemapFiles) entries = entries.Concat(snapshot?.Files ?? []);
            source = OrderEntries(entries).Select(e => new Tile(e.Name, Math.Max(1, Measure(e)), accent,
                () => { if (e.Folder) _ = Navigate(e.Path); else _ = SelectEntry(e); }, MeasureLabel(e), e));
        }
        var tiles = source.Take(Math.Clamp(preferences.TreemapLimit, 5, 100)).ToList();
        if (current is not null && preferences.ShowTreemapFree &&
            VisibleVolumes().FirstOrDefault(v => v.Path == current && v.Total > 0) is Volume drive && preferences.Metric is Metric.Logical or Metric.Allocated)
            tiles.Add(new("Espaço livre", Math.Max(1, drive.Free), panel, null, Storage.Format(drive.Free)));
        Put(canvas, Label("Mapa de armazenamento", 18, foreground, true), 17, 10);
        if (preferences.TreemapLegend) Put(canvas, current is null ? DiskLegend() :
            Label("Área proporcional à métrica selecionada", 12, muted), 14, canvas.ActualHeight - 30);
        if (tiles.Count == 0)
        {
            Put(canvas, Label(loading ? "Listando pastas…" : "Nenhum item para mostrar.", 14, muted), 17, 48);
            return;
        }
        var bounds = new Rect(18, 53, Math.Max(1, canvas.ActualWidth - 36), Math.Max(1, canvas.ActualHeight - 91));
        DrawTiles(canvas, tiles, 0, tiles.Count, bounds, false);
        if (preferences.TreemapDepth && !loading && snapshot is { Complete: true } && mapWork is null && mapChildren.Count == 0)
            _ = LoadTreemapChildren(tiles.Select(t => t.Entry).OfType<Entry>().Where(e => e.Folder).Take(8).ToArray());
    }

    private async Task LoadTreemapChildren(Entry[] folders)
    {
        if (folders.Length == 0) return;
        using var token = new CancellationTokenSource();
        mapWork = token;
        var parent = current;
        var allowed = preferences.Drives.ToArray();
        ScanFilter selectedFilter = filter;
        try
        {
            foreach (Entry folder in folders)
            {
                var child = await Task.Run(() => storage.Scan(folder.Path, allowed, selectedFilter, null, token.Token), token.Token);
                if (token.IsCancellationRequested || current != parent || !ReferenceEquals(mapWork, token)) return;
                mapChildren[folder.Path] = child;
            }
            if (!windowClosed && ViewMode == "Mapa" && mapCanvas is Canvas canvas && ReferenceEquals(chartCanvas, canvas)) Draw(canvas);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (Storage.IsReadError(e) || e is ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException) { }
        finally { if (ReferenceEquals(mapWork, token)) mapWork = null; }
    }

    private void DrawTiles(Canvas canvas, IReadOnlyList<Tile> tiles, int start, int length, Rect bounds, bool nested)
    {
        if (bounds.Width < 3 || bounds.Height < 3) return;
        if (length == 1)
        {
            var tile = tiles[start];
            Brush fill = tile.Color;
            if (preferences.TreemapRelief && fill is SolidColorBrush color)
                fill = new LinearGradientBrush(color.Color, Color.Multiply(color.Color, .65f), 75);
            var button = Button(preferences.ShowTreemapLabels && bounds.Width > 68 && bounds.Height > 35
                ? $"{tile.Name}\n{tile.Value}" : "", () => tile.Open?.Invoke());
            AutomationProperties.SetName(button, tile.Name);
            button.Background = fill;
            button.Foreground = tile.Color == panel ? foreground : Brushes.Black;
            button.Width = bounds.Width - 2;
            button.Height = bounds.Height - 2;
            button.Margin = new Thickness(0);
            button.ToolTip = $"{tile.Name}: {tile.Value}";
            button.Padding = new Thickness(3);
            button.Template = RoundedTemplate(3);
            button.ContentTemplate = CaptionTemplate(TextWrapping.Wrap);
            if (tile.Entry is not null)
            {
                button.ContextMenu = FileMenu(() => tile.Entry);
                if (preferences.EnableDragDrop) AttachFileDrag(button, tile.Entry.Path);
            }
            Put(canvas, button, bounds.X + 1, bounds.Y + 1);
            if (!nested && tile.Entry is Entry entry && mapChildren.TryGetValue(entry.Path, out var level) &&
                preferences.TreemapDepth && bounds.Width >= 115 && bounds.Height >= 85)
            {
                IEnumerable<Entry> childEntries = level.Folders;
                if (preferences.ShowTreemapFiles) childEntries = childEntries.Concat(level.Files);
                var children = childEntries.OrderByDescending(e => e.Size).Take(12)
                    .Select(e => new Tile(e.Name, Math.Max(1, e.Size), surface, () =>
                    { if (e.Folder) _ = Navigate(e.Path); else _ = SelectEntry(e); }, Storage.Format(e.Size), e)).ToArray();
                if (children.Length > 0)
                    DrawTiles(canvas, children, 0, children.Length,
                        new Rect(bounds.X + 5, bounds.Y + bounds.Height * .54, bounds.Width - 10, bounds.Height * .46 - 5), true);
            }
            if (nested) button.Foreground = foreground;
            return;
        }
        double total = 0, left = 0;
        for (int i = start; i < start + length; i++) total += tiles[i].Weight;
        int split = 0;
        do { left += tiles[start + split++].Weight; } while (split < length - 1 && left < total / 2);
        double share = Math.Clamp(left / total, .01, .99);
        Rect first, remainder;
        if (bounds.Width >= bounds.Height)
        {
            double cut = bounds.Width * share;
            first = new(bounds.X, bounds.Y, cut, bounds.Height);
            remainder = new(bounds.X + cut, bounds.Y, bounds.Width - cut, bounds.Height);
        }
        else
        {
            double cut = bounds.Height * share;
            first = new(bounds.X, bounds.Y, bounds.Width, cut);
            remainder = new(bounds.X, bounds.Y + cut, bounds.Width, bounds.Height - cut);
        }
        DrawTiles(canvas, tiles, start, split, first, nested);
        DrawTiles(canvas, tiles, start + split, length - split, remainder, nested);
    }

    private static void AttachFileDrag(Button button, string path)
    {
        if (RemoteSources.IsVirtual(path)) return;
        Point? start = null;
        button.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(button);
        button.PreviewMouseLeftButtonUp += (_, _) => start = null;
        button.PreviewMouseMove += (_, e) =>
        {
            if (start is not Point point || e.LeftButton != MouseButtonState.Pressed ||
                (e.GetPosition(button) - point).Length < SystemParameters.MinimumHorizontalDragDistance) return;
            start = null;
            DragDrop.DoDragDrop(button, new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy);
        };
    }
}

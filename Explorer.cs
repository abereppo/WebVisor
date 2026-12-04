using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace WherePath;

public sealed partial class Explorer : Window
{
    private readonly Storage storage;
    private readonly Preferences preferences;
    private readonly PreferenceStore store;
    private IReadOnlyList<Volume> knownDrives = [];
    private IReadOnlyList<Volume> portableDevices = [];
    private readonly DispatcherTimer drift = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly List<(TranslateTransform Offset, Line Line, Point Anchor)> floating = [];
    private readonly Stopwatch motion = new();
    private CancellationTokenSource? scan;
    private Snapshot? snapshot;
    private ScanFilter filter = new();
    private Grid? explorerBody;
    private Canvas? chartCanvas;
    private Border? chartHost;
    private TextBlock? partialNotice;
    private bool windowClosed;
    private Entry? selected;
    private Origin? selectedOrigin;
    private string? current;
    private string? settings;
    private string? saveError;
    private string? readError;
    private readonly SemaphoreSlim ownerReads = new(3);
    private bool loading;
    private bool animateNext;
    private Point? fromNode;
    private Brush background = Brushes.Black, panel = Brushes.Black, surface = Brushes.Black;
    private Brush foreground = Brushes.White, muted = Brushes.LightGray, accent = Brushes.DodgerBlue;
    private Brush comfortable = Brushes.DodgerBlue, low = Brushes.Gold, critical = Brushes.IndianRed;

    public Explorer(Storage storage, Preferences preferences, PreferenceStore store,
        Func<IReadOnlyList<Volume>>? drives = null) : this(storage, preferences, store, null, drives) { }

    internal Explorer(Storage storage, Preferences preferences, PreferenceStore store,
        StartupScanResult? startup, Func<IReadOnlyList<Volume>>? drives)
    {
        this.storage = storage;
        this.preferences = preferences;
        this.store = store;
        if (startup is not null)
        {
            current = startup.Path;
            snapshot = startup.Snapshot;
            preferences.Configured = true;
            if (!preferences.Drives.Any(path => Storage.SameTarget(path, startup.Path)))
                preferences.Drives.Add(startup.Path);
        }
        if (drives is not null) knownDrives = drives();
        Title = "WherePath";
        Width = 1264;
        Height = 784;
        MinWidth = 840;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            e.Effects = preferences.EnableDragDrop && e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            if (!preferences.EnableDragDrop || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } paths) return;
            string? path = Directory.Exists(paths[0]) ? paths[0] : Path.GetDirectoryName(paths[0]);
            if (path is not null) AuthorizeAndOpen(path);
            e.Handled = true;
        };
        drift.Tick += (_, _) => MoveNodes();
        Activated += (_, _) => UpdateMotion();
        Deactivated += (_, _) => drift.Stop();
        Closed += (_, _) =>
        {
            windowClosed = true;
            drift.Stop();
            StopGuideScroll();
            folderTreeRead?.Cancel();
            folderTreeRead?.Dispose();
            scan?.Cancel();
            mapWork?.Cancel();
            SystemEvents.UserPreferenceChanged -= SystemPreferenceChanged;
        };
        SystemEvents.UserPreferenceChanged += SystemPreferenceChanged;
        settings = preferences.Configured ? null : "Permissões";
        Render();
        if (drives is null) Loaded += async (_, _) => await RefreshVolumes();
    }

    private bool CanMove => preferences.Motion != "Reduzir" &&
        (preferences.Motion == "Ativar" || SystemParameters.ClientAreaAnimation);

    private void SystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs args) =>
        Dispatcher.InvokeAsync(() => { if (preferences.Theme == "Sistema" || preferences.Motion == "Sistema") Render(); });

    private static Brush Paint(string hex)
    {
        var result = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        result.Freeze();
        return result;
    }

    private void Palette()
    {
        string theme = preferences.Theme;
        if (theme == "Sistema")
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            theme = SystemParameters.HighContrast ? "Alto contraste" :
                key?.GetValue("AppsUseLightTheme") is 0 ? "Escuro" : "Claro";
        }
        string[] colors = theme switch
        {
            "Claro" => ["#FFFFFF", "#EDF2F8", "#F7F9FC", "#142238", "#475975", "#1756B6", "#805300", "#AD2438"],
            "Escuro" => ["#181818", "#252525", "#202020", "#F3F3F3", "#C1C1C1", "#8BB8FF", "#FFD180", "#FF9698"],
            "Alto contraste" => ["#000000", "#121212", "#000000", "#FFFFFF", "#FFFFFF", "#00E5FF", "#FFF200", "#FF315A"],
            _ => ["#101827", "#192538", "#111B2C", "#EFF5FF", "#A6B9D3", "#76AEFF", "#FFD180", "#FF9698"]
        };
        comfortable = Paint(colors[5]);
        background = Paint(Custom("Fundo", colors[0]));
        panel = Paint(colors[1]);
        surface = Paint(Custom("Fundo", colors[2]));
        foreground = Paint(Custom("Texto", colors[3]));
        muted = Paint(colors[4]);
        accent = Paint(Custom("Destaque", colors[5]));
        low = Paint(colors[6]);
        critical = Paint(colors[7]);
    }

    private string Custom(string key, string fallback) =>
        preferences.Colors.TryGetValue(preferences.Theme + "/" + key, out string? value) && IsHex(value) ? value : fallback;

    private static bool IsHex(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);

    private void Render()
    {
        if (windowClosed) return;
        drift.Stop();
        floating.Clear();
        StopGuideScroll();
        folderGuide = null;
        guideFolders = null;
        if (treeSlot is not null) treeSlot.Child = null;
        treeSlot = null;
        viewSelector = null;
        explorerBody = null;
        chartCanvas = null;
        chartHost = null;
        partialNotice = null;
        Palette();
        Background = background;
        var shell = new DockPanel();
        Content = shell;
        var menuBar = NavigatorBar();
        DockPanel.SetDock(menuBar, Dock.Top);
        shell.Children.Add(menuBar);
        if (settings is null)
        {
            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            treeDrawer = ViewMode == "Árvore" ? null : TreeDrawer();
            if (treeDrawer is not null) layout.Children.Add(treeDrawer);
            var explorer = ExplorerView();
            Grid.SetColumn(explorer, 1);
            layout.Children.Add(explorer);
            if (saveError is not null) AddSaveNotice(layout);
            shell.Children.Add(layout);
            if (focusViewSelector) viewSelector?.Focus();
            focusViewSelector = false;
            return;
        }
        treeDrawer = null;
        var settingsLayout = new Grid();
        settingsLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(185) });
        settingsLayout.ColumnDefinitions.Add(new ColumnDefinition());
        shell.Children.Add(settingsLayout);
        var sidebarShell = new DockPanel { Background = panel };
        settingsLayout.Children.Add(sidebarShell);
        var identity = Label("•  WherePath", 19, accent, true);
        identity.Margin = new Thickness(16, 13, 10, 15);
        DockPanel.SetDock(identity, Dock.Top);
        sidebarShell.Children.Add(identity);
        var footer = Button("Configurações", () => { mapWork?.Cancel(); settings = "Aparência"; Render(); });
        footer.Margin = new Thickness(12, 8, 12, 16);
        DockPanel.SetDock(footer, Dock.Bottom);
        sidebarShell.Children.Add(footer);
        var sidebar = Panel(panel, 12);
        sidebarShell.Children.Add(sidebar);
        AddButton(sidebar, "←  Explorador", () =>
        {
            if (!preferences.Configured) return;
            settings = null;
            Render();
        });
        sidebar.Children.Add(Label("Configurações", 15, foreground, true));
        foreach (string tab in new[] { "Aparência", "Acessibilidade", "Permissões" })
            AddButton(sidebar, tab, () => { settings = tab; Render(); }, settings == tab);
        var content = SettingsView(settings);
        Grid.SetColumn(content, 1);
        settingsLayout.Children.Add(content);
        if (saveError is not null) AddSaveNotice(settingsLayout);
    }

    private void AddSaveNotice(Grid layout)
    {
        var notice = Label(saveError!, 13, critical);
        notice.VerticalAlignment = VerticalAlignment.Bottom;
        notice.HorizontalAlignment = HorizontalAlignment.Right;
        notice.Background = panel;
        Grid.SetColumn(notice, 1);
        layout.Children.Add(notice);
    }

    private Brush StatusColor(int status) => status switch { 0 => comfortable, 1 => low, 2 => critical, _ => muted };

    private async Task RefreshVolumes()
    {
        knownDrives = await Task.Run(Storage.Drives);
        if (settings == "Permissões" || settings is null) Render();
        if (preferences.Drives.Any(path => path.StartsWith("mtp:", StringComparison.Ordinal)))
        {
            try { portableDevices = await storage.Remote.DiscoverDevices(); }
            catch (IOException) { }
            if (settings == "Permissões" || settings is null) Render();
        }
    }

    private IReadOnlyList<Volume> VisibleVolumes() => knownDrives.Concat(portableDevices)
        .Concat(preferences.Sources.Concat(preferences.PortableLabels.Keys)
            .Where(source => !portableDevices.Any(v => v.Path == source))
            .Select(source => new Volume(source, 0, 0, SourceName(source))))
        .Where(d => preferences.Drives.Any(path => Storage.SameTarget(path, d.Path)))
        .DistinctBy(d => Storage.TargetKey(d.Path)).ToArray();

    private string SourceName(string path) => RemoteSources.IsVirtual(path)
        ? portableDevices.FirstOrDefault(d => d.Path == path)?.Name ?? preferences.PortableLabels.GetValueOrDefault(path) ??
          (path.StartsWith("mtp:", StringComparison.OrdinalIgnoreCase) ? "Dispositivo MTP" : RemoteSources.Name(path))
        : Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;

    private async Task Navigate(string? path)
    {
        if (navigatorRoot is not null && (path is null || !Storage.Within(path, navigatorRoot))) navigatorRoot = null;
        scan?.Cancel();
        mapWork?.Cancel();
        current = path;
        snapshot = null;
        selected = null;
        selectedOrigin = null;
        readError = null;
        animateNext = true;
        if (path is null) { loading = false; Render(); return; }

        var next = new CancellationTokenSource();
        scan = next;
        loading = true;
        Render();
        try
        {
            string[] allowed = preferences.Drives.ToArray();
            ScanFilter activeFilter = filter;
            var result = await Task.Run(() => storage.Scan(path, allowed, activeFilter, update =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (windowClosed || next.IsCancellationRequested || !loading || !ReferenceEquals(scan, next)) return;
                    snapshot = update;
                    UpdateExplorer();
                }, DispatcherPriority.Background);
            }, next.Token), next.Token).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                if (windowClosed || next.IsCancellationRequested || !ReferenceEquals(scan, next)) return;
                snapshot = result;
                loading = false;
                UpdateExplorer();
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException) when (next.IsCancellationRequested) { }
        catch (Exception e) when (e is UnauthorizedAccessException or ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(scan, next)) return;
                loading = false;
                readError = e is System.Text.RegularExpressions.RegexMatchTimeoutException
                    ? "O filtro demorou demais. Tente uma expressão mais simples."
                    : "Não foi possível ler a pasta ou aplicar o filtro.";
                UpdateExplorer();
            });
        }
        finally
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(scan, next)) scan = null;
                next.Dispose();
            });
        }
    }

    private void Up()
    {
        if (current is not null && !AtNavigatorRoot(current)) _ = Navigate(ParentOf(current));
    }

    private string? ParentOf(string path)
    {
        string? parent = RemoteSources.IsVirtual(path) ? RemoteSources.Parent(path) : Directory.GetParent(path)?.FullName;
        return parent is not null && Storage.Allowed(parent, preferences.Drives) ? parent : null;
    }

    private void UpdateExplorer()
    {
        if (windowClosed || explorerBody is null || settings is not null) return;
        if (!drawerMoving && chartCanvas is not null) Draw(chartCanvas);
        RefreshFolderTree();
        RefreshFolderGuide();
        RefreshPartialNotice();
        RefreshDetails();
    }

    private void RefreshPartialNotice()
    {
        if (partialNotice is null) return;
        int skipped = snapshot?.Skipped ?? 0;
        partialNotice.Visibility = !loading && skipped > 0 ? Visibility.Visible : Visibility.Collapsed;
        partialNotice.Text = skipped == 1 ? "1 item ignorado. Tamanho parcial." : $"{skipped} itens ignorados. Tamanho parcial.";
    }

    private void RefreshDetails()
    {
        if (windowClosed || explorerBody is null || settings is not null) return;
        var previous = FindList(explorerBody);
        var oldScroll = previous is not null ? Descendants<ScrollViewer>(previous).FirstOrDefault() : null;
        double offset = oldScroll?.VerticalOffset ?? 0;
        bool restoreFocus = previous?.IsKeyboardFocusWithin == true;
        foreach (var element in explorerBody.Children.OfType<FrameworkElement>()
            .Where(e => !ReferenceEquals(e, chartHost)).ToArray())
            explorerBody.Children.Remove(element);
        AddDetails(explorerBody);
        if (offset > 0 || restoreFocus)
        {
            var replacement = FindList(explorerBody);
            if (replacement is not null)
            {
                replacement.Loaded += (_, _) =>
                {
                    Descendants<ScrollViewer>(replacement).FirstOrDefault()?.ScrollToVerticalOffset(offset);
                    if (restoreFocus) replacement.Focus();
                };
            }
        }
    }

    private static ListView? FindList(DependencyObject root) => Descendants<ListView>(root).FirstOrDefault();

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (T descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private Grid ExplorerView()
    {
        var view = new Grid { Margin = new Thickness(22) };
        view.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        view.RowDefinitions.Add(new RowDefinition());
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 14), LastChildFill = true };
        var modes = ViewMenu();
        modes.HorizontalAlignment = HorizontalAlignment.Left;
        var title = new StackPanel();
        var crumbs = new WrapPanel();
        AddButton(crumbs, "Este PC", () => _ = Navigate(null));
        if (current is not null)
        {
            var ancestors = new Stack<string>();
            for (string? item = current; item is not null; item = AtNavigatorRoot(item) ? null : ParentOf(item)) ancestors.Push(item);
            foreach (string item in ancestors)
            {
                crumbs.Children.Add(Label("›", 13, muted));
                var step = AddButton(crumbs, SourceName(item), () => _ = Navigate(item));
                step.MaxWidth = 160;
                step.ContentTemplate = CaptionTemplate(TextWrapping.NoWrap);
                step.ToolTip = item;
            }
        }
        title.Children.Add(crumbs);
        title.Children.Add(Label(CurrentName(), 30, foreground, true));
        header.Children.Add(title);
        var heading = new StackPanel();
        heading.Children.Add(modes);
        heading.Children.Add(header);
        heading.Children.Add(CommandBar());
        partialNotice = Label("", 13, muted);
        partialNotice.Margin = new Thickness(0, 0, 0, 8);
        heading.Children.Add(partialNotice);
        RefreshPartialNotice();
        view.Children.Add(heading);
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(preferences.Details ? 304 : 0) });
        if (ViewMode == "Mapa" && preferences.TreemapBottom)
        {
            body.ColumnDefinitions.Clear();
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(preferences.Details ? 1 : 0, GridUnitType.Star) });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
        }
        Grid.SetRow(body, 1);
        view.Children.Add(body);
        explorerBody = body;

        if (ViewMode == "Árvore")
        {
            chartHost = TreePane();
            body.Children.Add(chartHost);
            AddDetails(body);
            return view;
        }

        var canvas = new Canvas { ClipToBounds = true };
        AutomationProperties.SetName(canvas, "Área de visualização");
        var graphicCard = new Border { Background = surface, CornerRadius = new CornerRadius(14),
            Margin = new Thickness(0, 0, 12, 0), Child = canvas };
        chartCanvas = canvas;
        chartHost = graphicCard;
        canvas.SizeChanged += (_, _) => ResizeChart(canvas);
        if (body.RowDefinitions.Count > 0) Grid.SetRow(graphicCard, 1);
        body.Children.Add(graphicCard);
        AddDetails(body);
        return view;
    }

    private void AddDetails(Grid body)
    {
        if (!preferences.Details) return;
        var details = DetailPanel();
        if (body.RowDefinitions.Count == 0) Grid.SetColumn(details, 1);
        body.Children.Add(details);
    }

    private string CurrentName() => current is null ? "Unidades" : SourceName(current);

    private string ViewMode => preferences.View.Length == 0 ? preferences.Columns ? "Colunas" : "Teia" : preferences.View;

    private void SetMode(string view)
    {
        if (view != "Mapa") mapWork?.Cancel();
        preferences.View = view;
        preferences.Columns = view == "Colunas";
        Save();
        Render();
    }

    private FrameworkElement DetailPanel()
    {
        var root = new DockPanel();
        var top = Panel(Brushes.Transparent, 12);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        top.Children.Add(Label(current is null ? "Unidades selecionadas" : "Conteúdo da pasta", 18, foreground, true));
        if (loading)
        {
            string status = snapshot is null ? "Listando pastas…" :
                $"Calculando tamanhos · {snapshot.Measured}/{snapshot.Discovered} pastas";
            top.Children.Add(Label(status, 13, muted));
            AddButton(top, "Cancelar", () => { scan?.Cancel(); loading = false; readError = "Varredura cancelada. Resultados parciais."; UpdateExplorer(); });
        }
        else if (readError is not null) top.Children.Add(Label(readError, 13, muted));
        if (current is not null && !loading) AddButton(top, "Atualizar", () => { storage.Invalidate(); _ = Navigate(current); });
        if (selected is { Folder: false } file)
        {
            top.Children.Add(Label(file.Name, 15, foreground, true));
            top.Children.Add(Label($"Tamanho: {FormatBytes(file.Size)}", 13, muted));
            top.Children.Add(Label("Origem do download", 14, muted, true));
            if (selectedOrigin is not Origin origin) top.Children.Add(Label("Lendo metadados…", 13, muted));
            else
            {
                if (origin.Referrer is null && origin.Download is null) top.Children.Add(Label("Origem desconhecida", 13, muted));
                if (origin.Referrer is not null) OriginButton(top, "Página", origin.Referrer);
                if (origin.Download is not null) OriginButton(top, "Download", origin.Download);
            }
            if (!file.Path.StartsWith("mtp:", StringComparison.OrdinalIgnoreCase))
                AddButton(top, "Abrir arquivo", () => Open(file.Path));
        }

        var rows = current is null
            ? VisibleVolumes().Select(d => new Entry(d.Path, d.Name, true, d.Used)).ToArray()
            : OrderEntries((snapshot?.Folders ?? []).Concat(snapshot?.Files ?? [])).ToArray();
        var list = new ListView
        {
            Background = panel, Foreground = foreground, BorderThickness = new Thickness(0), Margin = new Thickness(10, 0, 10, 10),
            ItemsSource = rows.Select(e => new EntryRow(e, $"{(e.Folder ? "› " : "")}{e.Name}", MeasureLabel(e))).ToArray()
        };
        var columns = new GridView();
        columns.Columns.Add(new GridViewColumn { Header = "Nome", Width = 158, DisplayMemberBinding = new Binding(nameof(EntryRow.Label)) });
        columns.Columns.Add(new GridViewColumn { Header = MetricName(), Width = 100, DisplayMemberBinding = new Binding(nameof(EntryRow.Value)) });
        if (preferences.ShowMetadata)
        {
            columns.Columns.Add(new GridViewColumn { Header = "Alocado", Width = 85, DisplayMemberBinding = new Binding(nameof(EntryRow.Allocated)) });
            columns.Columns.Add(new GridViewColumn { Header = "Arquivos", Width = 70, DisplayMemberBinding = new Binding(nameof(EntryRow.Count)) });
            columns.Columns.Add(new GridViewColumn { Header = "Acesso", Width = 120, DisplayMemberBinding = new Binding(nameof(EntryRow.Accessed)) });
            columns.Columns.Add(new GridViewColumn { Header = "Modificado", Width = 120, DisplayMemberBinding = new Binding(nameof(EntryRow.Modified)) });
            columns.Columns.Add(new GridViewColumn { Header = "Proprietário", Width = 130, DisplayMemberBinding = new Binding(nameof(EntryRow.Owner)) });
        }
        var headingStyle = new Style(typeof(GridViewColumnHeader));
        headingStyle.Setters.Add(new Setter(BackgroundProperty, surface));
        headingStyle.Setters.Add(new Setter(ForegroundProperty, foreground));
        headingStyle.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0)));
        headingStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(5, 5, 4, 5)));
        columns.ColumnHeaderContainerStyle = headingStyle;
        list.View = columns;
        list.ItemContainerStyle = DetailItemStyle();
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(list, true);
        if (selected is not null)
            list.SelectedIndex = Array.FindIndex(rows, e => e.Path == selected.Path);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is EntryRow { Entry.Folder: false } row && row.Entry.Path != selected?.Path)
            {
                _ = SelectEntry(row.Entry);
            }
        };
        void OpenFolder()
        {
            if (list.SelectedItem is EntryRow { Entry.Folder: true } row) _ = Navigate(row.Entry.Path);
        }
        list.MouseDoubleClick += (_, _) => OpenFolder();
        list.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) OpenFolder(); };
        list.ContextMenu = FileMenu(() => (list.SelectedItem as EntryRow)?.Entry);
        root.Children.Add(list);
        return new Border { CornerRadius = new CornerRadius(14), Background = panel, Child = root };
    }

    private Style DetailItemStyle()
    {
        var template = new ControlTemplate(typeof(ListViewItem));
        var shell = new FrameworkElementFactory(typeof(Border));
        shell.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        shell.SetValue(Border.PaddingProperty, new Thickness(5, 4, 4, 4));
        shell.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        var content = new FrameworkElementFactory(typeof(GridViewRowPresenter));
        content.SetValue(GridViewRowPresenter.ColumnsProperty, new TemplateBindingExtension(GridView.ColumnCollectionProperty));
        content.SetValue(GridViewRowPresenter.ContentProperty, new TemplateBindingExtension(ContentControl.ContentProperty));
        shell.AppendChild(content);
        template.VisualTree = shell;
        var style = new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(TemplateProperty, template));
        style.Setters.Add(new Setter(ForegroundProperty, foreground));
        style.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
        if (preferences.ShowMetadata)
            style.Setters.Add(new EventSetter(LoadedEvent, new RoutedEventHandler(ResolveRowOwner)));
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(BackgroundProperty, surface));
        style.Triggers.Add(hover);
        var selection = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selection.Setters.Add(new Setter(BackgroundProperty, accent));
        selection.Setters.Add(new Setter(ForegroundProperty, ContrastText(accent)));
        style.Triggers.Add(selection);
        return style;
    }

    private async void ResolveRowOwner(object sender, RoutedEventArgs e)
    {
        if (sender is not ListViewItem { DataContext: EntryRow row } || row.OwnerRequested) return;
        row.OwnerRequested = true;
        await ownerReads.WaitAsync();
        try
        {
            if (windowClosed || sender is ListViewItem item && (!item.IsLoaded || !ReferenceEquals(item.DataContext, row))) return;
            string owner = await Task.Run(() => FileOwner(row.Entry.Path));
            if (!windowClosed) row.SetOwner(owner);
        }
        finally { ownerReads.Release(); }
    }

    private sealed record EntryRow(Entry Entry, string Label, string Value) : INotifyPropertyChanged
    {
        public string Allocated => Entry.Allocated is long size ? Storage.Format(size) : "—";
        public string Count => Entry.Complete ? Entry.FileCount.ToString("N0") : "…";
        public string Accessed => Date(Entry.Accessed);
        public string Modified => Date(Entry.Modified);
        public string Owner { get; private set; } = "—";
        public bool OwnerRequested { get; set; }
        public event PropertyChangedEventHandler? PropertyChanged;
        public void SetOwner(string name)
        {
            Owner = name;
            PropertyChanged?.Invoke(this, new(nameof(Owner)));
        }
        private static string Date(DateTime date) => date == default ? "—" : date.ToLocalTime().ToString("g");
    }

    private async Task SelectEntry(Entry entry)
    {
        selected = entry;
        selectedOrigin = null;
        RefreshDetails();
        string[] allowed = preferences.Drives.ToArray();
        var origin = await Task.Run(() => Storage.ReadOrigin(entry.Path, allowed));
        await Dispatcher.InvokeAsync(() =>
        {
            if (windowClosed || !ReferenceEquals(selected, entry)) return;
            selectedOrigin = origin;
            RefreshDetails();
        });
    }

    private void OriginButton(Panel parent, string role, Uri uri)
    {
        var button = AddButton(parent, $"{role}: {uri.IdnHost}", () => Open(uri.AbsoluteUri));
        button.ToolTip = uri.AbsoluteUri;
    }

    private void Open(string destination)
    {
        try { Process.Start(new ProcessStartInfo(destination) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { saveError = "Não foi possível abrir o item."; Render(); }
    }

    private record Mark(string Name, long Size, Brush Color, Action Open, string? Status = null, string? Caption = null);

    private void Draw(Canvas canvas)
    {
        if (canvas.ActualWidth < 100 || canvas.ActualHeight < 100) return;
        drift.Stop();
        floating.Clear();
        canvas.Children.Clear();
        if (ViewMode == "Mapa") { DrawTreemap(canvas); return; }
        var marks = current is null
            ? VisibleVolumes().OrderByDescending(d => d.Used)
                .Select(d => new Mark(d.Name, d.Used, StatusColor(d.Status),
                    () => _ = Navigate(d.Path), d.Total > 0 ? $"{Storage.Format(d.Free)} livres" : "Capacidade indisponível")).ToArray()
            : OrderEntries(snapshot?.Folders ?? []).Select(e => new Mark(e.Name, Measure(e), accent,
                () => _ = Navigate(e.Path), Caption: MeasureLabel(e))).ToArray();

        if (marks.Length == 0)
        {
            string message = loading ? "Calculando tamanhos…" : readError ??
                (current is null ? "Selecione unidades em Configurações › Permissões." : "Nenhuma subpasta.");
            Put(canvas, Label(message, 15, muted), 22, 25);
            if (current is not null && ViewMode == "Teia") DrawCenter(canvas);
            return;
        }
        if (ViewMode == "Colunas") DrawColumns(canvas, marks);
        else DrawWeb(canvas, marks);
        if (CanMove && animateNext)
            canvas.BeginAnimation(OpacityProperty, new DoubleAnimation(.72, 1, new Duration(TimeSpan.FromMilliseconds(225))));
        animateNext = false;
        UpdateMotion();
    }

    private void DrawCenter(Canvas canvas)
    {
        bool canGoUp = current is not null && !AtNavigatorRoot(current);
        string caption = current is null ? "Este PC" : canGoUp ? $"{CurrentName()}\n↑ Voltar" : CurrentName();
        var center = Button(caption, Up, true);
        center.Width = center.Height = 112;
        center.Template = RoundedTemplate(56);
        center.ContentTemplate = CaptionTemplate(TextWrapping.Wrap);
        center.Background = panel;
        center.Foreground = foreground;
        center.BorderBrush = accent;
        center.BorderThickness = new Thickness(1.5);
        center.ToolTip = current;
        center.IsEnabled = canGoUp;
        double x = canvas.ActualWidth / 2, y = canvas.ActualHeight * .48;
        Put(canvas, center, x - 56, y - 56);
        if (fromNode is Point origin && CanMove)
        {
            var offset = new TranslateTransform();
            center.RenderTransform = offset;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            offset.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(origin.X - x, 0, TimeSpan.FromMilliseconds(230)) { EasingFunction = ease });
            offset.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(origin.Y - y, 0, TimeSpan.FromMilliseconds(230)) { EasingFunction = ease });
        }
        fromNode = null;
    }

    private void DrawWeb(Canvas canvas, Mark[] marks)
    {
        const int limit = 20;
        int count = Math.Min(marks.Length, limit);
        double cx = canvas.ActualWidth / 2, cy = canvas.ActualHeight * .48;
        double radiusX = Math.Max(55, cx - 75), radiusY = Math.Max(45, cy - 72);
        double size = Math.Clamp(80 - count * 3.6, 20, 72);
        for (int i = 0; i < count; i++)
        {
            var mark = marks[i];
            double angle = .24 + i * 2 * Math.PI / count;
            double jitter = 1 - (i % 3) * .075;
            double x = cx + radiusX * Math.Cos(angle) * jitter;
            double y = cy + radiusY * Math.Sin(angle) * jitter;
            var line = new Line { X1 = cx, Y1 = cy, X2 = x, Y2 = y, Stroke = muted, StrokeThickness = 1, Opacity = .40 };
            canvas.Children.Add(line);
            var node = new StackPanel { Width = 122 };
            var dot = Button("", () => { fromNode = new Point(x, y); mark.Open(); });
            dot.Background = mark.Color;
            dot.ToolTip = mark.Name;
            dot.Width = dot.Height = size;
            dot.Template = RoundedTemplate(size / 2);
            dot.Margin = new Thickness(0);
            dot.HorizontalAlignment = HorizontalAlignment.Center;
            AutomationProperties.SetName(dot, mark.Name);
            node.Children.Add(dot);
            var info = Label($"{mark.Name}\n{mark.Caption ?? Storage.Format(mark.Size)}" +
                (preferences.StatusLabels && mark.Status is not null ? $" · {mark.Status}" : ""), 12, foreground);
            info.TextAlignment = TextAlignment.Center;
            info.TextTrimming = TextTrimming.CharacterEllipsis;
            info.TextWrapping = TextWrapping.NoWrap;
            info.ToolTip = mark.Name;
            node.Children.Add(info);
            var offset = new TranslateTransform();
            node.RenderTransform = offset;
            Put(canvas, node, x - 61, y - size / 2);
            floating.Add((offset, line, new Point(x, y)));
        }
        DrawCenter(canvas);
        if (marks.Length > count) Put(canvas, Label($"Mostrando {count} itens. Veja todos na lista.", 12, muted), 12, 3);
    }

    private void DrawColumns(Canvas canvas, Mark[] marks)
    {
        int count = Math.Min(marks.Length, 8);
        double width = canvas.ActualWidth, height = canvas.ActualHeight;
        double left = 54, right = width - 18, baseline = Math.Max(110, height - 96), top = 75;
        double range = Math.Max(24, baseline - top);
        double pitch = (right - left) / count;
        double max = Math.Max(1, marks.Take(count).Max(m => m.Size) * 1.15);
        Put(canvas, Label(current is null ? "Espaço ocupado por unidade" :
            preferences.Metric == Metric.Logical ? "Espaço ocupado por pasta" : MetricName() + " por pasta",
            18, foreground, true), 18, 12);
        for (int tick = 0; tick <= 4; tick++)
        {
            double y = baseline - tick * range / 4;
            canvas.Children.Add(new Line { X1 = left, X2 = right, Y1 = y, Y2 = y, Stroke = muted, Opacity = .24 });
            Put(canvas, Label(current is null ? Storage.Format((long)(max * tick / 4)) :
                FormatMetric((long)(max * tick / 4)), 10, muted), 3, y - 12);
        }
        for (int i = 0; i < count; i++)
        {
            var mark = marks[i];
            double x = left + pitch * i;
            double barHeight = Math.Max(3, mark.Size / max * range);
            var bar = Button("", mark.Open);
            bar.Background = mark.Color;
            bar.Width = Math.Min(82, pitch * .70);
            bar.Height = barHeight;
            bar.Template = RoundedTemplate(5);
            bar.ToolTip = $"{mark.Name}: {mark.Caption ?? Storage.Format(mark.Size)}";
            AutomationProperties.SetName(bar, mark.Name);
            Put(canvas, bar, x + (pitch - bar.Width) / 2, baseline - barHeight - 3);
            var value = Label(mark.Caption ?? Storage.Format(mark.Size), 11, foreground, true);
            value.Width = pitch;
            value.TextAlignment = TextAlignment.Center;
            Put(canvas, value, x, baseline - barHeight - 29);
            var caption = Label(mark.Name + (preferences.StatusLabels && mark.Status is not null ? "\n" + mark.Status : ""), 11, foreground);
            caption.Width = pitch;
            caption.TextAlignment = TextAlignment.Center;
            caption.TextWrapping = TextWrapping.NoWrap;
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            caption.ToolTip = mark.Name;
            Put(canvas, caption, x, baseline + 5);
        }
        if (current is null) Put(canvas, DiskLegend(), 12, height - 33);
        else Put(canvas, Label(marks.Length > count ? $"Mostrando {count} itens. Veja todos na lista." :
            "Selecione uma coluna para abrir a pasta.", 12, muted), 12, height - 29);
    }

    private void UpdateMotion()
    {
        if (IsActive && floating.Count > 0 && CanMove && preferences.Float)
        {
            if (!drift.IsEnabled) { motion.Restart(); drift.Start(); }
        }
        else drift.Stop();
    }

    private void MoveNodes()
    {
        double time = motion.Elapsed.TotalSeconds;
        for (int i = 0; i < floating.Count; i++)
        {
            var (offset, line, anchor) = floating[i];
            offset.X = Math.Sin(time * (.8 + (i % 4) * .07) + i * 1.7) * 5;
            offset.Y = Math.Sin(time * (.9 + (i % 3) * .06) + i * 2.3) * 4;
            line.X2 = anchor.X + offset.X;
            line.Y2 = anchor.Y + offset.Y;
        }
    }

    private CheckBox Check(string name, bool active) => new()
    {
        Content = name, IsChecked = active, Foreground = foreground,
        FontSize = 14 * preferences.TextScale, Margin = new Thickness(5, 10, 5, 10)
    };

    private void Change(Action action) { action(); Save(); Render(); }

    private void Save()
    {
        try { store.Save(preferences); saveError = null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { saveError = "As preferências desta sessão não puderam ser salvas."; }
    }

    private static StackPanel Panel(Brush color, double padding) => new() { Background = color, Margin = new Thickness(padding) };

    private TextBlock Label(string text, double size, Brush color, bool bold = false) => new()
    {
        Text = text, FontSize = size * preferences.TextScale, Foreground = color,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(3),
        TextWrapping = TextWrapping.Wrap
    };

    private Button AddButton(Panel parent, string text, Action action, bool active = false)
    {
        var button = Button(text, action, active);
        parent.Children.Add(button);
        return button;
    }

    private Button Button(string text, Action action, bool active = false)
    {
        var button = new Button
        {
            Content = text, Background = active ? accent : panel, Foreground = active ? ContrastText(accent) : foreground,
            FontSize = 13 * preferences.TextScale, Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(3), Cursor = System.Windows.Input.Cursors.Hand, BorderThickness = new Thickness(0),
            Template = RoundedTemplate(7), HorizontalContentAlignment = HorizontalAlignment.Center
        };
        button.Click += (_, _) => action();
        return button;
    }

    private static ControlTemplate RoundedTemplate(double radius)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(OpacityProperty, .82));
        template.Triggers.Add(hover);
        return template;
    }

    private static DataTemplate CaptionTemplate(TextWrapping wrapping)
    {
        var caption = new FrameworkElementFactory(typeof(TextBlock));
        caption.SetBinding(TextBlock.TextProperty, new Binding());
        caption.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        caption.SetValue(TextBlock.TextWrappingProperty, wrapping);
        caption.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
        caption.SetValue(FrameworkElement.MaxHeightProperty, 54d);
        return new DataTemplate { VisualTree = caption };
    }

    internal static Brush ContrastText(Brush fill)
    {
        if (fill is not SolidColorBrush brush) return Brushes.Black;
        static double Linear(byte channel)
        {
            double value = channel / 255d;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(brush.Color.R) + .7152 * Linear(brush.Color.G) +
            .0722 * Linear(brush.Color.B) > .179 ? Brushes.Black : Brushes.White;
    }

    private static DataTemplate ThemePreview(string theme)
    {
        string[] colors = theme switch
        {
            "Claro" => ["#FFFFFF", "#1756B6", "#AD2438"],
            "Escuro" => ["#181818", "#8BB8FF", "#FF9698"],
            "Alto contraste" => ["#000000", "#00E5FF", "#FF315A"],
            "Sistema" => ["#EDF2F8", "#1756B6", "#151F31"],
            _ => ["#111B2C", "#76AEFF", "#FF9698"]
        };
        var card = new FrameworkElementFactory(typeof(StackPanel));
        var strip = new FrameworkElementFactory(typeof(Border));
        strip.SetValue(Border.BackgroundProperty, Paint(colors[0]));
        strip.SetValue(Border.BorderBrushProperty, Paint("#62738B"));
        strip.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        strip.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        strip.SetValue(FrameworkElement.HeightProperty, 27d);
        strip.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 0, 5));
        var samples = new FrameworkElementFactory(typeof(StackPanel));
        samples.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        samples.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        samples.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        foreach (string color in colors.Skip(1))
        {
            var dot = new FrameworkElementFactory(typeof(Ellipse));
            dot.SetValue(Shape.FillProperty, Paint(color));
            dot.SetValue(FrameworkElement.WidthProperty, 10d);
            dot.SetValue(FrameworkElement.HeightProperty, 10d);
            dot.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 0, 4, 0));
            samples.AppendChild(dot);
        }
        strip.AppendChild(samples);
        card.AppendChild(strip);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding());
        name.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
        card.AppendChild(name);
        return new DataTemplate { VisualTree = card };
    }

    private static void Put(Canvas parent, UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        parent.Children.Add(element);
    }
}

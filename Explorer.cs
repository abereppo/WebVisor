using System.Diagnostics;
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

public sealed class Explorer : Window
{
    private readonly Storage storage;
    private readonly Preferences preferences;
    private readonly PreferenceStore store;
    private readonly Func<IReadOnlyList<Volume>> drives;
    private readonly DispatcherTimer drift = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly List<(TranslateTransform Offset, Line Line, Point Anchor)> floating = [];
    private readonly Stopwatch motion = new();
    private CancellationTokenSource? scan;
    private Snapshot? snapshot;
    private Entry? selected;
    private string? current;
    private string? settings;
    private string? saveError;
    private string? readError;
    private bool loading;
    private bool animateNext;
    private Point? fromNode;
    private Brush background = Brushes.Black, panel = Brushes.Black, surface = Brushes.Black;
    private Brush foreground = Brushes.White, muted = Brushes.LightGray, accent = Brushes.DodgerBlue;
    private Brush comfortable = Brushes.DodgerBlue, low = Brushes.Gold, critical = Brushes.IndianRed;

    public Explorer(Storage storage, Preferences preferences, PreferenceStore store,
        Func<IReadOnlyList<Volume>>? drives = null)
    {
        this.storage = storage;
        this.preferences = preferences;
        this.store = store;
        this.drives = drives ?? Storage.Drives;
        Title = "WherePath";
        Width = 1264;
        Height = 784;
        MinWidth = 840;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        drift.Tick += (_, _) => MoveNodes();
        Activated += (_, _) => UpdateMotion();
        Deactivated += (_, _) => drift.Stop();
        Closed += (_, _) => { drift.Stop(); scan?.Cancel(); SystemEvents.UserPreferenceChanged -= SystemPreferenceChanged; };
        SystemEvents.UserPreferenceChanged += SystemPreferenceChanged;
        settings = preferences.Configured ? null : "Permissões";
        Render();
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
        drift.Stop();
        floating.Clear();
        Palette();
        Background = background;
        var shell = new Grid();
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(185) });
        shell.ColumnDefinitions.Add(new ColumnDefinition());
        Content = shell;
        var sidebar = Panel(panel, 16);
        shell.Children.Add(sidebar);
        sidebar.Children.Add(Label("WherePath", 22, accent, true));
        AddButton(sidebar, "Explorador", () =>
        {
            if (!preferences.Configured) return;
            settings = null;
            Render();
        });
        AddButton(sidebar, "Configurações", () => { settings = "Aparência"; Render(); });
        if (settings is not null)
        {
            foreach (string tab in new[] { "Aparência", "Acessibilidade", "Permissões" })
                AddButton(sidebar, tab, () => { settings = tab; Render(); }, settings == tab);
        }
        else
        {
            sidebar.Children.Add(Label("Unidades", 13, muted, true));
            foreach (var drive in VisibleVolumes()) AddButton(sidebar, drive.Name, () => _ = Navigate(drive.Path));
        }
        var content = settings is not null ? SettingsView(settings) : ExplorerView();
        Grid.SetColumn(content, 1);
        shell.Children.Add(content);
        if (saveError is not null)
        {
            var notification = Label(saveError, 13, critical);
            notification.VerticalAlignment = VerticalAlignment.Bottom;
            notification.HorizontalAlignment = HorizontalAlignment.Right;
            notification.Background = panel;
            Grid.SetColumn(notification, 1);
            shell.Children.Add(notification);
        }
    }

    private IReadOnlyList<Volume> VisibleVolumes() => drives()
        .Where(d => preferences.Drives.Contains(d.Path, StringComparer.OrdinalIgnoreCase)).ToArray();

    private async Task Navigate(string? path)
    {
        scan?.Cancel();
        current = path;
        snapshot = null;
        selected = null;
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
            var result = await Task.Run(() => storage.Scan(path, allowed, next.Token), next.Token).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                if (next.IsCancellationRequested || !ReferenceEquals(scan, next)) return;
                snapshot = result;
                loading = false;
                Render();
            });
        }
        catch (OperationCanceledException) when (next.IsCancellationRequested) { }
        catch (UnauthorizedAccessException)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(scan, next)) return;
                loading = false;
                readError = "A pasta está inacessível, redirecionada ou fora das unidades selecionadas.";
                Render();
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
        if (current is not null) _ = Navigate(Directory.GetParent(current)?.FullName);
    }

    private Grid ExplorerView()
    {
        var view = new Grid { Margin = new Thickness(22) };
        view.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        view.RowDefinitions.Add(new RowDefinition());
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 14), LastChildFill = true };
        var modes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        DockPanel.SetDock(modes, Dock.Right);
        header.Children.Add(modes);
        AddButton(modes, "Teia", () => SetMode(false), !preferences.Columns);
        AddButton(modes, "Colunas", () => SetMode(true), preferences.Columns);
        var title = new StackPanel();
        var crumbs = new WrapPanel();
        AddButton(crumbs, "Este PC", () => _ = Navigate(null));
        if (current is not null)
        {
            var ancestors = new Stack<DirectoryInfo>();
            for (var item = new DirectoryInfo(current); item is not null; item = item.Parent) ancestors.Push(item);
            foreach (var item in ancestors)
            {
                crumbs.Children.Add(Label("›", 13, muted));
                var step = AddButton(crumbs, item.Name, () => _ = Navigate(item.FullName));
                step.MaxWidth = 160;
                step.ContentTemplate = CaptionTemplate(TextWrapping.NoWrap);
                step.ToolTip = item.FullName;
            }
        }
        title.Children.Add(crumbs);
        title.Children.Add(Label(CurrentName(), 30, foreground, true));
        header.Children.Add(title);
        view.Children.Add(header);
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(275) });
        Grid.SetRow(body, 1);
        view.Children.Add(body);

        var canvas = new Canvas { Background = surface, ClipToBounds = true, Margin = new Thickness(0, 0, 12, 0) };
        canvas.SizeChanged += (_, _) => Draw(canvas);
        body.Children.Add(canvas);
        var details = DetailPanel();
        Grid.SetColumn(details, 1);
        body.Children.Add(details);
        return view;
    }

    private string CurrentName() => current is null ? "Unidades" :
        Path.GetFileName(Path.TrimEndingDirectorySeparator(current)) is { Length: > 0 } name ? name : new DirectoryInfo(current).Name;

    private void SetMode(bool columns)
    {
        preferences.Columns = columns;
        Save();
        Render();
    }

    private FrameworkElement DetailPanel()
    {
        var root = new DockPanel { Background = panel };
        var top = Panel(panel, 12);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        top.Children.Add(Label(current is null ? "Unidades selecionadas" : "Conteúdo da pasta", 18, foreground, true));
        if (loading)
        {
            top.Children.Add(Label("Calculando tamanhos…", 13, muted));
            AddButton(top, "Cancelar", () => { scan?.Cancel(); loading = false; readError = "Varredura cancelada."; Render(); });
        }
        else if (readError is not null) top.Children.Add(Label(readError, 13, muted));
        else if (snapshot?.Skipped > 0) top.Children.Add(Label($"{snapshot.Skipped} itens ignorados. Tamanho parcial.", 13, muted));
        if (current is not null && !loading) AddButton(top, "Atualizar", () => _ = Navigate(current));
        if (selected is { Folder: false } file)
        {
            top.Children.Add(Label(file.Name, 15, foreground, true));
            top.Children.Add(Label("Origem do download", 14, muted, true));
            var origin = Storage.ReadOrigin(file.Path);
            if (origin.Referrer is null && origin.Download is null) top.Children.Add(Label("Origem desconhecida", 13, muted));
            if (origin.Referrer is not null) OriginButton(top, "Página", origin.Referrer);
            if (origin.Download is not null) OriginButton(top, "Download", origin.Download);
            AddButton(top, "Abrir arquivo", () => Open(file.Path));
        }

        var rows = current is null
            ? VisibleVolumes().Select(d => new Entry(d.Path, d.Name, true, d.Used)).ToArray()
            : (snapshot?.Folders ?? []).Concat(snapshot?.Files ?? []).ToArray();
        var list = new ListBox
        {
            Background = panel, Foreground = foreground, BorderThickness = new Thickness(0), Margin = new Thickness(10, 0, 10, 10),
            DisplayMemberPath = nameof(EntryRow.Label),
            ItemsSource = rows.Select(e => new EntryRow(e, $"{(e.Folder ? "› " : "")}{e.Name}   {Storage.Format(e.Size)}")).ToArray()
        };
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(list, true);
        if (selected is not null)
            list.SelectedIndex = Array.FindIndex(rows, e => e.Path == selected.Path);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is EntryRow { Entry.Folder: false } row && row.Entry.Path != selected?.Path)
            {
                selected = row.Entry;
                Render();
            }
        };
        void OpenFolder()
        {
            if (list.SelectedItem is EntryRow { Entry.Folder: true } row) _ = Navigate(row.Entry.Path);
        }
        list.MouseDoubleClick += (_, _) => OpenFolder();
        list.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) OpenFolder(); };
        root.Children.Add(list);
        return root;
    }

    private record EntryRow(Entry Entry, string Label);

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

    private record Mark(string Name, long Size, Brush Color, Action Open, string? Status = null);

    private void Draw(Canvas canvas)
    {
        if (canvas.ActualWidth < 100 || canvas.ActualHeight < 100) return;
        drift.Stop();
        floating.Clear();
        canvas.Children.Clear();
        var marks = current is null
            ? VisibleVolumes().OrderByDescending(d => d.Used)
                .Select(d => new Mark(d.Name, d.Used, d.Status switch { 1 => low, 2 => critical, _ => comfortable },
                    () => _ = Navigate(d.Path), $"{Storage.Format(d.Free)} livres")).ToArray()
            : (snapshot?.Folders ?? []).Select(e => new Mark(e.Name, e.Size, accent, () => _ = Navigate(e.Path))).ToArray();

        if (loading || marks.Length == 0)
        {
            string message = loading ? "Calculando tamanhos…" : readError ??
                (current is null ? "Selecione unidades em Configurações › Permissões." : "Nenhuma subpasta.");
            Put(canvas, Label(message, 15, muted), 22, 25);
            if (current is not null && !preferences.Columns) DrawCenter(canvas);
            return;
        }
        if (preferences.Columns) DrawColumns(canvas, marks);
        else DrawWeb(canvas, marks);
        if (CanMove && animateNext)
            canvas.BeginAnimation(OpacityProperty, new DoubleAnimation(.72, 1, new Duration(TimeSpan.FromMilliseconds(225))));
        animateNext = false;
        UpdateMotion();
    }

    private void DrawCenter(Canvas canvas)
    {
        var center = Button(current is null ? "Este PC" : $"{CurrentName()}\n↑ Voltar", Up, true);
        center.Width = center.Height = 112;
        center.Template = RoundedTemplate(56);
        center.ContentTemplate = CaptionTemplate(TextWrapping.Wrap);
        center.ToolTip = current;
        center.IsEnabled = current is not null;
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
            var info = Label($"{mark.Name}\n{Storage.Format(mark.Size)}" +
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
        Put(canvas, Label(current is null ? "Espaço ocupado por unidade" : "Espaço ocupado por pasta", 18, foreground, true), 18, 12);
        for (int tick = 0; tick <= 4; tick++)
        {
            double y = baseline - tick * range / 4;
            canvas.Children.Add(new Line { X1 = left, X2 = right, Y1 = y, Y2 = y, Stroke = muted, Opacity = .24 });
            Put(canvas, Label(Storage.Format((long)(max * tick / 4)), 10, muted), 3, y - 12);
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
            bar.ToolTip = $"{mark.Name}: {Storage.Format(mark.Size)}";
            AutomationProperties.SetName(bar, mark.Name);
            Put(canvas, bar, x + (pitch - bar.Width) / 2, baseline - barHeight - 3);
            var value = Label(Storage.Format(mark.Size), 11, foreground, true);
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
        string hint = marks.Length > count ? $"Mostrando {count} itens. Veja todos na lista."
            : current is null ? "A cor indica espaço livre: confortável, baixo ou crítico."
            : "Selecione uma coluna para abrir a pasta.";
        Put(canvas, Label(hint, 12, muted), 12, height - 29);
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

    private FrameworkElement SettingsView(string tab)
    {
        var content = Panel(background, 24);
        content.Children.Add(Label(tab, 31, foreground, true));
        if (tab == "Permissões")
        {
            content.Children.Add(Label(preferences.Configured ? "Unidades visíveis" : "Escolha os discos que o WherePath pode ler", 17, foreground, true));
            var selection = new HashSet<string>(preferences.Drives, StringComparer.OrdinalIgnoreCase);
            var volumes = drives();
            if (volumes.Count == 0) content.Children.Add(Label("Nenhuma unidade local disponível.", 14, muted));
            foreach (var volume in volumes)
            {
                var check = Check($"{volume.Name}   {Storage.Format(volume.Free)} livres", selection.Contains(volume.Path));
                check.Checked += (_, _) => selection.Add(volume.Path);
                check.Unchecked += (_, _) => selection.Remove(volume.Path);
                content.Children.Add(check);
            }
            AddButton(content, preferences.Configured ? "Aplicar permissões" : "Continuar", () =>
            {
                preferences.Drives = selection.ToList();
                preferences.Configured = true;
                Save();
                settings = null;
                if (current is not null && !Storage.Allowed(current, selection)) _ = Navigate(null);
                else Render();
            }, true);
        }
        else if (tab == "Acessibilidade")
        {
            content.Children.Add(Label("Leitura", 18, foreground, true));
            Selector(content, "Tamanho do texto", ["100%", "115%", "130%"],
                preferences.TextScale >= 1.3 ? "130%" : preferences.TextScale >= 1.15 ? "115%" : "100%",
                choice => Change(() => preferences.TextScale = double.Parse(choice.TrimEnd('%')) / 100));
            SettingCheck(content, "Indicadores textuais de espaço livre", preferences.StatusLabels,
                active => preferences.StatusLabels = active);
            content.Children.Add(Label("Movimento", 18, foreground, true));
            Selector(content, "Reduzir movimento", ["Sistema", "Reduzir", "Ativar"], preferences.Motion,
                value => Change(() => preferences.Motion = value));
            SettingCheck(content, "Movimento dos nós periféricos", preferences.Float, active => preferences.Float = active);
        }
        else
        {
            content.Children.Add(Label("Tema", 18, foreground, true));
            var themes = new WrapPanel();
            content.Children.Add(themes);
            foreach (string theme in new[] { "WherePath", "Escuro", "Claro", "Alto contraste", "Sistema" })
            {
                var tile = AddButton(themes, theme, () => Change(() => preferences.Theme = theme), preferences.Theme == theme);
                tile.MinWidth = 112;
                tile.ContentTemplate = ThemePreview(theme);
            }
            content.Children.Add(Label("Personalização", 18, foreground, true));
            ColorEditor(content, "Fundo", "Fundo principal", background);
            ColorEditor(content, "Destaque", "Destaques e links", accent);
            ColorEditor(content, "Texto", "Texto principal", foreground);
            AddButton(content, "Restaurar cores do tema", () => Change(() =>
            {
                foreach (string part in new[] { "Fundo", "Destaque", "Texto" }) preferences.Colors.Remove(preferences.Theme + "/" + part);
            }));
        }
        return new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private void ColorEditor(Panel parent, string part, string name, Brush brush)
    {
        var row = new DockPanel { Background = panel, Margin = new Thickness(0, 4, 0, 4) };
        parent.Children.Add(row);
        var field = new TextBox
        {
            Width = 107, Margin = new Thickness(6), VerticalContentAlignment = VerticalAlignment.Center
        };
        field.Text = "#" + brush.ToString()[^6..];
        AutomationProperties.SetName(field, name);
        var apply = Button("Aplicar", () =>
        {
            string color = field.Text.Trim();
            if (!IsHex(color)) { field.ToolTip = "Use #RRGGBB"; field.BorderBrush = critical; return; }
            Change(() => preferences.Colors[preferences.Theme + "/" + part] = color);
        });
        DockPanel.SetDock(apply, Dock.Right); row.Children.Add(apply);
        DockPanel.SetDock(field, Dock.Right); row.Children.Add(field);
        row.Children.Add(Label(name, 14, foreground));
    }

    private void Selector(Panel parent, string name, string[] options, string currentValue, Action<string> changed)
    {
        parent.Children.Add(Label(name, 14, muted));
        var combo = new ComboBox { ItemsSource = options, SelectedItem = currentValue, Width = 180,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4) };
        AutomationProperties.SetName(combo, name);
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is string value) changed(value); };
        parent.Children.Add(combo);
    }

    private void SettingCheck(Panel parent, string name, bool active, Action<bool> changed)
    {
        var check = Check(name, active);
        check.Checked += (_, _) => Change(() => changed(true));
        check.Unchecked += (_, _) => Change(() => changed(false));
        parent.Children.Add(check);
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
            Content = text, Background = active ? accent : panel, Foreground = active ? Brushes.Black : foreground,
            FontSize = 13 * preferences.TextScale, Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(3), Cursor = System.Windows.Input.Cursors.Hand, BorderThickness = new Thickness(0),
            Template = RoundedTemplate(7)
        };
        button.Click += (_, _) => action();
        return button;
    }

    private static ControlTemplate RoundedTemplate(double radius)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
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

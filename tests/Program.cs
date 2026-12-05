using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WherePath;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string workspace = Directory.CreateTempSubdirectory("WherePath-check-").FullName;
        string path = Directory.CreateDirectory(Path.Combine(workspace, "Downloads")).FullName;
        string child = Directory.CreateDirectory(Path.Combine(path, "Subpasta")).FullName;
        string download = Path.Combine(path, "download.pdf");
        string root = Path.GetPathRoot(path)!;
        File.WriteAllBytes(download, new byte[128]);
        File.WriteAllBytes(Path.Combine(child, "nested.txt"), new byte[2048]);
        File.WriteAllText(download + ":Zone.Identifier",
            "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://cdn.example.org/report.pdf\r\nReferrerUrl=https://example.org/reports\r\n");
        var storage = new Storage();
        string settingsPath = Path.Combine(path, "preferences.json");
        var store = new PreferenceStore(settingsPath);
        var prefs = new Preferences { Float = false, Motion = "Ativar" };
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Explorer? window = null;
        try
        {
            try { storage.Scan(path, [], default); throw new InvalidOperationException("Leitura fora da seleção."); }
            catch (UnauthorizedAccessException) { }
            var snapshot = storage.Scan(path, [root], default);
            Require(snapshot.Folders.Count == 1 && snapshot.Folders[0].Size == 2048 &&
                snapshot.Files.Single().Size == 128 && snapshot.Skipped == 0, "Tamanho dos filhos");
            string junction = Path.Combine(path, "PastaRedirecionada");
            using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c mklink /J PastaRedirecionada Subpasta")
            {
                WorkingDirectory = path, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true
            })!)
            {
                Require(mklink.WaitForExit(5000) && mklink.ExitCode == 0, "Criação de junction de teste");
            }
            try
            {
                Require(storage.Scan(path, [root], default).Skipped == 1, "Ignora junction durante a enumeração");
                try { storage.Scan(junction, [root], default); throw new InvalidOperationException("Junction aberta diretamente."); }
                catch (UnauthorizedAccessException) { }
                var guard = typeof(Explorer).GetMethod("RequireUnusedDestination", BindingFlags.Static | BindingFlags.NonPublic)!;
                try { guard.Invoke(null, [junction]); throw new InvalidOperationException("Transferência aceitou destino redirecionado."); }
                catch (TargetInvocationException error) when (error.InnerException is IOException) { }
                Console.WriteLine("PASS WP-28 destino redirecionado recusado");
            }
            finally { Directory.Delete(junction); }
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                try { storage.Scan(path, [root], cancel.Token); throw new InvalidOperationException("Sem cancelamento."); }
                catch (OperationCanceledException) { }
            }
            Console.WriteLine("PASS ALFA-02");
            var origin = Storage.ReadOrigin(download);
            Require(origin.Download?.Host == "cdn.example.org" && origin.Referrer?.AbsolutePath == "/reports", "Origem e referência");
            Require(Storage.ReadOrigin(Path.Combine(child, "nested.txt")) == new Origin(null, null), "Origem ausente");
            File.WriteAllText(download + ":Zone.Identifier", "HostUrl=file:///C:/local.exe");
            Require(Storage.ReadOrigin(download).Download is null, "Esquema local excluído");
            File.WriteAllText(download + ":Zone.Identifier",
                "[ZoneTransfer]\r\nHostUrl=https://cdn.example.org/report.pdf\r\nReferrerUrl=https://example.org/reports\r\n");
            string checks = Directory.CreateDirectory(Path.Combine(workspace, "Verificações")).FullName;
            Motor020(checks, path, root, download);
            WebDav020().GetAwaiter().GetResult();
            StartupChecks(checks, args);
            NavigatorSources(checks);
            WebChecks(checks, args);

            window = new Explorer(storage, prefs, store,
                () => [new(root, 256L << 30, 18L << 30), new("Z:\\", 1000L << 30, 448L << 30)]);
            window.Show();
            Pump();
            Require(Find<TextBlock>(window, x => x.Text == "Escolha os discos que o WherePath pode ler") != null,
                "Primeira abertura pede escolha");
            var first = Find<CheckBox>(window, x => x.Content is string s && s.StartsWith($"Disco {root.TrimEnd('\\')}"));
            Require(first.IsChecked == false, "Nenhuma unidade é pré-selecionada");
            first.IsChecked = true;
            Click(window, "Continuar");
            Require(store.Load().Drives.SequenceEqual([root]) && store.Load().Configured, "Seleção explícita persistida");
            Capture(window, args, "teia-unidades");
            ChooseView(window, "Gráfico");
            Capture(window, args, "colunas-unidades");
            ChooseView(window, "Teia");
            Console.WriteLine("PASS ALFA-01");
            var navigate = typeof(Explorer).GetMethod("Navigate", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var opening = (Task)navigate.Invoke(window, [path])!;
            WaitFor(() => opening.IsCompleted);
            opening.GetAwaiter().GetResult();
            WaitFor(() => Elements<Button>(window).Any(b => AutomationProperties.GetName(b) == "Subpasta"));
            string folderTitle = Path.GetFileName(path);
            Require(Elements<TextBlock>(window).Any(t => t.Text == folderTitle), "Título da pasta");
            var list = Elements<ListView>(window).Single();
            list.SelectedItem = list.Items.Cast<object>().Single(item => item.ToString()!.Contains("download.pdf"));
            Pump();
            WaitFor(() => Elements<Button>(window).Any(b => Equals(b.Content, "Página: example.org")));
            Require(Elements<Button>(window).Any(b => Equals(b.Content, "Página: example.org")) &&
                Elements<Button>(window).Any(b => Equals(b.Content, "Download: cdn.example.org")), "Detalhes de origem na interface");
            Console.WriteLine("PASS ALFA-03");
            Console.WriteLine("PASS WP-32");
            Capture(window, args, "teia");
            var tree = Elements<TreeView>(window).Single();
            var rootItem = (TreeViewItem)tree.Items[0];
            var branch = rootItem.Items.OfType<TreeViewItem>().Single(item => Equals(item.Tag, child));
            branch.IsExpanded = true;
            WaitFor(() => branch.Items.OfType<TreeViewItem>().Any(item => item.Header?.ToString()?.Contains("nested.txt") == true));
            Require(!Find<Button>(window, b => Equals(b.Content, "Arquivo")).IsEnabled &&
                !Find<Button>(window, b => Equals(b.Content, "Editar")).IsEnabled, "Menus superiores aguardam ações");
            ChooseView(window, "Gráfico");
            Console.WriteLine("PASS MODO-MENU");
            Require(Elements<TextBlock>(window).Any(t => t.Text == folderTitle) &&
                Elements<TextBlock>(window).Any(t => t.Text == "Espaço ocupado por pasta") &&
                Elements<ListView>(window).Single().Items.Count >= 2 &&
                Elements<Button>(window).Any(b => Equals(b.Content, "Página: example.org")), "Colunas mantêm pasta, lista e detalhes");
            Capture(window, args, "colunas");
            Console.WriteLine("PASS WP-20");
            var graphic = Find<Canvas>(window, c => AutomationProperties.GetName(c) == "Área de visualização");
            var drawer = Find<Border>(window, border => AutomationProperties.GetName(border) == "Painel da árvore");
            double expandedWidth = graphic.ActualWidth;
            Find<Button>(window, b => AutomationProperties.GetName(b) == "Recolher árvore")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(tree.IsVisible && drawer.HasAnimatedProperties,
                "Painel começa a recolher com animação de largura");
            WaitFor(() => !tree.IsVisible && graphic.ActualWidth > expandedWidth + 200);
            Find<Button>(window, b => AutomationProperties.GetName(b) == "Mostrar árvore")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(drawer.HasAnimatedProperties,
                "Painel começa a reabrir com animação de largura");
            WaitFor(() => tree.IsVisible && Math.Abs(graphic.ActualWidth - expandedWidth) < 1);
            Require(branch.IsExpanded, "Fechar e reabrir preservam a expansão");
            ChooseView(window, "Apenas árvore");
            Require(ReferenceEquals(Elements<TreeView>(window).Single(), tree) && branch.IsExpanded &&
                tree.ActualWidth > 450 && !Elements<Canvas>(window).Any(c => AutomationProperties.GetName(c) == "Área de visualização") &&
                Elements<TextBlock>(window).Any(t => t.Text == folderTitle), "Apenas árvore amplia a árvore e mantém a pasta e a expansão");
            Console.WriteLine("PASS MODO-ARVORE");
            Capture(window, args, "arvore");
            var more = Find<Button>(window, b => Equals(b.Content, "Mais"));
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            more.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Mapa de armazenamento"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            more.ContextMenu.IsOpen = false;
            Pump();
            Require(Elements<TextBlock>(window).Any(x => x.Text == "Mapa de armazenamento"), "Treemap acessível");
            Capture(window, args, "mapa");
            Console.WriteLine("PASS WP-24");
            ChooseView(window, "Teia");
            Require(ReferenceEquals(tree, Elements<TreeView>(window).Single()) && branch.IsExpanded &&
                Elements<TextBlock>(window).Any(t => t.Text == folderTitle), "Voltar à Teia conserva a árvore e a pasta atual");
            Find<Button>(window, x => AutomationProperties.GetName(x) == "Subpasta")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => Elements<Button>(window).Any(b => Equals(b.Content, "Subpasta\n↑ Voltar")));
            Click(window, "Subpasta\n↑ Voltar");
            WaitFor(() => Elements<Button>(window).Any(b => Equals(b.Content, folderTitle + "\n↑ Voltar")));
            Console.WriteLine("PASS ALFA-04");
            Console.WriteLine("PASS ALFA-05");
            WaitFor(() => Elements<Button>(window).Any(button => Equals(button.Content, "Atualizar")));
            var backdropTree = Elements<TreeView>(window).Single();
            long readsBeforeSettings = storage.DirectoriesRead;
            ClickNamed(window, "Configurações");
            var popin = Find<DockPanel>(window, pane => AutomationProperties.GetName(pane) == "Configurações do WherePath");
            Require(popin.IsVisible && backdropTree.IsVisible && !backdropTree.IsEnabled &&
                storage.DirectoriesRead == readsBeforeSettings, "Configurações abre sobre a mesma árvore sem ler o disco novamente");
            Require(Find<Button>(window, button => AutomationProperties.GetName(button) == "Maximizar janela").Content is Viewbox &&
                Find<Button>(window, button => AutomationProperties.GetName(button) == "Repor posições da Teia").Content is Viewbox,
                "Moldura e Teia usam ícones vetoriais");
            ClickNamed(window, "Fechar configurações");
            Require(!popin.IsVisible && backdropTree.IsEnabled && ReferenceEquals(backdropTree, Elements<TreeView>(window).Single()),
                "Fechar retorna ao explorador e reaproveita a árvore");
            ClickNamed(window, "Configurações");
            var currentPopin = Find<DockPanel>(window, pane => AutomationProperties.GetName(pane) == "Configurações do WherePath");
            if (currentPopin.Parent is Border card) WaitFor(() => card.Opacity > .99);
            Capture(window, args, "configuracoes-wherepath");
            Click(window, "Claro");
            Require(window.Background is SolidColorBrush { Color: var clear } && clear == Colors.White,
                "O tema claro pinta a janela e a moldura");
            Capture(window, args, "configuracoes-claro");
            Click(window, "Escuro");
            Require(window.Background is SolidColorBrush { Color: var dark } && dark == Color.FromRgb(24, 24, 24),
                "O tema escuro usa grafite");
            Click(window, "Sistema");
            using (var themeKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                Color system = SystemParameters.HighContrast ? Colors.Black :
                    themeKey?.GetValue("AppsUseLightTheme") is 0 ? Color.FromRgb(24, 24, 24) : Colors.White;
                Require(window.Background is SolidColorBrush brush && brush.Color == system, "Sistema acompanha a aparência atual do Windows");
            }
            Click(window, "Alto contraste");
            Require(window.Background is SolidColorBrush { Color: var high } && high == Colors.Black &&
                window.Resources["WpAccent"] is SolidColorBrush { Color: var highlight } && highlight == Color.FromRgb(0, 229, 255),
                "Alto contraste usa fundo preto e destaque saturado");
            Capture(window, args, "aparencia");
            Picker020(window, store, args);
            Click(window, "Acessibilidade");
            Find<ComboBox>(window, x => AutomationProperties.GetName(x) == "Tamanho do texto").SelectedItem = "115%";
            Pump();
            Find<ComboBox>(window, x => AutomationProperties.GetName(x) == "Reduzir movimento").SelectedItem = "Reduzir";
            Pump();
            Capture(window, args, "acessibilidade");
            Click(window, "Permissões");
            Capture(window, args, "permissoes");
            var saved = store.Load();
            Require(saved.Theme == "Alto contraste" && saved.Motion == "Reduzir" &&
                saved.TextScale == 1.15 && saved.Drives.SequenceEqual([root]), "Configurações persistidas");
            ClickNamed(window, "Fechar configurações");
            Console.WriteLine("PASS APARENCIA-POPIN");
            Find<Button>(window, b => AutomationProperties.GetName(b) == "Recolher árvore")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!tree.IsVisible, "Movimento reduzido recolhe o painel imediatamente");
            Find<Button>(window, b => AutomationProperties.GetName(b) == "Mostrar árvore")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(tree.IsVisible, "Movimento reduzido reabre o painel imediatamente");
            Console.WriteLine("PASS MODO-PAINEL");
            ChooseView(window, "Apenas árvore", reducedMotion: true);
            string deepFolder = Directory.CreateDirectory(Path.Combine(child, "Direta", "Profunda")).FullName;
            File.WriteAllText(Path.Combine(deepFolder, "direto.txt"), "teste");
            window.AuthorizeAndOpen(deepFolder);
            WaitFor(() => Elements<TreeView>(window).Any(view => view.Items.OfType<TreeViewItem>().Any(item =>
                Equals(item.Tag, deepFolder) && item.IsSelected && item.IsExpanded &&
                item.Items.OfType<TreeViewItem>().Any(file => file.Header?.ToString()?.Contains("direto.txt") == true))));
            Console.WriteLine("PASS MODO-NAVEGACAO");
            Console.WriteLine("PASS ALFA-06");
            return 0;
        }
        finally
        {
            window?.Close();
            app.Shutdown();
            if (Path.GetDirectoryName(workspace) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
                Path.GetFileName(workspace).StartsWith("WherePath-check-", StringComparison.Ordinal))
                Directory.Delete(workspace, true);
        }
    }

    private static void ChooseView(Window window, string caption, bool reducedMotion = false)
    {
        Find<Button>(window, b => AutomationProperties.GetName(b).StartsWith("Visualização atual:"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var popup = Find<Popup>(window, candidate => candidate.IsOpen);
        Require(popup.Placement == PlacementMode.Bottom &&
            popup.PopupAnimation == (reducedMotion ? PopupAnimation.None : PopupAnimation.Slide),
            "O seletor se abre para baixo e respeita a preferência de movimento");
        Require(Elements<Button>(popup.Child).Select(b => b.Content?.ToString()).SequenceEqual(["Teia", "Gráfico", "Apenas árvore"]),
            "O seletor oferece os três modos de visualização");
        Click(popup.Child, caption);
    }

    private static void Capture(Window window, string[] args, string name)
    {
        if (args.Length == 0) return;
        Directory.CreateDirectory(args[0]);
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(args[0], name + ".png"));
        encoder.Save(stream);
    }

    private static void Click(DependencyObject window, string caption)
    {
        Find<Button>(window, x => Equals(x.Content, caption)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }

    private static void WaitFor(Func<bool> condition)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            Pump();
            Thread.Sleep(10);
        }
        Require(condition(), "Navegação não concluiu");
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static T Find<T>(DependencyObject root, Func<T, bool> condition) where T : DependencyObject =>
        Elements<T>(root).First(condition);

    private static IEnumerable<T> Elements<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T element) yield return element;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Elements<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static void Require(bool value, string behavior)
    {
        if (!value) throw new InvalidOperationException(behavior);
    }
}

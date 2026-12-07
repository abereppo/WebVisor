using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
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
            if (args.LastOrDefault() == "--mockup-only")
            {
                MockupChecks(workspace, args[..^1]);
                return 0;
            }
            if (args.LastOrDefault() == "--navigator-only")
            {
                NavigatorSources(workspace);
                return 0;
            }
            if (args.LastOrDefault() == "--startup-only")
            {
                StartupChecks(workspace, args[..^1]);
                return 0;
            }
            MotionChecks();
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
            MockupChecks(checks, args);

            window = new Explorer(storage, prefs, store,
                () => [new(root, 256L << 30, 18L << 30), new("Z:\\", 1000L << 30, 448L << 30)]);
            window.Show();
            Pump();
            Require(Find<TextBlock>(window, x => x.Text == "Escolha os discos que o WebVisor pode ler") != null,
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
            var initialCanvas = Find<Canvas>(window, canvas => AutomationProperties.GetName(canvas) == "Área de visualização");
            var initialCard = (Border)((Grid)initialCanvas.Parent).Parent;
            ChooseViewOption(window, "Mostrar painel de detalhes");
            Require(initialCard.RenderTransform is TransformGroup detailReflow &&
                detailReflow.Children.OfType<ScaleTransform>().Single().HasAnimatedProperties,
                "O gráfico se ajusta suavemente ao abrir os detalhes");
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
            var sibling = rootItem.Items.OfType<TreeViewItem>().Single(item => item.Tag is Entry entry && entry.Path == download);
            var siblingRow = (FrameworkElement)sibling.Template.FindName("Row", sibling);
            CheckFolderHover(branch, animated: true, window, args);
            var disclosure = (ToggleButton)branch.Template.FindName("Disclosure", branch);
            disclosure.ApplyTemplate();
            var chevron = (UIElement)disclosure.Template.FindName("Chevron", disclosure);
            var rotation = (RotateTransform)chevron.RenderTransform;
            var subtree = (FrameworkElement)branch.Template.FindName("Subtree", branch);
            var stem = (Border)branch.Template.FindName("BranchGuide", branch);
            var toggle = (IToggleProvider)new ToggleButtonAutomationPeer(disclosure).GetPattern(PatternInterface.Toggle);
            Require(!branch.IsExpanded && disclosure.IsChecked == false && disclosure.IsVisible &&
                !disclosure.Focusable && rotation.Angle == 0, "Chevron vetorial da árvore começa recolhido e mantém o foco na linha");
            toggle.Toggle();
            Require(rotation.HasAnimatedProperties, "A seta gira durante a abertura");
            window.UpdateLayout();
            Require(siblingRow.RenderTransform is TranslateTransform { HasAnimatedProperties: true } &&
                stem.RenderTransform is TransformGroup guide &&
                guide.Children.OfType<ScaleTransform>().Single().HasAnimatedProperties,
                "As linhas abaixo deslizam e a guia vertical cresce ao abrir a pasta");
            WaitFor(() => branch.Items.OfType<TreeViewItem>().Any(item => item.Header?.ToString()?.Contains("nested.txt") == true));
            Require(subtree.RenderTransform is TranslateTransform && subtree.HasAnimatedProperties,
                "A primeira leitura revela as linhas com deslocamento e opacidade");
            window.UpdateLayout();
            Capture(window, args, "arvore-lateral");
            var fileRow = branch.Items.OfType<TreeViewItem>().Single();
            var hiddenDisclosure = (ToggleButton)fileRow.Template.FindName("Disclosure", fileRow);
            Require(branch.IsExpanded && disclosure.IsChecked == true && stem.IsVisible && stem.ActualWidth > 0,
                "A expansão mostra a linha de hierarquia");
            Require(hiddenDisclosure.Visibility == Visibility.Hidden && fileRow.TranslatePoint(new Point(), branch).X > 0,
                "Arquivos aparecem recuados, sem setas");
            WaitFor(() => siblingRow.RenderTransform.Value.IsIdentity);
            toggle.Toggle();
            Require(!branch.IsExpanded && subtree.IsVisible && subtree.HasAnimatedProperties,
                "As linhas recolhidas permanecem visíveis durante a saída animada");
            WaitFor(() => !subtree.IsVisible);
            Require(siblingRow.RenderTransform is TranslateTransform { HasAnimatedProperties: true },
                "As linhas abaixo deslizam também ao recolher a pasta");
            WaitFor(() => !branch.IsExpanded && !stem.IsVisible && rotation.Angle == 0);
            toggle.Toggle();
            Require(subtree.HasAnimatedProperties, "Reabrir a pasta também anima as linhas em cache");
            WaitFor(() => branch.IsExpanded && stem.IsVisible && rotation.Angle == 90 && subtree.Opacity == 1);
            var rootSubtree = (FrameworkElement)rootItem.Template.FindName("Subtree", rootItem);
            var rootHeader = (FrameworkElement)rootItem.Template.FindName("PART_Header", rootItem);
            void ClickRoot() => rootHeader.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseDownEvent });
            ClickRoot();
            Require(!rootItem.IsExpanded && rootSubtree.IsVisible && rootSubtree.HasAnimatedProperties,
                "Clicar no nome da raiz recolhe o ramo com animação");
            WaitFor(() => !rootSubtree.IsVisible);
            ClickRoot();
            WaitFor(() => rootItem.IsExpanded && branch.IsExpanded && rootSubtree.IsVisible && rootSubtree.Opacity == 1);
            Console.WriteLine("PASS ARVORE-VISUAL");
            Require(Find<Button>(window, b => Equals(b.Content, "Arquivo")).IsEnabled &&
                Find<Button>(window, b => Equals(b.Content, "Editar")).IsEnabled, "Menus superiores oferecem ações");
            ChooseView(window, "Gráfico");
            Console.WriteLine("PASS MODO-MENU");
            Require(Elements<TextBlock>(window).Any(t => t.Text == folderTitle) &&
                Elements<TextBlock>(window).Any(t => t.Text == "Espaço ocupado por pasta") &&
                Elements<ListView>(window).Single().Items.Count >= 2 &&
                Elements<Button>(window).Any(b => Equals(b.Content, "Página: example.org")), "Colunas mantêm pasta, lista e detalhes");
            Button? SubfolderBar() => Elements<Button>(window).FirstOrDefault(button => button.Parent is Canvas &&
                AutomationProperties.GetName(button) == "Subpasta");
            var openingBar = SubfolderBar()!;
            Require(openingBar.RenderTransform is ScaleTransform { HasAnimatedProperties: true } &&
                openingBar.RenderTransformOrigin.Y == 1, "As barras sobem da base ao abrir o gráfico");
            var openingRise = (ScaleTransform)openingBar.RenderTransform;
            WaitFor(() => openingRise.ScaleY == 1);
            Capture(window, args, "colunas");
            Console.WriteLine("PASS WP-20");
            var graphic = Find<Canvas>(window, c => AutomationProperties.GetName(c) == "Área de visualização");
            var chartCard = (Border)((Grid)graphic.Parent).Parent;
            var chartBody = (Grid)chartCard.Parent;
            var detailsCard = chartBody.Children.OfType<Border>().Single(border => !ReferenceEquals(border, chartCard));
            Require(chartCard.TranslatePoint(new Point(), chartBody).Y == detailsCard.TranslatePoint(new Point(), chartBody).Y &&
                chartCard.TranslatePoint(new Point(0, chartCard.ActualHeight), chartBody).Y ==
                detailsCard.TranslatePoint(new Point(0, detailsCard.ActualHeight), chartBody).Y,
                "O gráfico e o painel de conteúdo têm as bordas superior e inferior alinhadas");
            var drawer = Find<Border>(window, border => AutomationProperties.GetName(border) == "Painel da árvore");
            Require(drawer.Child is Border { BorderThickness.Right: 0 }, "O gráfico encontra a árvore sem divisória");
            double expandedWidth = graphic.ActualWidth;
            double drawerWidth = drawer.Width;
            var sidebarButton = Find<Button>(window, b => AutomationProperties.GetName(b) == "Recolher árvore");
            var sidebarButtonPosition = sidebarButton.TranslatePoint(new Point(), window);
            Require(!sidebarButton.IsDescendantOf(drawer) && sidebarButtonPosition.X < 10 && sidebarButtonPosition.Y < 10,
                "O botão fica no canto superior esquerdo, fora da árvore");
            sidebarButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(tree.IsVisible && !drawer.HasAnimatedProperties && drawer.Width == drawerWidth &&
                drawer.RenderTransform is TranslateTransform { X: 0 }, "Painel anima a posição visual com a largura fixa");
            WaitFor(() => drawer.RenderTransform is TranslateTransform offset && offset.X < -15 && offset.X > -drawerWidth + 15);
            ClickNamed(window, "Mostrar árvore");
            WaitFor(() => tree.IsVisible && drawer.RenderTransform is TranslateTransform { X: 0 } &&
                Math.Abs(graphic.ActualWidth - expandedWidth) < 1);
            Find<Button>(window, b => AutomationProperties.GetName(b) == "Recolher árvore")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => !tree.IsVisible && graphic.ActualWidth > expandedWidth + 200);
            Require(sidebarButton.IsVisible && AutomationProperties.GetName(sidebarButton) == "Mostrar árvore" &&
                sidebarButton.TranslatePoint(new Point(), window) == sidebarButtonPosition,
                "O mesmo botão permanece no lugar com a árvore recolhida");
            Find<Button>(window, b => AutomationProperties.GetName(b) == "Mostrar árvore")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!drawer.HasAnimatedProperties && drawer.RenderTransform is TranslateTransform offset && offset.X < 0,
                "Painel reaparece fora da área visível e desliza para dentro");
            WaitFor(() => tree.IsVisible && drawer.RenderTransform is TranslateTransform { X: 0 } &&
                Math.Abs(graphic.ActualWidth - expandedWidth) < 1);
            Require(branch.IsExpanded, "Fechar e reabrir preservam a expansão");
            Require(ReferenceEquals(openingRise, SubfolderBar()?.RenderTransform), "Redimensionar o gráfico não reinicia a subida");
            ChooseView(window, "Apenas árvore");
            Require(ReferenceEquals(Elements<TreeView>(window).Single(), tree) && branch.IsExpanded &&
                tree.ActualWidth > 450 && !Elements<Canvas>(window).Any(c => AutomationProperties.GetName(c) == "Área de visualização") &&
                Elements<TextBlock>(window).Any(t => t.Text == folderTitle), "Apenas árvore amplia a árvore e mantém a pasta e a expansão");
            Console.WriteLine("PASS MODO-ARVORE");
            Capture(window, args, "arvore");
            ChooseViewOption(window, "Mapa de armazenamento");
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
            WaitFor(() => !Elements<Button>(window).Any(button => button.IsVisible && Equals(button.Content, "Cancelar leitura")));
            ChooseView(window, "Gráfico");
            var barBeforeVisit = SubfolderBar()!;
            barBeforeVisit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => Elements<TextBlock>(window).Any(text => text.Text == "Nenhuma subpasta."));
            ClickNamed(window, "Voltar no histórico");
            WaitFor(() => SubfolderBar() is not null);
            var returnedBar = SubfolderBar()!;
            Require(returnedBar.RenderTransform is ScaleTransform { HasAnimatedProperties: true } &&
                !ReferenceEquals(barBeforeVisit.RenderTransform, returnedBar.RenderTransform),
                "Mudar de pasta inicia uma nova subida das barras");
            ChooseView(window, "Teia");
            var backdropTree = Elements<TreeView>(window).Single();
            long readsBeforeSettings = storage.DirectoriesRead;
            ClickNamed(window, "Configurações");
            var popin = Find<DockPanel>(window, pane => AutomationProperties.GetName(pane) == "Configurações do WebVisor");
            Require(popin.IsVisible && backdropTree.IsVisible && !backdropTree.IsEnabled &&
                storage.DirectoriesRead == readsBeforeSettings, "Configurações abre sobre a mesma árvore sem ler o disco novamente");
            Require(Find<Button>(window, button => AutomationProperties.GetName(button) == "Maximizar janela").Content is Viewbox &&
                Find<Button>(window, button => AutomationProperties.GetName(button) == "Repor posições da Teia").Content is Viewbox,
                "Moldura e Teia usam ícones vetoriais");
            ClickNamed(window, "Fechar configurações");
            Require(popin.IsVisible && popin.Parent is Border { Parent: Grid { HasAnimatedProperties: true } },
                "Configurações faz a transição de saída");
            WaitFor(() => !popin.IsVisible);
            Require(!popin.IsVisible && backdropTree.IsEnabled && ReferenceEquals(backdropTree, Elements<TreeView>(window).Single()),
                "Fechar retorna ao explorador e reaproveita a árvore");
            ClickNamed(window, "Configurações");
            var currentPopin = Find<DockPanel>(window, pane => AutomationProperties.GetName(pane) == "Configurações do WebVisor");
            if (currentPopin.Parent is Border card)
            {
                WaitFor(() => card.Opacity > .99);
                Require(card.BorderBrush is SolidColorBrush outline && window.Resources["WpBorder"] is SolidColorBrush divider &&
                    outline.Color != divider.Color, "O pop-in usa seu próprio contorno sutil");
            }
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
            CheckFolderHover(branch, animated: false, window, args);
            branch.IsExpanded = false;
            Pump();
            var reducedDisclosure = (ToggleButton)branch.Template.FindName("Disclosure", branch);
            var reducedChevron = (UIElement)reducedDisclosure.Template.FindName("Chevron", reducedDisclosure);
            var reducedRotation = (RotateTransform)reducedChevron.RenderTransform;
            Require(reducedRotation.Angle == 0 && !reducedRotation.HasAnimatedProperties, "A seta recolhe sem animação no modo reduzido");
            branch.IsExpanded = true;
            WaitFor(() => reducedRotation.Angle == 90);
            Require(!reducedRotation.HasAnimatedProperties && subtree.Opacity == 1,
                "Movimento reduzido abre as linhas e ajusta a seta imediatamente");
            Console.WriteLine("PASS MODO-PAINEL");
            ChooseView(window, "Gráfico", reducedMotion: true);
            Require(SubfolderBar()?.RenderTransform is ScaleTransform { ScaleY: 1, HasAnimatedProperties: false },
                "Movimento reduzido exibe as barras na altura final");
            Console.WriteLine("PASS ANIMACAO-GRAFICO");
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
        var selector = Find<Button>(window, b => AutomationProperties.GetName(b).StartsWith("Visualização atual:"));
        selector.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        var menu = selector.ContextMenu;
        Require(menu.Placement == PlacementMode.Bottom && menu.IsOpen && menu.RenderTransform.Value.IsIdentity &&
            LogicalTreeHelper.GetParent(menu) is Popup { PopupAnimation: PopupAnimation.None },
            "O seletor de visualização abre instantaneamente para baixo");
        var arrow = HeaderArrow(selector);
        Require(reducedMotion ? arrow.Angle == 180 && !arrow.HasAnimatedProperties : arrow.HasAnimatedProperties,
            "A seta indica o menu aberto e respeita a preferência de movimento");
        var choices = menu.Items.OfType<MenuItem>().ToArray();
        Require(choices.Select(item => item.Header?.ToString()).SequenceEqual(["Teia", "Gráfico", "Apenas árvore"]),
            "O seletor oferece os três modos de visualização");
        choices.Single(item => Equals(item.Header, caption)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump();
    }

    private static RotateTransform HeaderArrow(Button selector) =>
        (RotateTransform)((DockPanel)selector.Content).Children[0].RenderTransform;

    private static void MotionChecks()
    {
        var spring = new MotionSpring(0);
        spring.Step(1, .045);
        double atTurn = spring.Value;
        double velocity = spring.Velocity;
        spring.Step(0, 0);
        Require(spring.Value == atTurn && spring.Velocity == velocity, "Redirecionar a mola preserva posição e velocidade");
        spring.Step(0, .004);
        Require(spring.Value > atTurn, "A inversão freia o movimento anterior antes de voltar");
        for (int i = 0; i < 150 && spring.Step(0, 1d / 60); i++) { }
        Require(spring.Value == 0 && spring.Velocity == 0, "A mola converge e encerra o movimento");
        Console.WriteLine("PASS ANIMACAO-MOLA");
    }

    private static void Capture(FrameworkElement element, string[] args, string name)
    {
        if (args.Length == 0) return;
        Directory.CreateDirectory(args[0]);
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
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

    private static void CheckFolderHover(TreeViewItem item, bool animated, Window window, string[] args)
    {
        var row = (FolderHoverRow)item.Template.FindName("Row", item);
        var caption = (ContentPresenter)item.Template.FindName("PART_Header", item);
        var original = ((SolidColorBrush)TextElement.GetForeground(caption)).Color;
        var accent = ((SolidColorBrush)window.Resources["WpAccent"]).Color;
        double rowHeight = row.ActualHeight;
        row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
        Color CaptionColor() => ((SolidColorBrush)TextElement.GetForeground(caption)).Color;
        if (animated)
        {
            Require(TextElement.GetForeground(caption) is SolidColorBrush { HasAnimatedProperties: true },
                "A cor do texto é animada");
            var held = Stopwatch.StartNew();
            WaitFor(() => held.ElapsedMilliseconds >= 300);
            Require(CaptionColor() == accent, "O realce permanece após a transição");
            Capture(window, args, "arvore-realce-cursor");
        }
        else Require(!row.MotionEnabled && CaptionColor() == accent,
            "Movimento reduzido mantém apenas o realce instantâneo na fonte");
        Require(row.Background == Brushes.Transparent && row.ActualHeight == rowHeight &&
            caption.RenderTransform.Value.IsIdentity, "O realce não cria caixa nem aumenta o texto");
        row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
        WaitFor(() => CaptionColor() == original);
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

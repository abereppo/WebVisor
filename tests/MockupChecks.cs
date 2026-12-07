using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using WherePath;

internal static partial class Program
{
    private static void MockupChecks(string fixture, string[] args)
    {
        string source = Directory.CreateDirectory(Path.Combine(fixture, "Explorador visual")).FullName;
        foreach (string name in new[] { "Documentos", "Downloads", "Imagens", "Projetos", "Vídeos" })
        {
            string path = Directory.CreateDirectory(Path.Combine(source, name)).FullName;
            File.WriteAllBytes(Path.Combine(path, "Exemplo.bin"), new byte[name.Length * 1024]);
        }
        for (int index = 1; index <= 32; index++)
            Directory.CreateDirectory(Path.Combine(source, "Downloads", $"Pasta {index:D2}"));
        var storage = new Storage();
        var preferences = new Preferences { Drives = [source], Motion = "Reduzir", Float = false };
        var window = new Explorer(storage, preferences, new PreferenceStore(Path.Combine(fixture, "mockup-settings.json")),
            new StartupScanResult(source, storage.WarmUp(source, _ => { }, default)), () => [new(source, 1024L << 20, 400L << 20, "Disco C:")])
            { Width = 1070, Height = 619 };
        window.Show();
        try
        {
            Pump();
            Click(OpenNavigatorPopup(window, "Selecionar disco"), "Disco C:");
            WaitFor(() => Elements<Button>(window).Any(button => AutomationProperties.GetName(button) == "Projetos") &&
                !Elements<Button>(window).Any(button => button.IsVisible && Equals(button.Content, "Cancelar leitura")));
            Require(!Find<Button>(window, button => AutomationProperties.GetName(button) == "Próximo disco").IsEnabled &&
                !Find<Button>(window, button => AutomationProperties.GetName(button) == "Disco anterior").IsEnabled,
                "Com um único disco em foco, as setas ficam inativas");
            var chart = Find<Canvas>(window, canvas => AutomationProperties.GetName(canvas) == "Área de visualização");
            Require(chart.ActualWidth > window.ActualWidth * .64 && chart.TranslatePoint(new Point(), window).Y < 55 &&
                chart.ActualHeight > window.ActualHeight * .80 && !Elements<ListView>(window).Any(),
                "A Teia ocupa a área central desde o topo, sem o painel de detalhes aberto de início");
            var webPanel = Find<Grid>(window, grid => AutomationProperties.GetName(grid) == "Painel da Teia");
            var frame = webPanel.Children.OfType<Border>().Single();
            var farCorner = frame.TranslatePoint(new Point(frame.ActualWidth, frame.ActualHeight), window);
            Require(chart.IsDescendantOf(webPanel) && Elements<Button>(webPanel).Any(button =>
                AutomationProperties.GetName(button) == "Localização atual") &&
                frame.CornerRadius is { TopLeft: > 0, BottomLeft: > 0, TopRight: 0, BottomRight: 0 } &&
                Math.Abs(farCorner.X - window.ActualWidth) < 1 && Math.Abs(farCorner.Y - window.ActualHeight) < 1,
                "O painel envolve a Teia, arredonda à esquerda e encosta na direita e na base da janela");
            var guide = Find<ListBox>(webPanel, list => AutomationProperties.GetName(list) == "Guia de subpastas da Teia");
            double guideLeft = guide.TranslatePoint(new Point(), frame).X;
            Require(guide.IsVisible && guideLeft > 0 && guideLeft + guide.ActualWidth < frame.ActualWidth,
                "A guia de listras fica dentro do painel");
            ClickNamed(window, "Recolher árvore");
            Require(!guide.IsVisible, "A guia recolhe com a árvore");
            ClickNamed(window, "Mostrar árvore");
            Require(guide.IsVisible, "A guia reaparece dentro do painel");
            CheckWebDrawerMotion(window, preferences, chart);
            var title = Elements<TextBlock>(window).Single(label => label.Text == "WebVisor");
            Require(title.FontFamily.Source == "Segoe UI" && title.FontWeight == FontWeights.Bold,
                "O nome do WebVisor usa tipografia proporcional em negrito");
            var drawer = Find<Border>(window, border => AutomationProperties.GetName(border) == "Painel da árvore");
            var panelStart = frame.TranslatePoint(new Point(), drawer);
            Require(Math.Abs(panelStart.X - drawer.ActualWidth) < 1 && Math.Abs(panelStart.Y) < 1 &&
                frame.BorderThickness.Left == 0 && drawer.Child is Border { BorderThickness.Right: 0 },
                "O painel encosta na barra superior e encontra a árvore sem uma divisória");
            var toolbarButton = Find<Button>(drawer, button => AutomationProperties.GetName(button) == "Selecionar disco");
            Require(title.IsDescendantOf(drawer) &&
                title.TranslatePoint(new Point(), drawer).Y < toolbarButton.TranslatePoint(new Point(), drawer).Y,
                "O título da janela aparece somente no topo do painel lateral, acima dos controles da árvore");
            CheckFlatExplorer(window);
            CheckWebCenterColor(window);
            CheckDarkInk(window, Color.FromRgb(213, 218, 227), Color.FromRgb(168, 178, 192));
            var typeface = new Typeface(window.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            Require(typeface.TryGetGlyphTypeface(out var glyph) && glyph.FamilyNames.Values.Contains("Cascadia Code") &&
                glyph.FontUri.ToString().Contains("CascadiaCode.ttf", StringComparison.OrdinalIgnoreCase),
                "A prévia usa a Cascadia Code incorporada");
            var tree = Elements<TreeView>(drawer).Single();
            var treeSize = Find<TextBlock>(tree, text => text.Text == "10,0 KB");
            Require(treeSize.FontSize < tree.FontSize &&
                Equals(treeSize.FontFamily, window.FontFamily), "Os tamanhos da árvore usam a fonte reduzida");
            Capture(window, args, "wherepath-composicao");
            ClickNamed(window, "Configurações");
            Click(window, "Claro");
            ClickNamed(window, "Fechar configurações");
            CheckFlatExplorer(window);
            CheckWebCenterColor(window);
            Capture(window, args, "wherepath-composicao-claro");
            ClickNamed(window, "Configurações");
            Click(window, "Sistema");
            ClickNamed(window, "Fechar configurações");
            var shell = ((Border)window.Content).Child;
            var preferenceChanged = typeof(Explorer).GetMethod("SystemPreferenceChanged",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            preferenceChanged.Invoke(window, [window,
                new Microsoft.Win32.UserPreferenceChangedEventArgs(Microsoft.Win32.UserPreferenceCategory.General)]);
            Pump();
            Require(ReferenceEquals(shell, ((Border)window.Content).Child),
                "Notificações do Windows sem mudança efetiva não remontam o explorador");
            var surface = window.Content;
            ChooseView(window, "Gráfico", reducedMotion: true);
            var chartTitle = Find<TextBlock>(window, text => text.Text == "Espaço ocupado por pasta");
            Require(Canvas.GetLeft(chartTitle) == 12 &&
                !Elements<TextBlock>(window).Any(text => text.Text.StartsWith("Mostrando ") ||
                    text.Text == "Selecione uma coluna para abrir a pasta."),
                "O título acompanha a margem da caixa e o gráfico dispensa o rodapé auxiliar");
            Capture(window, args, "grafico-sem-avisos");
            ChooseView(window, "Teia", reducedMotion: true);
            Require(ReferenceEquals(surface, window.Content), "A troca de visualização preserva a superfície da janela");
            ClickNamed(window, "Configurações");
            Click(window, "Escuro");
            ClickNamed(window, "Fechar configurações");
            CheckDarkInk(window, Color.FromRgb(214, 214, 214), Color.FromRgb(175, 175, 175));
            Capture(window, args, "wherepath-composicao-escuro");
            ClickNamed(window, "Configurações");
            Click(window, "WebVisor");
            ClickNamed(window, "Fechar configurações");

            preferences.Motion = "Ativar";
            window.Resources[SystemParameters.MenuPopupAnimationKey] = PopupAnimation.Fade;
            var location = Find<Button>(window, button => AutomationProperties.GetName(button) == "Localização atual");
            ClickNamed(window, "Localização atual");
            var locationMenu = location.ContextMenu;
            Require(locationMenu.IsOpen && LogicalTreeHelper.GetParent(locationMenu) is Popup { PopupAnimation: PopupAnimation.None },
                "O menu de localização abre sem animação mesmo quando o sistema usa transições");
            var locationArrow = HeaderArrow(location);
            Require(locationArrow.HasAnimatedProperties, "A seta da localização gira ao abrir");
            WaitFor(() => locationArrow.Angle == 180);
            var locationItem = locationMenu.Items.OfType<MenuItem>().First();
            var locationPadding = locationItem.Padding;
            Capture(locationMenu, args, "menu-localizacao");
            CheckMenuLayout(window, locationMenu);
            locationMenu.IsOpen = false;
            Pump();
            Require(locationArrow.HasAnimatedProperties, "A seta da localização gira ao fechar");
            WaitFor(() => locationArrow.Angle == 0);
            ClickNamed(window, "Visualização atual: Teia");
            var selector = Find<Button>(window, button => AutomationProperties.GetName(button) == "Visualização atual: Teia");
            var modeMenu = selector.ContextMenu;
            var modeItem = modeMenu.Items.OfType<MenuItem>().First();
            Require(modeMenu.IsOpen && LogicalTreeHelper.GetParent(modeMenu) is Popup { PopupAnimation: PopupAnimation.None } &&
                modeMenu.BorderBrush is SolidColorBrush modeOutline && locationMenu.BorderBrush is SolidColorBrush menuOutline &&
                modeOutline.Color == menuOutline.Color && modeItem.Padding == locationPadding &&
                modeItem.Margin == locationItem.Margin && modeItem.FontSize == locationItem.FontSize && !modeItem.IsEnabled,
                "O seletor abre sem animação e usa o estilo do menu de localização, inclusive no item atual");
            var modeArrow = HeaderArrow(selector);
            Require(modeArrow.HasAnimatedProperties, "A seta da visualização gira ao abrir");
            WaitFor(() => modeArrow.Angle == 180);
            Capture(modeMenu, args, "menu-visualizacao");
            modeMenu.IsOpen = false;
            Pump();
            Require(modeArrow.HasAnimatedProperties, "A seta da visualização gira ao fechar");
            WaitFor(() => modeArrow.Angle == 0);
            preferences.Motion = "Reduzir";
            ClickNamed(window, "Visualização atual: Teia");
            Require(modeArrow.Angle == 180 && !modeArrow.HasAnimatedProperties,
                "A seta da visualização muda de direção sem animação no modo reduzido");
            selector.ContextMenu.IsOpen = false;
            Pump();
            var tools = ViewOptionsMenu(window);
            CheckMenuLayout(window, tools);
            var menuScroll = Elements<ScrollViewer>(tools).First();
            Require(menuScroll.ScrollableHeight > 0 && menuScroll.VerticalScrollBarVisibility == ScrollBarVisibility.Hidden &&
                !Elements<ScrollBar>(menuScroll).Any(bar => bar.IsVisible),
                "O menu de três pontos mantém a rolagem com a barra oculta");
            Require(LogicalTreeHelper.GetParent(tools) is Popup { PopupAnimation: PopupAnimation.None },
                "O menu de opções também abre sem animação");
            window.Resources.Remove(SystemParameters.MenuPopupAnimationKey);
            var metric = tools.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Métrica"));
            metric.IsSubmenuOpen = true;
            Pump();
            Require(metric.Template.FindName("PART_Popup", metric) is Popup { IsOpen: true }, "Submenu temático abre os controles de métrica");
            metric.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Arquivos")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            tools.IsOpen = false;
            Pump();
            Require(preferences.Metric == Metric.Files, "A métrica continua acessível nas opções da visualização");

            var folder = Find<TreeViewItem>(window, item => item.ContextMenu is not null);
            var folderMenu = folder.ContextMenu;
            folderMenu.PlacementTarget = folder;
            folderMenu.IsOpen = true;
            Pump();
            CheckMenuLayout(window, folderMenu);
            Capture(folderMenu, args, "menu-de-pasta");
            folderMenu.IsOpen = false;
            Pump();

            ClickNamed(window, "Projetos");
            WaitFor(() => Elements<TextBlock>(window).Any(t => t.Text == "Projetos"));
            CheckTopBarHover(Find<Button>(window, button => AutomationProperties.GetName(button) == "Voltar no histórico"));
            ClickNamed(window, "Voltar no histórico");
            WaitFor(() => Elements<Button>(window).Any(b => AutomationProperties.GetName(b) == "Projetos" && b.IsEnabled));
            CheckTopBarHover(Find<Button>(window, button => AutomationProperties.GetName(button) == "Avançar no histórico"));
            ClickNamed(window, "Avançar no histórico");
            WaitFor(() => Elements<TextBlock>(window).Any(t => t.Text == "Projetos"));
            ChooseViewOption(window, "Mostrar painel de detalhes");
            WaitFor(() => Elements<ListView>(window).Any(list => list.Items.Count == 1));
            ClickNamed(window, "Fechar detalhes");
            Require(!Elements<ListView>(window).Any(), "O painel de detalhes devolve espaço à Teia ao fechar");
            ClickNamed(window, "Voltar no histórico");
            WaitFor(() => Elements<Button>(window).Any(button => AutomationProperties.GetName(button) == "Downloads" && button.IsEnabled));
            ClickNamed(window, "Downloads");
            WaitFor(() => Elements<ListBox>(window).Any(list => list.Items.Count == 32));
            CheckScrollableGuide(window, preferences, args);
            CheckTopMenus(window, args);
            CheckSearchFrame(window, args);
            ClickNamed(window, "Repor posições da Teia");
            WaitFor(() => Elements<Button>(window).Any(button => Equals(button.Content, "Disco C:") && !button.IsEnabled) &&
                Elements<Button>(window).Any(button => AutomationProperties.GetName(button) == "Downloads" && button.IsEnabled));
            CheckMaximizedWorkArea(window, args);
            Console.WriteLine("PASS FIGMA-COMPOSICAO");
        }
        finally { window.Close(); }
    }

    private static void CheckWebDrawerMotion(Explorer window, Preferences preferences, Canvas chart)
    {
        var center = Find<Button>(chart, button => Equals(button.Content, "Disco C:"));
        Rect Bounds() => center.TransformToAncestor(window).TransformBounds(new Rect(center.RenderSize));
        void Toggle(string label)
        {
            var button = Find<Button>(window, item => AutomationProperties.GetName(item) == label);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void CheckMove(string label, double direction)
        {
            Rect start = Bounds();
            Toggle(label);
            Rect first = Bounds();
            Require(Math.Abs(first.X - start.X) < 2 && Math.Abs(first.Width - first.Height) < 1,
                "Ao começar a deslizar, o nó central preserva a posição e a forma");
            WaitFor(() => (Bounds().X - start.X) * direction is > 12 and < 85);
            Rect during = Bounds();
            Require(Math.Abs(during.Width - during.Height) < 1, "O nó permanece redondo durante o deslocamento");
            WaitFor(() => chart.RenderTransform.Value.IsIdentity);
            Require((Bounds().X - start.X) * direction > 85, "O nó termina no centro da área redimensionada");
        }

        preferences.Motion = "Ativar";
        CheckMove("Recolher árvore", -1);
        CheckMove("Mostrar árvore", 1);
        preferences.Motion = "Reduzir";
        Console.WriteLine("PASS TEIA-CENTRO-PAINEL");
    }

    private static void CheckTopBarHover(Button button)
    {
        Require(button.IsEnabled && System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(button),
            "O comando está disponível e a moldura deixa o botão receber o clique");
        var window = Window.GetWindow(button);
        var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), window);
        Require(window.InputHitTest(center) is Visual hit && (ReferenceEquals(hit, button) || hit.IsDescendantOf(button)),
            "O centro do botão recebe o ponteiro na barra superior");
        var idle = button.Background;
        button.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
            { RoutedEvent = UIElement.MouseEnterEvent });
        Require(button.Background is SolidColorBrush { Color.A: 255 } && !Equals(button.Background, idle),
            "O botão no topo realça ao passar o cursor");
        button.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
            { RoutedEvent = UIElement.MouseLeaveEvent });
        Require(Equals(button.Background, idle), "O realce some ao retirar o cursor");
    }

    private static void CheckSearchFrame(Explorer window, string[] args)
    {
        bool rounded = false;
        window.Dispatcher.InvokeAsync(() =>
        {
            var dialog = window.OwnedWindows.OfType<Window>().Single();
            try
            {
                var card = (Border)dialog.Content;
                var image = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    (int)card.ActualWidth, (int)card.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(card);
                byte[] pixel = new byte[4];
                image.CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
                rounded = dialog.Title == "Buscar pasta na árvore" && dialog.AllowsTransparency &&
                    dialog.Background is SolidColorBrush { Color.A: 0 } && card.CornerRadius.TopLeft == 14 && pixel[3] == 0;
                Capture(dialog, args, "busca-moldura");
            }
            finally { dialog.Close(); }
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        ClickNamed(window, "Buscar pasta");
        Require(rounded, "A janela de busca é transparente fora do fundo arredondado");
        Console.WriteLine("PASS BUSCA-MOLDURA");
    }

    private static void CheckTopMenus(Explorer window, string[] args)
    {
        ContextMenu Open(string title)
        {
            var trigger = Find<Button>(window, button => Equals(button.Content, title));
            CheckTopBarHover(trigger);
            trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Require(trigger.ContextMenu is { IsOpen: true } menu &&
                LogicalTreeHelper.GetParent(menu) is Popup { PopupAnimation: PopupAnimation.None },
                $"O menu {title} abre no estilo compartilhado");
            CheckMenuLayout(window, trigger.ContextMenu);
            return trigger.ContextMenu;
        }

        void Activate(ContextMenu menu, string header)
        {
            var item = menu.Items.OfType<MenuItem>().Single(candidate => Equals(candidate.Header, header));
            Require(item.IsEnabled, $"A ação {header} está disponível");
            menu.IsOpen = false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
        }

        var archive = Open("Arquivo");
        Capture(archive, args, "menu-arquivo");
        bool framed = false;
        window.Dispatcher.InvokeAsync(() =>
        {
            var dialog = window.OwnedWindows.OfType<Window>().Single();
            framed = dialog.Title == "Nova pasta" && dialog.Content is Border { CornerRadius.TopLeft: 14 } card &&
                Equals(card.BorderBrush.ToString(), archive.BorderBrush.ToString());
            dialog.Close();
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Activate(archive, "Nova pasta…");
        Require(framed, "Nova pasta usa um diálogo arredondado com o mesmo contorno discreto dos menus");

        var edit = Open("Editar");
        Capture(edit, args, "menu-editar");
        Activate(edit, "Configurações…");
        Require(Elements<DockPanel>(window).Any(pane => AutomationProperties.GetName(pane) == "Configurações do WebVisor"),
            "Editar abre as configurações no pop-in existente");
        ClickNamed(window, "Fechar configurações");
        Console.WriteLine("PASS MENUS-ARQUIVO-EDITAR");
    }

    private static void CheckScrollableGuide(Window window, Preferences preferences, string[] args)
    {
        var guide = Find<ListBox>(window, list => AutomationProperties.GetName(list) == "Guia de subpastas da Teia");
        var scroll = Elements<ScrollViewer>(guide).Single();
        Require(scroll.ScrollableHeight > 0 && guide.OpacityMask is LinearGradientBrush start &&
            start.GradientStops[0].Color.A == 255 && start.GradientStops[^1].Color.A == 0,
            "A guia cheia desvanece no fim da área visível");
        scroll.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, -120)
            { RoutedEvent = UIElement.MouseWheelEvent });
        WaitFor(() => scroll.VerticalOffset > 0 && guide.OpacityMask is LinearGradientBrush mask &&
            mask.GradientStops[0].Color.A == 0 && mask.GradientStops[^1].Color.A == 0);
        var marker = Elements<ListBoxItem>(guide).First(item =>
            item.TranslatePoint(new Point(0, item.ActualHeight / 2), guide).Y is > 30 and < 100);
        void PointAt(RoutedEvent direction) => marker.RaiseEvent(new System.Windows.Input.MouseEventArgs(
            System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = direction });
        Border? Hint() => PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(source => source.RootVisual is not null).SelectMany(source => Elements<Border>(source.RootVisual))
            .FirstOrDefault(border => AutomationProperties.GetName(border) == "Nome da pasta na guia" && border.IsVisible);
        preferences.Motion = "Ativar";
        PointAt(UIElement.MouseEnterEvent);
        WaitFor(() => Hint() is not null);
        var hint = Hint()!;
        Require(hint.Child is TextBlock text && text.Text == ((Entry)marker.Content).Name &&
            Equals(hint.Background, window.Resources["WpPanel"]) && hint.HasAnimatedProperties,
            "O traço mostra o nome da pasta em uma dica temática com fade");
        WaitFor(() => hint.Opacity == 1);
        Capture(hint, args, "dica-guia");
        PointAt(UIElement.MouseLeaveEvent);
        Require(hint.IsVisible && hint.HasAnimatedProperties, "A dica começa a desaparecer antes de fechar");
        WaitFor(() => Hint() is null);
        preferences.Motion = "Reduzir";
        PointAt(UIElement.MouseEnterEvent);
        WaitFor(() => Hint() is { Opacity: 1, HasAnimatedProperties: false });
        PointAt(UIElement.MouseLeaveEvent);
        WaitFor(() => Hint() is null);
        scroll.ScrollToEnd();
        WaitFor(() => guide.OpacityMask is LinearGradientBrush end && end.GradientStops[^1].Color.A == 255);
        Console.WriteLine("PASS GUIA-ROLAGEM-DICA");
    }

    private static void CheckMenuLayout(Window window, ContextMenu menu)
    {
        var item = menu.Items.OfType<MenuItem>().First();
        var header = Elements<ContentPresenter>(item).Single();
        Require(header.TranslatePoint(new Point(), item).X == 8, "O texto do menu começa junto à borda esquerda do item");
        foreach (var divider in menu.Items.OfType<Separator>())
        {
            var line = Elements<Border>(divider).Single();
            double left = line.TranslatePoint(new Point(), item).X;
            double right = item.ActualWidth - left - line.ActualWidth;
            double pixel = 1 / VisualTreeHelper.GetDpi(line).DpiScaleY;
            Require(Math.Abs(left - right) < pixel * 2 && left > 0 && Math.Abs(line.ActualHeight - 1) <= pixel / 2 &&
                Equals(line.Background, window.Resources["WpMenuDivider"]),
                $"Divisória do menu fora do padrão: esquerda={left}, direita={right}, altura={line.ActualHeight}, " +
                $"cor={line.Background}, esperada={window.Resources["WpMenuDivider"]}");
        }
    }

    private static void CheckFlatExplorer(Window window)
    {
        var drawer = Find<Border>(window, border => AutomationProperties.GetName(border) == "Painel da árvore");
        Require(drawer.Child is Border pane && ReferenceEquals(pane.Background, window.Background) &&
            ReferenceEquals(Elements<TreeView>(drawer).Single().Background, window.Background),
            "O painel da árvore e a lista acompanham o fundo da janela");
        var selector = Find<Button>(window, button => AutomationProperties.GetName(button) == "Visualização atual: Teia");
        Require(selector.Background is SolidColorBrush { Color.A: 0 } && selector.BorderThickness == new Thickness(0),
            "O seletor de visualização fica sem caixa de fundo");
        var disk = Find<TextBlock>(drawer, label => AutomationProperties.GetName(label).StartsWith("Disco atual:"));
        Require(disk.TextAlignment == TextAlignment.Center && disk.VerticalAlignment == VerticalAlignment.Center,
            "O nome do disco fica centralizado no rodapé da árvore");
    }

    private static void CheckDarkInk(Window window, Color text, Color topBar)
    {
        Require(window.Foreground is SolidColorBrush body && body.Color == text &&
            Elements<Button>(window).Where(button => AutomationProperties.GetName(button) is "Buscar pasta" or "Fechar janela"
                || Equals(button.Content, "Arquivo")).All(button => button.Foreground is SolidColorBrush ink && ink.Color == topBar),
            "O texto principal e a barra superior usam tons diferentes");
    }

    private static void CheckWebCenterColor(Window window)
    {
        var chart = Find<Canvas>(window, canvas => AutomationProperties.GetName(canvas) == "Área de visualização");
        var center = Find<Button>(chart, button => Equals(button.Content, "Disco C:"));
        Require(ReferenceEquals(center.Background, window.Resources["WpAccent"]) &&
            Equals(center.Foreground, Explorer.ContrastText(center.Background)), "O centro da Teia usa o destaque do tema com texto contrastante");
    }

    private static void CheckMaximizedWorkArea(Window window, string[] args)
    {
        var monitor = new Int32Rect(-1920, -120, 1920, 1080);
        var workWithLeftTaskbar = new Int32Rect(-1860, -120, 1860, 1080);
        Require(WindowFrame.RelativeWorkArea(monitor, workWithLeftTaskbar) == new Int32Rect(60, 0, 1860, 1080),
            "A barra lateral é descontada inclusive em monitores com origem negativa");
        ClickNamed(window, "Maximizar janela");
        WaitFor(() => window.WindowState == WindowState.Maximized);
        window.UpdateLayout();
        Require(WindowFrame.TryGetMonitorBounds(new WindowInteropHelper(window).Handle, out _, out var work),
            "Área de trabalho do monitor disponível");
        var client = (FrameworkElement)window.Content;
        var start = client.PointToScreen(new Point());
        var end = client.PointToScreen(new Point(client.ActualWidth, client.ActualHeight));
        Require(Math.Abs(start.X - work.X) <= 2 && Math.Abs(start.Y - work.Y) <= 2 &&
            Math.Abs(end.X - work.X - work.Width) <= 2 && Math.Abs(end.Y - work.Y - work.Height) <= 2,
            $"A janela maximizada redimensiona o conteúdo para a área útil ({start}–{end}; {work})");
        Capture(window, args, "janela-maximizada");
    }
}

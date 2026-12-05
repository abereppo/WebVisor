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
            var title = Elements<TextBlock>(window).Single(label => label.Text == "WherePath");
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
            Click(window, "Escuro");
            ClickNamed(window, "Fechar configurações");
            CheckDarkInk(window, Color.FromRgb(214, 214, 214), Color.FromRgb(175, 175, 175));
            Capture(window, args, "wherepath-composicao-escuro");
            ClickNamed(window, "Configurações");
            Click(window, "WherePath");
            ClickNamed(window, "Fechar configurações");

            window.Resources[SystemParameters.MenuPopupAnimationKey] = PopupAnimation.Fade;
            var location = Find<Button>(window, button => AutomationProperties.GetName(button) == "Localização atual");
            ClickNamed(window, "Localização atual");
            var locationMenu = location.ContextMenu;
            Require(locationMenu.IsOpen && LogicalTreeHelper.GetParent(locationMenu) is Popup { PopupAnimation: PopupAnimation.None },
                "O menu de localização abre sem animação mesmo quando o sistema usa transições");
            var locationItem = locationMenu.Items.OfType<MenuItem>().First();
            var locationPadding = locationItem.Padding;
            Capture(locationMenu, args, "menu-localizacao");
            CheckMenuLayout(window, locationMenu);
            locationMenu.IsOpen = false;
            Pump();
            ClickNamed(window, "Visualização atual: Teia");
            var modeMenu = Find<Popup>(window, popup => popup.IsOpen);
            var modeCard = (Border)modeMenu.Child;
            var modeItem = Elements<Button>(modeCard).First();
            Require(modeCard.BorderBrush is SolidColorBrush modeOutline && locationMenu.BorderBrush is SolidColorBrush menuOutline &&
                modeOutline.Color == menuOutline.Color && modeItem.Padding == locationPadding &&
                modeItem.Margin == locationItem.Margin && modeItem.FontSize == locationItem.FontSize,
                $"Os menus de visualização e localização divergem no contorno ou alinhamento. " +
                $"Recuo: {modeItem.Padding} e {locationPadding}. Margem: {modeItem.Margin} e {locationItem.Margin}. " +
                $"Fonte: {modeItem.FontSize} e {locationItem.FontSize}.");
            Capture(modeCard, args, "menu-visualizacao");
            modeMenu.IsOpen = false;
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
            ClickNamed(window, "Voltar no histórico");
            WaitFor(() => Elements<Button>(window).Any(b => AutomationProperties.GetName(b) == "Projetos" && b.IsEnabled));
            ClickNamed(window, "Avançar no histórico");
            WaitFor(() => Elements<TextBlock>(window).Any(t => t.Text == "Projetos"));
            ChooseViewOption(window, "Mostrar painel de detalhes");
            WaitFor(() => Elements<ListView>(window).Any(list => list.Items.Count == 1));
            ClickNamed(window, "Fechar detalhes");
            Require(!Elements<ListView>(window).Any(), "O painel de detalhes devolve espaço à Teia ao fechar");
            CheckMaximizedWorkArea(window, args);
            Console.WriteLine("PASS FIGMA-COMPOSICAO");
        }
        finally { window.Close(); }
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

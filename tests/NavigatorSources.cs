using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using WherePath;

internal static partial class Program
{
    private static void NavigatorSources(string fixture)
    {
        string first = Directory.CreateDirectory(Path.Combine(fixture, "Primeiro volume")).FullName;
        string second = Directory.CreateDirectory(Path.Combine(fixture, "Segundo volume")).FullName;
        string blocked = Directory.CreateDirectory(Path.Combine(fixture, "Não autorizado")).FullName;
        string root = Directory.CreateDirectory(Path.Combine(first, "Área de trabalho")).FullName;
        string big = Directory.CreateDirectory(Path.Combine(root, "Grande")).FullName;
        string last = Directory.CreateDirectory(Path.Combine(root, "Z-final")).FullName;
        File.WriteAllBytes(Path.Combine(big, "volume.dat"), new byte[8000]);
        for (int i = 0; i < 80; i++) Directory.CreateDirectory(Path.Combine(big, $"Detalhe {i:00}"));
        string file = Path.Combine(last, "origem.txt");
        File.WriteAllBytes(file, new byte[123]);
        File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nHostUrl=https://cdn.example.org/origem.txt\r\n");
        string firstByName = Directory.CreateDirectory(Path.Combine(root, "A-entrada")).FullName;
        for (int i = 0; i < 35; i++) Directory.CreateDirectory(Path.Combine(root, $"Pasta {i:00}"));
        Directory.SetLastWriteTimeUtc(last, DateTime.UtcNow.AddDays(1));

        var storage = new Storage();
        var startup = new StartupScanResult(first, storage.WarmUp(first, _ => { }, default));
        var preferences = new Preferences { Drives = [first, second], Motion = "Ativar", Float = false, Unit = "B", Precision = 0 };
        var store = new PreferenceStore(Path.Combine(fixture, "navigator-preferences.json"));
        var window = new Explorer(storage, preferences, store, startup, () =>
            [new(first, 20000, 10000, "Disco A"), new(second, 20000, 10000, "Disco B"), new(blocked, 20000, 10000, "Disco bloqueado")]);
        window.Show();
        try
        {
            Pump();
            bool DiskInFocus(string name, string path) =>
                Elements<TextBlock>(window).Any(label => AutomationProperties.GetName(label) == $"Disco atual: {name}") &&
                Elements<TreeView>(window).Any(tree => tree.Items.OfType<TreeViewItem>().Any(item => Equals(item.Tag, path)));
            var volumes = OpenNavigatorPopup(window, "Selecionar disco");
            Require(Elements<Button>(volumes).Any(button => Equals(button.Content, "Disco bloqueado · Autorizar")),
                "Disco sem permissão aparece com indicação de autorização");
            Click(volumes, "Disco B");
            WaitFor(() => DiskInFocus("Disco B", second));
            ClickNamed(window, "Próximo disco");
            WaitFor(() => DiskInFocus("Disco A", first));
            ClickNamed(window, "Disco anterior");
            WaitFor(() => DiskInFocus("Disco B", second));
            Require(!preferences.Drives.Contains(blocked), "As setas alternam apenas entre discos autorizados");
            Console.WriteLine("PASS FONTE-DISCOS");

            var form = OpenNavigatorPopup(window, "Adicionar pasta por endereço");
            var input = Find<TextBox>(form, box => AutomationProperties.GetName(box) == "Endereço da pasta");
            input.Text = "pasta-relativa";
            Click(form, "Abrir como raiz");
            Require(Elements<TextBlock>(form).Any(label => label.IsVisible && label.Text.StartsWith("Informe um caminho completo")),
                "O formulário mantém o erro de caminho inválido visível");
            input.Text = Path.Combine(first, "pasta-inexistente");
            Click(form, "Abrir como raiz");
            WaitFor(() => Elements<TextBlock>(form).Any(label => label.IsVisible && label.Text.StartsWith("A pasta não existe")));
            Require(DiskInFocus("Disco B", second), "A pasta inexistente não muda a raiz em foco");
            input.Text = $"  \"{root}\"  ";
            Click(form, "Abrir como raiz");
            WaitFor(() => Elements<TreeView>(window).Any(tree => tree.Items.OfType<TreeViewItem>().Any(item =>
                Equals(item.Tag, root) && item.Items.OfType<TreeViewItem>().Count() == 38)));
            Require(Elements<Button>(window).Any(button => Equals(button.Content, "Área de trabalho") && !button.IsEnabled) &&
                !Elements<Button>(window).Any(button => Equals(button.Content, "Primeiro volume")),
                "A pasta escolhida vira a raiz da árvore e da navegação");
            Console.WriteLine("PASS FONTE-PASTA");

            void Sort(string label, string expected)
            {
                Click(OpenNavigatorPopup(window, "Ordenar pastas"), label);
                var tree = Elements<TreeView>(window).Single();
                var boundRoot = (TreeViewItem)tree.Items[0];
                Require(Equals(((TreeViewItem)boundRoot.Items[0]).Tag, expected), $"Ordenação por {label}");
            }
            Sort("Data de modificação", last);
            Sort("Tamanho", big);
            Sort("Ordem alfabética", firstByName);
            var guide = Find<ListBox>(window, list => AutomationProperties.GetName(list) == "Guia de subpastas da Teia");
            Require(guide.Items.Count == 38 && guide.Items[^1] is Entry final && final.Path == last,
                "Guia acompanha todas as subpastas imediatas e a ordem escolhida");
            var sidebar = Elements<TreeView>(window).Single();
            var scroll = Elements<ScrollViewer>(sidebar).First();
            Require(scroll.ScrollableHeight > 0 && scroll.VerticalScrollBarVisibility == ScrollBarVisibility.Hidden &&
                !Elements<ScrollBar>(scroll).Any(bar => bar.IsVisible), "A árvore tem área rolável com a barra lateral oculta");
            var rootItem = (TreeViewItem)sidebar.Items[0];
            var expanded = rootItem.Items.OfType<TreeViewItem>().Single(item => Equals(item.Tag, big));
            var following = rootItem.Items.OfType<TreeViewItem>().Single(item => Equals(item.Tag, Path.Combine(root, "Pasta 00")));
            expanded.IsExpanded = true;
            WaitFor(() => expanded.Items.Count == 81 && scroll.ExtentHeight > 2000);
            expanded.IsExpanded = false;
            var expandedSubtree = (FrameworkElement)expanded.Template.FindName("Subtree", expanded);
            WaitFor(() => !expandedSubtree.IsVisible);
            var linkedRow = (FrameworkElement)following.Template.FindName("Row", following);
            Require(linkedRow.RenderTransform is TranslateTransform { HasAnimatedProperties: true },
                "Ao fechar uma pasta grande, a próxima linha volta à área visível deslizando");
            WaitFor(() => linkedRow.RenderTransform.Value.IsIdentity);

            var folder = (TreeViewItem)rootItem.Items[^1];
            double initial = scroll.VerticalOffset;
            guide.SelectedItem = guide.Items[^1];
            WaitFor(() =>
            {
                if (!folder.IsSelected || scroll.VerticalOffset <= initial + 10 || !folder.IsDescendantOf(scroll)) return false;
                double y = folder.TranslatePoint(new Point(0, 0), scroll).Y;
                return y >= 0 && y + folder.ActualHeight <= scroll.ViewportHeight + 2;
            });
            Require(Elements<TextBlock>(window).Any(label => label.Text == "Área de trabalho"),
                "O guia seleciona na árvore sem trocar a pasta em foco");
            folder.IsExpanded = true;
            WaitFor(() => folder.Items.OfType<TreeViewItem>().Any(item => item.Tag is Entry entry && entry.Path == file));
            folder.Items.OfType<TreeViewItem>().Single(item => item.Tag is Entry entry && entry.Path == file).IsSelected = true;
            WaitFor(() => Elements<Button>(window).Any(button => Equals(button.Content, "Download: cdn.example.org")));
            Require(Elements<TextBlock>(window).Any(label => label.Text == "Tamanho: 123 B"), "Arquivo selecionado mostra tamanho e origem");
            ClickNamed(window, "Recolher subpastas");
            Require(!folder.IsExpanded && ((TreeViewItem)sidebar.Items[0]).IsExpanded, "Somente a raiz permanece expandida");
            ClickNamed(window, "Expandir subpastas");
            Require(folder.IsExpanded, "O botão abre as subpastas do primeiro nível");
            ClickNamed(window, "Recolher subpastas");
            Require(!folder.IsExpanded, "O mesmo botão recolhe as subpastas que abriu");
            window.AuthorizeAndOpen(last);
            WaitFor(() => Elements<TextBlock>(window).Any(label => label.Text == "Z-final") &&
                Elements<ListBox>(window).Any(list => AutomationProperties.GetName(list) == "Guia de subpastas da Teia" && list.Items.Count == 0));
            ChooseViewOption(window, "Atualizar leitura");
            WaitFor(() => !Elements<Button>(window).Any(button => button.IsVisible && Equals(button.Content, "Cancelar leitura")));
            Require(Equals(Elements<TreeView>(window).Single().Items.OfType<TreeViewItem>().Single().Tag, root),
                "Atualizar uma subpasta conserva a raiz escolhida no formulário");
            Console.WriteLine("PASS FONTE-ARVORE-GUIA");
        }
        finally { window.Close(); }
    }

    private static DependencyObject OpenNavigatorPopup(Explorer window, string name)
    {
        ClickNamed(window, name);
        var popup = Find<Popup>(window, candidate => candidate.IsOpen);
        var fill = (SolidColorBrush)window.Resources["WpPanel"];
        var border = (SolidColorBrush)window.Resources["WpBorder"];
        Require(popup.Placement == PlacementMode.Bottom && popup.Child is Border { CornerRadius.TopLeft: 9 } card &&
            Equals(card.Background, fill) && card.BorderBrush is SolidColorBrush outline &&
            outline.Color != border.Color && outline.Color != fill.Color,
            "O pop-in abre abaixo do botão, com fundo temático, cantos arredondados e contorno discreto");
        return popup.Child;
    }

    private static void ClickNamed(DependencyObject element, string name)
    {
        Find<Button>(element, button => AutomationProperties.GetName(button) == name)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }

    private static void ChooseViewOption(Explorer window, string caption)
    {
        var menu = ViewOptionsMenu(window);
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, caption)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.IsOpen = false;
        Pump();
    }

    private static ContextMenu ViewOptionsMenu(Explorer window)
    {
        var more = Find<Button>(window, button => AutomationProperties.GetName(button) == "Opções da visualização");
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        return more.ContextMenu;
    }
}

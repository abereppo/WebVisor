using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
            Require((chart.Parent as Grid)?.Parent is Border { Background: null },
                "O fundo da Teia é o mesmo da janela");
            Capture(window, args, "wherepath-composicao");
            ClickNamed(window, "Configurações");
            Click(window, "Claro");
            ClickNamed(window, "Fechar configurações");
            Capture(window, args, "wherepath-composicao-claro");
            ClickNamed(window, "Configurações");
            Click(window, "WherePath");
            ClickNamed(window, "Fechar configurações");

            var tools = ViewOptionsMenu(window);
            var metric = tools.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Métrica"));
            metric.IsSubmenuOpen = true;
            Pump();
            Require(metric.Template.FindName("PART_Popup", metric) is Popup { IsOpen: true }, "Submenu temático abre os controles de métrica");
            metric.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Arquivos")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            tools.IsOpen = false;
            Pump();
            Require(preferences.Metric == Metric.Files, "A métrica continua acessível nas opções da visualização");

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
            Console.WriteLine("PASS FIGMA-COMPOSICAO");
        }
        finally { window.Close(); }
    }
}

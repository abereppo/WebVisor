using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PdfSharp.Pdf.IO;
using WherePath;

internal static partial class Program
{
    private static void Motor020(string workspace, string path, string root, string download)
    {
        var engine = new Storage();
        var updates = new List<Snapshot>();
        var total = engine.Scan(path, [root], new(), updates.Add, default);
        Require(updates.Count > 0 && !updates[0].Complete && updates[0].Folders.Single().Name == "Subpasta" &&
            !updates[0].Folders[0].Complete && total.Complete && total.Folders[0].Size == 2048,
            "Primeiro nível antes dos tamanhos e resultado convergente");
        Console.WriteLine("PASS WP-01");
        Console.WriteLine("PASS WP-02");

        long before = engine.DirectoriesRead;
        var reused = engine.Scan(path, [root], default);
        Require(reused.Folders[0].Size == 2048 && engine.DirectoriesRead - before == 1,
            "Reentrada enumera o nível atual sem repetir os descendentes");
        Console.WriteLine("PASS WP-04");

        var nested = Path.Combine(path, "Subpasta", "nested.txt");
        File.AppendAllText(nested, "novo");
        engine.Invalidate();
        Require(engine.Scan(path, [root], default).Folders[0].Size == 2052, "Atualização invalida o total");
        File.WriteAllBytes(nested, new byte[2048]);
        Console.WriteLine("PASS WP-05");

        using var canceled = new CancellationTokenSource();
        Snapshot? partial = null;
        try
        {
            engine.Scan(path, [root], new(), progress => { partial = progress; canceled.Cancel(); }, canceled.Token);
            throw new InvalidOperationException("A medição continuou depois do cancelamento.");
        }
        catch (OperationCanceledException)
        {
            Require(partial is { Complete: false, Discovered: 1 }, "Primeira atualização preservada");
        }
        Console.WriteLine("PASS WP-03");

        var filtered = engine.Scan(path, [root], new("*.txt", "Curinga", true), null, default);
        Require(filtered.Files.Count == 0 && filtered.Folders.Single().FileCount == 1, "Curinga agrega só arquivos correspondentes");
        var onlyPdf = engine.Scan(path, [root], new(@"\.pdf$", "Expressão regular", true), null, default);
        Require(onlyPdf.Files.Single().Path == download && onlyPdf.Folders.Count == 0, "Expressão regular e pastas vazias");
        var excluded = engine.Scan(path, [root], new("*.pdf\n*.txt\n!Subpasta", "Curinga", true, true), null, default);
        Require(excluded.Files.Single().Path == download && excluded.Folders.Count == 0,
            "Regras combinadas excluem os descendentes da pasta indicada");
        Console.WriteLine("PASS WP-25");

        Require(total.Files.Single().Allocated is >= 0 && total.Folders.Single().FileCount == 1,
            "Metadados nativos de alocação e contagem");
        Console.WriteLine("PASS WP-22");

        string longBase = Directory.CreateDirectory(Path.Combine(workspace, "long")).FullName;
        string deep = longBase;
        for (int i = 0; i < 5; i++) deep = Directory.CreateDirectory(Path.Combine(deep, new string('a', 53))).FullName;
        File.WriteAllText(Path.Combine(deep, "length.txt"), "1234567");
        Require(deep.Length > 260 && engine.Scan(longBase, [root], default).Folders.Single().Size == 7,
            "Caminhos longos");
        Require(Storage.Allowed(@"\\host\store\folder", [@"\\host\store\"]) &&
            !Storage.Allowed(@"\\host\store-extra", [@"\\host\store\"]), "Compartilhamento aprovado por limite de caminho");
        Require(NtfsAllocationAndCompression(workspace), "Compressão e descompressão NTFS em fixture");
        Console.WriteLine("PASS WP-29");

        string pdf = Path.Combine(workspace, "Relatório.pdf");
        Reports.WritePdf(pdf, "São Paulo", Enumerable.Range(0, 49)
            .Select(i => new ReportRow($"Diretório {i}", i % 4, 2048, 4096, 1)).ToArray(), true);
        using var document = PdfReader.Open(pdf, PdfDocumentOpenMode.Import);
        Require(document.PageCount == 2 && document.Info.Title.Contains("São Paulo"), "PDF multipágina recuperável");
        Console.WriteLine("PASS WP-27");
    }

    private static bool NtfsAllocationAndCompression(string workspace)
    {
        string file = Path.Combine(workspace, "compressao.txt");
        File.WriteAllText(file, new string('A', 72 * 1024));
        Require(new DriveInfo(Path.GetPathRoot(file)!).DriveFormat == "NTFS", "O teste de compressão precisa de NTFS.");
        var type = typeof(Storage).Assembly.GetType("WherePath.NtfsCompression")!;
        var apply = type.GetMethod("Apply")!;
        apply.Invoke(null, [file, true]);
        bool compressed = File.GetAttributes(file).HasFlag(FileAttributes.Compressed);
        apply.Invoke(null, [file, false]);
        return compressed && !File.GetAttributes(file).HasFlag(FileAttributes.Compressed);
    }

    private static async Task WebDav020()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string root = $"http://127.0.0.1:{port}/raiz/";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        int requests = 0;
        Task host = Task.Run(async () =>
        {
            foreach (string directory in new[] { "raiz", "raiz/pasta" })
            {
                using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
                using var network = connection.GetStream();
                using var lines = new StreamReader(network, Encoding.ASCII, false, 1024, leaveOpen: true);
                string? request = await lines.ReadLineAsync(timeout.Token);
                Require(request == $"PROPFIND /{directory}/ HTTP/1.1", "PROPFIND limitado à pasta selecionada");
                bool depth = false;
                int bodyLength = 0;
                while (await lines.ReadLineAsync(timeout.Token) is string header && header.Length > 0)
                {
                    depth |= header.Equals("Depth: 1", StringComparison.OrdinalIgnoreCase);
                    if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        bodyLength = int.Parse(header[(header.IndexOf(':') + 1)..].Trim());
                }
                Require(depth, "Somente descendentes imediatos por requisição");
                if (bodyLength != 0) await lines.ReadBlockAsync(new char[bodyLength].AsMemory(), timeout.Token);
                string xml = directory == "raiz" ? """
                    <D:multistatus xmlns:D="DAV:">
                      <D:response><D:href>/raiz/</D:href><D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>
                      <D:response><D:href>/raiz/pasta/</D:href><D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>
                      <D:response><D:href>/outra/fuga.pdf</D:href><D:propstat><D:prop><D:getcontentlength>900</D:getcontentlength></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>
                    </D:multistatus>
                    """ : """
                    <D:multistatus xmlns:D="DAV:">
                      <D:response><D:href>/raiz/pasta/relat%C3%B3rio.pdf</D:href><D:propstat><D:prop><D:getcontentlength>247</D:getcontentlength></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>
                    </D:multistatus>
                    """;
                byte[] bytes = Encoding.UTF8.GetBytes(xml);
                byte[] response = Encoding.ASCII.GetBytes($"HTTP/1.1 207 Multi-Status\r\nContent-Type: application/xml\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                await network.WriteAsync(response, timeout.Token);
                await network.WriteAsync(bytes, timeout.Token);
                requests++;
            }
        });
        var engine = new Storage();
        var result = await Task.Run(() => engine.Scan(root, [root], timeout.Token), timeout.Token).ConfigureAwait(false);
        await host.ConfigureAwait(false);
        Require(result.Folders.Single().Name == "pasta" && result.Folders.Single().Size == 247 &&
            result.Folders.Single().Allocated is null && result.Files.Count == 0 && requests == 2,
            "Leitura WebDAV com soma de pasta e escopo restrito");
        Console.WriteLine("PASS WP-21 WebDAV e limites UNC; MTP físico não exercitado");
    }

    private static void Picker020(Explorer owner, PreferenceStore store, string[] args)
    {
        var initial = store.Load().Colors.ToDictionary();
        var trigger = Find<Button>(owner, button => AutomationProperties.GetName(button) == "Escolher cor de destaques e links");
        void Open(bool apply)
        {
            owner.Dispatcher.BeginInvoke(new Action(() =>
            {
                var picker = Application.Current.Windows.OfType<ColorPicker>().Single();
                var settings = Find<DockPanel>(owner, pane => AutomationProperties.GetName(pane) == "Configurações do WherePath");
                Require(settings.Parent is Border { BorderBrush: SolidColorBrush settingsBorder } &&
                    picker.Content is Border { BorderBrush: SolidColorBrush pickerBorder, CornerRadius.TopLeft: 14 } &&
                    pickerBorder.Color == settingsBorder.Color, "O seletor usa o mesmo contorno do pop-in de Configurações");
                var hue = Find<Slider>(picker, x => AutomationProperties.GetName(x) == "Matiz");
                hue.Value = 136;
                picker.UpdateLayout();
                var rail = (Border)hue.Template.FindName("HueRail", hue);
                var track = (Track)hue.Template.FindName("PART_Track", hue);
                double thumbX = track.Thumb.TranslatePoint(new Point(track.Thumb.ActualWidth / 2, 0), rail).X;
                Require(hue.IsMoveToPointEnabled && Math.Abs(thumbX / rail.ActualWidth - hue.Value / hue.Maximum) < .02,
                    "A alça de matiz coincide com a posição da cor na faixa");
                var spectrum = Find<Canvas>(picker, x => AutomationProperties.GetName(x) == "Saturação e brilho");
                var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(spectrum), 0, Key.Left)
                    { RoutedEvent = Keyboard.KeyDownEvent };
                spectrum.RaiseEvent(key);
                var preview = picker.Value;
                Require(preview.G > preview.R && preview.G > preview.B, "Seleção verde pelo gradiente sem digitar o hex");
                WaitFor(() => picker.Opacity >= .99);
                Capture(picker, args, "seletor-de-cor");
                Click(picker, apply ? "Aplicar cor" : "Cancelar");
                Require(picker.IsVisible && picker.HasAnimatedProperties, "O seletor recebe transição de fechamento");
            }), DispatcherPriority.ApplicationIdle);
            trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        Open(false);
        Require(store.Load().Colors.Count == initial.Count, "Cancelar conserva as preferências");
        Open(true);
        var saved = store.Load().Colors["Alto contraste/Destaque"];
        Require(ColorPicker.TryHex(saved, out var color) && color.G > color.R && color.G > color.B,
            "Cor escolhida visualmente persiste no tema");
        Console.WriteLine("PASS WP-17");
        Console.WriteLine("PASS WP-18");
        Console.WriteLine("PASS WP-19");
    }
}

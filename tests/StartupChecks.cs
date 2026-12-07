using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32.SafeHandles;
using WherePath;

internal static partial class Program
{
    private static void StartupChecks(string fixture, string[] args)
    {
        string source = Path.Combine(fixture, "Disco de teste");
        string branch = Directory.CreateDirectory(Path.Combine(source, "Projetos", "Fontes")).Parent!.FullName;
        File.WriteAllBytes(Path.Combine(branch, "Fontes", "exemplo.txt"), new byte[127]);
        string blocked = Directory.CreateDirectory(Path.Combine(source, "Sem leitura")).FullName;
        File.WriteAllBytes(Path.Combine(blocked, "oculto.bin"), new byte[19]);
        using (var exclusive = OpenExclusiveDirectory(blocked, 1, 0, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
        {
            Require(!exclusive.IsInvalid, "Abre diretório de teste sem compartilhamento de leitura");
            StartupNavigation(source, branch, args);
        }

        StartupPermissionDenied(source, fixture);
        StartupRetry(fixture);
        StartupCancel(source);
        MeasureStartup(fixture);
    }

    private static void StartupNavigation(string source, string branch, string[] args)
    {
        Require(App.SystemVolumePath(@"Q:\Windows\System32") == @"Q:\", "Descobre a unidade pelo diretório do Windows");
        using var resume = new ManualResetEventSlim();
        var storage = new Storage();
        var store = new PreferenceStore(Path.Combine(Path.GetDirectoryName(source)!, "startup-preferences.json"));
        var preferences = new Preferences { Motion = "Reduzir", Details = false, Theme = "WherePath", Unit = "B", Precision = 0 };
        store.Save(preferences);
        var explorer = StartupExplorer(storage, preferences, store);
        var opening = explorer.OpenStartup(source, (path, report, token) => storage.WarmUp(path, value =>
        {
            Require(path == source, "Somente a raiz escolhida foi entregue ao motor");
            report(value);
            if (value.Visited == 1) resume.Wait(token);
        }, token), []);
        try
        {
            WaitFor(() => Elements<Button>(explorer).Any(button => Equals(button.Content, "Permitir leitura") && button.IsVisible));
            var loading = Elements<StartupView>(explorer).Single();
            IntPtr handle = new WindowInteropHelper(explorer).Handle;
            var size = explorer.RenderSize;
            using (var systemTheme = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                Color system = SystemParameters.HighContrast ? Colors.Black : systemTheme?.GetValue("AppsUseLightTheme") is 0
                    ? Color.FromRgb(24, 24, 24) : Colors.White;
                Require(loading.Background is SolidColorBrush brush && brush.Color == system,
                    "A permissão da primeira abertura usa o tema do Windows");
            }
            Brush startupFill = loading.Background;
            Require(storage.DirectoriesRead == 0 && !opening.IsCompleted && !store.Load().Configured,
                "A primeira abertura aguarda consentimento antes de ler ou salvar");
            Capture(explorer, args, "permissao-inicial");
            Click(explorer, "Permitir leitura");
            WaitFor(() => Elements<TextBlock>(explorer).Any(text => text.Text == "Pastas varridas: 1  |  Itens ignorados: 0"));
            Require(explorer.IsVisible && Application.Current.MainWindow == explorer && !opening.IsCompleted &&
                explorer.RenderSize == size && loading.ActualWidth >= size.Width - 1 && loading.ActualHeight >= size.Height - 33 &&
                Equals(startupFill, loading.Background) && storage.DirectoriesRead == 1,
                "O carregamento mantém o tamanho, tema inicial e janela enquanto a leitura avança");
            Require(store.Load().Configured && store.Load().Drives.SequenceEqual([source]),
                "O primeiro aceite autoriza e salva somente o disco oferecido");
            var graph = (Canvas)loading.FindName("LoadingGraph");
            var bar = (ProgressBar)loading.FindName("Activity");
            var counts = (TextBlock)loading.FindName("Counts");
            Require(graph.Children.OfType<System.Windows.Shapes.Ellipse>().Count() == 4 &&
                graph.Children.OfType<System.Windows.Shapes.Line>().Count() == 3 && bar.IsIndeterminate &&
                graph.TranslatePoint(new Point(), loading).Y < bar.TranslatePoint(new Point(), loading).Y &&
                bar.TranslatePoint(new Point(), loading).Y < counts.TranslatePoint(new Point(), loading).Y,
                "A mini-teia, a barra e a contagem seguem a ordem do layout");
            Console.WriteLine("PASS INIT-01");
            Console.WriteLine("PASS INIT-02");
            Capture(explorer, args, "inicializacao");
            resume.Set();
            WaitFor(() => opening.IsCompleted);
            opening.GetAwaiter().GetResult();
            WaitFor(() => Elements<TextBlock>(explorer).Any(text => text.Text == "Projetos\n127 B"));

            Require(!loading.IsVisible && explorer.IsVisible && storage.DirectoriesRead == 4 && explorer.RenderSize == size &&
                new WindowInteropHelper(explorer).Handle == handle && Application.Current.MainWindow == explorer &&
                Elements<TextBlock>(explorer).Any(text => text.Text == Path.GetFileName(source)),
                "A Teia aparece na mesma janela, com os totais e o disco já em foco");
            Console.WriteLine("PASS INIT-03");
            Require(Elements<Button>(explorer).Any(button => AutomationProperties.GetName(button) == "Localização atual" &&
                AutomationProperties.GetHelpText(button) == "1 item ignorado. Tamanho parcial.") &&
                loading.Completion.Result?.Snapshot.Skipped == 1 && !Elements<ListView>(explorer).Any(),
                "Leitura parcial sinalizada com painel de detalhes oculto e pasta acessível visível");
            Console.WriteLine("PASS INIT-05");

            Find<Button>(explorer, button => AutomationProperties.GetName(button) == "Projetos")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => Elements<TextBlock>(explorer).Any(text => text.Text == "Fontes\n127 B"));
            Require(storage.DirectoriesRead == 5, "O clique na teia reenumera somente o nível atual");
            string alias = Path.Combine(source, "projetos");
            var sameFolder = storage.Scan(alias, [source], default);
            Require(storage.DirectoriesRead == 6 && sameFolder.Folders.Single().Size == 127,
                $"Um caminho com outra capitalização conserva os totais da pasta já medida (leituras: {storage.DirectoriesRead})");
            File.WriteAllBytes(Path.Combine(branch, "Fontes", "exemplo.txt"), new byte[171]);
            var filtered = storage.Scan(branch, [source], new("ausente"), null, default);
            Require(filtered.Folders.Single().Size == 0, "O filtro não recupera totais incompatíveis do índice inicial");
            storage.Invalidate();
            Require(storage.Scan(branch, [source], default).Folders.Single().Size == 171, "Atualizar descarta o índice inicial");
            Console.WriteLine("PASS INIT-04");
        }
        finally
        {
            if (explorer.IsVisible) explorer.Close();
        }
    }

    private static Explorer StartupExplorer(Storage storage, Preferences preferences, PreferenceStore store)
    {
        var explorer = new Explorer(storage, preferences, store, null, () => [], deferStartup: true);
        Application.Current.MainWindow = explorer;
        return explorer;
    }

    private static void StartupPermissionDenied(string source, string fixture)
    {
        var storage = new Storage();
        var store = new PreferenceStore(Path.Combine(fixture, "startup-denied.json"));
        var explorer = StartupExplorer(storage, new() { Motion = "Reduzir" }, store);
        var opening = explorer.OpenStartup(source, storage.WarmUp, []);
        Click(explorer, "Não permitir");
        WaitFor(() => opening.IsCompleted);
        opening.GetAwaiter().GetResult();
        Require(!explorer.IsVisible && storage.DirectoriesRead == 0 && !store.Load().Configured,
            "Negar encerra o aplicativo sem ler ou gravar permissões");

        var revoked = new Preferences { Configured = true, Motion = "Reduzir" };
        explorer = StartupExplorer(storage, revoked, store);
        opening = explorer.OpenStartup(source, storage.WarmUp, []);
        try
        {
            WaitFor(() => opening.IsCompleted);
            Require(explorer.IsVisible && storage.DirectoriesRead == 0 && revoked.Drives.Count == 0 &&
                !Elements<StartupView>(explorer).Any(),
                "O disco revogado nas configurações não é lido nem autorizado de novo ao abrir");
        }
        finally { explorer.Close(); }
        Console.WriteLine("PASS INIT-PERMISSAO");
    }

    private static void StartupRetry(string fixture)
    {
        string missing = Path.Combine(fixture, "Nova raiz");
        var storage = new Storage();
        var explorer = StartupExplorer(storage, new() { Configured = true, Motion = "Ativar", Theme = "Escuro", Drives = [missing] }, new());
        var opening = explorer.OpenStartup(missing, storage.WarmUp, []);
        try
        {
            WaitFor(() => Elements<Button>(explorer).Any(button => Equals(button.Content, "Tentar novamente") && button.IsVisible));
            var loading = Elements<StartupView>(explorer).Single();
            Require(!opening.IsCompleted && loading.Background is SolidColorBrush { Color: var color } &&
                color == Color.FromRgb(24, 24, 24) && Find<Button>(loading, button => Equals(button.Content, "Sair")).IsVisible,
                "A abertura autorizada usa o tema salvo e a falha oferece recuperação");
            IntPtr handle = new WindowInteropHelper(explorer).Handle;
            Directory.CreateDirectory(missing);
            Click(loading, "Tentar novamente");
            WaitFor(() => opening.IsCompleted);
            opening.GetAwaiter().GetResult();
            WaitFor(() => !loading.IsVisible);
            Require(loading.Completion.Result?.Path == missing && new WindowInteropHelper(explorer).Handle == handle &&
                explorer.IsVisible, "Nova tentativa abre a raiz e conclui o fade na mesma janela");
            Console.WriteLine("PASS INIT-06");
        }
        finally { explorer.Close(); }
    }

    private static void StartupCancel(string source)
    {
        using var cancelled = new CancellationTokenSource();
        var storage = new Storage();
        try
        {
            _ = storage.WarmUp(source, progress => { if (progress.Visited == 4) cancelled.Cancel(); }, cancelled.Token);
            throw new InvalidOperationException("O índice cancelado foi publicado");
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
        long before = storage.DirectoriesRead;
        storage.Scan(source, [source], default);
        Require(storage.DirectoriesRead - before == 4, "Nenhum total da leitura cancelada chega ao cache");

        using var worker = new ManualResetEventSlim();
        var explorer = StartupExplorer(storage, new() { Configured = true, Motion = "Reduzir", Drives = [source] }, new());
        var opening = explorer.OpenStartup(source, (_, report, token) =>
        {
            report(new(1, 0));
            token.WaitHandle.WaitOne();
            worker.Set();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Trabalho continuou após sair");
        }, []);
        try
        {
            WaitFor(() => Elements<TextBlock>(explorer).Any(text => text.Text.StartsWith("Pastas varridas: 1")));
            Require(!Elements<Button>(explorer).Any(button => button.IsVisible && Equals(button.Content, "Cancelar")),
                "A tela de carregamento não apresenta botão Cancelar");
            ClickNamed(explorer, "Fechar janela");
            WaitFor(() => worker.IsSet && opening.IsCompleted);
            Require(!explorer.IsVisible, "Fechar encerra a tela e sinaliza a tarefa");
            Console.WriteLine("PASS INIT-07");
        }
        finally { if (explorer.IsVisible) explorer.Close(); }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle OpenExclusiveDirectory(string path, int access, int sharing, IntPtr security,
        int disposition, int flags, IntPtr template);

    private static void MeasureStartup(string fixture)
    {
        const int branches = 24, leaves = 16, filesPerLeaf = 32;
        string root = Path.Combine(fixture, "Desempenho inicial");
        for (int branch = 0; branch < branches; branch++)
        for (int leaf = 0; leaf < leaves; leaf++)
        {
            string path = Directory.CreateDirectory(Path.Combine(root, $"P{branch:00}", $"F{leaf:00}")).FullName;
            for (int file = 0; file < filesPerLeaf; file++)
                File.WriteAllBytes(Path.Combine(path, $"{file:00}.bin"), [0]);
        }

        using var process = Process.GetCurrentProcess();
        var storage = new Storage();
        double scanMs = 0;
        var explorer = StartupExplorer(storage, new() { Configured = true, Motion = "Reduzir", Drives = [root] }, new());
        Snapshot? snapshot = null;
        Snapshot Scan(string path, Action<StartupScanProgress> progress, CancellationToken token)
        {
            var scanTime = Stopwatch.StartNew();
            var result = storage.WarmUp(path, progress, token);
            scanMs = scanTime.Elapsed.TotalMilliseconds;
            return snapshot = result;
        }
        process.Refresh();
        long ramStart = process.WorkingSet64;
        TimeSpan cpuStart = process.TotalProcessorTime;
        var elapsed = Stopwatch.StartNew();
        var opening = explorer.OpenStartup(root, Scan, []);
        try
        {
            WaitFor(() => opening.IsCompleted);
            opening.GetAwaiter().GetResult();
            WaitFor(() => Elements<Canvas>(explorer).Any(canvas => canvas.ActualWidth > 0));
            elapsed.Stop();
        }
        finally
        {
            explorer.Close();
        }
        process.Refresh();
        double cpu = (process.TotalProcessorTime - cpuStart).TotalMilliseconds;
        double ramEnd = process.WorkingSet64 / (1024d * 1024d);
        long folders = storage.DirectoriesRead;
        int files = branches * leaves * filesPerLeaf;
        Require(snapshot is not null && snapshot.Folders.Sum(branch => branch.FileCount) == files && folders == 1 + branches + branches * leaves,
            "Contagem da fonte sintética confere");
        var navigation = Stopwatch.StartNew();
        storage.Scan(snapshot!.Folders[0].Path, [root], default);
        navigation.Stop();
        Require(storage.DirectoriesRead == folders + 1, "Revisita mede somente o nível atual");
        Console.WriteLine(FormattableString.Invariant($"METRICS startup files={files} folders={folders} ui_ms={elapsed.Elapsed.TotalMilliseconds:F2} scan_ms={scanMs:F2} cpu_ms={cpu:F2} working_set_before_mib={ramStart / (1024d * 1024d):F2} working_set_after_mib={ramEnd:F2} revisit_ms={navigation.Elapsed.TotalMilliseconds:F2}"));
    }
}

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
        var preferences = new Preferences { Motion = "Reduzir", Details = false, Drives = [@"Z:\"], Unit = "B", Precision = 0 };
        store.Save(preferences);
        var loading = new StartupWindow(source, (path, report, token) => storage.WarmUp(path, value =>
        {
            Require(path == source, "Somente a raiz escolhida foi entregue ao motor");
            report(value);
            if (value.Visited == 1) resume.Wait(token);
        }, token));
        var application = Application.Current;
        var opening = App.OpenExplorer(application, loading, storage, store, []);
        try
        {
            WaitFor(() => Elements<TextBlock>(loading).Any(text => text.Text == "Pastas visitadas: 1   ·   Itens ignorados: 0"));
            Require(loading.IsVisible && application.MainWindow == loading && !opening.IsCompleted && storage.DirectoriesRead == 1 &&
                !application.Windows.OfType<Explorer>().Any(), "Carregamento visível antes da conclusão");
            Console.WriteLine("PASS INIT-01");
            Console.WriteLine("PASS INIT-02");
            Capture(loading, args, "inicializacao");
            resume.Set();
            WaitFor(() => opening.IsCompleted);
            opening.GetAwaiter().GetResult();
            var explorer = (Explorer)application.MainWindow;
            WaitFor(() => Elements<TextBlock>(explorer).Any(text => text.Text == "Projetos\n127 B"));

            Require(!loading.IsVisible && explorer.IsVisible && storage.DirectoriesRead == 4 &&
                Elements<TextBlock>(explorer).Any(text => text.Text == Path.GetFileName(source)),
                "Explorador abre na raiz medida com totais imediatos");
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
                "Um caminho com outra capitalização conserva os totais da pasta já medida");
            File.WriteAllBytes(Path.Combine(branch, "Fontes", "exemplo.txt"), new byte[171]);
            var filtered = storage.Scan(branch, [source], new("ausente"), null, default);
            Require(filtered.Folders.Single().Size == 0, "O filtro não recupera totais incompatíveis do índice inicial");
            storage.Invalidate();
            Require(storage.Scan(branch, [source], default).Folders.Single().Size == 171, "Atualizar descarta o índice inicial");
            Console.WriteLine("PASS INIT-04");
        }
        finally
        {
            if (loading.IsVisible) loading.Close();
            if (application.MainWindow is Explorer explorer) explorer.Close();
        }
    }

    private static void StartupRetry(string fixture)
    {
        string missing = Path.Combine(fixture, "Nova raiz");
        var storage = new Storage();
        var loading = new StartupWindow(missing, storage.WarmUp);
        loading.Show();
        try
        {
            WaitFor(() => Elements<Button>(loading).Any(button => Equals(button.Content, "Tentar novamente") && button.IsVisible));
            Require(!loading.Completion.IsCompleted && Find<Button>(loading, button => Equals(button.Content, "Sair")).IsVisible,
                "Falha na raiz mantém ações de recuperação");
            Directory.CreateDirectory(missing);
            Click(loading, "Tentar novamente");
            WaitFor(() => loading.Completion.IsCompleted);
            Require(loading.Completion.Result?.Path == missing, "Nova tentativa abre a raiz disponível");
            Console.WriteLine("PASS INIT-06");
        }
        finally { loading.Close(); }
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
        var loading = new StartupWindow(source, (_, report, token) =>
        {
            report(new(1, 0));
            token.WaitHandle.WaitOne();
            worker.Set();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Trabalho continuou após sair");
        });
        loading.Show();
        try
        {
            WaitFor(() => Elements<TextBlock>(loading).Any(text => text.Text.StartsWith("Pastas visitadas: 1")));
            Click(loading, "Cancelar");
            WaitFor(() => worker.IsSet && loading.Completion.IsCompleted);
            Require(loading.Completion.Result is null && !loading.IsVisible, "Cancelar encerra a tela e sinaliza a tarefa");
            Console.WriteLine("PASS INIT-07");
        }
        finally { if (loading.IsVisible) loading.Close(); }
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
        var loading = new StartupWindow(root, (path, progress, token) =>
        {
            var scanTime = Stopwatch.StartNew();
            var result = storage.WarmUp(path, progress, token);
            scanMs = scanTime.Elapsed.TotalMilliseconds;
            return result;
        });
        process.Refresh();
        long ramStart = process.WorkingSet64;
        TimeSpan cpuStart = process.TotalProcessorTime;
        var elapsed = Stopwatch.StartNew();
        Snapshot snapshot;
        Explorer? explorer = null;
        loading.Show();
        try
        {
            WaitFor(() => loading.Completion.IsCompleted);
            var startup = loading.Completion.Result!;
            snapshot = startup.Snapshot;
            bool rendered = false;
            explorer = new Explorer(storage, new() { Motion = "Reduzir" }, new(), startup, () => []);
            explorer.ContentRendered += (_, _) => rendered = true;
            explorer.Show();
            loading.Close();
            WaitFor(() => rendered);
            elapsed.Stop();
        }
        finally
        {
            if (loading.IsVisible) loading.Close();
            explorer?.Close();
        }
        process.Refresh();
        double cpu = (process.TotalProcessorTime - cpuStart).TotalMilliseconds;
        double ramEnd = process.WorkingSet64 / (1024d * 1024d);
        long folders = storage.DirectoriesRead;
        int files = branches * leaves * filesPerLeaf;
        Require(snapshot.Folders.Sum(branch => branch.FileCount) == files && folders == 1 + branches + branches * leaves,
            "Contagem da fonte sintética confere");
        var navigation = Stopwatch.StartNew();
        storage.Scan(snapshot.Folders[0].Path, [root], default);
        navigation.Stop();
        Require(storage.DirectoriesRead == folders + 1, "Revisita mede somente o nível atual");
        Console.WriteLine(FormattableString.Invariant($"METRICS startup files={files} folders={folders} ui_ms={elapsed.Elapsed.TotalMilliseconds:F2} scan_ms={scanMs:F2} cpu_ms={cpu:F2} working_set_before_mib={ramStart / (1024d * 1024d):F2} working_set_after_mib={ramEnd:F2} revisit_ms={navigation.Elapsed.TotalMilliseconds:F2}"));
    }
}

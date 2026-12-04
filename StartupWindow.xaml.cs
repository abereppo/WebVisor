using System.Windows;

namespace WherePath;

internal readonly record struct StartupScanProgress(long Visited, int Skipped);
internal sealed record StartupScanResult(string Path, Snapshot Snapshot);

internal sealed partial class StartupWindow : Window
{
    private readonly string path;
    private readonly Func<string, Action<StartupScanProgress>, CancellationToken, Snapshot> scan;
    private readonly TaskCompletionSource<StartupScanResult?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? active;

    public StartupWindow(string path, Func<string, Action<StartupScanProgress>, CancellationToken, Snapshot> scan)
    {
        this.path = path;
        this.scan = scan;
        InitializeComponent();
    }

    public Task<StartupScanResult?> Completion => completion.Task;

    protected override async void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        await Run();
    }

    protected override void OnClosed(EventArgs e)
    {
        active?.Cancel();
        completion.TrySetResult(null);
        base.OnClosed(e);
    }

    private async void Retry_Click(object sender, RoutedEventArgs e) => await Run();
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private async Task Run()
    {
        if (active is not null || completion.Task.IsCompleted) return;
        using var attempt = new CancellationTokenSource();
        active = attempt;
        Heading.Text = "Preparando o WherePath";
        Description.Text = $"Lendo as pastas do disco do Windows ({path}).";
        Activity.IsIndeterminate = true;
        Activity.Visibility = Visibility.Visible;
        Counts.Visibility = Visibility.Visible;
        ShowCounts(default);
        Retry.Visibility = Visibility.Collapsed;
        Exit.Content = "Cancelar";

        IProgress<StartupScanProgress> progress = new Progress<StartupScanProgress>(value =>
        {
            if (active == attempt && !attempt.IsCancellationRequested) ShowCounts(value);
        });
        try
        {
            var snapshot = await Task.Run(() => scan(path, progress.Report, attempt.Token), attempt.Token);
            if (!attempt.IsCancellationRequested) completion.TrySetResult(new(path, snapshot));
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested) { }
        catch (Exception error) when (Storage.IsReadError(error))
        {
            if (attempt.IsCancellationRequested) return;
            Heading.Text = "Não foi possível ler o disco do Windows";
            Description.Text = "Você pode tentar ler o disco novamente ou sair do WherePath.";
            Activity.IsIndeterminate = false;
            Activity.Visibility = Visibility.Collapsed;
            Counts.Visibility = Visibility.Collapsed;
            Exit.Content = "Sair";
            Retry.Visibility = Visibility.Visible;
            Retry.Focus();
        }
        finally { active = null; }
    }

    private void ShowCounts(StartupScanProgress value) =>
        Counts.Text = $"Pastas visitadas: {value.Visited:N0}   ·   Itens ignorados: {value.Skipped:N0}";
}

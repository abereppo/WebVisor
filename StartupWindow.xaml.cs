using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace WherePath;

internal readonly record struct StartupScanProgress(long Visited, int Skipped);
internal sealed record StartupScanResult(string Path, Snapshot Snapshot);

internal sealed partial class StartupWindow : Window
{
    private readonly string path;
    private readonly Func<string, Action<StartupScanProgress>, CancellationToken, Snapshot> scan;
    private readonly TaskCompletionSource<StartupScanResult?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? active;
    private readonly TranslateTransform activityOffset = new();
    private Border? activityMark;
    internal string Motion { get; set; } = "Sistema";

    public StartupWindow(string path, Func<string, Action<StartupScanProgress>, CancellationToken, Snapshot> scan)
    {
        this.path = path;
        this.scan = scan;
        InitializeComponent();
        Activity.SizeChanged += (_, _) => UpdateActivity();
        StateChanged += (_, _) => UpdateActivity();
        Activated += (_, _) => UpdateActivity();
        Deactivated += (_, _) => UpdateActivity();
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
        activityOffset.BeginAnimation(TranslateTransform.XProperty, null);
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
        UpdateActivity();
        Counts.Visibility = Visibility.Visible;
        ShowCounts(default);
        Retry.Visibility = Visibility.Collapsed;
        Exit.Content = "Cancelar";

        void Report(StartupScanProgress value)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (active == attempt && !attempt.IsCancellationRequested) ShowCounts(value);
            }, DispatcherPriority.Background);
        }
        Snapshot? result = null;
        bool failed = false;
        try
        {
            result = await Task.Run(() => scan(path, Report, attempt.Token), attempt.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested) { }
        catch (Exception error) when (Storage.IsReadError(error))
        {
            failed = true;
        }
        finally
        {
            if (!Dispatcher.HasShutdownStarted)
                await Dispatcher.InvokeAsync(() =>
                {
                    active = null;
                    activityOffset.BeginAnimation(TranslateTransform.XProperty, null);
                    if (attempt.IsCancellationRequested) return;
                    if (result is Snapshot snapshot) completion.TrySetResult(new(path, snapshot));
                    else if (failed)
                    {
                        Heading.Text = "Não foi possível ler o disco do Windows";
                        Description.Text = "Você pode tentar ler o disco novamente ou sair do WherePath.";
                        Activity.IsIndeterminate = false;
                        Activity.Visibility = Visibility.Collapsed;
                        Counts.Visibility = Visibility.Collapsed;
                        Exit.Content = "Sair";
                        Retry.Visibility = Visibility.Visible;
                        Retry.Focus();
                    }
                }, DispatcherPriority.Background);
        }
    }

    private void UpdateActivity()
    {
        activityOffset.BeginAnimation(TranslateTransform.XProperty, null);
        Activity.ApplyTemplate();
        activityMark ??= Activity.Template.FindName("ActivityMark", Activity) as Border;
        if (activityMark is null) return;
        activityMark.RenderTransform = activityOffset;
        activityOffset.X = Math.Max(0, (Activity.ActualWidth - activityMark.Width) / 2);
        if (active is null || !IsActive || Activity.ActualWidth <= 0 || WindowState == WindowState.Minimized || !UiMotion.Enabled(Motion)) return;
        var sweep = UiMotion.To(Activity.ActualWidth, TimeSpan.FromMilliseconds(1250), -activityMark.Width);
        sweep.RepeatBehavior = RepeatBehavior.Forever;
        activityOffset.BeginAnimation(TranslateTransform.XProperty, sweep);
    }

    private void ShowCounts(StartupScanProgress value) =>
        Counts.Text = $"Pastas visitadas: {value.Visited:N0}   ·   Itens ignorados: {value.Skipped:N0}";
}

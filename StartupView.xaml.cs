using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace WherePath;

internal readonly record struct StartupScanProgress(long Visited, int Skipped);
internal sealed record StartupScanResult(string Path, Snapshot Snapshot);

internal sealed partial class StartupView : UserControl
{
    private readonly Window host;
    private readonly string path;
    private readonly Func<string, Action<StartupScanProgress>, CancellationToken, Snapshot> scan;
    private readonly Action? authorize;
    private readonly Func<bool> canMove;
    private readonly TaskCompletionSource<StartupScanResult?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? active;
    private readonly TranslateTransform activityOffset = new();
    private Border? activityMark;
    public StartupView(Window host, string path, Func<string, Action<StartupScanProgress>, CancellationToken, Snapshot> scan,
        Action? authorize, Func<bool> canMove)
    {
        this.host = host;
        this.path = path;
        this.scan = scan;
        this.authorize = authorize;
        this.canMove = canMove;
        InitializeComponent();
        if (authorize is not null)
        {
            PermissionDescription.Text = $"O WebVisor precisa ler as pastas do disco do Windows ({path}) para mostrar o espaço ocupado.";
            PermissionOverlay.Visibility = Visibility.Visible;
        }
        else LoadingPanel.Visibility = Visibility.Visible;
        Activity.SizeChanged += (_, _) => UpdateActivity();
        Loaded += Begin;
        host.StateChanged += ActivityChanged;
        host.Activated += ActivityChanged;
        host.Deactivated += ActivityChanged;
        host.Closed += HostClosed;
    }

    public Task<StartupScanResult?> Completion => completion.Task;

    private async void Begin(object sender, RoutedEventArgs e)
    {
        Loaded -= Begin;
        if (authorize is null)
        {
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            await Run();
        }
        else
        {
            Deny.Focus();
            if (canMove()) UiMotion.Reveal(PermissionCard, 7, UiMotion.SurfaceDuration);
        }
    }

    private void ActivityChanged(object? sender, EventArgs e) => UpdateActivity();

    private void HostClosed(object? sender, EventArgs e)
    {
        active?.Cancel();
        Complete(null);
    }

    private void Complete(StartupScanResult? result)
    {
        host.StateChanged -= ActivityChanged;
        host.Activated -= ActivityChanged;
        host.Deactivated -= ActivityChanged;
        host.Closed -= HostClosed;
        activityOffset.BeginAnimation(TranslateTransform.XProperty, null);
        completion.TrySetResult(result);
    }

    private async void Retry_Click(object sender, RoutedEventArgs e) => await Run();
    private void Exit_Click(object sender, RoutedEventArgs e) => host.Close();

    private async void Allow_Click(object sender, RoutedEventArgs e)
    {
        authorize?.Invoke();
        PermissionOverlay.Visibility = Visibility.Collapsed;
        LoadingPanel.Visibility = Visibility.Visible;
        Cancel.Focus();
        if (canMove()) UiMotion.Fade(LoadingPanel, 0, 1, UiMotion.SurfaceDuration);
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
        await Run();
    }

    private async Task Run()
    {
        if (active is not null || completion.Task.IsCompleted) return;
        using var attempt = new CancellationTokenSource();
        active = attempt;
        ReadingPanel.Visibility = Visibility.Visible;
        Cancel.Visibility = Visibility.Visible;
        FailurePanel.Visibility = Visibility.Collapsed;
        Cancel.Focus();
        UpdateActivity();
        ShowCounts(default);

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
                    if (result is Snapshot snapshot) Complete(new(path, snapshot));
                    else if (failed)
                    {
                        ReadingPanel.Visibility = Visibility.Collapsed;
                        Cancel.Visibility = Visibility.Collapsed;
                        FailurePanel.Visibility = Visibility.Visible;
                        Retry.Focus();
                    }
                }, DispatcherPriority.Background);
        }
    }

    private void UpdateActivity()
    {
        bool moving = active is not null && host.IsActive && host.WindowState != WindowState.Minimized && canMove();
        activityOffset.BeginAnimation(TranslateTransform.XProperty, null);
        Activity.ApplyTemplate();
        activityMark ??= Activity.Template.FindName("ActivityMark", Activity) as Border;
        if (activityMark is null) return;
        activityMark.RenderTransform = activityOffset;
        activityOffset.X = Math.Max(0, (Activity.ActualWidth - activityMark.Width) / 2);
        if (!moving || Activity.ActualWidth <= 0) return;
        var sweep = UiMotion.To(Activity.ActualWidth, TimeSpan.FromMilliseconds(1250), -activityMark.Width);
        sweep.RepeatBehavior = RepeatBehavior.Forever;
        activityOffset.BeginAnimation(TranslateTransform.XProperty, sweep);
    }

    private void ShowCounts(StartupScanProgress value) =>
        Counts.Text = $"Pastas varridas: {value.Visited:N0}  |  Itens ignorados: {value.Skipped:N0}";
}

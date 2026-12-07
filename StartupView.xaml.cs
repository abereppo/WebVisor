using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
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
    private readonly RenderMotion graphFrames = new();
    private static readonly Point GraphCenter = new(26, 24);
    private readonly (Point Anchor, TranslateTransform Dot, MatrixTransform Edge)[] graphNodes =
        new (Point, TranslateTransform, MatrixTransform)[3];
    private double graphTime;

    public StartupView(Window host, string path, Func<string, Action<StartupScanProgress>, CancellationToken, Snapshot> scan,
        Action? authorize, Func<bool> canMove)
    {
        this.host = host;
        this.path = path;
        this.scan = scan;
        this.authorize = authorize;
        this.canMove = canMove;
        InitializeComponent();
        BuildGraph();
        DrawGraph();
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
        graphFrames.Stop();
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
                    graphFrames.Stop();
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
        if (moving)
            graphFrames.Start(elapsed =>
            {
                if (!canMove())
                {
                    activityOffset.BeginAnimation(TranslateTransform.XProperty, null);
                    graphTime = 0;
                    DrawGraph();
                    return false;
                }
                graphTime += elapsed;
                DrawGraph();
                return true;
            });
        else graphFrames.Stop();
        activityOffset.BeginAnimation(TranslateTransform.XProperty, null);
        Activity.ApplyTemplate();
        activityMark ??= Activity.Template.FindName("ActivityMark", Activity) as Border;
        if (activityMark is null) return;
        activityMark.RenderTransform = activityOffset;
        activityOffset.X = Math.Max(0, (Activity.ActualWidth - activityMark.Width) / 2);
        if (!moving || Activity.ActualWidth <= 0) return;
        var sweep = new DoubleAnimation(-activityMark.Width, Activity.ActualWidth, TimeSpan.FromMilliseconds(1450))
            { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }, RepeatBehavior = RepeatBehavior.Forever };
        activityOffset.BeginAnimation(TranslateTransform.XProperty, sweep);
    }

    private void BuildGraph()
    {
        Point[] anchors = [new(6, 27), new(46, 6), new(44, 42)];
        for (int i = 0; i < anchors.Length; i++)
        {
            var edge = new MatrixTransform();
            var link = new Line { X2 = 1, StrokeThickness = 1, Opacity = .72, RenderTransform = edge };
            link.SetResourceReference(Shape.StrokeProperty, "WpStartupInk");
            System.Windows.Controls.Panel.SetZIndex(link, -1);
            LoadingGraph.Children.Add(link);

            var dot = new TranslateTransform();
            var satellite = new Ellipse { Width = 4, Height = 4, RenderTransform = dot };
            satellite.SetResourceReference(Shape.FillProperty, "WpStartupInk");
            LoadingGraph.Children.Add(satellite);
            graphNodes[i] = (anchors[i], dot, edge);
        }

        var center = new Ellipse { Width = 20, Height = 20 };
        center.SetResourceReference(Shape.FillProperty, "WpStartupGraphicAccent");
        Canvas.SetLeft(center, GraphCenter.X - center.Width / 2);
        Canvas.SetTop(center, GraphCenter.Y - center.Height / 2);
        LoadingGraph.Children.Add(center);
    }

    private void DrawGraph()
    {
        for (int i = 0; i < graphNodes.Length; i++)
        {
            var (anchor, dot, edge) = graphNodes[i];
            double phase = i * 2.1;
            var position = anchor + new Vector(Math.Sin(graphTime * 3.4 + phase) * 2.5,
                Math.Sin(graphTime * 2.9 + phase) * 2);
            var link = position - GraphCenter;
            double length = link.Length;
            dot.X = position.X - 2;
            dot.Y = position.Y - 2;
            edge.Matrix = new Matrix(link.X, link.Y, -link.Y / length, link.X / length, GraphCenter.X, GraphCenter.Y);
        }
    }

    private void ShowCounts(StartupScanProgress value) =>
        Counts.Text = $"Pastas varridas: {value.Visited:N0}  |  Itens ignorados: {value.Skipped:N0}";
}

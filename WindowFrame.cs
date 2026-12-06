using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using ShapePath = System.Windows.Shapes.Path;

namespace WherePath;

internal enum FrameIcon { Sidebar, Folder, FolderAdd, Sort, Collapse, Expand, Settings, Left, Right, Down, Search, Refresh, More, Close, Minimize, Maximize, Restore }

internal static class WindowFrame
{
    private static readonly IReadOnlyDictionary<FrameIcon, Geometry> Shapes = new Dictionary<FrameIcon, string>
    {
        [FrameIcon.Sidebar] = "M3,4 H17 V16 H3 Z M8,4 V16",
        [FrameIcon.Folder] = "M3,4 H8 L10,6.5 H16 Q17.5,6.5 17.5,8 V15 Q17.5,16.5 16,16.5 H4 Q2.5,16.5 2.5,15 V5.5 Q2.5,4 3,4 Z",
        [FrameIcon.FolderAdd] = "M3,4 H8 L10,6.5 H16 Q17.5,6.5 17.5,8 V15 Q17.5,16.5 16,16.5 H4 Q2.5,16.5 2.5,15 V5.5 Q2.5,4 3,4 Z M10.5,8.8 V14.3 M7.75,11.55 H13.25",
        [FrameIcon.Sort] = "M6,17 V3.5 M2.8,7 L6,3.5 9.2,7 M11,6 H17 M11,10 H15.5 M11,14 H14",
        [FrameIcon.Collapse] = "M6,3 L10,7 14,3 M6,17 L10,13 14,17",
        [FrameIcon.Expand] = "M6,7 L10,3 14,7 M6,13 L10,17 14,13",
        [FrameIcon.Settings] = "M8,3 H12 L13,5 15,5 17,8 16,10 17,12 15,15 13,15 12,17 H8 L7,15 H5 L3,12 4,10 3,8 5,5 H7 Z M10,7 A3,3 0 1 1 9.99,7 Z",
        [FrameIcon.Left] = "M12,5 L7,10 12,15",
        [FrameIcon.Right] = "M8,5 L13,10 8,15",
        [FrameIcon.Down] = "M5,8 L10,13 15,8",
        [FrameIcon.Search] = "M9,4 A5,5 0 1 1 8.99,4 Z M12.6,12.6 L17,17",
        [FrameIcon.Refresh] = "M16,8 A6,6 0 1 0 16,12 M16,4 V8 H12",
        [FrameIcon.More] = "M4,10 H5 M9.5,10 H10.5 M15,10 H16",
        [FrameIcon.Close] = "M5,5 L15,15 M15,5 L5,15",
        [FrameIcon.Minimize] = "M5,12 H15",
        [FrameIcon.Maximize] = "M5,5 H15 V15 H5 Z",
        [FrameIcon.Restore] = "M5,7 H13 V15 H5 Z M7,7 V5 H15 V13 H13"
    }.ToDictionary(pair => pair.Key, pair => PathGeometry(pair.Value));

    private static Geometry PathGeometry(string text)
    {
        var geometry = Geometry.Parse(text);
        geometry.Freeze();
        return geometry;
    }

    public static void SetIcon(Button button, FrameIcon icon, string name)
    {
        button.Content = IconVisual(button, icon);
        button.ToolTip = name;
        AutomationProperties.SetName(button, name);
    }

    public static void AddChevron(Button button, string text, RotateTransform rotation)
    {
        var row = new DockPanel();
        var arrow = IconVisual(button, FrameIcon.Down);
        arrow.RenderTransformOrigin = new Point(.5, .5);
        arrow.RenderTransform = rotation;
        DockPanel.SetDock(arrow, Dock.Right);
        row.Children.Add(arrow);
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 6, 0) });
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Content = row;
    }

    private static Viewbox IconVisual(Button button, FrameIcon icon)
    {
        var path = new ShapePath { Data = Shapes[icon], StrokeThickness = 1.6,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        path.SetBinding(ShapePath.StrokeProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = button });
        return new Viewbox { Width = 16, Height = 16, IsHitTestVisible = false,
            Child = new Canvas { Width = 20, Height = 20, Children = { path } } };
    }

    public static void Attach(Window window, bool resizable)
    {
        window.WindowStyle = WindowStyle.None;
        window.UseLayoutRounding = true;
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = resizable ? 32 : 36, ResizeBorderThickness = resizable ? new Thickness(5) : new Thickness(0),
            GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false
        });
        if (resizable)
            window.SourceInitialized += (_, _) =>
                (PresentationSource.FromVisual(window) as HwndSource)?.AddHook(FitMaximizedWindow);
    }

    private static IntPtr FitMaximizedWindow(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int getMinMaxInfo = 0x0024;
        if (message != getMinMaxInfo || lParam == IntPtr.Zero || !TryGetMonitorBounds(hwnd, out var screen, out var work))
            return IntPtr.Zero;

        var area = RelativeWorkArea(screen, work);
        var limits = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        limits.MaxPosition = new NativePoint(area.X, area.Y);
        limits.MaxSize = new NativePoint(area.Width, area.Height);
        Marshal.StructureToPtr(limits, lParam, false);
        // Let WPF continue applying the window's minimum and maximum tracking sizes.
        return IntPtr.Zero;
    }

    internal static Int32Rect RelativeWorkArea(Int32Rect screen, Int32Rect work) =>
        new(work.X - screen.X, work.Y - screen.Y, work.Width, work.Height);

    internal static bool TryGetMonitorBounds(IntPtr hwnd, out Int32Rect screen, out Int32Rect work)
    {
        const uint nearestMonitor = 2;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var monitor = MonitorFromWindow(hwnd, nearestMonitor);
        bool available = monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info);
        screen = info.Screen.Bounds;
        work = info.Work.Bounds;
        return available;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Int32Rect Bounds => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Screen, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    public static DockPanel Bar(Window window, Brush fill, Brush text, UIElement? tools = null, bool resizable = false,
        bool showTitle = true)
    {
        var bar = new DockPanel { Height = resizable ? 32 : 36, Background = fill, LastChildFill = false };
        var windowButtons = new StackPanel { Orientation = Orientation.Horizontal };
        var hover = new SolidColorBrush(text is SolidColorBrush brush ? Color.FromArgb(30, brush.Color.R, brush.Color.G, brush.Color.B)
            : Color.FromArgb(30, 128, 128, 128));
        hover.Freeze();
        WindowChrome.SetIsHitTestVisibleInChrome(windowButtons, true);
        DockPanel.SetDock(windowButtons, Dock.Right);
        bar.Children.Add(windowButtons);
        Button CaptionButton(FrameIcon icon, string label, Action action)
        {
            var button = new Button { Width = 42, Height = resizable ? 30 : 34, Padding = new Thickness(7),
                Background = Brushes.Transparent, Foreground = text, BorderThickness = new Thickness(0) };
            SetIcon(button, icon, label);
            button.MouseEnter += (_, _) => button.Background = hover;
            button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
            button.Click += (_, _) => action();
            windowButtons.Children.Add(button);
            return button;
        }
        if (resizable)
        {
            CaptionButton(FrameIcon.Minimize, "Minimizar janela", () => SystemCommands.MinimizeWindow(window));
            var maximize = CaptionButton(FrameIcon.Maximize, "Maximizar janela", () =>
            {
                if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
                else SystemCommands.MaximizeWindow(window);
            });
            void Sync() => SetIcon(maximize, window.WindowState == WindowState.Maximized ? FrameIcon.Restore : FrameIcon.Maximize,
                window.WindowState == WindowState.Maximized ? "Restaurar janela" : "Maximizar janela");
            bar.Loaded += (_, _) => { Sync(); window.StateChanged += StateChanged; };
            bar.Unloaded += (_, _) => window.StateChanged -= StateChanged;
            void StateChanged(object? sender, EventArgs args) => Sync();
        }
        CaptionButton(FrameIcon.Close, "Fechar janela", () => SystemCommands.CloseWindow(window));
        if (tools is not null)
        {
            WindowChrome.SetIsHitTestVisibleInChrome(tools, true);
            DockPanel.SetDock(tools, Dock.Left);
            bar.Children.Add(tools);
        }
        if (showTitle)
        {
            var title = new TextBlock { Text = window.Title, Foreground = text, FontSize = 12,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(title, Dock.Left);
            bar.Children.Add(title);
        }
        return bar;
    }
}

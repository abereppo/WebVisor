using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using ShapePath = System.Windows.Shapes.Path;

namespace WherePath;

internal enum FrameIcon { Sidebar, Folder, FolderAdd, Sort, Collapse, Settings, Left, Right, Down, Search, Refresh, More, Close, Minimize, Maximize, Restore }

internal static class WindowFrame
{
    private static readonly IReadOnlyDictionary<FrameIcon, Geometry> Shapes = new Dictionary<FrameIcon, string>
    {
        [FrameIcon.Sidebar] = "M3,4 H17 V16 H3 Z M8,4 V16",
        [FrameIcon.Folder] = "M3,6 H9 L11,8 H17 V15 H3 Z",
        [FrameIcon.FolderAdd] = "M3,6 H9 L11,8 H17 V15 H3 Z M10,9 V14 M7.5,11.5 H12.5",
        [FrameIcon.Sort] = "M6,16 V4 M3,7 L6,4 9,7 M11,6 H17 M11,10 H15 M11,14 H13",
        [FrameIcon.Collapse] = "M5,5 L10,9 15,5 M5,15 L10,11 15,15",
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

    public static void AddChevron(Button button, string text)
    {
        var row = new DockPanel();
        var arrow = IconVisual(button, FrameIcon.Down);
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
    }

    public static DockPanel Bar(Window window, Brush fill, Brush text, UIElement? tools = null, bool resizable = false)
    {
        var bar = new DockPanel { Height = resizable ? 32 : 36, Background = fill };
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
        var title = new TextBlock { Text = window.Title, Foreground = text, FontSize = 12,
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
        if (tools is not null)
        {
            WindowChrome.SetIsHitTestVisibleInChrome(tools, true);
            DockPanel.SetDock(tools, Dock.Left);
            bar.Children.Add(tools);
        }
        DockPanel.SetDock(title, Dock.Left);
        bar.Children.Add(title);
        return bar;
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace WherePath;

public sealed partial class Explorer
{
    private FrameworkElement ViewActions()
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        if (ViewMode == "Teia")
        {
            var reset = ToolIcon(bar, FrameIcon.Refresh, "Repor posições da Teia", ReturnToStartupWeb);
            reset.ToolTip = "Voltar ao disco inicial e repor a Teia";
        }
        Button? options = null;
        options = ToolIcon(bar, FrameIcon.More, "Opções da visualização", () => ShowMenu(options!, ExplorerMenu()));
        return bar;
    }

    private string WebColorCaption() => webColors ? "Desativar cores informativas" : "Ativar cores informativas";

    private void ToggleWebColors()
    {
        webColors = !webColors;
        WebColorsChanged();
    }

    private void ToggleWebSize()
    {
        webSizeVisible = !webSizeVisible;
        if (webSizeControl is not Border control) return;
        control.IsEnabled = webSizeVisible;
        if (webSizeVisible)
        {
            bool resume = control.IsVisible;
            control.Visibility = Visibility.Visible;
            if (CanMove) UiMotion.Reveal(control, new Vector(0, 6), UiMotion.SurfaceDuration, resume);
            Dispatcher.BeginInvoke(() => Descendants<Slider>(control).FirstOrDefault()?.Focus());
        }
        else if (CanMove)
        {
            UiMotion.Dismiss(control, new Vector(0, 6), UiMotion.SurfaceDuration, Hide);
        }
        else Hide();

        void Hide()
        {
            if (webSizeVisible) return;
            control.Visibility = Visibility.Collapsed;
            control.BeginAnimation(OpacityProperty, null);
            control.RenderTransform = Transform.Identity;
        }
    }

    private void WebColorsChanged()
    {
        double bytes = webColors && snapshot is { Complete: true } data
            ? data.Folders.Sum(folder => (double)folder.Size) + data.Files.Sum(file => (double)file.Size) : 0;
        foreach (var node in webNodes.Values)
        {
            if (!webColors || node.Mark is not Mark mark) node.Dot.Background = webNodeFill;
            else if (mark.Bytes is not long size) node.Dot.Background = mark.Color;
            else if (bytes <= 0) node.Dot.Background = comfortable;
            else
            {
                double share = size / bytes;
                node.Dot.Background = share >= .35 ? critical : share >= .15 ? low : comfortable;
            }
        }
    }

    private Border WebSizeControl()
    {
        var contents = new DockPanel();
        var percent = Label($"{webSize:0}%", 12, foreground);
        DockPanel.SetDock(percent, Dock.Right);
        contents.Children.Add(percent);
        var slider = new Slider
        {
            Minimum = 60, Maximum = 150, Value = webSize, SmallChange = 5, LargeChange = 10,
            Width = 165, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true,
            Foreground = accent, Margin = new Thickness(0, 0, 8, 0)
        };
        AutomationProperties.SetName(slider, "Tamanho de exibição");
        slider.ValueChanged += (_, e) =>
        {
            webSize = e.NewValue;
            percent.Text = $"{webSize:0}%";
            TickWeb();
        };
        contents.Children.Add(slider);
        return webSizeControl = new Border
        {
            Child = contents, Background = panel, BorderBrush = muted, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 0, 9),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = webSizeVisible ? Visibility.Visible : Visibility.Collapsed
        };
    }

    private void ReturnToStartupWeb()
    {
        if (startupPath is string path && Storage.Allowed(path, preferences.Drives) &&
            (!SameLocation(current, path) || !SameLocation(navigatorRoot, path)))
        {
            OpenNavigatorRoot(path);
            return;
        }
        ResetWebPositions();
    }

    private void ResetWebPositions()
    {
        ReleaseWebGrab();
        webHover = null;
        if (webFlight is not null && webRoot is not null) webRoot.Pull = webRoot.Position - webRoot.Anchor;
        webFlight = null;
        if (webFlightTint is not null) webFlightTint.Opacity = 0;
        webFlightTint = null;
        webRevealReady = null;
        foreach (var node in webNodes.Values)
        {
            if (node.RevealAt is null) continue;
            node.Pull = node.Position - node.Anchor - node.Ambient;
            node.RevealAt = null;
        }
        if (webRoot is not null) webRoot.Dot.Background = accent;
        TickWeb();
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WherePath;

public sealed partial class Explorer
{
    private FrameworkElement WebActions()
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        var reset = AddButton(bar, "", ResetWebPositions);
        WindowFrame.SetIcon(reset, FrameIcon.Refresh, "Repor posições da Teia");
        var (menu, popup, options) = NavigatorDropdown("", "Opções da Teia");
        WindowFrame.SetIcon((Button)menu.Children[0], FrameIcon.More, "Opções da Teia");
        Button? colors = null;
        colors = AddButton(options, WebColorCaption(), () =>
        {
            webColors = !webColors;
            colors!.Content = WebColorCaption();
            WebColorsChanged();
            popup.IsOpen = false;
        });
        colors.ToolTip = "Nos discos, indica espaço livre. Nas pastas, indica a parcela do tamanho lógico do diretório em foco.";
        AddButton(options, "Tamanho de exibição", () =>
        {
            popup.IsOpen = false;
            webSizeVisible = !webSizeVisible;
            if (webSizeControl is not Border control) return;
            control.Visibility = webSizeVisible ? Visibility.Visible : Visibility.Collapsed;
            if (webSizeVisible) Descendants<Slider>(control).FirstOrDefault()?.Focus();
        });
        bar.Children.Add(menu);
        return bar;
    }

    private string WebColorCaption() => webColors ? "Desativar cores informativas" : "Ativar cores informativas";

    private void WebColorsChanged()
    {
        double bytes = webColors && snapshot is { Complete: true } data
            ? data.Folders.Sum(folder => (double)folder.Size) + data.Files.Sum(file => (double)file.Size) : 0;
        foreach (var node in webNodes.Values)
        {
            if (!webColors || node.Mark is not Mark mark) node.Dot.Background = accent;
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
            if (webZoom is not ScaleTransform zoom) return;
            ResizeWebScale(zoom, ScaleTransform.ScaleXProperty, zoom.ScaleX, webSize / 100);
            ResizeWebScale(zoom, ScaleTransform.ScaleYProperty, zoom.ScaleY, webSize / 100);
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

    private void ResizeWebScale(ScaleTransform zoom, DependencyProperty property, double current, double target)
    {
        zoom.SetValue(property, target);
        if (CanMove)
        {
            zoom.BeginAnimation(property, new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(130))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
            });
        }
        else zoom.BeginAnimation(property, null);
    }

    private void ResetWebPositions()
    {
        ReleaseWebGrab();
        webHover = null;
        if (webFlight is not null && webRoot is not null) webRoot.Pull = webRoot.Position - webRoot.Anchor;
        webFlight = null;
        webRevealReady = null;
        foreach (var node in webNodes.Values)
        {
            if (node.RevealAt is null) continue;
            node.Pull = node.Position - node.Anchor - node.Ambient;
            node.RevealAt = null;
        }
        if (webRoot is not null) webRoot.Dot.Background = panel;
        TickWeb();
    }
}

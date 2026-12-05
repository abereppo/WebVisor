using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WherePath;

public sealed partial class Explorer
{
    private static readonly Uri ThemeUri = new("/WherePath;component/ExplorerTheme.xaml", UriKind.Relative);
    private static readonly string[] SettingsSections = ["Aparência", "Acessibilidade", "Permissões"];
    private Grid? workspace;
    private Grid? explorerLayout;
    private Grid? settingsOverlay;
    private Brush themeBorder = Brushes.Gray;
    private Brush themeThumb = Brushes.Gray;
    private Brush webCenterFill = Brushes.White;
    private Brush webNodeFill = Brushes.LightGray;

    private void InitializeAppearance()
    {
        WindowFrame.Attach(this, resizable: true);
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = ThemeUri });
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || settings is null || !preferences.Configured) return;
            if (Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }) return;
            CloseSettings();
            e.Handled = true;
        };
    }

    private void PublishPalette()
    {
        if (preferences.Colors.TryGetValue(preferences.Theme + "/Fundo", out var custom) && IsHex(custom))
        {
            panel = Mix(background, ContrastText(background), .075);
            surface = Mix(background, ContrastText(background), .025);
        }
        double contrast = preferences.Theme == "Alto contraste" || preferences.Theme == "Sistema" && SystemParameters.HighContrast ? .70 : .20;
        themeBorder = Mix(panel, foreground, contrast);
        themeThumb = Mix(panel, foreground, .46);
        webCenterFill = Mix(surface, foreground, .89);
        webNodeFill = Mix(foreground, accent, .26);
        SetThemeResources(this);
    }

    private void SetThemeResources(Window window)
    {
        var resources = window.Resources;
        resources["WpPanel"] = panel;
        resources["WpSurface"] = surface;
        resources["WpText"] = foreground;
        resources["WpAccent"] = accent;
        resources["WpBorder"] = themeBorder;
        resources["WpThumb"] = themeThumb;
        resources[SystemColors.WindowBrushKey] = surface;
        resources[SystemColors.WindowTextBrushKey] = foreground;
        resources[SystemColors.ControlBrushKey] = panel;
        resources[SystemColors.ControlTextBrushKey] = foreground;
        resources[SystemColors.HighlightBrushKey] = accent;
        resources[SystemColors.HighlightTextBrushKey] = ContrastText(accent);
    }

    private static Brush Mix(Brush first, Brush second, double fraction)
    {
        Color start = ((SolidColorBrush)first).Color;
        Color end = ((SolidColorBrush)second).Color;
        byte Blend(byte a, byte b) => (byte)Math.Round(a + (b - a) * fraction);
        var result = new SolidColorBrush(Color.FromRgb(Blend(start.R, end.R), Blend(start.G, end.G), Blend(start.B, end.B)));
        result.Freeze();
        return result;
    }

    private void FrameDialog(Window window, UIElement content)
    {
        window.Content = null;
        SetThemeResources(window);
        window.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = ThemeUri });
        WindowFrame.Attach(window, resizable: false);
        var shell = new DockPanel { Background = window.Background };
        var bar = WindowFrame.Bar(window, panel, foreground);
        DockPanel.SetDock(bar, Dock.Top);
        shell.Children.Add(bar);
        shell.Children.Add(content);
        window.Content = shell;
    }

    private void OpenSettings()
    {
        settings = "Aparência";
        PauseWeb();
        StopGuideScroll();
        ShowSettings(animate: true, focusClose: true);
    }

    private void CloseSettings()
    {
        if (!preferences.Configured || settings is null) return;
        settings = null;
        if (settingsOverlay is not null) workspace?.Children.Remove(settingsOverlay);
        settingsOverlay = null;
        if (explorerLayout is null) return;
        explorerLayout.IsEnabled = true;
        Descendants<Button>(explorerLayout).FirstOrDefault(button => button.IsVisible &&
            AutomationProperties.GetName(button) == "Configurações")?.Focus();
        UpdateWebTimer();
    }

    private void ShowSettings(bool animate = false, bool focusClose = false)
    {
        if (workspace is null || explorerLayout is null || settings is not string tab) return;
        explorerLayout.IsEnabled = false;
        if (settingsOverlay is not null) workspace.Children.Remove(settingsOverlay);
        settingsOverlay = new Grid();
        var backdrop = new Border { Background = new SolidColorBrush(Color.FromArgb(148, 7, 9, 14)) };
        backdrop.MouseLeftButtonDown += (_, _) => CloseSettings();
        settingsOverlay.Children.Add(backdrop);
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165 * preferences.TextScale) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        var list = new StackPanel { Margin = new Thickness(12, 12, 12, 12) };
        foreach (string section in SettingsSections)
        {
            var item = AddButton(list, section, () => { settings = section; ShowSettings(); }, section == tab);
            item.HorizontalContentAlignment = HorizontalAlignment.Left;
            item.Padding = new Thickness(11, 9, 9, 9);
        }
        var navigation = new Border { Background = surface, Child = list, BorderBrush = themeBorder,
            BorderThickness = new Thickness(0, 0, 1, 0), CornerRadius = new CornerRadius(0, 0, 0, 13) };
        body.Children.Add(navigation);
        var content = SettingsView(tab);
        Grid.SetColumn(content, 1);
        body.Children.Add(content);

        var popin = new DockPanel { Background = panel };
        KeyboardNavigation.SetTabNavigation(popin, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(popin, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetName(popin, "Configurações do WherePath");
        AutomationProperties.SetIsDialog(popin, true);
        var header = new DockPanel { Margin = new Thickness(15, 8, 10, 8), MinHeight = 38 };
        var close = Button("", CloseSettings);
        WindowFrame.SetIcon(close, FrameIcon.Close, "Fechar configurações");
        close.Background = Brushes.Transparent;
        close.IsEnabled = preferences.Configured;
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var title = Label("Configurações", 16, foreground, true);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        var headerFrame = new Border { Child = header, BorderBrush = themeBorder, BorderThickness = new Thickness(0, 0, 0, 1) };
        DockPanel.SetDock(headerFrame, Dock.Top);
        popin.Children.Add(headerFrame);
        popin.Children.Add(body);
        var card = new Border { Child = popin, MaxWidth = 790, MaxHeight = 580, Margin = new Thickness(34),
            Background = panel, BorderBrush = themeBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14) };
        // Rounded background comes from the frame. Child surfaces leave the corners clear.
        popin.Background = Brushes.Transparent;
        settingsOverlay.Children.Add(card);
        workspace.Children.Add(settingsOverlay);
        if (animate && CanMove)
        {
            var offset = new TranslateTransform();
            card.RenderTransform = offset;
            offset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(7, 0, TimeSpan.FromMilliseconds(160))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
            card.BeginAnimation(OpacityProperty, new DoubleAnimation(.4, 1, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop });
        }
        var focused = focusClose && close.IsEnabled ? close : list.Children.OfType<Button>().First(button => Equals(button.Content, tab));
        focused.Dispatcher.InvokeAsync(() => { if (focused.IsVisible) focused.Focus(); }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

}

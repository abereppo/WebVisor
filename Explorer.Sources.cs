using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace WherePath;

public sealed partial class Explorer
{
    private string? navigatorRoot;

    private bool AtNavigatorRoot(string path) => navigatorRoot is not null && Storage.SameTarget(path, navigatorRoot);

    private (StackPanel Host, Popup Popup, StackPanel Content) NavigatorDropdown(string caption, string name)
    {
        var host = new StackPanel();
        var popup = new Popup { AllowsTransparency = true, Placement = PlacementMode.Bottom, StaysOpen = false,
            PopupAnimation = CanMove ? PopupAnimation.Fade : PopupAnimation.None };
        var trigger = AddButton(host, caption, () => popup.IsOpen = !popup.IsOpen);
        AutomationProperties.SetName(trigger, name);
        trigger.ToolTip = name;
        popup.PlacementTarget = trigger;
        var content = new StackPanel { Margin = new Thickness(4) };
        var card = new Border
        {
            Child = new ScrollViewer { Content = content, MaxHeight = 380, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden },
            MinWidth = 165, Background = panel, BorderBrush = SubtleOutline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9)
        };
        popup.Child = card;
        popup.Opened += (_, _) =>
        {
            if (CanMove) UiMotion.Slide(card, new Vector(0, -6), new Vector(), UiMotion.SurfaceDuration);
            if (trigger.IsKeyboardFocused && content.Children.OfType<Control>().FirstOrDefault(c => c.Focusable && c.IsEnabled) is { } first)
                first.Focus();
        };
        content.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            popup.IsOpen = false;
            trigger.Focus();
            e.Handled = true;
        };
        host.Unloaded += (_, _) => popup.IsOpen = false;
        host.Children.Add(popup);
        return (host, popup, content);
    }

    private void AddNavigatorOption(Panel items, string caption, Action action, bool selected)
    {
        var option = AddButton(items, caption, action);
        var idle = selected ? surface : Brushes.Transparent;
        var hover = Mix(panel, foreground, .10);
        option.Margin = HeaderMenuItemMargin;
        option.Padding = (Thickness)FindResource("WpMenuItemPadding");
        option.Template = RoundedTemplate(6, dimOnHover: false);
        option.Background = idle;
        option.Foreground = selected ? muted : foreground;
        option.HorizontalContentAlignment = HorizontalAlignment.Left;
        option.MouseEnter += (_, _) => option.Background = hover;
        option.MouseLeave += (_, _) => option.Background = idle;
        if (selected) AutomationProperties.SetItemStatus(option, "Atual");
    }

    private FrameworkElement FolderToolbar()
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 4, 4, 3) };
        var (disks, diskPopup, choices) = NavigatorDropdown("", "Selecionar disco");
        WindowFrame.SetIcon((Button)disks.Children[0], FrameIcon.Folder, "Selecionar disco");
        var volumes = NavigatorDisks();
        if (volumes.Length == 0) choices.Children.Add(Label("Nenhum disco disponível", 13, muted));
        foreach (var disk in volumes)
        {
            bool authorized = Storage.Allowed(disk.Path, preferences.Drives);
            AddNavigatorOption(choices, authorized ? disk.Name : $"{disk.Name} · Autorizar", () =>
            {
                diskPopup.IsOpen = false;
                if (!authorized && !Confirm($"Permitir a leitura de {disk.Path}?")) return;
                if (!authorized) ApproveSource(disk.Path, invalidate: false);
                OpenNavigatorRoot(disk.Path);
            }, CurrentDisk(volumes)?.Path == disk.Path);
        }
        bar.Children.Add(disks);

        var (folder, pathPopup, inputPanel) = NavigatorDropdown("", "Adicionar pasta por endereço");
        WindowFrame.SetIcon((Button)folder.Children[0], FrameIcon.FolderAdd, "Adicionar pasta por endereço");
        inputPanel.Width = 304;
        inputPanel.Margin = new Thickness(8);
        var label = Label("Endereço da pasta", 13, foreground, true);
        label.Margin = new Thickness(0, 0, 0, 5);
        inputPanel.Children.Add(label);
        var input = new TextBox { Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0), Background = surface,
            Foreground = foreground, BorderBrush = SubtleOutline, MaxLength = 32767 };
        AutomationProperties.SetName(input, "Endereço da pasta");
        inputPanel.Children.Add(input);
        var state = Label("", 13, muted);
        state.Margin = new Thickness(0, 5, 0, 0);
        state.Visibility = Visibility.Collapsed;
        inputPanel.Children.Add(state);
        var open = Button("Abrir como raiz", () => { }, true);
        open.Margin = new Thickness(0, 8, 0, 0);
        open.Click += async (_, _) => await OpenTypedFolder(pathPopup, input, open, state);
        inputPanel.Children.Add(open);
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || !open.IsEnabled) return;
            e.Handled = true;
            open.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        };
        bar.Children.Add(folder);

        var (sorting, sortPopup, sorts) = NavigatorDropdown("", "Ordenar pastas");
        WindowFrame.SetIcon((Button)sorting.Children[0], FrameIcon.Sort, "Ordenar pastas");
        foreach (var (caption, key, ascending) in new[]
        {
            ("Tamanho", "Tamanho", false), ("Ordem alfabética", "Nome", true),
            ("Data de modificação", "Última alteração", false)
        })
        {
            AddNavigatorOption(sorts, caption, () =>
            {
                sortPopup.IsOpen = false;
                sortBy = key;
                reverseSort = ascending;
                Render();
            }, sortBy == key || (key == "Tamanho" && sortBy == "Métrica" && preferences.Metric == Metric.Logical));
        }
        bar.Children.Add(sorting);
        treeDepthToggle = AddButton(bar, "", () => SetFolderTreeDepth(CanCollapseSubfolders() ? 0 : 1));
        UpdateTreeDepthToggle();
        foreach (var button in bar.Children.OfType<StackPanel>().Select(option => (Button)option.Children[0]).Append(treeDepthToggle))
        {
            button.Padding = new Thickness(6, 5, 6, 5);
            button.Margin = new Thickness(1);
            button.Background = Brushes.Transparent;
        }
        return bar;
    }

    private FrameworkElement FolderFooter()
    {
        var footer = new DockPanel { Margin = new Thickness(5, 7, 5, 7) };
        var setup = Button("", OpenSettings);
        setup.Background = Brushes.Transparent;
        WindowFrame.SetIcon(setup, FrameIcon.Settings, "Configurações");
        DockPanel.SetDock(setup, Dock.Right);
        footer.Children.Add(setup);
        var authorized = AuthorizedDisks();
        Volume? active = CurrentDisk(authorized);
        foreach (var (icon, name, direction) in new[] { (FrameIcon.Left, "Disco anterior", -1), (FrameIcon.Right, "Próximo disco", 1) })
        {
            var arrow = Button("", () => SwitchDisk(direction));
            arrow.Background = Brushes.Transparent;
            arrow.IsEnabled = authorized.Length > 1 || (authorized.Length == 1 && active is null);
            WindowFrame.SetIcon(arrow, icon, name);
            DockPanel.SetDock(arrow, direction < 0 ? Dock.Left : Dock.Right);
            footer.Children.Add(arrow);
        }
        string title = active?.Name ?? "Unidades";
        var nameLabel = Label(title, 12, foreground, true);
        nameLabel.VerticalAlignment = VerticalAlignment.Center;
        nameLabel.TextAlignment = TextAlignment.Center;
        nameLabel.TextWrapping = TextWrapping.NoWrap;
        nameLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        nameLabel.ToolTip = title;
        AutomationProperties.SetName(nameLabel, $"Disco atual: {title}");
        footer.Children.Add(nameLabel);
        return footer;
    }

    private Volume[] AuthorizedDisks() =>
        NavigatorDisks().Where(disk => Storage.Allowed(disk.Path, preferences.Drives)).ToArray();

    private void SwitchDisk(int direction)
    {
        var disks = AuthorizedDisks();
        if (disks.Length == 0) return;
        var active = CurrentDisk(disks);
        if (active is null)
            OpenNavigatorRoot(direction > 0 ? disks[0].Path : disks[^1].Path);
        else if (disks.Length > 1)
            OpenNavigatorRoot(disks[(Array.IndexOf(disks, active) + direction + disks.Length) % disks.Length].Path);
    }

    private Volume[] NavigatorDisks() => knownDrives.Concat(portableDevices)
        .DistinctBy(disk => Storage.TargetKey(disk.Path)).ToArray();

    private Volume? CurrentDisk(IEnumerable<Volume> disks) => current is null ? null : disks
        .Where(disk => Storage.Within(current, disk.Path)).MaxBy(disk => disk.Path.Length);

    private void OpenNavigatorRoot(string path)
    {
        _ = NavigateCore(path, path);
    }

    private async Task OpenTypedFolder(Popup popup, TextBox input, Button open, TextBlock state)
    {
        string address = input.Text.Trim().Trim('"');
        string path;
        state.Foreground = critical;
        state.Visibility = Visibility.Visible;
        try
        {
            if (!Path.IsPathFullyQualified(address) || address.StartsWith(@"\\.", StringComparison.Ordinal) ||
                address.StartsWith(@"\\?\", StringComparison.Ordinal)) throw new ArgumentException();
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(address));
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            state.Text = "Informe um caminho completo de pasta do Windows.";
            return;
        }
        bool allowed = Storage.Allowed(path, preferences.Drives);
        if (!allowed)
        {
            // A confirmação usa uma janela modal. Mantenha o formulário disponível atrás dela.
            popup.StaysOpen = true;
            bool approved;
            try { approved = Confirm($"Permitir a leitura de {path}?"); }
            finally { popup.StaysOpen = false; }
            if (!approved)
            {
                state.Text = "A leitura desta pasta não foi autorizada.";
                return;
            }
        }

        open.IsEnabled = input.IsEnabled = false;
        bool dismissed = false;
        void Dismiss(object? sender, EventArgs e) => dismissed = true;
        popup.Closed += Dismiss;
        state.Foreground = muted;
        state.Text = "Verificando o endereço…";
        bool readable = await Task.Run(() =>
        {
            try { return Storage.VerifyPath(path); }
            catch (Exception error) when (Storage.IsReadError(error)) { return false; }
        }).ConfigureAwait(false);
        await Dispatcher.InvokeAsync(() =>
        {
            popup.Closed -= Dismiss;
            open.IsEnabled = input.IsEnabled = true;
            if (windowClosed || dismissed || !popup.IsOpen) return;
            if (!readable)
            {
                state.Foreground = critical;
                state.Text = "A pasta não existe, está inacessível ou é um redirecionamento.";
                input.Focus();
                return;
            }
            popup.IsOpen = false;
            if (!allowed) ApproveSource(path, invalidate: false);
            OpenNavigatorRoot(path);
        });
    }
}

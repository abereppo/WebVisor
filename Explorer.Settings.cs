using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace WherePath;

public sealed partial class Explorer
{
    private FrameworkElement SettingsView(string tab)
    {
        var content = Panel(Brushes.Transparent, 19);
        content.Children.Add(Label(tab, 25, foreground, true));
        switch (tab)
        {
            case "Permissões": PermissionsPanel(content); break;
            case "Acessibilidade": AccessibilityPanel(content); break;
            default: AppearancePanel(content); break;
        }
        return new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private void AppearancePanel(Panel content)
    {
        SectionTitle(content, "Tema");
        var themes = new UniformGrid { Rows = 1, Margin = new Thickness(0, 0, 0, 9) };
        content.Children.Add(themes);
        foreach (string theme in new[] { "WherePath", "Escuro", "Claro", "Alto contraste", "Sistema" })
        {
            var tile = AddButton(themes, theme == "WherePath" ? "WebVisor" : theme, () => Change(() => preferences.Theme = theme), preferences.Theme == theme);
            tile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            tile.MinHeight = 76;
            if (preferences.Theme != theme) tile.Background = surface;
            tile.Margin = new Thickness(3, 0, 6, 5);
            tile.ContentTemplate = ThemePreview(theme);
        }
        SectionTitle(content, "Personalização", "Ajuste as cores do tema selecionado.");
        ColorEditor(content, "Fundo", "Fundo principal", "Área principal da janela", background);
        ColorEditor(content, "Destaque", "Destaques e links", "Seleção, links e ações", accent);
        ColorEditor(content, "Texto", "Texto principal", "Títulos, rótulos e informações", foreground);
        var reset = AddButton(content, "Restaurar cores do tema", () => Change(() =>
        {
            foreach (string part in new[] { "Fundo", "Destaque", "Texto" })
                preferences.Colors.Remove(preferences.Theme + "/" + part);
        }));
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Margin = new Thickness(3, 12, 3, 0);
    }

    private void ColorEditor(Panel parent, string part, string name, string description, Brush brush)
    {
        string hex = "#" + brush.ToString()[^6..];
        var button = Button("Escolher cor", () =>
        {
            var picker = new ColorPicker(this, name, ((SolidColorBrush)brush).Color, panel, foreground, accent);
            FrameDialog(picker, (UIElement)picker.Content, SubtleOutline);
            if (picker.ShowDialog() == true)
            {
                Color color = picker.Value;
                Change(() => preferences.Colors[preferences.Theme + "/" + part] = $"#{color.R:X2}{color.G:X2}{color.B:X2}");
            }
        });
        button.ToolTip = hex;
        AutomationProperties.SetName(button, "Escolher cor de " + name.ToLowerInvariant());
        var sample = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        sample.Children.Add(new Border { Width = 20, Height = 20, Background = brush,
            BorderBrush = themeBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 5, 0) });
        sample.Children.Add(button);
        SettingRow(parent, name, description, sample);
    }

    private void AccessibilityPanel(Panel content)
    {
        SectionTitle(content, "Leitura");
        var scale = Choice("Tamanho do texto", ["100%", "115%", "130%"],
            preferences.TextScale >= 1.3 ? "130%" : preferences.TextScale >= 1.15 ? "115%" : "100%",
            choice => Change(() => preferences.TextScale = double.Parse(choice.TrimEnd('%')) / 100));
        SettingRow(content, "Tamanho do texto", "Aumenta rótulos e informações da interface.", scale);
        var status = StatusSwitch("", preferences.StatusLabels);
        AutomationProperties.SetName(status, "Indicadores textuais");
        status.Checked += (_, _) => Change(() => preferences.StatusLabels = true);
        status.Unchecked += (_, _) => Change(() => preferences.StatusLabels = false);
        SettingRow(content, "Indicadores textuais", "Acompanha as cores de espaço livre com valores.", status);

        SectionTitle(content, "Movimento");
        SettingRow(content, "Reduzir movimento", "Reduz as transições e pausa o movimento contínuo da teia.",
            Choice("Reduzir movimento", ["Sistema", "Reduzir", "Ativar"], preferences.Motion,
                value => Change(() => preferences.Motion = value)));
        var nodes = StatusSwitch("", preferences.Float);
        AutomationProperties.SetName(nodes, "Movimento dos nós periféricos");
        nodes.Checked += (_, _) => Change(() => preferences.Float = true);
        nodes.Unchecked += (_, _) => Change(() => preferences.Float = false);
        SettingRow(content, "Movimento dos nós periféricos", "Deslocamento leve das pastas e conexões.", nodes);
    }

    private void PermissionsPanel(Panel content)
    {
        SectionTitle(content, preferences.Configured ? "Unidades visíveis" : "Escolha os discos que o WebVisor pode ler",
            "Escolha quais unidades e fontes aparecem no explorador.");
        var selection = new HashSet<string>(preferences.Drives, StringComparer.Ordinal);
        var volumes = knownDrives.Concat(portableDevices)
            .Concat(preferences.Sources.Concat(preferences.PortableLabels.Keys)
                .Select(path => new Volume(path, 0, 0, SourceName(path))))
            .DistinctBy(volume => Storage.TargetKey(volume.Path)).ToArray();
        if (volumes.Length == 0) content.Children.Add(Label("Nenhuma unidade detectada. Você pode adicionar uma pasta.", 14, muted));
        foreach (var volume in volumes)
        {
            string available = volume.Total > 0 ? $"{Storage.Format(volume.Free)} livres" : volume.Path.StartsWith("mtp:") ? "Dispositivo móvel" : volume.Path;
            var check = StatusSwitch($"{volume.Name}   {available}", selection.Any(path => Storage.SameTarget(path, volume.Path)));
            check.Checked += (_, _) => selection.Add(volume.Path);
            check.Unchecked += (_, _) => selection.RemoveWhere(path => Storage.SameTarget(path, volume.Path));
            var state = Label(check.IsChecked == true ? "Visível" : "Oculta", 12, muted);
            state.VerticalAlignment = VerticalAlignment.Center;
            check.Checked += (_, _) => state.Text = "Visível";
            check.Unchecked += (_, _) => state.Text = "Oculta";
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            right.Children.Add(state);
            right.Children.Add(check);
            var row = SettingRow(content, volume.Name, available, right);
            check.ToolTip = volume.Path;
            if (preferences.Sources.Contains(volume.Path))
            {
                var menu = new ContextMenu();
                var remove = new MenuItem { Header = "Remover fonte da lista" };
                remove.Click += (_, _) =>
                {
                    preferences.Sources.Remove(volume.Path);
                    preferences.Drives.Remove(volume.Path);
                    ApplyAllowed(preferences.Drives);
                };
                menu.Items.Add(remove);
                row.ContextMenu = menu;
            }
        }
        var actions = new WrapPanel { Margin = new Thickness(0, 11, 0, 0) };
        content.Children.Add(actions);
        AddButton(actions, "Adicionar pasta ou rede", AddFolderSource);
        AddButton(actions, "Adicionar WebDAV", AddWebDavSource);
        AddButton(actions, "Buscar dispositivos MTP", async () =>
        {
            try { portableDevices = await storage.Remote.DiscoverDevices(); Render(); }
            catch (IOException e) { MessageBox.Show(this, e.Message, "Dispositivos MTP"); }
        });
        AddButton(actions, preferences.Configured ? "Aplicar permissões" : "Continuar",
            () => ApplyAllowed(selection), true);
    }

    private void ApplyAllowed(IEnumerable<string> input)
    {
        bool onboarding = !preferences.Configured;
        string[] selection = input.DistinctBy(Storage.TargetKey).ToArray();
        foreach (Volume device in portableDevices.Where(d => selection.Any(path => Storage.SameTarget(path, d.Path))))
            preferences.PortableLabels[device.Path] = device.Name;
        scan?.Cancel();
        mapWork?.Cancel();
        storage.Invalidate();
        preferences.Drives = selection.ToList();
        preferences.Configured = true;
        Save();
        settings = onboarding ? null : "Permissões";
        _ = Navigate(current is not null && Storage.Allowed(current, selection) ? current : null);
    }

    private void AddFolderSource()
    {
        var dialog = new OpenFolderDialog { Title = "Escolher pasta ou compartilhamento" };
        if (dialog.ShowDialog(this) != true) return;
        ApproveSource(dialog.FolderName);
    }

    private void AddWebDavSource()
    {
        var dialog = new Window { Owner = this, Title = "Adicionar WebDAV", Width = 480,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, Background = background, Foreground = foreground };
        var content = Panel(background, 20);
        FrameDialog(dialog, content);
        var address = new TextBox { Padding = new Thickness(6), Margin = new Thickness(0, 3, 0, 8) };
        var username = new TextBox { Padding = new Thickness(6), Margin = new Thickness(0, 3, 0, 8) };
        var password = new PasswordBox { Padding = new Thickness(6), Margin = new Thickness(0, 3, 0, 8) };
        content.Children.Add(Label("Endereço WebDAV", 17, foreground, true));
        content.Children.Add(address);
        content.Children.Add(Label("Usuário, se necessário", 13, foreground));
        content.Children.Add(username);
        content.Children.Add(Label("Senha da sessão", 13, foreground));
        content.Children.Add(password);
        var error = Label("", 13, critical);
        content.Children.Add(error);
        AddButton(content, "Autorizar e adicionar", () =>
        {
            try
            {
                string source = RemoteSources.NormalizeWebDav(address.Text);
                if (username.Text.Length > 0) storage.Remote.SetCredentials(source, username.Text, password.Password);
                dialog.Close();
                ApproveSource(source);
            }
            catch (ArgumentException e) { error.Text = e.Message; }
        }, true);
        dialog.ShowDialog();
    }

    private void ApproveSource(string source, bool invalidate = true)
    {
        if (!preferences.Sources.Any(path => Storage.SameTarget(path, source))) preferences.Sources.Add(source);
        if (!preferences.Drives.Any(path => Storage.SameTarget(path, source))) preferences.Drives.Add(source);
        preferences.Configured = true;
        if (invalidate) storage.Invalidate();
        Save();
        Render();
    }

    private void SectionTitle(Panel parent, string title, string? caption = null)
    {
        var heading = Label(title, 19, foreground, true);
        heading.Margin = new Thickness(3, 15, 3, 7);
        parent.Children.Add(heading);
        if (caption is not null) parent.Children.Add(Label(caption, 13, muted));
    }

    private Border SettingRow(Panel parent, string name, string description, FrameworkElement control)
    {
        var row = new DockPanel();
        DockPanel.SetDock(control, Dock.Right);
        control.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(control);
        var text = new StackPanel();
        text.Children.Add(Label(name, 14, foreground, true));
        text.Children.Add(Label(description, 12, muted));
        row.Children.Add(text);
        var card = new Border { CornerRadius = new CornerRadius(8), Background = surface, Padding = new Thickness(13, 7, 13, 7),
            Margin = new Thickness(0, 4, 0, 4), Child = row };
        parent.Children.Add(card);
        return card;
    }

    private ComboBox Choice(string name, string[] options, string value, Action<string> selected)
    {
        var control = new ComboBox { ItemsSource = options, SelectedItem = value, MinWidth = 148,
            Background = panel, Foreground = foreground, BorderBrush = muted,
            Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 4), Template = ChoiceTemplate.Value };
        control.Resources[SystemColors.WindowBrushKey] = panel;
        control.Resources[SystemColors.WindowTextBrushKey] = foreground;
        control.Resources[SystemColors.HighlightBrushKey] = accent;
        control.Resources[SystemColors.HighlightTextBrushKey] = ContrastText(accent);
        var style = new Style(typeof(ComboBoxItem));
        style.Setters.Add(new Setter(ForegroundProperty, foreground));
        var item = new FrameworkElementFactory(typeof(Border));
        item.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        item.SetValue(Border.PaddingProperty, new Thickness(8, 6, 8, 6));
        item.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        style.Setters.Add(new Setter(TemplateProperty, new ControlTemplate(typeof(ComboBoxItem)) { VisualTree = item }));
        var active = new Trigger { Property = ComboBoxItem.IsHighlightedProperty, Value = true };
        active.Setters.Add(new Setter(BackgroundProperty, accent));
        active.Setters.Add(new Setter(ForegroundProperty, ContrastText(accent)));
        style.Triggers.Add(active);
        control.ItemContainerStyle = style;
        AutomationProperties.SetName(control, name);
        control.SelectionChanged += (_, _) => { if (control.SelectedItem is string text) selected(text); };
        return control;
    }

    private CheckBox StatusSwitch(string caption, bool value)
    {
        var control = Check(caption, value);
        control.Width = 40;
        control.Height = 22;
        var track = new FrameworkElementFactory(typeof(Border));
        track.Name = "Track";
        track.SetValue(Border.BackgroundProperty, muted);
        track.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
        var knob = new FrameworkElementFactory(typeof(System.Windows.Shapes.Ellipse));
        knob.Name = "Knob";
        knob.SetValue(WidthProperty, 16d);
        knob.SetValue(HeightProperty, 16d);
        knob.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
        knob.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        knob.SetValue(MarginProperty, new Thickness(3, 0, 3, 0));
        knob.SetValue(System.Windows.Shapes.Shape.FillProperty, ContrastText(muted));
        track.AppendChild(knob);
        var template = new ControlTemplate(typeof(CheckBox)) { VisualTree = track };
        var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        on.Setters.Add(new Setter(Border.BackgroundProperty, accent, "Track"));
        on.Setters.Add(new Setter(HorizontalAlignmentProperty, HorizontalAlignment.Right, "Knob"));
        on.Setters.Add(new Setter(System.Windows.Shapes.Shape.FillProperty, ContrastText(accent), "Knob"));
        template.Triggers.Add(on);
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, foreground, "Track"));
        focus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1), "Track"));
        template.Triggers.Add(focus);
        control.Template = template;
        return control;
    }

    private static readonly Lazy<ControlTemplate> ChoiceTemplate = new(() => (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type ComboBox}">
          <Grid MinHeight="30">
            <ToggleButton Focusable="False" ClickMode="Press"
                          IsChecked="{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}"
                          Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}">
              <ToggleButton.Template>
                <ControlTemplate TargetType="{x:Type ToggleButton}">
                  <Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                          BorderThickness="1" CornerRadius="6" Opacity="0.9"/>
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <ContentPresenter Margin="8,4,24,4" VerticalAlignment="Center" IsHitTestVisible="False"
                              Content="{TemplateBinding SelectionBoxItem}"
                              ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"/>
            <Path Data="M1,2 L5,6 9,2" Stroke="{TemplateBinding Foreground}" StrokeThickness="1.4"
                  StrokeStartLineCap="Round" StrokeEndLineCap="Round" Margin="0,0,9,0"
                  HorizontalAlignment="Right" VerticalAlignment="Center" IsHitTestVisible="False"/>
            <Popup x:Name="PART_Popup" Placement="Bottom" Focusable="False"
                   IsOpen="{TemplateBinding IsDropDownOpen}" AllowsTransparency="True"
                   PopupAnimation="{DynamicResource WpPopupAnimation}">
              <Border MinWidth="{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}"
                      MaxHeight="{TemplateBinding MaxDropDownHeight}" Background="{TemplateBinding Background}"
                      BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" CornerRadius="6">
                <ScrollViewer CanContentScroll="True"><ItemsPresenter/></ScrollViewer>
              </Border>
            </Popup>
          </Grid>
        </ControlTemplate>
        """));
}

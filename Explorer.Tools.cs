using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using VBFileSystem = Microsoft.VisualBasic.FileIO.FileSystem;
using VB = Microsoft.VisualBasic.FileIO;

namespace WherePath;

public sealed partial class Explorer
{
    private static void ShowMenu(Button target, ContextMenu menu)
    {
        target.Resources[SystemParameters.MenuPopupAnimationKey] = PopupAnimation.None;
        target.ContextMenu = menu;
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private ContextMenu ArchiveMenu()
    {
        var menu = new ContextMenu { BorderBrush = SubtleOutline };
        MenuAction(menu, "Abrir pasta…", AddFolderSourceAndOpen);
        MenuAction(menu, "Nova pasta…", NewFolder, current is not null && !RemoteSources.IsVirtual(current));
        MenuAction(menu, "Atualizar leitura", RefreshReading, current is not null && !loading);
        AddMenuSeparator(menu);
        MenuAction(menu, "Exportar nível atual em PDF…", () => _ = SaveReport(false), !loading);
        MenuAction(menu, "Exportar pasta e subpastas em PDF…", () => _ = SaveReport(true), current is not null && !loading);
        AddMenuSeparator(menu);
        MenuAction(menu, "Sair", Close);
        return menu;
    }

    private ContextMenu EditMenu()
    {
        var menu = new ContextMenu { BorderBrush = SubtleOutline };
        string? path = selected?.Path ?? current;
        MenuAction(menu, "Copiar caminho", () => Clipboard.SetText(path!), enabled: path is not null);
        AddMenuSeparator(menu);
        MenuAction(menu, "Buscar pasta na árvore…", FindFolder, current is not null);
        MenuAction(menu, "Filtrar…", EditFilter, check: filter != new ScanFilter());
        MenuAction(menu, "Ordenar e formatar…", ViewOptions);
        AddMenuSeparator(menu);
        MenuAction(menu, "Configurações…", OpenSettings);
        return menu;
    }

    private void RefreshReading()
    {
        storage.Invalidate();
        _ = Navigate(current);
    }

    private ContextMenu ExplorerMenu()
    {
        var menu = new ContextMenu();
        ScrollViewer.SetVerticalScrollBarVisibility(menu, ScrollBarVisibility.Hidden);
        if (ViewMode == "Teia")
        {
            MenuAction(menu, WebColorCaption(), ToggleWebColors);
            MenuAction(menu, "Tamanho de exibição", ToggleWebSize, check: webSizeVisible);
            AddMenuSeparator(menu);
        }
        MenuAction(menu, DetailsVisible ? "Fechar painel de detalhes" : "Mostrar painel de detalhes", ToggleDetails);
        MenuAction(menu, "Abrir pasta…", AddFolderSourceAndOpen);
        MenuAction(menu, "Filtrar…", EditFilter, check: filter != new ScanFilter());
        var metric = new MenuItem { Header = "Métrica" };
        foreach (var (value, label) in new[] { (Metric.Logical, "Tamanho"), (Metric.Allocated, "Alocado"),
            (Metric.Files, "Arquivos"), (Metric.Percentage, "% do total") })
            MenuAction(metric, label, () => Change(() => preferences.Metric = value), check: preferences.Metric == value);
        menu.Items.Add(metric);
        menu.Items.Add(ReportMenu());
        AddMenuSeparator(menu);
        MenuAction(menu, "Atualizar leitura", RefreshReading, current is not null);
        MenuAction(menu, "Buscar pasta na árvore", FindFolder, current is not null);
        MenuAction(menu, "Expandir árvore…", ExpandOptions, !treeHidden || ViewMode == "Árvore");
        MenuAction(menu, "Abrir pasta pai", Up, current is not null && !AtNavigatorRoot(current));
        MenuAction(menu, "Colunas de metadados", () => Change(() => preferences.ShowMetadata = !preferences.ShowMetadata),
            check: preferences.ShowMetadata);
        MenuAction(menu, "Ordenar e formatar", ViewOptions);
        MenuAction(menu, "Mapa de armazenamento", () => SetMode("Mapa"));
        MenuAction(menu, "Opções do treemap", MapOptions);
        MenuAction(menu, "Abrir localização no Explorador", () => Reveal(current!), current is not null && !RemoteSources.IsVirtual(current));
        MenuAction(menu, "Nova pasta", NewFolder, current is not null && !RemoteSources.IsVirtual(current));
        AddMenuSeparator(menu);
        MenuAction(menu, "Integração com o Explorador", ToggleShell, check: ShellIntegration.Enabled());
        MenuAction(menu, "Reabrir como administrador", Elevate, !ShellIntegration.IsAdministrator());
        MenuAction(menu, "Licenças", ShowLicenses);
        return menu;
    }

    private void ShowLicenses()
    {
        var (dialog, body) = Dialog("Licenças");
        foreach (var (name, resource) in new[] { ("PDFsharp-WPF 6.2.4", "PDFsharp"), ("Cascadia Code", "CascadiaCode") })
        {
            using var stream = typeof(Explorer).Assembly.GetManifestResourceStream($"WherePath.licenses.{resource}.txt");
            if (stream is null) continue;
            using var reader = new StreamReader(stream);
            body.Children.Add(Label(name, 17, foreground, true));
            body.Children.Add(Label(reader.ReadToEnd(), 12, muted));
        }
        dialog.ShowDialog();
    }

    private MenuItem ReportMenu()
    {
        var report = new MenuItem { Header = "Relatórios" };
        MenuAction(report, "Exportar nível atual em PDF", () => _ = SaveReport(false));
        MenuAction(report, "Exportar pasta e subpastas em PDF", () => _ = SaveReport(true), current is not null && !loading);
        MenuAction(report, "Imprimir nível atual", PrintReport);
        return report;
    }

    private ContextMenu FileMenu(Func<Entry?> selection)
    {
        var menu = new ContextMenu();
        MenuAction(menu, "Abrir", () =>
        {
            if (selection() is not Entry entry) return;
            if (entry.Folder) _ = Navigate(entry.Path);
            else if (!entry.Path.StartsWith("mtp:", StringComparison.OrdinalIgnoreCase)) Open(entry.Path);
        });
        MenuAction(menu, "Abrir no Explorador", () =>
        {
            if (selection() is Entry entry && !RemoteSources.IsVirtual(entry.Path)) Reveal(entry.Path);
        });
        MenuAction(menu, "Copiar caminho", () => { if (selection() is Entry entry) Clipboard.SetText(entry.Path); });
        MenuAction(menu, "Propriedades", () =>
        {
            if (selection() is Entry entry && !RemoteSources.IsVirtual(entry.Path)) ShellIntegration.Properties(entry.Path);
        });
        AddMenuSeparator(menu);
        MenuAction(menu, "Copiar para…", () => Transfer(selection(), false));
        MenuAction(menu, "Mover para…", () => Transfer(selection(), true));
        MenuAction(menu, "Renomear…", () => Rename(selection()));
        MenuAction(menu, "Enviar à Lixeira…", () => Recycle(selection()));
        AddMenuSeparator(menu);
        MenuAction(menu, "Detalhes da compressão", () => _ = InspectCompression(selection()));
        MenuAction(menu, "Compactar com NTFS…", () => _ = Compress(selection(), true));
        MenuAction(menu, "Descompactar NTFS…", () => _ = Compress(selection(), false));
        return menu;
    }

    private void AddMenuSeparator(ItemsControl menu) =>
        menu.Items.Add(new Separator { Style = (Style)FindResource("WpMenuSeparatorStyle") });

    private static void MenuAction(ItemsControl parent, string title, Action action, bool enabled = true, bool? check = null)
    {
        var item = new MenuItem { Header = title, IsEnabled = enabled, IsCheckable = check is not null, IsChecked = check ?? false };
        item.Click += (_, _) => action();
        parent.Items.Add(item);
    }

    private void AddFolderSourceAndOpen()
    {
        var dialog = new OpenFolderDialog { Title = "Escolher pasta ou compartilhamento" };
        if (dialog.ShowDialog(this) == true) AuthorizeAndOpen(dialog.FolderName);
    }

    internal void AuthorizeAndOpen(string path)
    {
        if (!Path.IsPathFullyQualified(path) || RemoteSources.IsVirtual(path) ||
            path.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(@"\\?\GLOBALROOT", StringComparison.OrdinalIgnoreCase)) return;
        if (!Storage.Allowed(path, preferences.Drives) &&
            MessageBox.Show(this, $"Permitir a leitura de {path}?", "Autorizar pasta",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (!Storage.Allowed(path, preferences.Drives)) ApproveSource(path);
        settings = null;
        _ = Navigate(path);
    }

    private void EditFilter()
    {
        var (dialog, content) = Dialog("Filtrar árvore");
        var text = new TextBox { Text = filter.Text, MaxLength = 2048, AcceptsReturn = true, Height = 80,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6) };
        AutomationProperties.SetName(text, "Padrão do filtro");
        content.Children.Add(Label("Nome ou caminho", 14, foreground));
        content.Children.Add(text);
        content.Children.Add(Label("Use uma regra por linha. Comece com ! para excluir.", 12, muted));
        var type = Choice("Tipo de filtro", ["Nome", "Nome exato", "Caminho", "Curinga", "Expressão regular"], filter.Mode, _ => { });
        content.Children.Add(type);
        var hide = Check("Ocultar pastas vazias", filter.HideEmpty);
        content.Children.Add(hide);
        var branches = Check("Aplicar também ao nome das pastas ancestrais", filter.Branches);
        content.Children.Add(branches);
        var error = Label("", 13, critical);
        content.Children.Add(error);
        var row = new WrapPanel();
        content.Children.Add(row);
        AddButton(row, "Limpar", () => { dialog.Close(); ApplyFilter(new()); });
        AddButton(row, "Aplicar filtro", () =>
        {
            var value = new ScanFilter(text.Text.Trim(), type.SelectedItem?.ToString() ?? "Nome",
                hide.IsChecked == true, branches.IsChecked == true);
            try { _ = value.Compile(); }
            catch (ArgumentException) { error.Text = "Expressão regular inválida."; return; }
            dialog.Close();
            ApplyFilter(value);
        }, true).IsDefault = true;
        dialog.ShowDialog();
    }

    private void ApplyFilter(ScanFilter value)
    {
        filter = value;
        storage.Invalidate();
        _ = Navigate(current);
    }

    private void FindFolder()
    {
        if (current is null) return;
        string? query = Prompt("Buscar pasta na árvore", "Nome ou trecho do caminho");
        if (string.IsNullOrWhiteSpace(query)) return;
        string parent = current;
        var (dialog, content) = Dialog("Resultados da árvore");
        content.Children.Add(Label("Buscando pastas…", 14, muted));
        var results = new ListBox { Height = 300, Background = surface, Foreground = foreground };
        content.Children.Add(results);
        using var token = new CancellationTokenSource();
        dialog.Closed += (_, _) => token.Cancel();
        var allowed = preferences.Drives.ToArray();
        dialog.Loaded += async (_, _) =>
        {
            try
            {
                var found = await Task.Run(() =>
                {
                    var result = new List<Entry>();
                    var paths = new Stack<string>();
                    paths.Push(parent);
                    while (paths.TryPop(out var scanPath))
                    {
                        token.Token.ThrowIfCancellationRequested();
                        var currentLevel = storage.ListFolders(scanPath, allowed, token.Token);
                        foreach (Entry folder in currentLevel)
                        {
                            paths.Push(folder.Path);
                            if (folder.Path.Contains(query, StringComparison.OrdinalIgnoreCase)) result.Add(folder);
                        }
                    }
                    return result.OrderBy(e => e.Path).ToArray();
                }, token.Token);
                if (token.IsCancellationRequested) return;
                ((TextBlock)content.Children[0]).Text = $"{found.Length} resultados";
                results.ItemsSource = found;
                results.DisplayMemberPath = nameof(Entry.Path);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (Storage.IsReadError(e))
            {
                if (!token.IsCancellationRequested) ((TextBlock)content.Children[0]).Text = "Busca parcial ou inacessível.";
            }
        };
        AddButton(content, "Abrir pasta selecionada", () =>
        {
            if (results.SelectedItem is not Entry entry) return;
            dialog.Close();
            _ = Navigate(entry.Path);
        }, true);
        dialog.ShowDialog();
    }

    private void ViewOptions()
    {
        var (window, body) = Dialog("Ordenar e formatar");
        body.Children.Add(Label("Ordenar por", 14, foreground));
        var sort = Choice("Ordenação", ["Métrica", "Tamanho", "Nome", "Última alteração", "Último acesso", "Arquivos"], sortBy, _ => { });
        body.Children.Add(sort);
        var reverse = Check("Ordem crescente", reverseSort);
        body.Children.Add(reverse);
        body.Children.Add(Label("Unidade", 14, foreground));
        var unit = Choice("Unidade", ["Automática", "TB", "GB", "MB", "KB", "B"], preferences.Unit, _ => { });
        body.Children.Add(unit);
        body.Children.Add(Label("Casas decimais", 14, foreground));
        var places = Choice("Casas decimais", ["0", "1", "2", "3"], preferences.Precision.ToString(), _ => { });
        body.Children.Add(places);
        AddButton(body, "Aplicar", () =>
        {
            sortBy = sort.SelectedItem?.ToString() ?? "Métrica";
            reverseSort = reverse.IsChecked == true;
            preferences.Unit = unit.SelectedItem?.ToString() ?? "Automática";
            preferences.Precision = int.Parse(places.SelectedItem?.ToString() ?? "1");
            window.Close();
            Save();
            Render();
        }, true);
        window.ShowDialog();
    }

    private void ExpandOptions()
    {
        var (window, body) = Dialog("Expandir árvore");
        string[] levels = ["Somente o nível atual", "1 nível", "2 níveis", "3 níveis", "Todos os níveis"];
        var depth = Choice("Níveis", levels, levels[Math.Clamp(treeDepth, 0, 4)], _ => { });
        body.Children.Add(depth);
        AddButton(body, "Aplicar", () =>
        {
            if (depth.SelectedIndex == 4 && !Confirm("Expandir todas as pastas disponíveis? Em discos grandes essa operação pode demorar."))
                return;
            window.Close();
            SetFolderTreeDepth(depth.SelectedIndex == 4 ? int.MaxValue : Math.Max(0, depth.SelectedIndex));
        }, true);
        window.ShowDialog();
    }

    private void MapOptions()
    {
        var (window, body) = Dialog("Opções do treemap");
        body.Children.Add(Label("Nível de detalhe", 14, foreground));
        var detail = Choice("Nível de detalhe", ["15", "30", "60", "100"], preferences.TreemapLimit.ToString(), _ => { });
        body.Children.Add(detail);
        var options = new (string Label, bool Current, Action<bool> Set)[]
        {
            ("Exibir arquivos", preferences.ShowTreemapFiles, value => preferences.ShowTreemapFiles = value),
            ("Exibir nomes", preferences.ShowTreemapLabels, value => preferences.ShowTreemapLabels = value),
            ("Exibir hierarquia", preferences.TreemapDepth, value => preferences.TreemapDepth = value),
            ("Mostrar espaço livre", preferences.ShowTreemapFree, value => preferences.ShowTreemapFree = value),
            ("Relevo 3D", preferences.TreemapRelief, value => preferences.TreemapRelief = value),
            ("Mostrar na parte inferior", preferences.TreemapBottom, value => preferences.TreemapBottom = value),
            ("Exibir legenda", preferences.TreemapLegend, value => preferences.TreemapLegend = value),
            ("Permitir arrastar para o Explorador", preferences.EnableDragDrop, value => preferences.EnableDragDrop = value)
        };
        var checks = options.Select(setting => Check(setting.Label, setting.Current)).ToArray();
        foreach (var check in checks) body.Children.Add(check);
        AddButton(body, "Aplicar", () =>
        {
            preferences.TreemapLimit = int.Parse(detail.SelectedItem?.ToString() ?? "30");
            for (int index = 0; index < checks.Length; index++) options[index].Set(checks[index].IsChecked == true);
            window.Close();
            Save();
            Render();
        }, true);
        window.ShowDialog();
    }

    private (Window Window, StackPanel Body) Dialog(string title)
    {
        var window = new Window { Owner = this, Title = title, Width = 440,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, Background = background, Foreground = foreground };
        var body = Panel(background, 24);
        FrameDialog(window, new ScrollViewer { Content = body, MaxHeight = Math.Max(300, WorkAreaHeight() - 85),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, SubtleOutline);
        return (window, body);
    }

    private static double WorkAreaHeight() => SystemParameters.WorkArea.Height;

    private string? Prompt(string title, string caption, string initial = "")
    {
        var (window, body) = Dialog(title);
        body.Children.Add(Label(caption, 14, foreground));
        var input = new TextBox { Text = initial, MaxLength = 255, Padding = new Thickness(6), Margin = new Thickness(0, 4, 0, 8) };
        AutomationProperties.SetName(input, caption);
        body.Children.Add(input);
        var confirm = AddButton(body, "Confirmar", () => { if (input.Text.Trim().Length > 0) window.DialogResult = true; }, true);
        confirm.IsDefault = true;
        return window.ShowDialog() == true ? input.Text.Trim() : null;
    }

    private static string FileOwner(string path)
    {
        if (RemoteSources.IsVirtual(path)) return "—";
        try
        {
            FileSystemSecurity info = Directory.Exists(path) ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner)
                : new FileInfo(path).GetAccessControl(AccessControlSections.Owner);
            return info.GetOwner(typeof(NTAccount))?.Value ?? "—";
        }
        catch (Exception e) when (Storage.IsReadError(e) || e is IdentityNotMappedException or NotSupportedException) { return "—"; }
    }

    private void Reveal(string path)
    {
        var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        if (Directory.Exists(path)) info.ArgumentList.Add(path);
        else { info.ArgumentList.Add("/select,"); info.ArgumentList.Add(path); }
        try { Process.Start(info); }
        catch (Win32Exception error) { MessageBox.Show(this, error.Message, "Explorador"); }
    }

    private static bool ValidName(string text) => text is not ("." or "..") && text.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && !text.EndsWith('.') && !text.EndsWith(' ');

    private bool CanChange(Entry? entry) => entry is not null && !RemoteSources.IsVirtual(entry.Path) &&
        Storage.Allowed(entry.Path, preferences.Drives) && ParentOf(entry.Path) is not null;

    private void RunFileChange(Action change)
    {
        try
        {
            change();
            storage.Invalidate();
            _ = Navigate(current);
        }
        catch (Exception e) when (Storage.IsReadError(e) || e is InvalidOperationException or ArgumentException)
        { MessageBox.Show(this, e.Message, "Operação não concluída", MessageBoxButton.OK, MessageBoxImage.Information); }
    }

    private void NewFolder()
    {
        if (current is not string parent || RemoteSources.IsVirtual(parent)) return;
        string? name = Prompt("Nova pasta", "Nome da pasta");
        if (name is null || !ValidName(name)) return;
        RunFileChange(() => { if (Storage.VerifyPath(parent)) Directory.CreateDirectory(Path.Combine(parent, name)); });
    }

    private void Rename(Entry? entry)
    {
        if (!CanChange(entry) || entry is null) return;
        string? name = Prompt("Renomear", "Novo nome", entry.Name);
        if (name is null || !ValidName(name) || name == entry.Name) return;
        RunFileChange(() =>
        {
            ValidateWrite(entry.Path);
            string target = Path.Combine(Path.GetDirectoryName(entry.Path)!, name);
            if (entry.Folder) Directory.Move(entry.Path, target);
            else File.Move(entry.Path, target);
        });
    }

    private void Transfer(Entry? entry, bool move)
    {
        if (entry is null || RemoteSources.IsVirtual(entry.Path) || move && !CanChange(entry)) return;
        var dialog = new OpenFolderDialog { Title = move ? "Mover para" : "Copiar para" };
        if (dialog.ShowDialog(this) != true) return;
        if (move && !Confirm($"Mover {entry.Name} para {dialog.FolderName}?")) return;
        RunFileChange(() =>
        {
            ValidateWrite(entry.Path);
            if (!Storage.VerifyPath(dialog.FolderName)) throw new IOException("Destino inválido.");
            var target = Path.Combine(dialog.FolderName, entry.Name);
            if (entry.Folder && Storage.Within(target, entry.Path)) throw new IOException("Escolha um destino fora da pasta selecionada.");
            if (entry.Folder)
            {
                RequireUnusedDestination(target);
                VerifyTreeNoRedirects(entry.Path);
            }
            if (entry.Folder && move) VBFileSystem.MoveDirectory(entry.Path, target, false);
            else if (entry.Folder) VBFileSystem.CopyDirectory(entry.Path, target, false);
            else if (move) File.Move(entry.Path, target);
            else File.Copy(entry.Path, target);
        });
    }

    private static void VerifyTreeNoRedirects(string parent)
    {
        var pending = new Stack<string>();
        pending.Push(parent);
        while (pending.TryPop(out var folder))
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(folder))
            {
                FileAttributes attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("A pasta contém um redirecionamento.");
                if (attributes.HasFlag(FileAttributes.Directory)) pending.Push(path);
            }
        }
    }

    private static void RequireUnusedDestination(string destination)
    {
        try { _ = File.GetAttributes(destination); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw new IOException("O destino já existe. Escolha outra pasta para evitar mesclar arquivos.");
    }

    private static void ValidateWrite(string path)
    {
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        if (parent is not null && !Storage.VerifyPath(parent)) throw new IOException("O item está indisponível.");
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Operação bloqueada em item redirecionado.");
    }

    private bool Confirm(string action) => MessageBox.Show(this, action, "WebVisor", MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void Recycle(Entry? entry)
    {
        if (entry is null || !CanChange(entry) || entry.Path.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(entry.Path)!).DriveType != DriveType.Fixed) return;
        if (!Confirm($"Enviar {entry.Name} à Lixeira?")) return;
        RunFileChange(() =>
        {
            ValidateWrite(entry.Path);
            if (entry.Folder) VBFileSystem.DeleteDirectory(entry.Path, VB.UIOption.AllDialogs,
                VB.RecycleOption.SendToRecycleBin, VB.UICancelOption.DoNothing);
            else VBFileSystem.DeleteFile(entry.Path, VB.UIOption.AllDialogs,
                VB.RecycleOption.SendToRecycleBin, VB.UICancelOption.DoNothing);
        });
    }

    private async Task InspectCompression(Entry? entry)
    {
        if (entry is null || RemoteSources.IsVirtual(entry.Path)) return;
        string state = await Task.Run(() => NtfsCompression.Describe(entry.Path, entry.Attributes));
        if (!windowClosed) MessageBox.Show(this, $"{entry.Name}\n{state}", "Compressão");
    }

    private async Task Compress(Entry? entry, bool compress)
    {
        if (entry is null || !CanChange(entry) || !Confirm($"{(compress ? "Compactar" : "Descompactar")} {entry.Name} e, se for pasta, seus arquivos?")) return;
        try
        {
            ValidateWrite(entry.Path);
            var result = await Task.Run(() => NtfsCompression.Apply(entry.Path, compress));
            if (windowClosed) return;
            MessageBox.Show(this, $"{result.Changed} itens alterados. {result.Skipped} ignorados ou indisponíveis.", "Compressão NTFS");
            storage.Invalidate();
            _ = Navigate(current);
        }
        catch (Exception e) when (Storage.IsReadError(e)) { MessageBox.Show(this, e.Message, "Compressão NTFS"); }
    }

    private void ToggleShell()
    {
        try
        {
            bool enabled = ShellIntegration.Enabled();
            if (!Confirm(enabled ? "Remover a opção do menu de contexto do Windows?" :
                "Adicionar “Analisar com WebVisor” ao menu de contexto desta conta do Windows?")) return;
            ShellIntegration.SetEnabled(!enabled);
        }
        catch (Exception e) when (Storage.IsReadError(e)) { MessageBox.Show(this, e.Message, "Integração com Explorador"); }
    }

    private void Elevate()
    {
        if (Environment.ProcessPath is not string launcher ||
            Path.GetFileNameWithoutExtension(launcher).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return;
        var launch = new ProcessStartInfo(launcher) { UseShellExecute = true, Verb = "runas" };
        if (current is not null && !RemoteSources.IsVirtual(current))
        {
            launch.ArgumentList.Add("--scan");
            launch.ArgumentList.Add(current);
        }
        try { if (Process.Start(launch) is not null) Close(); }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { }
        catch (Win32Exception e) { MessageBox.Show(this, e.Message, "Reabrir como administrador"); }
    }

    private IReadOnlyList<ReportRow> CurrentRows() => current is null
        ? VisibleVolumes().Select(v => new ReportRow(v.Name, 0, v.Used, null, 0)).ToArray()
        : OrderEntries((snapshot?.Folders ?? []).Concat(snapshot?.Files ?? []))
            .Select(e => new ReportRow(e.Name + (e.Complete ? "" : " (parcial)"), 0, e.Size, e.Allocated, e.FileCount)).ToArray();

    private async Task SaveReport(bool recursive)
    {
        var dialog = new SaveFileDialog { DefaultExt = ".pdf", Filter = "Documento PDF (*.pdf)|*.pdf",
            FileName = "WebVisor-armazenamento.pdf", OverwritePrompt = true };
        if (dialog.ShowDialog(this) != true) return;
        var title = CurrentName();
        IReadOnlyList<ReportRow> rows = CurrentRows();
        var scanRoot = current;
        bool partial = loading || snapshot?.Skipped > 0 || snapshot?.Complete == false;
        var allowed = preferences.Drives.ToArray();
        ScanFilter selectedFilter = filter;
        var (status, body) = Dialog("Exportar PDF");
        body.Children.Add(Label("Preparando relatório…", 15, foreground));
        using var stop = new CancellationTokenSource();
        var cancellation = stop.Token;
        status.Closing += (_, _) => stop.Cancel();
        status.Closed += (_, _) => stop.Cancel();
        AddButton(body, "Cancelar", status.Close);
        status.Loaded += async (_, _) =>
        {
            try
            {
                await Task.Run(() =>
                {
                    if (recursive && scanRoot is not null)
                    {
                        var collected = new List<ReportRow>();
                        var pending = new Stack<(string Path, int Depth, Entry? Item)>();
                        pending.Push((scanRoot, 0, null));
                        while (pending.TryPop(out var next))
                        {
                            cancellation.ThrowIfCancellationRequested();
                            if (next.Item is Entry item)
                            {
                                collected.Add(new(item.Name, next.Depth - 1, item.Size, item.Allocated, item.FileCount));
                                if (!item.Folder) continue;
                            }
                            var levels = storage.Scan(next.Path, allowed, selectedFilter, null, cancellation);
                            partial |= levels.Skipped > 0;
                            foreach (var child in levels.Folders.Concat(levels.Files).Reverse())
                                pending.Push((child.Path, next.Depth + 1, child));
                        }
                        rows = collected;
                    }
                    Reports.WritePdf(dialog.FileName, title, rows, partial, cancellation);
                }, cancellation);
                status.Close();
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (Storage.IsReadError(e) || e is InvalidOperationException or ArgumentException
                or System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                if (!stop.IsCancellationRequested)
                {
                    status.Close();
                    MessageBox.Show(this, e.Message, "Exportar PDF");
                }
            }
        };
        status.ShowDialog();
    }

    private void PrintReport()
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;
        var document = new FlowDocument { FontSize = 11, PagePadding = new Thickness(32), ColumnWidth = double.PositiveInfinity };
        document.Blocks.Add(new Paragraph(new Run("WebVisor • " + CurrentName())) { FontSize = 20 });
        if (loading || snapshot?.Skipped > 0 || snapshot?.Complete == false)
            document.Blocks.Add(new Paragraph(new Run("Resultados parciais")) { FontWeight = FontWeights.Bold });
        foreach (var row in CurrentRows())
            document.Blocks.Add(new Paragraph(new Run($"{row.Name}    {Storage.Format(row.Size)}")) { Margin = new Thickness(0, 0, 0, 5) });
        dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, "WebVisor");
    }
}

internal static class ShellIntegration
{
    private static readonly string[] Keys = [
        @"Software\Classes\Directory\shell\WherePath", @"Software\Classes\Drive\shell\WherePath"];

    public static bool Enabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Keys[0]);
        return key is not null;
    }

    public static bool IsAdministrator()
    {
        using var current = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static void SetEnabled(bool enabled)
    {
        string executable = Environment.ProcessPath ?? throw new IOException("Caminho do WherePath indisponível.");
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use o .exe portátil para registrar o menu de contexto.");
        foreach (string path in Keys)
        {
            if (!enabled) { Registry.CurrentUser.DeleteSubKeyTree(path, false); continue; }
            using var parent = Registry.CurrentUser.CreateSubKey(path);
            parent.SetValue("", "Analisar com WebVisor");
            parent.SetValue("Icon", executable);
            using var command = parent.CreateSubKey("command");
            command.SetValue("", $"\"{executable}\" --scan \"%1\"");
        }
    }

    public static void Properties(string path) => SHObjectProperties(IntPtr.Zero, 2, path, null);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHObjectProperties(IntPtr parent, uint type, string name, string? page);
}

internal static class NtfsCompression
{
    public static string Describe(string path, FileAttributes attributes)
    {
        uint size = 8;
        int result = WofIsExternalFile(NativeDirectory.ExtendedPath(path), out bool external, out uint provider, out ulong info, ref size);
        if (result == 0 && external && provider == 2)
            return ((uint)info) switch { 0 => "XPRESS 4K", 1 => "LZX", 2 => "XPRESS 8K", 3 => "XPRESS 16K", _ => "WOF" };
        return attributes.HasFlag(FileAttributes.Compressed) ? "NTFS (LZNT1)" : "Sem compressão NTFS detectada";
    }

    public static (int Changed, int Skipped) Apply(string path, bool compress)
    {
        var pending = new Stack<string>();
        pending.Push(path);
        int changed = 0, skipped = 0;
        ushort format = compress ? (ushort)1 : (ushort)0;
        while (pending.TryPop(out var current))
        {
            try
            {
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                using SafeFileHandle handle = Open(NativeDirectory.ExtendedPath(current), 0xC0000000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                if (!handle.IsInvalid && DeviceIoControl(handle, 0x9C040, ref format, 2, IntPtr.Zero, 0, out _, IntPtr.Zero)) changed++;
                else skipped++;
                if ((attributes & FileAttributes.Directory) != 0)
                    foreach (string child in Directory.EnumerateFileSystemEntries(current)) pending.Push(child);
            }
            catch (Exception e) when (Storage.IsReadError(e)) { skipped++; }
        }
        return (changed, skipped);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle Open(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, ref ushort input, uint inputSize,
        IntPtr output, uint outputSize, out uint bytes, IntPtr overlapped);

    [DllImport("WofUtil.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WofIsExternalFile(string path, [MarshalAs(UnmanagedType.Bool)] out bool external,
        out uint provider, out ulong information, ref uint length);
}

using System.Collections;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Line = System.Windows.Shapes.Line;
using WherePath;

internal static partial class Program
{
    private static void WebChecks(string fixture, string[] args)
    {
        string root = Directory.CreateDirectory(Path.Combine(fixture, "Teia sintética")).FullName;
        string big = Directory.CreateDirectory(Path.Combine(root, "Grande")).FullName;
        string small = Directory.CreateDirectory(Path.Combine(root, "Pequena")).FullName;
        string medium = Directory.CreateDirectory(Path.Combine(root, "Média")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(big, "Dentro")).FullName;
        File.WriteAllBytes(Path.Combine(nested, "volume.bin"), new byte[9500]);
        File.WriteAllBytes(Path.Combine(small, "menor.bin"), new byte[500]);
        File.WriteAllBytes(Path.Combine(medium, "medio.bin"), new byte[1900]);
        for (int index = 0; index < 18; index++) Directory.CreateDirectory(Path.Combine(root, $"Vazia {index:00}"));
        string overflow = Path.Combine(root, "Vazia 17");
        var storage = new Storage();
        var snapshot = storage.WarmUp(root, _ => { }, default);
        var preferences = new Preferences { Drives = [fixture], Motion = "Ativar", Float = false };
        var window = new Explorer(storage, preferences, new PreferenceStore(Path.Combine(fixture, "teia-prefs.json")),
            new StartupScanResult(root, snapshot), () => []);
        window.Show();
        try
        {
            Pump();
            WaitFor(() => window.IsActive && Elements<Button>(window).Any(b => AutomationProperties.GetName(b) == "Grande"));
            var nodes = (IDictionary)WebField(window, "webNodes")!;
            var largeNode = nodes[big]!;
            var smallNode = nodes[small]!;
            var largeButton = WebProperty<Button>(largeNode, "Dot");
            Require(largeButton.Template.FindName("NodeFace", largeButton) is System.Windows.Shapes.Ellipse,
                "Um nó pequeno conserva a forma circular durante a ampliação");
            var smallView = WebProperty<StackPanel>(smallNode, "View");
            var center = WebField(window, "webRoot")!;
            var centerView = WebProperty<StackPanel>(center, "View");
            var centerScale = WebProperty<ScaleTransform>(center, "Scale");
            var centerButton = WebProperty<Button>(center, "Dot");
            centerView.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
            WaitFor(() => centerScale.ScaleX > 1.07 && smallView.Opacity < .40);
            Require(centerView.Opacity == 1 && centerButton.Opacity == 1, "O centro cresce sob o cursor sem perder opacidade");
            centerView.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
            WaitFor(() => Math.Abs(centerScale.ScaleX - 1) < .005 && smallView.Opacity > .99);
            Point initial = WebProperty<Point>(largeNode, "Position");
            SetWebField(window, "loading", true);
            SetWebField(window, "snapshot", snapshot with
            {
                Folders = snapshot.Folders.Select(entry => entry with { Size = entry.Path == overflow ? 12000 : 0 }).ToArray(),
                Complete = false
            });
            InvokeWeb(window, "UpdateExplorer");
            Require(nodes.Count == 20 && !nodes.Contains(overflow) && ReferenceEquals(largeNode, nodes[big]) &&
                WebProperty<Point>(largeNode, "Position") == initial,
                "Lotes parciais mantêm a instância e a posição do nó");
            SetWebField(window, "loading", false);
            SetWebField(window, "snapshot", snapshot);
            InvokeWeb(window, "UpdateExplorer");
            Console.WriteLine("PASS TEIA-ESTAVEL");

            var largeView = WebProperty<StackPanel>(largeNode, "View");
            largeView.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
            var largeScale = WebProperty<ScaleTransform>(largeNode, "Scale");
            var caption = WebProperty<TextBlock>(largeNode, "Caption");
            var line = WebProperty<Line>(largeNode, "Link");
            WaitFor(() => largeScale.ScaleX > 1.10 && smallView.Opacity < .40);
            Require(centerView.Opacity == 1 && line.RenderTransform.Value.Transform(new Vector(0, 1)).Length > 1 && line.Stroke == (Brush)WebField(window, "accent")!,
                "O realce usa a cor do tema e mantém o centro visível");
            Require(caption.Foreground == line.Stroke && Math.Abs(caption.TransformToVisual((Canvas)WebField(window, "webLayer")!)
                    .Transform(new Point(10, 0)).X - caption.TransformToVisual((Canvas)WebField(window, "webLayer")!)
                    .Transform(new Point(0, 0)).X - 10 * largeScale.ScaleX) < .01,
                "A legenda usa o destaque do tema e cresce junto ao nó");
            Capture(window, args, "teia-realce");
            largeView.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
            WaitFor(() => smallView.Opacity > .99 && largeScale.ScaleX < 1.01);
            Require(caption.Foreground == (Brush)WebField(window, "foreground")!, "A legenda volta à cor normal");

            int scans = (int)storage.DirectoriesRead;
            var from = WebProperty<Point>(largeNode, "Position");
            var rootBefore = WebProperty<Point>(center, "Position");
            Vector towardsCenter = rootBefore - from;
            towardsCenter.Normalize();
            var layer = (Canvas)WebField(window, "webLayer")!;
            Point pointer = Mouse.GetPosition(layer);
            largeView.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
            Require(Equals(InvokeWeb(window, "MoveWebDrag", largeNode, pointer + towardsCenter), false),
                "Movimento abaixo do limite continua sendo clique");
            Require(Equals(InvokeWeb(window, "MoveWebDrag", largeNode, pointer + towardsCenter * 60), true),
                "Movimento acima do limite passa a ser arrasto");
            WaitFor(() => (WebProperty<Point>(center, "Position") - rootBefore).Length > 2);
            var dragged = WebProperty<Point>(largeNode, "Position");
            var endpoint = line.RenderTransform.Transform(new Point(line.X2, line.Y2));
            Require((dragged - from).Length > 50 && (endpoint - dragged).Length < .1,
                "O nó acompanha o arrasto com a conexão presa à posição visual");
            var release = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent };
            largeView.RaiseEvent(release);
            Require(release.Handled && WebField(window, "webGrab") is null, "Soltar o arrasto consome o evento antes do clique");
            WaitFor(() => (WebProperty<Point>(largeNode, "Position") - from).Length < 1);
            InvokeWeb(window, "ArmWebDrag", center, rootBefore);
            Require(Equals(InvokeWeb(window, "MoveWebDrag", center, rootBefore + new Vector(28, 25)), true), "O centro também pode ser arrastado");
            WaitFor(() => (WebProperty<Point>(largeNode, "Position") - from).Length > 4);
            ClickNamed(window, "Repor posições da Teia");
            WaitFor(() => (WebProperty<Point>(largeNode, "Position") - from).Length < 1);
            Require(storage.DirectoriesRead == scans, "Repor a Teia não repete a varredura");
            Console.WriteLine("PASS TEIA-ARRASTO-REALCE");

            ChooseViewOption(window, "Ativar cores informativas");
            var smallButton = WebProperty<Button>(smallNode, "Dot");
            var mediumButton = WebProperty<Button>(nodes[medium]!, "Dot");
            Require(largeButton.Background == (Brush)WebField(window, "critical")! &&
                mediumButton.Background == (Brush)WebField(window, "low")! &&
                smallButton.Background == (Brush)WebField(window, "comfortable")!, "Cores representam a participação por tamanho lógico");
            ChooseViewOption(window, "Desativar cores informativas");
            Require(largeButton.Background == (Brush)WebField(window, "webNodeFill")! &&
                smallButton.Background == largeButton.Background && mediumButton.Background == largeButton.Background,
                "Desativar restaura o destaque único do tema");
            ChooseViewOption(window, "Tamanho de exibição");
            var slider = Find<Slider>(window, s => s.IsVisible && AutomationProperties.GetName(s) == "Tamanho de exibição");
            Require(slider.Template.FindName("PART_Track", slider) is System.Windows.Controls.Primitives.Track { Thumb: not null },
                "Slider tem trilho e cursor temáticos");
            var zoom = (ScaleTransform)WebField(window, "webZoom")!;
            slider.Value = 130;
            WaitFor(() => zoom.ScaleX > 1.01 && zoom.ScaleX < 1.28);
            double beforeTurn = zoom.ScaleX;
            slider.Value = 90;
            Require(zoom.ScaleX >= beforeTurn - .02 && !zoom.HasAnimatedProperties,
                "Redirecionar o zoom preserva a escala corrente e usa a mesma mola");
            WaitFor(() => Math.Abs(zoom.ScaleX - .90) < .0005);
            slider.Value = 130;
            WaitFor(() => Math.Abs(zoom.ScaleX - 1.30) < .001 && Math.Abs(zoom.ScaleY - 1.30) < .001);
            Require(ReferenceEquals(nodes[big], largeNode), "O zoom conserva os nós carregados");
            preferences.Motion = "Reduzir";
            slider.Value = 100;
            Require(zoom.ScaleX == 1 && zoom.ScaleY == 1 && !zoom.HasAnimatedProperties,
                "Movimento reduzido ajusta o tamanho imediatamente");
            preferences.Motion = "Ativar";
            Console.WriteLine("PASS TEIA-CONTROLES");

            var start = WebProperty<Point>(largeNode, "Position");
            var graph = (Canvas)WebField(window, "webLayer")!;
            largeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(() => WebField(window, "webFlight") is not null && nodes.Contains(nested));
            var flight = WebField(window, "webFlight")!;
            var traveling = WebField(window, "webRoot")!;
            var emerging = WebProperty<StackPanel>(nodes[nested]!, "View");
            var newDot = WebProperty<Button>(nodes[nested]!, "Dot");
            Point origin = WebProperty<Point>(flight, "RelativePosition");
            Require(Math.Abs(origin.X * graph.Width - start.X) < 1 && Math.Abs(origin.Y * graph.Height - start.Y) < 1,
                "A transição parte da última posição visual do nó clicado");
            Require((WebProperty<Point>(traveling, "Position") - WebProperty<Point>(traveling, "Anchor")).Length > 1 &&
                emerging.Opacity == 0 && !emerging.IsHitTestVisible && !newDot.IsEnabled,
                "O centro se move antes de revelar os filhos");
            WaitFor(() => WebField(window, "webFlight") is null && Elements<Button>(window).Any(b => Equals(b.Content, "Grande\n↑ Voltar")) &&
                emerging.IsHitTestVisible && newDot.IsEnabled && emerging.Opacity > .99);
            ChooseViewOption(window, "Mostrar painel de detalhes");
            WaitFor(() => Elements<ListView>(window).Any(list => list.Items.Cast<object>().Any(item => item.ToString()!.Contains("Dentro"))));
            Click(window, "Grande\n↑ Voltar");
            WaitFor(() => Elements<Button>(window).Any(b => AutomationProperties.GetName(b) == "Grande"));
            Console.WriteLine("PASS TEIA-FOCO");
        }
        finally { window.Close(); }
    }

    private static object? WebField(Explorer window, string name) =>
        typeof(Explorer).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window);

    private static void SetWebField(Explorer window, string name, object value) =>
        typeof(Explorer).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);

    private static object? InvokeWeb(Explorer window, string name, params object[] arguments) =>
        typeof(Explorer).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, arguments);

    private static T WebProperty<T>(object node, string name) => (T)node.GetType().GetProperty(name)!.GetValue(node)!;
}

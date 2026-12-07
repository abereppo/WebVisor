using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace WherePath;

public sealed partial class Explorer
{
    private const int WebLimit = 20;
    private const double WebCenterSize = 78;
    private const double WebFocusSeconds = .28;
    private const double WebRevealSeconds = .18;
    private static readonly Vector[] SmallWebLayout =
        [new(-.16, -.83), new(.79, -.50), new(.83, .54), new(-.76, .43), new(.23, -.26)];
    private static readonly ControlTemplate WebDotTemplate = CreateWebDotTemplate();
    private readonly Stopwatch webClock = new();
    private readonly DispatcherTimer webTimer = new(DispatcherPriority.Render);
    private readonly Dictionary<string, WebNode> webNodes = new(StringComparer.Ordinal);
    private Canvas? webViewport;
    private Canvas? webLayer;
    private ScaleTransform? webZoom;
    private MotionSpring webZoomSpring;
    private WebNode? webRoot;
    private WebNode? webHover;
    private WebGrab? webGrab;
    private WebVisit? webVisit;
    private WebVisit? webFlight;
    private Border? webFlightTint;
    private TextBlock? webCaption;
    private double webFlightStart;
    private double? webRevealReady;
    private double webLastFrame;
    private TimeSpan? webLastRender;
    private bool webRendering;
    private bool webPanelsPending;
    private bool webColors;
    private bool webSizeVisible;
    private double webSize = 100;
    private Border? webSizeControl;

    private sealed class WebNode(StackPanel view, Button dot, TextBlock caption, TranslateTransform translation,
        ScaleTransform scale, Line? link, int slot)
    {
        public StackPanel View { get; } = view;
        public Button Dot { get; } = dot;
        public TextBlock Caption { get; } = caption;
        public TranslateTransform Translation { get; } = translation;
        public ScaleTransform Scale { get; } = scale;
        public Line? Link { get; } = link;
        public int Slot { get; } = slot;
        public Mark? Mark { get; set; }
        public double Diameter { get; set; }
        public Point Anchor { get; set; }
        public Point Position { get; set; }
        public MotionSpring PullX;
        public MotionSpring PullY;
        public Vector Pull
        {
            get => new(PullX.Value, PullY.Value);
            set { PullX.Reset(value.X); PullY.Reset(value.Y); }
        }
        public Vector Ambient { get; set; }
        public MotionSpring Emphasis;
        public MotionSpring Visibility = new(1);
        public double? RevealAt { get; set; }
    }

    private sealed record WebVisit(string? Target, Point RelativePosition, double Diameter, Color? Fill);

    private sealed class WebGrab(WebNode node, Point start, Point position)
    {
        public WebNode Node { get; } = node;
        public Point Start { get; } = start;
        public Point Position { get; } = position;
        public Vector Displacement { get; set; }
        public Vector Velocity { get; set; }
        public long UpdatedAt { get; set; } = Stopwatch.GetTimestamp();
        public bool Dragging { get; set; }
    }

    private void DrawWeb(Canvas viewport, Mark[] marks)
    {
        if (!ReferenceEquals(webViewport, viewport)) InitializeWeb(viewport);
        var layer = webLayer!;
        layer.Width = viewport.ActualWidth;
        layer.Height = viewport.ActualHeight;
        var center = new Point(layer.Width / 2, layer.Height * .54);
        webZoom!.CenterX = center.X;
        webZoom.CenterY = center.Y;

        // Do not replace visible folders as partial totals arrive in a different order.
        var visible = marks.Take(WebLimit).ToArray();
        if (loading && webNodes.Count > 0)
        {
            var measured = marks.ToDictionary(mark => mark.Key, StringComparer.Ordinal);
            visible = webNodes.OrderBy(pair => pair.Value.Slot).Where(pair => measured.ContainsKey(pair.Key))
                .Select(pair => measured[pair.Key]).Concat(marks.Where(mark => !webNodes.ContainsKey(mark.Key)))
                .Take(WebLimit).ToArray();
        }
        var keys = visible.Select(mark => mark.Key).ToHashSet(StringComparer.Ordinal);
        foreach (string key in webNodes.Keys.Where(key => !keys.Contains(key)).ToArray())
        {
            var node = webNodes[key];
            if (ReferenceEquals(node, webGrab?.Node)) ReleaseWebGrab();
            if (ReferenceEquals(node, webHover)) webHover = null;
            layer.Children.Remove(node.View);
            layer.Children.Remove(node.Link!);
            webNodes.Remove(key);
        }
        var occupied = webNodes.Values.Select(node => node.Slot).ToHashSet();
        foreach (Mark mark in visible)
        {
            if (!webNodes.TryGetValue(mark.Key, out var node))
            {
                int slot = 0;
                while (!occupied.Add(slot)) slot++;
                node = CreateWebNode(layer, slot);
                if (webRevealReady is double ready) node.RevealAt = Math.Max(ready, webClock.Elapsed.TotalSeconds);
                webNodes.Add(mark.Key, node);
            }
            node.Mark = mark;
            node.Dot.ToolTip = mark.Name;
            AutomationProperties.SetName(node.Dot, mark.Name);
            node.Caption.Text = $"{mark.Name}\n{mark.Caption ?? Storage.Format(mark.Size)}" +
                (preferences.StatusLabels && mark.Status is not null ? $" · {mark.Status}" : "");
            node.Caption.ToolTip = mark.Name;
        }

        double slots = Math.Max(1, occupied.Count == 0 ? 1 : occupied.Max() + 1);
        double diameter = Math.Clamp(43 / Math.Sqrt(webNodes.Count + .32), 10, 34);
        foreach (var node in webNodes.Values)
        {
            var position = WebPosition(node.Slot, (int)slots);
            node.Anchor = center + new Vector(Math.Max(32, center.X - 62) * position.X,
                Math.Max(30, Math.Min(center.Y, layer.Height - center.Y) - 40) * position.Y);
            SizeWebNode(node, diameter);
        }
        webRoot!.Anchor = center;
        WebColorsChanged();
        webCaption!.Text = marks.Length != 0 ? "" : loading ? "Listando pastas…" : readError ??
            (current is null ? "Selecione unidades em Configurações › Permissões." : "Nenhuma subpasta.");
        Canvas.SetTop(webCaption, Math.Max(6, layer.Height - 26));
        TickWeb();
    }

    private void InitializeWeb(Canvas viewport)
    {
        ClearWeb();
        webViewport = viewport;
        webZoom = new ScaleTransform(webSize / 100, webSize / 100);
        webZoomSpring.Reset(webSize / 100);
        webLayer = new Canvas { RenderTransform = webZoom };
        viewport.Children.Add(webLayer);
        webRoot = CreateWebNode(webLayer, -1);
        bool canGoUp = current is not null && !AtNavigatorRoot(current);
        webRoot.Dot.Content = current is null ? "Este PC" : canGoUp ? $"{CurrentName()}\n↑ Voltar" : CurrentName();
        webRoot.Dot.ToolTip = current;
        webRoot.Dot.ContentTemplate = CaptionTemplate(TextWrapping.Wrap);
        webRoot.Dot.Padding = new Thickness(6);
        webRoot.Dot.Background = accent;
        webRoot.Dot.Foreground = ContrastText(accent);
        webRoot.Dot.BorderBrush = themeBorder;
        webRoot.Dot.BorderThickness = new Thickness(1);
        webRoot.Dot.IsEnabled = canGoUp;
        SizeWebNode(webRoot, WebCenterSize);
        webCaption = Label("", 12, muted);
        webCaption.IsHitTestVisible = false;
        Put(viewport, webCaption, 12, 6);
        if (CanMove && webVisit is { } visit && visit.Target == current)
        {
            webFlight = visit;
            webFlightStart = webClock.Elapsed.TotalSeconds;
            webRevealReady = webFlightStart + WebFocusSeconds;
            if (visit.Fill is Color color)
            {
                var overlay = new Grid();
                webRoot.View.Children.Remove(webRoot.Dot);
                overlay.Children.Add(webRoot.Dot);
                webFlightTint = new Border { Background = new SolidColorBrush(color), CornerRadius = new CornerRadius(WebCenterSize / 2),
                    Width = WebCenterSize, Height = WebCenterSize, IsHitTestVisible = false };
                overlay.Children.Add(webFlightTint);
                webRoot.View.Children.Add(overlay);
            }
        }
        webVisit = null;
    }

    private static Vector WebPosition(int slot, int slots)
    {
        if (slots == 1) return new Vector(.62, .31);
        if (slots == 2) return slot == 0 ? new Vector(.64, .34) : new Vector(-.58, -.39);
        if (slots <= SmallWebLayout.Length) return SmallWebLayout[slot];
        double angle = .26 + slot * Math.Tau / slots + Math.Sin(slot * 1.43) * (.65 / slots);
        double distance = .59 + (slot * 7 % 11) * .033;
        return new Vector(Math.Cos(angle) * distance, Math.Sin(angle) * distance);
    }

    private WebNode CreateWebNode(Canvas layer, int slot)
    {
        bool root = slot < 0;
        var line = root ? null : new Line { X2 = 1, Stroke = muted, StrokeThickness = 1, IsHitTestVisible = false,
            RenderTransform = new MatrixTransform() };
        if (line is not null)
        {
            System.Windows.Controls.Panel.SetZIndex(line, -2);
            layer.Children.Add(line);
        }
        var shift = new TranslateTransform();
        var scale = new ScaleTransform();
        var transforms = new TransformGroup { Children = { scale, shift } };
        var view = new StackPanel { Width = root ? WebCenterSize : 122,
            Background = Brushes.Transparent, RenderTransform = transforms };
        scale.CenterX = view.Width / 2;
        WebNode? node = null;
        var dot = Button("", () =>
        {
            if (node is null) return;
            if (root && current is not null && !AtNavigatorRoot(current)) OpenWebNode(node, ParentOf(current), Up);
            else if (node.Mark is Mark mark) OpenWebNode(node, mark.Key, mark.Open);
        });
        dot.HorizontalAlignment = HorizontalAlignment.Center;
        dot.Margin = new Thickness(0);
        // The wrapper owns hover and capture, so a resting root can be dragged even when back is unavailable.
        var caption = Label("", 12, foreground);
        caption.TextAlignment = TextAlignment.Center;
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        caption.TextWrapping = TextWrapping.NoWrap;
        view.Children.Add(dot);
        if (!root) view.Children.Add(caption);
        node = new(view, dot, caption, shift, scale, line, slot);
        System.Windows.Controls.Panel.SetZIndex(view, root ? 3 : 1);
        Put(layer, view, 0, 0);

        view.MouseEnter += (_, _) => { if (webGrab?.Dragging != true) HoverWeb(node); };
        view.MouseLeave += (_, _) => { if (ReferenceEquals(webHover, node) && webGrab?.Dragging != true) HoverWeb(null); };
        dot.GotKeyboardFocus += (_, _) => HoverWeb(node);
        dot.LostKeyboardFocus += (_, _) => { if (ReferenceEquals(webHover, node) && !view.IsMouseOver) HoverWeb(null); };
        view.PreviewMouseLeftButtonDown += (_, e) => ArmWebDrag(node, e.GetPosition(layer));
        view.PreviewMouseMove += (_, e) =>
        {
            if (!ReferenceEquals(webGrab?.Node, node) || e.LeftButton != MouseButtonState.Pressed) return;
            if (MoveWebDrag(node, e.GetPosition(layer))) e.Handled = true;
        };
        view.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!ReferenceEquals(webGrab?.Node, node)) return;
            if (ReleaseWebGrab()) e.Handled = true;
            TickWeb();
        };
        view.LostMouseCapture += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, view) && ReferenceEquals(webGrab?.Node, node) && ReleaseWebGrab()) TickWeb();
        };
        return node;
    }

    private void OpenWebNode(WebNode node, string? path, Action open)
    {
        if (webGrab?.Dragging == true) return;
        if (CanMove && webLayer is { Width: > 0, Height: > 0 } layer)
        {
            Point position = node.Position;
            double diameter = node.Diameter * node.Scale.ScaleY;
            if (webZoom is ScaleTransform zoom)
            {
                double ratio = zoom.ScaleX / (webSize / 100);
                var pivot = new Point(zoom.CenterX, zoom.CenterY);
                position = pivot + (position - pivot) * ratio;
                diameter *= ratio;
            }
            webVisit = new(path, new Point(position.X / layer.Width, position.Y / layer.Height),
                diameter, (node.Dot.Background as SolidColorBrush)?.Color);
        }
        open();
    }

    private void ArmWebDrag(WebNode node, Point pointer)
    {
        if (webFlight is not null) return;
        webGrab = new(node, pointer, node.Position);
    }

    private bool MoveWebDrag(WebNode node, Point pointer)
    {
        if (webGrab is not WebGrab grab || grab.Node != node || webLayer is not Canvas layer) return false;
        Vector delta = pointer - grab.Start;
        if (!grab.Dragging)
        {
            double scale = webZoom?.ScaleX ?? 1;
            if (Math.Abs(delta.X * scale) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y * scale) < SystemParameters.MinimumVerticalDragDistance) return false;
            grab.Dragging = true;
            // Capture the wrapper so releasing after a drag never produces Button.Click.
            if (!node.View.CaptureMouse()) { ReleaseWebGrab(); return false; }
            HoverWeb(node.Link is null ? null : node);
        }
        Point target = grab.Position + delta;
        var bounds = new Rect(0, 0, layer.Width, layer.Height);
        if (webZoom is { Inverse: { } inverse }) bounds = inverse.TransformBounds(bounds);
        double radius = node.Diameter / 2;
        target.X = Math.Clamp(target.X, bounds.Left + radius, Math.Max(bounds.Left + radius, bounds.Right - radius));
        target.Y = Math.Clamp(target.Y, bounds.Top + radius, Math.Max(bounds.Top + radius, bounds.Bottom - radius));
        var displacement = target - node.Anchor;
        long now = Stopwatch.GetTimestamp();
        double elapsed = Math.Max(.012, Stopwatch.GetElapsedTime(grab.UpdatedAt, now).TotalSeconds);
        grab.Velocity = (displacement - grab.Displacement) / elapsed;
        if (grab.Velocity.Length > 1400) grab.Velocity *= 1400 / grab.Velocity.Length;
        grab.UpdatedAt = now;
        grab.Displacement = displacement;
        TickWeb();
        return true;
    }

    private bool ReleaseWebGrab()
    {
        if (webGrab is not WebGrab grab) return false;
        webGrab = null;
        if (!grab.Dragging) return false;
        if (CanMove && Stopwatch.GetElapsedTime(grab.UpdatedAt).TotalSeconds < .09)
        {
            grab.Node.PullX.Reset(grab.Displacement.X, grab.Velocity.X);
            grab.Node.PullY.Reset(grab.Displacement.Y, grab.Velocity.Y);
        }
        if (grab.Node.View.IsMouseCaptured) grab.Node.View.ReleaseMouseCapture();
        webHover = grab.Node.View.IsMouseOver ? grab.Node : null;
        return true;
    }

    private void HoverWeb(WebNode? node)
    {
        webHover = node;
        TickWeb();
    }

    private static void SizeWebNode(WebNode node, double diameter)
    {
        if (node.Diameter == diameter) return;
        node.Diameter = diameter;
        node.Scale.CenterY = diameter / 2;
        node.Dot.Width = node.Dot.Height = diameter;
        node.Dot.Template = node.Link is null ? RoundedTemplate(diameter / 2, dimOnHover: false) : WebDotTemplate;
    }

    private static ControlTemplate CreateWebDotTemplate()
    {
        var shape = new FrameworkElementFactory(typeof(Ellipse), "NodeFace");
        shape.SetValue(Shape.FillProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        shape.SetValue(Shape.StrokeThicknessProperty, 1d);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = shape };
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Shape.StrokeProperty, new DynamicResourceExtension("WpAccent"), "NodeFace"));
        template.Triggers.Add(focus);
        return template;
    }

    private void TickWeb()
    {
        if (webLayer is not Canvas layer || webRoot is not WebNode root) return;
        double time = webClock.Elapsed.TotalSeconds;
        double delta = Math.Clamp(time - webLastFrame, 0, .05);
        webLastFrame = time;
        bool animate = CanMove;
        var drag = webGrab is { Dragging: true } ? webGrab : null;
        Vector response = animate && drag is not null ? drag.Displacement : default;
        double ease = animate ? 1 - Math.Exp(-15 * delta) : 1;
        bool moving = false;

        if (webZoom is ScaleTransform zoom)
        {
            if (animate) moving |= webZoomSpring.Step(webSize / 100, delta, .0005);
            else webZoomSpring.Reset(webSize / 100);
            zoom.ScaleX = zoom.ScaleY = Math.Clamp(webZoomSpring.Value, .60, 1.50);
        }

        void Position(WebNode node, Vector pull)
        {
            if (drag?.Node == node) node.Pull = drag.Displacement;
            else if (animate) moving |= node.PullX.Step(pull.X, delta, .25) | node.PullY.Step(pull.Y, delta, .25);
            else node.Pull = pull;
            node.Position = node.Anchor + node.Pull;
        }

        Position(root, drag?.Node == root ? response : response * .18);
        double rootScale = 1;
        if (webFlight is WebVisit flight)
        {
            double progress = Math.Clamp((time - webFlightStart) / WebFocusSeconds, 0, 1);
            double travel = UiMotion.Ease(progress);
            var origin = new Point(flight.RelativePosition.X * layer.Width, flight.RelativePosition.Y * layer.Height);
            root.Position = origin + (root.Anchor - origin) * travel;
            rootScale = flight.Diameter / WebCenterSize * (1 - travel) + travel;
            if (webFlightTint is not null) webFlightTint.Opacity = 1 - travel;
            if (progress >= 1) { webFlight = null; webFlightTint = null; }
        }
        double rootEmphasis = webHover == root && webFlight is null ? 1 : 0;
        if (animate) moving |= root.Emphasis.Step(rootEmphasis, delta);
        else root.Emphasis.Reset(rootEmphasis);
        // The drawer scales the viewport to move the anchors. Keep the central circle round in that viewport.
        PlaceWebNode(root, rootScale * (1 + .09 * Math.Max(0, root.Emphasis.Value)), drawerChartScale?.ScaleX ?? 1);

        foreach (WebNode node in webNodes.Values)
        {
            double connection = drag?.Node == root ? .68 : .24;
            Position(node, response * connection);
            if (!animate || !preferences.Float || drag?.Node == node) node.Ambient = default;
            else if (node != webHover && webGrab?.Node != node)
            {
                double phase = node.Slot * 1.71;
                var drift = new Vector(Math.Sin(time * .66 + phase) * 2, Math.Sin(time * .81 + phase * 1.4) * 1.6);
                node.Ambient = Settle(node.Ambient, drift, ease);
            }
            node.Position += node.Ambient;
            double reveal = 1;
            if (node.RevealAt is double entry)
            {
                reveal = UiMotion.Ease((time - entry) / WebRevealSeconds);
                if (reveal >= 1) node.RevealAt = null;
                else moving = true;
            }
            if (reveal < 1) node.Position = root.Position + (node.Position - root.Position) * reveal;
            bool active = node == webHover;
            double opacity = webHover is null || active ? 1 : .32;
            if (animate) moving |= node.Emphasis.Step(active ? 1 : 0, delta) | node.Visibility.Step(opacity, delta);
            else
            {
                node.Emphasis.Reset(active ? 1 : 0);
                node.Visibility.Reset(opacity);
            }
            double nodeOpacity = Math.Clamp(node.Visibility.Value, .32, 1);
            node.View.Opacity = nodeOpacity * reveal;
            node.View.IsHitTestVisible = reveal > .57;
            if (node.Dot.IsEnabled != node.View.IsHitTestVisible) node.Dot.IsEnabled = node.View.IsHitTestVisible;
            PlaceWebNode(node, 1 + .13 * Math.Max(0, node.Emphasis.Value));
            var line = node.Link!;
            var link = node.Position - root.Position;
            double length = Math.Max(.001, link.Length);
            double thickness = active ? 1.8 : 1;
            ((MatrixTransform)line.RenderTransform).Matrix = new Matrix(link.X, link.Y,
                -link.Y * thickness / length, link.X * thickness / length, root.Position.X, root.Position.Y);
            int order = active ? 4 : 1;
            if (System.Windows.Controls.Panel.GetZIndex(node.View) != order)
            {
                System.Windows.Controls.Panel.SetZIndex(node.View, order);
                System.Windows.Controls.Panel.SetZIndex(line, active ? -1 : -2);
                line.Stroke = active ? accent : muted;
                node.Caption.Foreground = active ? accent : foreground;
            }
            line.Opacity = (active ? .94 : .40 * nodeOpacity) * reveal;
        }
        UpdateWebTimer(moving);
    }

    private static Vector Settle(Vector current, Vector target, double amount) =>
        (current - target).LengthSquared < .04 ? target : current + (target - current) * amount;

    private static void PlaceWebNode(WebNode node, double scale, double viewportScaleX = 1)
    {
        node.Translation.X = node.Position.X - node.View.Width / 2;
        node.Translation.Y = node.Position.Y - node.Diameter / 2;
        node.Scale.ScaleY = scale;
        node.Scale.ScaleX = scale / viewportScaleX;
    }

    private void UpdateWebTimer() => TickWeb();

    private void UpdateWebTimer(bool moving)
    {
        bool busy = moving || webGrab?.Dragging == true || webFlight is not null;
        if (!IsActive || settings is not null || WindowState == WindowState.Minimized || !CanMove || !(busy || preferences.Float && webNodes.Count > 0))
        {
            StopWebRendering();
            webTimer.Stop();
            webClock.Stop();
            return;
        }
        webClock.Start();
        if (busy)
        {
            webTimer.Stop();
            if (webRendering) return;
            webRendering = true;
            CompositionTarget.Rendering += RenderWebFrame;
        }
        else
        {
            StopWebRendering();
            webTimer.Interval = TimeSpan.FromMilliseconds(33);
            webTimer.Start();
        }
    }

    private bool WebIsEntering => webFlight is not null || webNodes.Values.Any(node => node.RevealAt is not null);

    private void RenderWebFrame(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs frame)
        {
            if (webLastRender == frame.RenderingTime) return;
            webLastRender = frame.RenderingTime;
        }
        TickWeb();
        if (!webPanelsPending || WebIsEntering) return;
        webPanelsPending = false;
        var viewport = webViewport;
        var completedSnapshot = snapshot;
        Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(webViewport, viewport) && ReferenceEquals(snapshot, completedSnapshot) && !WebIsEntering)
                RefreshExplorerPanels();
        }, DispatcherPriority.Background);
    }

    private void StopWebRendering()
    {
        if (!webRendering) return;
        CompositionTarget.Rendering -= RenderWebFrame;
        webRendering = false;
        webLastRender = null;
    }

    private void PauseWeb()
    {
        ReleaseWebGrab();
        StopWebRendering();
        webTimer.Stop();
        webClock.Stop();
    }

    private void ClearWeb()
    {
        PauseWeb();
        webViewport = webLayer = null;
        webZoom = null;
        webRoot = webHover = null;
        webCaption = null;
        webFlight = null;
        webFlightTint = null;
        webPanelsPending = false;
        webRevealReady = null;
        webNodes.Clear();
        webClock.Reset();
        webLastFrame = 0;
    }
}

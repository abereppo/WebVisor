using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WherePath;

public sealed class ColorPicker : Window
{
    private readonly Canvas spectrum = new() { Height = 204, Focusable = true };
    private readonly Grid pointer = new()
    {
        Width = 14, Height = 14, IsHitTestVisible = false,
        Children =
        {
            new Ellipse { Stroke = Brushes.Black, StrokeThickness = 3 },
            new Ellipse { Stroke = Brushes.White, StrokeThickness = 1.5, Margin = new Thickness(1) }
        }
    };
    private readonly Border preview = new() { Height = 30, CornerRadius = new CornerRadius(5) };
    private readonly TextBox hex = new() { Width = 110, MaxLength = 7, Padding = new Thickness(9, 5, 9, 5) };
    private readonly Slider hue = new() { Maximum = 359.999, SmallChange = 1, LargeChange = 15, IsMoveToPointEnabled = true, Height = 28 };
    private readonly TextBlock error = new() { Foreground = Brushes.IndianRed, Margin = new Thickness(0, 4, 0, 0) };
    private double saturation, brightness;
    private bool changing;
    public Color Value { get; private set; }

    public ColorPicker(Window owner, string field, Color initial, Brush surface, Brush text, Brush accent)
    {
        Owner = owner;
        Title = "Escolher cor • " + field;
        Width = 475;
        MaxHeight = SystemParameters.WorkArea.Height;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = surface;
        Foreground = text;
        var content = new StackPanel { Margin = new Thickness(24) };
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        content.Children.Add(new TextBlock { Text = field, FontSize = 23, FontWeight = FontWeights.SemiBold });
        content.Children.Add(new TextBlock
        {
            Text = "Escolha uma matiz na faixa colorida e ajuste a cor no gradiente.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 15)
        });
        content.Children.Add(spectrum);
        var shade = new Rectangle { IsHitTestVisible = false,
            Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) };
        spectrum.Children.Add(shade);
        spectrum.Children.Add(pointer);
        spectrum.SizeChanged += (_, _) =>
        {
            shade.Width = spectrum.ActualWidth;
            shade.Height = spectrum.ActualHeight;
            Refresh(false);
        };
        AutomationProperties.SetName(spectrum, "Saturação e brilho");
        spectrum.MouseLeftButtonDown += (_, e) =>
        {
            spectrum.Focus();
            spectrum.CaptureMouse();
            Move(e.GetPosition(spectrum));
        };
        spectrum.MouseMove += (_, e) =>
        {
            if (spectrum.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) Move(e.GetPosition(spectrum));
        };
        spectrum.MouseLeftButtonUp += (_, _) => spectrum.ReleaseMouseCapture();
        spectrum.KeyDown += (_, e) =>
        {
            const double delta = .02;
            switch (e.Key)
            {
                case Key.Left: saturation -= delta; break;
                case Key.Right: saturation += delta; break;
                case Key.Up: brightness += delta; break;
                case Key.Down: brightness -= delta; break;
                default: return;
            }
            saturation = Math.Clamp(saturation, 0, 1);
            brightness = Math.Clamp(brightness, 0, 1);
            Refresh();
            e.Handled = true;
        };

        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, .5), EndPoint = new Point(1, .5) };
        for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(Hsv(i * 60 % 360, 1, 1), i / 6d));
        hue.Margin = new Thickness(0, 11, 0, 0);
        hue.Background = rainbow;
        hue.SetResourceReference(StyleProperty, "ColorHueSlider");
        AutomationProperties.SetName(hue, "Matiz");
        hue.ValueChanged += (_, _) => { if (!changing) Refresh(); };
        content.Children.Add(hue);
        AutomationProperties.SetName(hex, "Hexadecimal opcional");
        hex.TextChanged += (_, _) =>
        {
            if (changing) return;
            if (TryHex(hex.Text.Trim(), out var typed)) Set(typed, false);
            else error.Text = "Use #RRGGBB ou escolha no gradiente.";
        };

        var samples = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        samples.ColumnDefinitions.Add(new ColumnDefinition());
        samples.ColumnDefinitions.Add(new ColumnDefinition());
        samples.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var before = new Border { Height = 30, Background = new SolidColorBrush(initial), CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 6, 0) };
        samples.Children.Add(Sample("Atual", before));
        var sample = Sample("Nova cor", preview);
        Grid.SetColumn(sample, 1);
        sample.Margin = new Thickness(0, 0, 10, 0);
        samples.Children.Add(sample);
        var number = Sample("Hex", hex);
        Grid.SetColumn(number, 2);
        samples.Children.Add(number);
        content.Children.Add(samples);
        content.Children.Add(error);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 17, 0, 0) };
        var cancel = new Button { Content = "Cancelar", Padding = new Thickness(15, 7, 15, 7), Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => DialogResult = false;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            DialogResult = false;
        };
        var apply = new Button { Content = "Aplicar cor", IsDefault = true, Background = accent, Foreground = Explorer.ContrastText(accent),
            Padding = new Thickness(16, 7, 16, 7) };
        apply.Click += (_, _) =>
        {
            if (TryHex(hex.Text.Trim(), out var chosen)) { Value = chosen; DialogResult = true; }
            else hex.Focus();
        };
        actions.Children.Add(cancel);
        actions.Children.Add(apply);
        content.Children.Add(actions);
        Set(initial);
    }

    private static StackPanel Sample(string name, FrameworkElement control)
    {
        var group = new StackPanel();
        group.Children.Add(new TextBlock { Text = name, Margin = new Thickness(0, 0, 0, 4) });
        group.Children.Add(control);
        return group;
    }

    private void Move(Point position)
    {
        if (spectrum.ActualWidth <= 0 || spectrum.ActualHeight <= 0) return;
        saturation = Math.Clamp(position.X / spectrum.ActualWidth, 0, 1);
        brightness = 1 - Math.Clamp(position.Y / spectrum.ActualHeight, 0, 1);
        Refresh();
    }

    private void Set(Color color, bool writeHex = true)
    {
        ColorToHsv(color, out double h, out saturation, out brightness);
        changing = true;
        hue.Value = h;
        changing = false;
        Refresh(writeHex);
    }

    private void Refresh(bool writeHex = true)
    {
        Value = Hsv(hue.Value, saturation, brightness);
        spectrum.Background = new LinearGradientBrush(Colors.White, Hsv(hue.Value, 1, 1), 0);
        Canvas.SetLeft(pointer, spectrum.ActualWidth * saturation - pointer.Width / 2);
        Canvas.SetTop(pointer, spectrum.ActualHeight * (1 - brightness) - pointer.Height / 2);
        preview.Background = new SolidColorBrush(Value);
        AutomationProperties.SetHelpText(spectrum, $"Saturação {saturation:P0}, brilho {brightness:P0}");
        if (writeHex)
        {
            changing = true;
            hex.Text = $"#{Value.R:X2}{Value.G:X2}{Value.B:X2}";
            changing = false;
        }
        if (writeHex || TryHex(hex.Text.Trim(), out _)) error.Text = "";
    }

    public static bool TryHex(string value, out Color color)
    {
        color = default;
        if (value.Length != 7 || value[0] != '#' ||
            !int.TryParse(value.AsSpan(1), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out int rgb)) return false;
        color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    public static Color Hsv(double hue, double saturation, double value)
    {
        double chroma = value * saturation;
        double segment = hue / 60;
        double x = chroma * (1 - Math.Abs(segment % 2 - 1));
        (double r, double g, double b) = (int)segment switch
        {
            0 => (chroma, x, 0d), 1 => (x, chroma, 0d), 2 => (0d, chroma, x),
            3 => (0d, x, chroma), 4 => (x, 0d, chroma), _ => (chroma, 0d, x)
        };
        double m = value - chroma;
        byte Element(double c) => (byte)Math.Clamp(Math.Round((c + m) * 255), 0, 255);
        return Color.FromRgb(Element(r), Element(g), Element(b));
    }

    private static void ColorToHsv(Color color, out double hue, out double saturation, out double value)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
        value = Math.Max(r, Math.Max(g, b));
        double delta = value - Math.Min(r, Math.Min(g, b));
        saturation = value == 0 ? 0 : delta / value;
        hue = delta == 0 ? 0 : value == r ? 60 * ((g - b) / delta % 6)
            : value == g ? 60 * ((b - r) / delta + 2) : 60 * ((r - g) / delta + 4);
        if (hue < 0) hue += 360;
    }
}

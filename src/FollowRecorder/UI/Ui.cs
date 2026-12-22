using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace FollowRecorder.UI;

/// <summary>Modern Obsidian/Studio UI building blocks shared across every window.</summary>
static class Ui
{
    public static readonly FontFamily IconsFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly FontFamily BodyFont = new("IBM Plex Sans Arabic, Cairo, Tajawal, Segoe UI Variable Text, Segoe UI");

    public static readonly Style TransparentTextBoxStyle = (Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="TextBox">
          <Setter Property="OverridesDefaultStyle" Value="True"/>
          <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TextBox">
            <ScrollViewer x:Name="PART_ContentHost" Margin="0" VerticalAlignment="Center"/>
          </ControlTemplate></Setter.Value></Setter>
        </Style>
        """);

    private static readonly Style CompactSwitchStyle = (Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ToggleButton">
          <Setter Property="FlowDirection" Value="LeftToRight"/><Setter Property="Cursor" Value="Hand"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ToggleButton">
            <Grid Width="32" Height="17" Background="Transparent">
              <Border x:Name="track" CornerRadius="8.5" BorderThickness="1" BorderBrush="#475569" Background="#2864748B"/>
              <Ellipse x:Name="knob" Width="11" Height="11" Fill="#CBD5E1" HorizontalAlignment="Left" Margin="3,0"/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsChecked" Value="True"><Setter TargetName="track" Property="Background" Value="#2563EB"/><Setter TargetName="track" Property="BorderBrush" Value="#2563EB"/><Setter TargetName="knob" Property="Fill" Value="White"/><Setter TargetName="knob" Property="HorizontalAlignment" Value="Right"/></Trigger>
              <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate></Setter.Value></Setter>
        </Style>
        """);

    public static Brush Red => Theme.Current.RecordRedBrush;
    public static Brush Accent => Theme.Current.AccentBrush;
    public static Brush Green => Theme.Current.SuccessBrush;
    public static Brush Amber => Theme.Current.WarningBrush;

    public static Brush Frozen(byte r, byte g, byte b, byte a = 255)
    {
        var x = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        x.Freeze();
        return x;
    }

    public static T Themed<T>(this T e, DependencyProperty property, string resource) where T : FrameworkElement { e.SetResourceReference(property, resource); return e; }
    public static T With<T>(this T e, Action<T> change) { change(e); return e; }
    public static T At<T>(this T e, int row, int column = 0, int columnSpan = 1) where T : UIElement { Grid.SetRow(e, row); Grid.SetColumn(e, column); Grid.SetColumnSpan(e, columnSpan); return e; }
    public static T Tip<T>(this T e, string tip) where T : FrameworkElement { e.ToolTip = tip; System.Windows.Automation.AutomationProperties.SetName(e, tip); return e; }

    public static TextBlock Text(string text, double size = 14, bool dim = false, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = dim ? Theme.Current.TextSecondaryBrush : Theme.Current.TextPrimaryBrush
    };

    public static TextBlock Icon(string glyph, double size = 16) => new()
    {
        Text = glyph,
        FontFamily = IconsFont,
        FontSize = size,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        FlowDirection = FlowDirection.LeftToRight,
        Foreground = Theme.Current.TextPrimaryBrush
    };

    public static StackPanel Stack(double gap, params UIElement?[] items) => Fill(new StackPanel(), gap, false, items);
    public static StackPanel Line(double gap, params UIElement?[] items) => Fill(new StackPanel { Orientation = Orientation.Horizontal }, gap, true, items);

    private static StackPanel Fill(StackPanel p, double gap, bool horizontal, UIElement?[] items)
    {
        foreach (var i in items)
        {
            if (i == null) continue;
            if (p.Children.Count > 0 && i is FrameworkElement f)
                f.Margin = horizontal ? new Thickness(f.Margin.Left + gap, f.Margin.Top, f.Margin.Right, f.Margin.Bottom) : new Thickness(f.Margin.Left, f.Margin.Top + gap, f.Margin.Right, f.Margin.Bottom);
            p.Children.Add(i);
        }
        return p;
    }

    public static Border GlassPanel(UIElement child, double radius = 22, Thickness? padding = null, bool shadow = true)
    {
        var p = Theme.Current;
        var b = new Border
        {
            Child = child,
            CornerRadius = new CornerRadius(radius),
            Padding = padding ?? new Thickness(0),
            BorderThickness = new Thickness(1),
            Background = p.AuroraPanelBrush,
            BorderBrush = p.AuroraPanelBorderBrush
        };
        if (shadow)
            b.Effect = new DropShadowEffect { Color = Color.FromRgb(0x04, 0x0A, 0x1E), BlurRadius = p.IsDark ? 30 : 22, ShadowDepth = 6, Opacity = p.IsDark ? 0.40 : 0.10 };
        return b;
    }

    public static Border GlassPill(UIElement child, double radius = 20, Thickness? padding = null, bool sheen = true)
    {
        var p = Theme.Current;
        var contentWrap = padding is { } pad ? (UIElement)new Border { Padding = pad, Child = child } : child;
        if (!sheen)
        {
            return new Border
            {
                Child = contentWrap,
                CornerRadius = new CornerRadius(radius),
                BorderThickness = new Thickness(1),
                Background = p.AuroraPillBrush,
                BorderBrush = p.AuroraPillBorderBrush
            };
        }

        var grad = new RadialGradientBrush(p.AuroraSheenColor, Colors.Transparent)
        {
            MappingMode = BrushMappingMode.Absolute,
            RadiusX = 95,
            RadiusY = 95,
            Center = new Point(40, 20),
            GradientOrigin = new Point(40, 20)
        };
        var sheenOverlay = new Border
        {
            IsHitTestVisible = false,
            CornerRadius = new CornerRadius(radius),
            Background = grad,
            Opacity = 0
        };
        var host = new Grid { Children = { sheenOverlay, contentWrap } };
        var outer = new Border
        {
            Child = host,
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(1),
            Background = p.AuroraPillBrush,
            BorderBrush = p.AuroraPillBorderBrush
        };
        outer.Resources["Sheen"] = sheenOverlay;
        outer.Resources["SheenEnabled"] = true;
        outer.MouseEnter += (_, e) =>
        {
            if (outer.Resources["SheenEnabled"] is true)
            {
                var pos = e.GetPosition(outer);
                grad.Center = pos; grad.GradientOrigin = pos;
                sheenOverlay.Opacity = 1;
            }
        };
        outer.MouseMove += (_, e) =>
        {
            if (outer.Resources["SheenEnabled"] is true)
            {
                var pos = e.GetPosition(outer);
                grad.Center = pos; grad.GradientOrigin = pos;
            }
        };
        outer.MouseLeave += (_, _) => sheenOverlay.Opacity = 0;
        return outer;
    }

    public static void SetGlassPillSheen(Border pill, bool enabled)
    {
        pill.Resources["SheenEnabled"] = enabled;
        if (!enabled && pill.Resources["Sheen"] is Border s) s.Opacity = 0;
    }

    public static (Grid Control, Action<double, string> Update) StorageRing(double size = 36, double stroke = 3.0)
    {
        var p = Theme.Current;
        var track = new System.Windows.Shapes.Ellipse
        {
            Width = size, Height = size,
            Stroke = p.IsDark ? Frozen(255, 255, 255, 38) : Frozen(15, 23, 42, 26),
            StrokeThickness = stroke
        };
        var arc = new System.Windows.Shapes.Path
        {
            Width = size, Height = size,
            Stroke = p.AuroraAmberBrush,
            StrokeThickness = stroke,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        var label = new TextBlock
        {
            FontSize = 9.5, FontWeight = FontWeights.Bold,
            Foreground = p.IsDark ? Frozen(0xFD, 0xE6, 0x8A) : Frozen(0xB4, 0x53, 0x09),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var g = new Grid { Width = size, Height = size, FlowDirection = FlowDirection.LeftToRight, Children = { track, arc, label } };
        void Update(double fraction, string text)
        {
            label.Text = text;
            double f = Math.Clamp(fraction, 0, 0.999);
            if (f <= 0.002) { arc.Visibility = Visibility.Collapsed; return; }
            arc.Visibility = Visibility.Visible;
            double cx = size / 2.0, cy = size / 2.0, r = (size - stroke) / 2.0;
            double angle = f * Math.PI * 2.0;
            var start = new Point(cx, cy - r);
            var end = new Point(cx + r * Math.Sin(angle), cy - r * Math.Cos(angle));
            var fig = new PathFigure { StartPoint = start, IsClosed = false };
            fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, angle > Math.PI, SweepDirection.Clockwise, true));
            var geo = new PathGeometry();
            geo.Figures.Add(fig);
            geo.Freeze();
            arc.Data = geo;
        }
        return (g, Update);
    }

    public static Border Card(string? title, params UIElement?[] rows)
    {
        var p = Theme.Current;
        var body = Stack(12, rows);
        if (title != null)
        {
            var head = Text(title, 15.5, bold: true);
            head.Margin = new Thickness(0, 0, 0, 6);
            body.Children.Insert(0, head);
        }
        return new Border
        {
            Child = body,
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(18, 16, 18, 18),
            BorderThickness = new Thickness(1),
            Background = p.AuroraPanelBrush,
            BorderBrush = p.AuroraPanelBorderBrush,
            Effect = new DropShadowEffect { Color = Color.FromRgb(0x04, 0x0A, 0x1E), BlurRadius = 20, ShadowDepth = 3, Opacity = p.IsDark ? 0.35 : 0.10 }
        };
    }

    /// <summary>Label (and hint) on one side, control on the other.</summary>
    public static Grid Row(string label, FrameworkElement control, string? hint, out TextBlock? hintBlock)
    {
        var g = new Grid { MinHeight = 34 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hintBlock = hint == null ? null : Text(hint, 11.5, dim: true);
        var text = Stack(2, Text(label, 13.5), hintBlock);
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Margin = new Thickness(0, 0, 16, 0);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        if (string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(control)))
            System.Windows.Automation.AutomationProperties.SetName(control, label);
        g.Children.Add(text);
        g.Children.Add(control.At(0, 1));
        return g;
    }

    public static Grid Row(string label, FrameworkElement control, string? hint = null) => Row(label, control, hint, out _);

    public static Border Badge(string text, Brush bg, Brush fg, double fontSize = 11.5) => new()
    {
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(8, 3, 8, 3),
        Background = bg,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = fontSize, FontWeight = FontWeights.SemiBold, Foreground = fg, VerticalAlignment = VerticalAlignment.Center }
    };

    public static Border Keycap(string text, bool darkStyle = true) => new()
    {
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(7, 2, 7, 3),
        BorderThickness = new Thickness(1, 1, 1, 2),
        BorderBrush = darkStyle ? Frozen(255, 255, 255, 50) : Theme.Current.BorderHighlightBrush,
        Background = darkStyle ? Frozen(0, 0, 0, 60) : Theme.Current.BgInputBrush,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = darkStyle ? Brushes.White : Theme.Current.TextPrimaryBrush, FlowDirection = FlowDirection.LeftToRight }
    };

    private static readonly Style SwitchStyle = (Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ToggleButton">
          <Setter Property="FlowDirection" Value="LeftToRight"/><Setter Property="Cursor" Value="Hand"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/>
          <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ToggleButton">
            <Grid Width="44" Height="24" Background="Transparent">
              <Border x:Name="track" CornerRadius="12" BorderThickness="1.5" BorderBrush="#475569" Background="#2264748B"/>
              <Ellipse x:Name="knob" Width="15" Height="15" Fill="#CBD5E1" HorizontalAlignment="Left" Margin="4,0"/>
              <Border x:Name="focus" CornerRadius="14" BorderThickness="2" BorderBrush="#60A5FA" Margin="-3" Visibility="Collapsed"/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsChecked" Value="True"><Setter TargetName="track" Property="Background" Value="#2563EB"/><Setter TargetName="track" Property="BorderBrush" Value="#2563EB"/><Setter TargetName="knob" Property="Fill" Value="White"/><Setter TargetName="knob" Property="HorizontalAlignment" Value="Right"/></Trigger>
              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="knob" Property="Width" Value="17"/><Setter TargetName="knob" Property="Height" Value="17"/></Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="focus" Property="Visibility" Value="Visible"/></Trigger>
              <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate></Setter.Value></Setter>
        </Style>
        """);

    public static ToggleButton Switch(bool value, Action<bool> changed)
    {
        var t = new ToggleButton { Style = SwitchStyle, IsChecked = value };
        t.Click += (_, _) => changed(t.IsChecked == true);
        return t;
    }

    public static ComboBox Combo<T>(IEnumerable<(string Text, T Value)> items, T selected, Action<T> changed, double width = 176)
    {
        var list = items.ToList();
        var c = new ComboBox { Width = width, Padding = new Thickness(10, 6, 10, 6) };
        foreach (var i in list) c.Items.Add(i.Text);
        c.SelectedIndex = Math.Max(0, list.FindIndex(i => EqualityComparer<T>.Default.Equals(i.Value, selected)));
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) changed(list[c.SelectedIndex].Value); };
        return c;
    }

    public static StackPanel Slider(double min, double max, double value, Func<double, string> show, Action<double> changed, double width = 132, double step = 0)
    {
        var label = Text(show(value), 12.5, dim: true);
        label.MinWidth = 48;
        label.TextAlignment = TextAlignment.Center;
        label.FlowDirection = FlowDirection.LeftToRight;
        var s = new Slider
        {
            Minimum = min, Maximum = max, Value = value, Width = Math.Max(60, width - 22),
            // Horizontal margin = thumb radius: at min/max the thumb centre sits
            // on the track end, so without it half the thumb is clipped (3.2.2).
            // Subtract 22 from Width so total footprint stays equal to `width` (3.3.0).
            Margin = new Thickness(11, 0, 11, 0),
            VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true,
            SmallChange = (max - min) / 50, LargeChange = (max - min) / 10
        };
        if (step > 0) { s.TickFrequency = step; s.IsSnapToTickEnabled = true; }
        s.ValueChanged += (_, e) => { label.Text = show(e.NewValue); changed(e.NewValue); };
        var line = Line(8, s, label);
        line.Tag = s;
        return line;
    }
    public static Slider SliderOf(StackPanel line) => (Slider)line.Tag;

    public static Button Button(string? glyph, string? text, Action click, bool primary = false, double size = 13.5)
    {
        var p = Theme.Current;
        var fg = primary ? p.AccentTextBrush : p.TextPrimaryBrush;
        var content = Line(8,
            glyph == null ? null : Icon(glyph, size + 1).With(i => i.Foreground = fg),
            text == null ? null : new TextBlock { Text = text, FontSize = size, FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal, Foreground = fg, VerticalAlignment = VerticalAlignment.Center });
        return BuildModernButton(content, text, click, primary, text == null);
    }

    public static Button SvgButton(string svgData, string? text, Action click, bool primary = false, double size = 13.5)
    {
        var p = Theme.Current;
        var fg = primary ? p.AccentTextBrush : p.TextPrimaryBrush;
        var content = Line(8,
            Icons.Svg(svgData, size + 1, fg),
            text == null ? null : new TextBlock { Text = text, FontSize = size, FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal, Foreground = fg, VerticalAlignment = VerticalAlignment.Center });
        return BuildModernButton(content, text, click, primary, text == null);
    }

    private static Button BuildModernButton(UIElement content, string? name, Action click, bool primary, bool iconOnly)
    {
        var p = Theme.Current;
        var bg = primary ? p.AccentStrongBrush : p.AuroraPillBrush;
        var border = primary ? p.AccentStrongBrush : p.AuroraPillBorderBrush;
        var b = new Button
        {
            Content = content,
            Padding = iconOnly ? new Thickness(9) : new Thickness(14, 7, 14, 7),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (primary)
        {
            b.Effect = new DropShadowEffect { Color = p.Accent, BlurRadius = 14, ShadowDepth = 0, Opacity = p.IsDark ? 0.35 : 0.20 };
        }
        b.Resources[typeof(Border)] = new Style(typeof(Border)) { Setters = { new Setter(Border.CornerRadiusProperty, new CornerRadius(999)) } };
        if (name != null) System.Windows.Automation.AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A row of mutually exclusive choices.</summary>
    public static Border Choices<T>(IEnumerable<(string Text, T Value)> items, T selected, Action<T> changed, double padding = 12)
    {
        var p = Theme.Current;
        var panel = new WrapPanel();
        var all = new List<(Border B, TextBlock T, T Value)>();
        void Paint(T now)
        {
            foreach (var (b, t, v) in all)
            {
                bool on = EqualityComparer<T>.Default.Equals(v, now);
                b.Background = on ? p.AccentStrongBrush : Brushes.Transparent;
                t.Foreground = on ? p.AccentTextBrush : p.TextPrimaryBrush;
                t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        foreach (var (text, value) in items)
        {
            var t = new TextBlock { Text = text, FontSize = 13 };
            var b = new Border
            {
                Child = t,
                CornerRadius = new CornerRadius(15),
                Padding = new Thickness(padding, 6, padding, 6),
                Cursor = System.Windows.Input.Cursors.Hand,
                Focusable = true
            };
            System.Windows.Automation.AutomationProperties.SetName(b, text);
            all.Add((b, t, value));
            panel.Children.Add(b);
            void Choose() { Paint(value); changed(value); }
            b.MouseLeftButtonUp += (_, _) => Choose();
            b.KeyDown += (_, e) => { if (e.Key is System.Windows.Input.Key.Space or System.Windows.Input.Key.Enter) { Choose(); e.Handled = true; } };
        }
        Paint(selected);
        return new Border
        {
            Child = panel,
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(3),
            BorderThickness = new Thickness(1),
            BorderBrush = p.AuroraPillBorderBrush,
            Background = p.AuroraPillBrush,
            Tag = (Action<T>)Paint
        };
    }


    /// <summary>Card with a small icon and a one-line description under the title.</summary>
    public static Border Card(string title, string icon, string? subtitle, params UIElement?[] rows)
    {
        var p = Theme.Current;
        var head = Line(10,
            new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(9), Background = p.BrushOf(p.Accent, 0.14), Child = Icons.Svg(icon, 15, p.AccentLightBrush), VerticalAlignment = VerticalAlignment.Center },
            Stack(1, Text(title, 15, bold: true), subtitle == null ? null : Text(subtitle, 11.5, dim: true)));
        head.Margin = new Thickness(0, 0, 0, 4);
        var body = Stack(12, rows);
        body.Children.Insert(0, head);
        return new Border
        {
            Child = body,
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(18, 16, 18, 18),
            BorderThickness = new Thickness(1),
            Background = p.AuroraPanelBrush,
            BorderBrush = p.AuroraPanelBorderBrush,
            Effect = new DropShadowEffect { Color = Color.FromRgb(0x04, 0x0A, 0x1E), BlurRadius = 20, ShadowDepth = 3, Opacity = p.IsDark ? 0.35 : 0.10 }
        };
    }

    /// <summary>Make a border behave like a button: click, Enter/Space, visible keyboard focus.</summary>
    public static Border Clickable(this Border b, string name, Action click)
    {
        b.Cursor = System.Windows.Input.Cursors.Hand;
        b.Focusable = true;
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        b.MouseLeftButtonUp += (_, _) => click();
        b.KeyDown += (_, e) => { if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space) { click(); e.Handled = true; } };
        Brush? before = null; double thick = 1;
        b.GotKeyboardFocus += (_, _) => { before = b.BorderBrush; thick = b.BorderThickness.Left; b.BorderBrush = Theme.Current.AccentLightBrush; b.BorderThickness = new Thickness(2); };
        b.LostKeyboardFocus += (_, _) => { if (before != null) b.BorderBrush = before; b.BorderThickness = new Thickness(thick); };
        return b;
    }

    /// <summary>
    /// One item of the vertical shape rail beside the preview (2.4 hybrid):
    /// a miniature of the ratio, the ratio, its name, and a status dot when
    /// selected, so selection is never colour alone.
    /// </summary>
    public static Border ShapeRailItem(string ratio, string name, int ratioW, int ratioH, bool selected, Action click, string automationName, bool marked = false, bool isOther = false)
    {
        var p = Theme.Current;
        var activeFg = p.AuroraRailFgBrush;
        UIElement glyph;
        if (isOther)
        {
            var sqGrid = new UniformGrid { Rows = 2, Columns = 2, Width = 14, Height = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 4; i++)
                sqGrid.Children.Add(new Border
                {
                    Width = 5, Height = 5, CornerRadius = new CornerRadius(1.5),
                    BorderThickness = new Thickness(1.3),
                    BorderBrush = selected ? activeFg : marked ? p.AccentLightBrush : p.AuroraMutedBrush,
                    Background = marked ? p.BrushOf(p.Accent, 0.20) : Brushes.Transparent,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                });
            glyph = sqGrid;
        }
        else
        {
            double gw = ratioW == 0 ? 18 : 18.0 * Math.Min(1, (double)ratioW / ratioH);
            double gh = ratioH == 0 ? 12 : 18.0 * Math.Min(1, (double)ratioH / ratioW);
            glyph = new Border
            {
                Width = Math.Max(6, gw), Height = Math.Max(6, gh), CornerRadius = new CornerRadius(2.5),
                BorderThickness = new Thickness(1.5),
                BorderBrush = selected ? activeFg : p.AuroraMutedBrush,
                Background = selected ? Frozen(0x3B, 0x82, 0xF6, 0x33) : Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
        }
        var holder = new Grid { Width = 22, Height = 20, HorizontalAlignment = HorizontalAlignment.Center, Children = { glyph } };
        var ratioText = string.IsNullOrEmpty(ratio) ? null : new TextBlock { Text = ratio, FontSize = 11.5, FontWeight = FontWeights.Bold, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Center, Foreground = selected ? activeFg : p.AuroraTextBrush };
        var nameText = new TextBlock { Text = name, FontSize = 9.5, FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center, Foreground = selected ? p.BrushOf(Color.FromRgb(0x33, 0x41, 0x55)) : p.AuroraMutedBrush, TextTrimming = TextTrimming.CharacterEllipsis };
        var b = new Border
        {
            Width = 62, CornerRadius = new CornerRadius(14),
            Padding = new Thickness(3, 5, 3, 5),
            BorderThickness = new Thickness(1),
            BorderBrush = selected ? (p.IsDark ? Brushes.White : p.BorderHighlightBrush) : marked ? p.BrushOf(p.AccentLight, 0.55) : p.AuroraPillBorderBrush,
            Background = selected ? Brushes.White : marked ? p.BrushOf(p.Accent, 0.18) : p.AuroraPillBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = Stack(1, holder, ratioText, nameText)
        }.Tip(automationName);
        if (selected)
            b.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 12, ShadowDepth = 2, Opacity = 0.22 };
        else
        {
            b.MouseEnter += (_, _) => b.Background = p.BrushOf(p.IsDark ? Colors.White : p.Accent, 0.14);
            b.MouseLeave += (_, _) => b.Background = marked ? p.BrushOf(p.Accent, 0.18) : p.AuroraPillBrush;
        }
        return b.Clickable(automationName, click);
    }

    /// <summary>Compact horizontal Aurora Glass toggle pill for the bottom control dock.</summary>
    public static Border CompactTogglePill(string svg, string label, bool on, Action<bool> changed, bool meter = false)
    {
        var p = Theme.Current;
        var icon = Icons.Svg(svg, 14, p.AuroraMutedBrush);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var text = new TextBlock
        {
            Text = label, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
            FlowDirection = Loc.Flow, Margin = new Thickness(6, 0, 6, 0)
        };
        var bars = new List<Border>();
        StackPanel? meterPanel = null;
        if (meter)
        {
            meterPanel = Line(2);
            meterPanel.FlowDirection = FlowDirection.LeftToRight;
            meterPanel.VerticalAlignment = VerticalAlignment.Center;
            meterPanel.Margin = new Thickness(4, 0, 6, 0);
            foreach (var h in new[] { 6.0, 11.0, 8.0 })
            {
                var bar = new Border { Width = 3, Height = h, CornerRadius = new CornerRadius(1.5), Background = p.BorderHighlightBrush, VerticalAlignment = VerticalAlignment.Center };
                bars.Add(bar); meterPanel.Children.Add(bar);
            }
        }
        var sw = new ToggleButton { Style = CompactSwitchStyle, IsChecked = on, IsHitTestVisible = false, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(icon.At(0, 0));
        grid.Children.Add(text.At(0, 1));
        if (meterPanel != null) grid.Children.Add(meterPanel.At(0, 2));
        grid.Children.Add(sw.At(0, 3));

        var b = new Border
        {
            Height = 40, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 0, 8, 0),
            BorderThickness = new Thickness(1), Child = grid, Tag = bars
        }.Tip(label);
        bool state = on;
        void Paint()
        {
            b.Background = state ? p.BrushOf(p.Accent, p.IsDark ? 0.24 : 0.14) : p.AuroraPillBrush;
            b.BorderBrush = state ? p.BrushOf(p.AccentLight, 0.65) : p.AuroraPillBorderBrush;
            icon.Stroke = state ? (p.IsDark ? p.AccentLightBrush : p.AccentStrongBrush) : p.AuroraMutedBrush;
            text.Foreground = state ? p.AuroraTextBrush : p.AuroraMutedBrush;
            text.FontWeight = state ? FontWeights.SemiBold : FontWeights.Normal;
            sw.IsChecked = state;
            if (!state) UpdatePillMeter(b, 0);
        }
        b.MouseEnter += (_, _) => { if (!state) b.Background = p.BrushOf(p.IsDark ? Colors.White : p.Accent, 0.12); };
        b.MouseLeave += (_, _) => Paint();
        Paint();
        return b.Clickable(label, () => { state = !state; Paint(); changed(state); });
    }

    /// <summary>
    /// A full-width toggle row for the control panel: icon, label, optional
    /// live meter bars, and a switch at the end. The whole row toggles.
    /// Selection is shown by fill, border, bold label and the switch itself.
    /// </summary>
    public static Border ToggleRow(string svg, string label, bool on, Action<bool> changed, bool meter = false)
    {
        var p = Theme.Current;
        var icon = Icons.Svg(svg, 17, p.TextSecondaryBrush);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var text = new TextBlock { Text = label, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        var bars = new List<Border>();
        StackPanel? meterPanel = null;
        if (meter)
        {
            meterPanel = Line(2.5);
            meterPanel.FlowDirection = FlowDirection.LeftToRight;
            meterPanel.VerticalAlignment = VerticalAlignment.Center;
            foreach (var h in new[] { 6.0, 10.0, 14.0, 10.0 })
            {
                var bar = new Border { Width = 3, Height = h, CornerRadius = new CornerRadius(1.5), Background = p.BorderHighlightBrush, VerticalAlignment = VerticalAlignment.Center };
                bars.Add(bar); meterPanel.Children.Add(bar);
            }
        }
        var sw = Switch(on, _ => { });
        sw.IsHitTestVisible = false;
        sw.Focusable = false;
        sw.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        text.Margin = new Thickness(10, 0, 10, 0);
        if (meterPanel != null) meterPanel.Margin = new Thickness(8, 0, 8, 0);
        grid.Children.Add(icon.At(0, 0));
        grid.Children.Add(text.At(0, 1));
        if (meterPanel != null) grid.Children.Add(meterPanel.At(0, 2));
        grid.Children.Add(sw.At(0, 3));
        var b = new Border
        {
            Height = 47, CornerRadius = new CornerRadius(23), Padding = new Thickness(16, 0, 12, 0),
            BorderThickness = new Thickness(1),
            Child = grid, Tag = bars
        }.Tip(label);
        bool state = on;
        void Paint()
        {
            b.Background = state ? p.BrushOf(p.Accent, 0.16) : p.BrushOf(p.BgElevated, 0.55);
            b.BorderBrush = state ? p.BrushOf(p.AccentLight, 0.55) : p.BorderHighlightBrush;
            icon.Stroke = state ? p.AccentLightBrush : p.TextSecondaryBrush;
            text.Foreground = state ? p.TextPrimaryBrush : p.TextSecondaryBrush;
            text.FontWeight = state ? FontWeights.SemiBold : FontWeights.Normal;
            sw.IsChecked = state;
            if (!state) UpdatePillMeter(b, 0);
        }
        b.MouseEnter += (_, _) => { if (!state) b.Background = p.BgSegmentBrush; };
        b.MouseLeave += (_, _) => Paint();
        Paint();
        return b.Clickable(label, () => { state = !state; Paint(); changed(state); });
    }

    /// <summary>A slider that fills its panel: label and value on one line, the slider under them.</summary>
    public static StackPanel LabeledSlider(string label, double min, double max, double value, Func<double, string> show, Action<double> changed, double step = 0)
    {
        var p = Theme.Current;
        var valueText = new TextBlock
        {
            Text = show(value), FontSize = 13, FontWeight = FontWeights.SemiBold,
            Foreground = p.AccentLightBrush, FlowDirection = FlowDirection.LeftToRight,
            VerticalAlignment = VerticalAlignment.Center
        };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Text(label, 13.5).At(0, 0));
        head.Children.Add(valueText.At(0, 1));
        var s = new Slider
        {
            Minimum = min, Maximum = max, Value = value,
            Margin = new Thickness(11, 0, 11, 0), // thumb radius: no clipping at the ends (3.2.2)
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            IsMoveToPointEnabled = true, SmallChange = (max - min) / 50, LargeChange = (max - min) / 10
        };
        if (step > 0) { s.TickFrequency = step; s.IsSnapToTickEnabled = true; }
        System.Windows.Automation.AutomationProperties.SetName(s, label);
        s.ValueChanged += (_, e) => { valueText.Text = show(e.NewValue); changed(e.NewValue); };
        return Stack(2, head, s);
    }

    /// <summary>Feed a 0..1 level into a ToggleRow's four meter bars.</summary>
    public static void UpdatePillMeter(Border pill, double level)
    {
        if (pill.Tag is not List<Border> bars) return;
        var p = Theme.Current;
        double[] shape = [0.45, 0.75, 1.0, 0.65];
        for (int i = 0; i < bars.Count; i++)
        {
            double amp = Math.Clamp(level, 0, 1) * shape[i];
            bars[i].Height = Math.Max(4, 4 + amp * 12);
            bars[i].Background = amp <= 0.04 ? p.BorderHighlightBrush : level > 0.92 ? p.WarningBrush : p.SuccessBrush;
        }
    }

    /// <summary>16-segment glowing LED meter for mic / system audio previews.</summary>
    public static StackPanel LedMeter(int segments = 14)
    {
        var panel = Line(3);
        panel.FlowDirection = FlowDirection.LeftToRight;
        panel.VerticalAlignment = VerticalAlignment.Center;
        for (int i = 0; i < segments; i++)
        {
            panel.Children.Add(new Border
            {
                Width = 4.5,
                Height = 14,
                CornerRadius = new CornerRadius(2),
                Background = Theme.Current.BorderSubtleBrush
            });
        }
        return panel;
    }

    public static void UpdateLedMeter(StackPanel meter, double level)
    {
        var p = Theme.Current;
        int n = meter.Children.Count;
        int lit = (int)Math.Round(Math.Clamp(level, 0, 1) * n);
        for (int i = 0; i < n; i++)
        {
            var b = (Border)meter.Children[i];
            if (i >= lit) { b.Background = p.BorderSubtleBrush; continue; }
            double frac = (i + 1) / (double)n;
            b.Background = frac > 0.88 ? p.RecordRedBrush : frac > 0.72 ? p.WarningBrush : p.SuccessBrush;
        }
    }

    /// <summary>Same direction, digits and font in every window.</summary>
    public static void Prepare(Window w)
    {
        w.FlowDirection = Loc.Flow;
        w.FontSize = 14;
        w.FontFamily = BodyFont;
        if (!w.AllowsTransparency) w.Background = Theme.Current.BgCanvasBrush;
        NumberSubstitution.SetSubstitution(w, NumberSubstitutionMethod.European);
    }

    /// <summary>Applies palette tokens to WPF system resources.</summary>
    public static void Colours(ResourceDictionary r)
    {
        var p = Theme.Current;
        foreach (var key in new[] { "AccentFillColorDefaultBrush", "AccentButtonBackground", "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed", "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed", "ProgressBarForeground", "ProgressBarIndeterminateForeground", "TextControlFocusedBorderBrush", "AccentControlElevationBorderBrush", "ComboBoxItemPillFillBrush" }) r[key] = p.AccentBrush;
        foreach (var key in new[] { "AccentFillColorSecondaryBrush", "AccentButtonBackgroundPointerOver" }) r[key] = p.BrushOf(p.Accent, 0.85);
        foreach (var key in new[] { "AccentFillColorTertiaryBrush", "AccentButtonBackgroundPressed" }) r[key] = p.BrushOf(p.AccentSecondary);
        foreach (var key in new[] { "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed", "TextOnAccentFillColorPrimaryBrush", "TextOnAccentFillColorSecondaryBrush" }) r[key] = p.AccentTextBrush;
        r["ApplicationBackgroundBrush"] = p.BgCanvasBrush;
        r["LayerFillColorDefaultBrush"] = p.BgSurfaceBrush;
        r["CardBackgroundFillColorDefaultBrush"] = p.BgElevatedBrush;
        r["CardStrokeColorDefaultBrush"] = p.BorderSubtleBrush;
        r["ControlFillColorDefaultBrush"] = p.BgInputBrush;
        r["TextFillColorPrimaryBrush"] = p.TextPrimaryBrush;
        r["TextFillColorSecondaryBrush"] = p.TextSecondaryBrush;
    }

    public static void Message(Window? owner, string text, string? title = null, bool warning = false)
    {
        var icon = warning ? MessageBoxImage.Warning : MessageBoxImage.Information;
        var options = Loc.Arabic ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : MessageBoxOptions.None;
        if (owner is { IsVisible: true }) MessageBox.Show(owner, text, title ?? "Follow Recorder", MessageBoxButton.OK, icon, MessageBoxResult.OK, options);
        else MessageBox.Show(text, title ?? "Follow Recorder", MessageBoxButton.OK, icon, MessageBoxResult.OK, options);
    }

    public static bool Ask(Window? owner, string text)
    {
        var options = Loc.Arabic ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : MessageBoxOptions.None;
        return (owner is { IsVisible: true } ? MessageBox.Show(owner, text, "Follow Recorder", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No, options)
            : MessageBox.Show(text, "Follow Recorder", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No, options)) == MessageBoxResult.Yes;
    }

    /// <summary>1:02:03 for long recordings, 2:03 for short ones.</summary>
    /// <summary>A picture size that reads width first in Arabic too (WPF ignores the Unicode isolate marks).</summary>
    public static string Pixels(int w, int h) => $"\u200E{w}\u200E×\u200E{h}\u200E";
    public static string Time(double seconds, bool tenths = false)
    {
        long t = (long)(Math.Max(0, seconds) * 10 + 0.0001), s = t / 10;
        string text = s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
        return tenths ? $"{text}.{t % 10}" : text;
    }

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetLong(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    /// <summary>Visible to the user, invisible in recordings and screenshots.</summary>
    public static bool HideFromCapture(Window w)
    {
        var hwnd = new WindowInteropHelper(w).EnsureHandle();
        // Ask, then read back: a successful request alone does not prove the window is out of the recording.
        bool hidden = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)
            && SetWindowDisplayAffinity(hwnd, 0x11) // WDA_EXCLUDEFROMCAPTURE
            && GetWindowDisplayAffinity(hwnd, out uint active) && active == 0x11;
        if (!hidden) AppLog.Write($"Window could not be excluded from capture: {w.Title}");
        return hidden;
    }
    public static void ShowInCapture(Window w) => SetWindowDisplayAffinity(new WindowInteropHelper(w).EnsureHandle(), 0);
    public static void NeverActivate(Window w) { var h = new WindowInteropHelper(w).EnsureHandle(); SetLong(h, -20, new IntPtr(GetLong(h, -20).ToInt64() | 0x08000000 | 0x80)); }
    /// <summary>Place a window in real screen pixels, whatever the scaling of that monitor.</summary>
    public static void PlacePixels(Window w, System.Drawing.Rectangle r, bool size = true) =>
        SetWindowPos(new WindowInteropHelper(w).EnsureHandle(), new IntPtr(-1), r.X, r.Y, r.Width, r.Height, size ? 0x0010u : 0x0011u);
    /// <summary>Keep a topmost non-activating window above freshly activated overlays.</summary>
    public static void KeepTopmost(Window w) { var h = new WindowInteropHelper(w).Handle; if (h != IntPtr.Zero) SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 0x0013u); }
}

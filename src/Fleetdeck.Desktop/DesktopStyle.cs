using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Fleetdeck.Shared;

namespace Fleetdeck.Desktop;

/// <summary>
/// FleetDeck OS designsystem:
/// 2 former (Skarp · Rack 4 px / Rund · Nordisk 14 px) × 2 materialer (Anodiseret Grafit / Børstet Aluminium) + Følg systemet.
/// Hardware-LED'er: #22C55E ok, #F59E0B advarsel, #EF4444 fejl, #3B82F6 aktivt job.
/// </summary>
public sealed class DesktopPalette
{
    public bool Dark { get; }
    public UiShape Shape { get; }

    public double CardCorner => Shape == UiShape.Rack ? 4 : 14;
    public double ControlCorner => Shape == UiShape.Rack ? 4 : 9;
    public double BadgeCorner => Shape == UiShape.Rack ? 3 : 7;

    public Color BgColor { get; }
    public Color SurfaceColor { get; }
    public Color ElevatedColor { get; }
    public Color AccentColor { get; }
    public Color BorderColor { get; }

    public IBrush Bg { get; }
    public IBrush Surface { get; }
    public IBrush Elevated { get; }
    public IBrush Accent { get; }
    public IBrush AccentSoft { get; }
    public IBrush Border { get; }
    public IBrush BorderStrong { get; }
    public IBrush Text { get; }
    public IBrush Muted { get; }
    public IBrush Subtle { get; }
    public IBrush Sidebar { get; }
    public IBrush InputBg { get; }

    // Hardware status LED'er (konstante tværplatforms farver)
    public static readonly IBrush LedOk = new SolidColorBrush(Color.Parse("#22C55E"));
    public static readonly IBrush LedWarn = new SolidColorBrush(Color.Parse("#F59E0B"));
    public static readonly IBrush LedError = new SolidColorBrush(Color.Parse("#EF4444"));
    public static readonly IBrush LedJob = new SolidColorBrush(Color.Parse("#3B82F6"));
    public static readonly IBrush LedIdle = new SolidColorBrush(Color.Parse("#6B7280"));

    private DesktopPalette(bool dark, UiShape shape)
    {
        Dark = dark;
        Shape = shape;
        BgColor = Color.Parse(dark ? "#0D0E10" : "#ECEEF2");
        SurfaceColor = Color.Parse(dark ? "#14161A" : "#F6F7F9");
        ElevatedColor = Color.Parse(dark ? "#1C1F26" : "#FFFFFF");
        AccentColor = Color.Parse(dark ? "#F97316" : "#EA580C");
        BorderColor = Color.Parse(dark ? "#2A2E38" : "#D5D9E0");

        Bg = new SolidColorBrush(BgColor);
        Surface = new SolidColorBrush(SurfaceColor);
        Elevated = new SolidColorBrush(ElevatedColor);
        Accent = new SolidColorBrush(AccentColor);
        AccentSoft = new SolidColorBrush(AccentColor, dark ? 0.18 : 0.12);
        Border = new SolidColorBrush(BorderColor);
        BorderStrong = new SolidColorBrush(Color.Parse(dark ? "#3B404E" : "#B8BFC9"));
        Text = new SolidColorBrush(Color.Parse(dark ? "#F3F4F6" : "#111827"));
        Muted = new SolidColorBrush(Color.Parse(dark ? "#9CA3AF" : "#4B5563"));
        Subtle = new SolidColorBrush(Color.Parse(dark ? "#6B7280" : "#6B7280"));
        Sidebar = new SolidColorBrush(Color.Parse(dark ? "#111317" : "#E4E7EC"));
        InputBg = new SolidColorBrush(Color.Parse(dark ? "#0F1115" : "#FFFFFF"));
    }

    public static DesktopPalette Current
    {
        get
        {
            var s = DesktopSettings.Current;
            var mat = s.GetMaterial();
            var dark = mat switch
            {
                UiMaterial.Graphite => true,
                UiMaterial.Aluminium => false,
                _ => Application.Current?.ActualThemeVariant == ThemeVariant.Dark,
            };
            return new DesktopPalette(dark, s.GetShape());
        }
    }

    public static DesktopPalette For(bool dark, UiShape shape) => new(dark, shape);

    public IBrush LedFor(TrayView.State st) => st switch
    {
        TrayView.State.Ok => LedOk,
        TrayView.State.Job => LedJob,
        TrayView.State.Attention or TrayView.State.Power => LedWarn,
        _ => LedError,
    };

    public IBrush ToneBrush(SetupTone t) => t switch
    {
        SetupTone.Ok => LedOk,
        SetupTone.Warn => LedWarn,
        SetupTone.Bad => LedError,
        _ => Accent,
    };
}

public static class DesktopStyle
{
    public static event Action? ThemeChanged;

    private static FluentTheme? _fluent;
    private static readonly List<IStyle> _shapeStyles = [];

    public static void Apply(Application app)
    {
        _fluent ??= new FluentTheme();
        if (!app.Styles.Contains(_fluent)) app.Styles.Add(_fluent);
        RefreshResources(app);
        app.ActualThemeVariantChanged += (_, _) =>
        {
            if (DesktopSettings.Current.GetMaterial() == UiMaterial.System)
            {
                RefreshResources(app);
                ThemeChanged?.Invoke();
            }
        };
    }

    public static void SetTheme(UiShape shape, UiMaterial material)
    {
        var s = DesktopSettings.Current;
        s.SetShape(shape);
        s.SetMaterial(material);
        s.Save();

        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = material switch
            {
                UiMaterial.Graphite => ThemeVariant.Dark,
                UiMaterial.Aluminium => ThemeVariant.Light,
                _ => ThemeVariant.Default,
            };
            RefreshResources(app);
        }
        ThemeChanged?.Invoke();
    }

    public static void ApplyInitialThemeVariant(Application app)
    {
        app.RequestedThemeVariant = DesktopSettings.Current.GetMaterial() switch
        {
            UiMaterial.Graphite => ThemeVariant.Dark,
            UiMaterial.Aluminium => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };
    }

    private static void RefreshResources(Application app)
    {
        var shape = DesktopSettings.Current.GetShape();
        app.Resources.ThemeDictionaries[ThemeVariant.Light] = BuildDict(DesktopPalette.For(false, shape));
        app.Resources.ThemeDictionaries[ThemeVariant.Dark] = BuildDict(DesktopPalette.For(true, shape));

        foreach (var old in _shapeStyles) app.Styles.Remove(old);
        _shapeStyles.Clear();

        var pal = DesktopPalette.Current;
        var ctrlCr = new CornerRadius(pal.ControlCorner);
        var btnStyle = new Style(x => x.OfType<Button>())
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, ctrlCr),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(12, 6)),
                new Setter(Layoutable.MinHeightProperty, 30d),
                new Setter(TemplatedControl.FontSizeProperty, 12.5d),
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
                new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center),
            },
        };
        var accentBtn = new Style(x => x.OfType<Button>().Class("accent"))
        {
            Setters =
            {
                new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold),
            },
        };
        var smBtn = new Style(x => x.OfType<Button>().Class("sm"))
        {
            Setters =
            {
                new Setter(TemplatedControl.PaddingProperty, new Thickness(9, 4)),
                new Setter(Layoutable.MinHeightProperty, 24d),
                new Setter(TemplatedControl.FontSizeProperty, 11.5d),
            },
        };
        var tbStyle = new Style(x => x.OfType<TextBox>())
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, ctrlCr),
            },
        };
        var cbStyle = new Style(x => x.OfType<ComboBox>())
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, ctrlCr),
            },
        };
        _shapeStyles.AddRange([btnStyle, accentBtn, smBtn, tbStyle, cbStyle]);
        foreach (var st in _shapeStyles) app.Styles.Add(st);
    }

    private static ResourceDictionary BuildDict(DesktopPalette p)
    {
        var accentHover = Shade(p.AccentColor, p.Dark ? 1.1 : 0.92);
        var accentPress = Shade(p.AccentColor, p.Dark ? 0.9 : 0.84);
        var btnHover = new SolidColorBrush(p.Dark ? Color.Parse("#242832") : Color.Parse("#F1F3F6"));
        var btnPress = new SolidColorBrush(p.Dark ? Color.Parse("#2B303C") : Color.Parse("#E5E8EE"));
        return new ResourceDictionary
        {
            ["SystemAccentColor"] = p.AccentColor,
            ["SystemAccentColorLight1"] = p.AccentColor,
            ["SystemAccentColorLight2"] = p.AccentColor,
            ["SystemAccentColorLight3"] = p.AccentColor,
            ["SystemAccentColorDark1"] = p.AccentColor,
            ["SystemAccentColorDark2"] = p.AccentColor,
            ["SystemAccentColorDark3"] = p.AccentColor,
            ["ButtonBackground"] = p.Elevated,
            ["ButtonBackgroundPointerOver"] = btnHover,
            ["ButtonBackgroundPressed"] = btnPress,
            ["ButtonBackgroundDisabled"] = p.Surface,
            ["ButtonForeground"] = p.Text,
            ["ButtonForegroundPointerOver"] = p.Text,
            ["ButtonForegroundPressed"] = p.Text,
            ["ButtonForegroundDisabled"] = p.Subtle,
            ["ButtonBorderBrush"] = p.Border,
            ["ButtonBorderBrushPointerOver"] = p.BorderStrong,
            ["ButtonBorderBrushPressed"] = p.BorderStrong,
            ["ButtonBorderBrushDisabled"] = p.Border,
            ["AccentButtonBackground"] = p.Accent,
            ["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(accentHover),
            ["AccentButtonBackgroundPressed"] = new SolidColorBrush(accentPress),
            ["AccentButtonBackgroundDisabled"] = p.Surface,
            ["AccentButtonForeground"] = Brushes.White,
            ["AccentButtonForegroundPointerOver"] = Brushes.White,
            ["AccentButtonForegroundPressed"] = Brushes.White,
            ["AccentButtonForegroundDisabled"] = p.Subtle,
            ["AccentButtonBorderBrush"] = p.Accent,
            ["AccentButtonBorderBrushPointerOver"] = new SolidColorBrush(accentHover),
            ["AccentButtonBorderBrushPressed"] = new SolidColorBrush(accentPress),
            ["TextControlBackground"] = p.InputBg,
            ["TextControlBackgroundPointerOver"] = p.InputBg,
            ["TextControlBackgroundFocused"] = p.InputBg,
            ["TextControlBorderBrush"] = p.Border,
            ["TextControlBorderBrushPointerOver"] = p.BorderStrong,
            ["TextControlBorderBrushFocused"] = p.Accent,
            ["TextControlForeground"] = p.Text,
            ["TextControlForegroundFocused"] = p.Text,
            ["TextControlForegroundPointerOver"] = p.Text,
            ["TextControlPlaceholderForeground"] = p.Subtle,
            ["ToggleSwitchFillOn"] = p.Accent,
            ["ToggleSwitchFillOnPointerOver"] = new SolidColorBrush(accentHover),
            ["ToggleSwitchFillOnPressed"] = new SolidColorBrush(accentPress),
            ["ToggleSwitchStrokeOn"] = p.Accent,
            ["ToggleSwitchStrokeOnPointerOver"] = new SolidColorBrush(accentHover),
            ["ToggleSwitchFillOff"] = new SolidColorBrush(p.Dark ? Color.Parse("#2A2E38") : Color.Parse("#CBD2DC")),
            ["ToggleSwitchFillOffPointerOver"] = new SolidColorBrush(p.Dark ? Color.Parse("#363B48") : Color.Parse("#B6BECA")),
            ["ToggleSwitchKnobFillOff"] = Brushes.White,
            ["ToggleSwitchKnobFillOffPointerOver"] = Brushes.White,
            ["ToggleSwitchKnobFillOn"] = Brushes.White,
            ["ToggleSwitchKnobFillOnPointerOver"] = Brushes.White,
        };
    }

    private static Color Shade(Color c, double factor)
    {
        byte Clamp(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
        return Color.FromArgb(c.A, Clamp(c.R * factor), Clamp(c.G * factor), Clamp(c.B * factor));
    }
}

/// <summary>Fælles FleetDeck OS UI-byggeklodser til alle desktopvinduer.</summary>
public static class Ui
{
    public static readonly FontFamily Mono = new("JetBrains Mono, Cascadia Mono, Menlo, Consolas, monospace");

    private static Bitmap? _logo;
    public static Bitmap Logo => _logo ??= new Bitmap(AssetLoader.Open(new Uri("avares://Fleetdeck.Desktop/Assets/fleetdeck.png")));
    public static WindowIcon AppIcon => new(Logo);

    public static DesktopPalette Pal => DesktopPalette.Current;

    public static TextBlock Text(string text, double size = 13, bool muted = false, FontWeight weight = FontWeight.Normal)
    {
        var p = Pal;
        return new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight,
            Foreground = muted ? p.Muted : p.Text,
            TextWrapping = TextWrapping.Wrap,
        };
    }

    public static TextBlock Section(string text)
    {
        var p = Pal;
        return new TextBlock
        {
            Text = text.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            Foreground = p.Muted,
            Margin = new Thickness(0, 0, 0, 6),
            LetterSpacing = 0.8,
        };
    }

    public static Border Card(params Control[] children)
    {
        var p = Pal;
        var sp = new StackPanel { Spacing = 4 };
        foreach (var c in children) sp.Children.Add(c);
        return new Border
        {
            Background = p.Surface,
            BorderBrush = p.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(p.CardCorner),
            Padding = new Thickness(14, 12),
            Child = sp,
        };
    }

    public static Border ElevatedCard(params Control[] children)
    {
        var p = Pal;
        var sp = new StackPanel { Spacing = 4 };
        foreach (var c in children) sp.Children.Add(c);
        return new Border
        {
            Background = p.Elevated,
            BorderBrush = p.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(p.CardCorner),
            Padding = new Thickness(12, 10),
            Child = sp,
        };
    }

    public static Border LedDot(IBrush color, double size = 10) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 2),
        Background = color,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static Border Badge(string label, IBrush color)
    {
        var p = Pal;
        var c = color is ISolidColorBrush sc ? sc.Color : p.AccentColor;
        return new Border
        {
            Background = new SolidColorBrush(c, p.Dark ? 0.22 : 0.14),
            BorderBrush = new SolidColorBrush(c, 0.5),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(p.BadgeCorner),
            Padding = new Thickness(7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = label,
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = p.Dark ? Brushes.White : new SolidColorBrush(c),
            },
        };
    }

    public static Control Hero(TextBlock title, TextBlock sub, Border? led = null)
    {
        var p = Pal;
        title.FontSize = 20;
        title.FontWeight = FontWeight.Bold;
        title.Foreground = p.Text;
        sub.Foreground = p.Muted;
        sub.FontSize = 12.5;

        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 0, 0, 4) };
        g.Children.Add(new Image
        {
            Source = Logo,
            Width = 44,
            Height = 44,
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        col.Children.Add(title);
        col.Children.Add(sub);
        Grid.SetColumn(col, 1);
        g.Children.Add(col);
        if (led is not null)
        {
            led.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(led, 2);
            g.Children.Add(led);
        }
        return g;
    }

    public static Control Row(string title, string sub, Control right, bool divider = true)
    {
        var p = Pal;
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, divider ? 8 : 0, 0, 0) };
        var col = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(Text(title, 13, weight: FontWeight.Medium));
        if (sub.Length > 0) col.Children.Add(Text(sub, 11.5, muted: true));
        g.Children.Add(col);
        right.VerticalAlignment = VerticalAlignment.Center;
        right.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        if (!divider) return g;
        var wrap = new StackPanel { Spacing = 0 };
        wrap.Children.Add(new Border { Height = 1, Background = p.Border, Margin = new Thickness(0, 8, 0, 0) });
        wrap.Children.Add(g);
        return wrap;
    }

    public static Control Pair(Control left, Control right)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        g.Children.Add(left);
        right.Margin = new Thickness(10, 0, 0, 0);
        right.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        return g;
    }

    public static ToggleSwitch Toggle(bool on = false) =>
        new() { IsChecked = on, OnContent = "", OffContent = "", MinWidth = 0 };

    public static Button Button(string text, bool primary = false, bool small = false)
    {
        var b = new Button { Content = text };
        if (primary) b.Classes.Add("accent");
        if (small) b.Classes.Add("sm");
        return b;
    }

    public static void FitToScreen(Window w)
    {
        if ((w.Screens.ScreenFromVisual(w) ?? w.Screens.Primary) is not { } sc || sc.Scaling <= 0) return;
        w.MaxHeight = Math.Max(360, sc.WorkingArea.Height / sc.Scaling - 60);
    }

    public static void StyleWindow(Window w)
    {
        w.Background = Pal.Bg;
        w.Icon = AppIcon;
    }

    public static Control SvgIcon(string name, double size, IBrush stroke)
    {
        var c = new Canvas { Width = size, Height = size };
        if (!SetupIcons.Paths.TryGetValue(name, out var paths)) return c;
        foreach (var raw in paths)
        {
            var fill = raw.StartsWith("F:", StringComparison.Ordinal);
            var d = fill ? raw[2..] : raw;
            var geom = ToGeometry(d, size / 24.0);
            c.Children.Add(new Avalonia.Controls.Shapes.Path
            {
                Data = geom,
                Stroke = fill ? null : stroke,
                Fill = fill ? stroke : null,
                StrokeThickness = fill ? 0 : 1.8 * (size / 24.0),
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
            });
        }
        return c;
    }

    private static StreamGeometry ToGeometry(string d, double s)
    {
        var g = new StreamGeometry();
        using var ctx = g.Open();
        foreach (var fig in SvgPath.Parse(d))
        {
            if (fig.Points.Count == 0) continue;
            ctx.BeginFigure(new Point(fig.Points[0].X * s, fig.Points[0].Y * s), fig.Closed);
            for (var i = 1; i + 2 < fig.Points.Count; i += 3)
            {
                ctx.CubicBezierTo(
                    new Point(fig.Points[i].X * s, fig.Points[i].Y * s),
                    new Point(fig.Points[i + 1].X * s, fig.Points[i + 1].Y * s),
                    new Point(fig.Points[i + 2].X * s, fig.Points[i + 2].Y * s));
            }
            ctx.EndFigure(fig.Closed);
        }
        return g;
    }
}

/// <summary>Statusbjælke nederst i vinduerne ('i' info, 'o' ok, 'w' advarsel, 'b' fejl).</summary>
public sealed class Pill : Border
{
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };

    public Pill()
    {
        CornerRadius = new CornerRadius(Ui.Pal.ControlCorner);
        Padding = new Thickness(12, 8);
        IsVisible = false;
        Child = _text;
    }

    public void Set(string text, char kind)
    {
        CornerRadius = new CornerRadius(Ui.Pal.ControlCorner);
        var c = kind switch
        {
            'o' => "#22C55E",
            'w' => "#F59E0B",
            'b' => "#EF4444",
            _ => "#3B82F6",
        };
        var color = Color.Parse(c);
        Background = new SolidColorBrush(color, 0.14);
        BorderBrush = new SolidColorBrush(color, 0.5);
        BorderThickness = new Thickness(1);
        _text.Foreground = Ui.Pal.Text;
        _text.Text = text;
        IsVisible = text.Length > 0;
    }

    public void Clear()
    {
        _text.Text = "";
        IsVisible = false;
    }
}

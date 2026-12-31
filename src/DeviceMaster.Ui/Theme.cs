using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DesignMaster;

namespace DeviceMaster.Ui;

/// <summary>
/// The shared design guide's look (DESIGN.md, #267): colour roles for light and dark, type, card shells, buttons,
/// switches, pick-one bars, drop-downs and sliders. The brushes are shared and mutable: <see cref="Apply"/> swaps
/// their colours, so every element that uses one follows a theme change live.
/// </summary>
public static class Theme
{
    // ---------- colour roles ----------

    public static readonly SolidColorBrush Bg = new();
    public static readonly SolidColorBrush Card = new();
    /// <summary>Raised: buttons, menus.</summary>
    public static readonly SolidColorBrush Raised = new();
    /// <summary>Inset: rows, tiles and fields in a card.</summary>
    public static readonly SolidColorBrush Inset = new();
    /// <summary>Line: card edges, dividers, tracks.</summary>
    public static readonly SolidColorBrush Line = new();
    /// <summary>Strong line: button and field edges.</summary>
    public static readonly SolidColorBrush Line2 = new();
    public static readonly SolidColorBrush Text = new();
    /// <summary>Text, secondary.</summary>
    public static readonly SolidColorBrush Dim = new();
    /// <summary>Text, faint.</summary>
    public static readonly SolidColorBrush Faint = new();
    /// <summary>Accent: links, icons, the app's name.</summary>
    public static readonly SolidColorBrush Accent = new();
    /// <summary>The hover fill for buttons, rows, tabs and menu items (design guide).</summary>
    public static readonly SolidColorBrush Hover = new();
    /// <summary>The fill while one of those is pressed (design guide).</summary>
    public static readonly SolidColorBrush Pressed = new();
    /// <summary>Behind a card's icon (design guide).</summary>
    public static readonly SolidColorBrush IconTile = new();
    /// <summary>Text on the gradient.</summary>
    public static readonly SolidColorBrush Ink = new();

    // states only: green, amber, orange, red
    public static readonly SolidColorBrush Good = new();
    public static readonly SolidColorBrush Warn = new();
    public static readonly SolidColorBrush Orange = new();
    public static readonly SolidColorBrush Danger = new();

    // chart series only (design guide): lines and dots, never text or states
    public static readonly SolidColorBrush Chart1 = new();
    public static readonly SolidColorBrush Chart2 = new();

    /// <summary>Solid red: the close button on hover and the destroy button in a dialog (design guide).</summary>
    public static readonly SolidColorBrush SolidRed = Frozen(DesignColours.Dark.SolidRed);
    /// <summary>Text on solid red.</summary>
    public static readonly SolidColorBrush OnSolidRed = Frozen(DesignColours.Dark.TextOnSolidRed);

    private static readonly GradientStop GradFrom = new(Rgb(DesignColours.Dark.GradientStart), 0);
    private static readonly GradientStop GradTo = new(Rgb(DesignColours.Dark.GradientEnd), 1);

    /// <summary>The one gradient, left to right: what is picked, switched on or the main action.</summary>
    public static readonly LinearGradientBrush Grad = new(new GradientStopCollection { GradFrom, GradTo }, 0);

    public static LinearGradientBrush AccentGrad() => Grad;

    private static readonly GradientStop GradHoverFrom = new(Rgb(DesignColours.Dark.GradientHoverStart), 0);
    private static readonly GradientStop GradHoverTo = new(Rgb(DesignColours.Dark.GradientHoverEnd), 1);
    private static readonly GradientStop GradPressedFrom = new(Rgb(DesignColours.Dark.GradientPressedStart), 0);
    private static readonly GradientStop GradPressedTo = new(Rgb(DesignColours.Dark.GradientPressedEnd), 1);

    /// <summary>The gradient while the pointer is over it (design guide).</summary>
    public static readonly LinearGradientBrush GradHover = new(new GradientStopCollection { GradHoverFrom, GradHoverTo }, 0);
    /// <summary>The gradient while it is pressed (design guide).</summary>
    public static readonly LinearGradientBrush GradPressed = new(new GradientStopCollection { GradPressedFrom, GradPressedTo }, 0);

    /// <summary>True while the dark palette is in use.</summary>
    public static bool IsDark { get; private set; } = true;

    /// <summary>Raised after <see cref="Apply"/> changed the palette.</summary>
    public static event Action? Changed;

    // ---------- type ----------

    public static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI");
    /// <summary>The same font's display cut, for the page title and big figures.</summary>
    public static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    public const double PageTitleSize = 28;
    public const double AppNameSize = 18;
    public const double CardTitleSize = 15.5;
    public const double BodySize = 14;
    public const double DetailSize = 13;
    public const double NoteSize = 12;

    static Theme() => Apply(dark: true);

    /// <summary>Switches every brush to the dark or light palette (Windows' high contrast colours win over both).</summary>
    public static void Apply(bool dark)
    {
        IsDark = dark;
        if (SystemParameters.HighContrast)
        {
            ApplyHighContrast();
        }
        else if (dark)
        {
            Use(DarkPalette);
        }
        else
        {
            Use(LightPalette);
        }

        Changed?.Invoke();
    }

    /// <summary>Under Windows' high contrast the system's own colours replace the palette (DESIGN.md).</summary>
    private static void ApplyHighContrast()
    {
        Bg.Color = Card.Color = Inset.Color = SystemColors.WindowColor;
        Raised.Color = Hover.Color = Pressed.Color = IconTile.Color = SystemColors.ControlColor;
        Line.Color = SystemColors.GrayTextColor;
        Line2.Color = Text.Color = Dim.Color = SystemColors.WindowTextColor;
        Faint.Color = SystemColors.GrayTextColor;
        Accent.Color = SystemColors.HotTrackColor;
        Ink.Color = SystemColors.HighlightTextColor;
        GradFrom.Color = GradTo.Color = SystemColors.HighlightColor;
        GradHoverFrom.Color = GradHoverTo.Color = GradPressedFrom.Color = GradPressedTo.Color = SystemColors.HighlightColor;
        Good.Color = Warn.Color = Orange.Color = Danger.Color = SystemColors.WindowTextColor;
        Chart1.Color = SystemColors.HighlightColor;
        Chart2.Color = SystemColors.HotTrackColor;
    }

    /// <summary>One side of the shared guide's colours, from DesignMaster's generated <see cref="DesignColours"/>.</summary>
    private sealed record Palette(uint Background, uint Card, uint Raised, uint Inset, uint IconTile, uint Line, uint StrongLine,
        uint Text, uint TextSecondary, uint TextFaint, uint Accent, uint GradientStart, uint GradientEnd, uint TextOnGradient,
        uint Good, uint Attention, uint Warning, uint Problem, uint Hover, uint Pressed,
        uint GradientHoverStart, uint GradientHoverEnd, uint GradientPressedStart, uint GradientPressedEnd, uint Chart1, uint Chart2);

    private static readonly Palette DarkPalette = new(
        DesignColours.Dark.Background, DesignColours.Dark.Card, DesignColours.Dark.Raised, DesignColours.Dark.Inset,
        DesignColours.Dark.IconTile, DesignColours.Dark.Line, DesignColours.Dark.StrongLine, DesignColours.Dark.Text,
        DesignColours.Dark.TextSecondary, DesignColours.Dark.TextFaint, DesignColours.Dark.Accent,
        DesignColours.Dark.GradientStart, DesignColours.Dark.GradientEnd, DesignColours.Dark.TextOnGradient,
        DesignColours.Dark.Good, DesignColours.Dark.Attention, DesignColours.Dark.Warning, DesignColours.Dark.Problem,
        DesignColours.Dark.Hover, DesignColours.Dark.Pressed, DesignColours.Dark.GradientHoverStart, DesignColours.Dark.GradientHoverEnd,
        DesignColours.Dark.GradientPressedStart, DesignColours.Dark.GradientPressedEnd, DesignColours.Dark.Chart1, DesignColours.Dark.Chart2);

    private static readonly Palette LightPalette = new(
        DesignColours.Light.Background, DesignColours.Light.Card, DesignColours.Light.Raised, DesignColours.Light.Inset,
        DesignColours.Light.IconTile, DesignColours.Light.Line, DesignColours.Light.StrongLine, DesignColours.Light.Text,
        DesignColours.Light.TextSecondary, DesignColours.Light.TextFaint, DesignColours.Light.Accent,
        DesignColours.Light.GradientStart, DesignColours.Light.GradientEnd, DesignColours.Light.TextOnGradient,
        DesignColours.Light.Good, DesignColours.Light.Attention, DesignColours.Light.Warning, DesignColours.Light.Problem,
        DesignColours.Light.Hover, DesignColours.Light.Pressed, DesignColours.Light.GradientHoverStart, DesignColours.Light.GradientHoverEnd,
        DesignColours.Light.GradientPressedStart, DesignColours.Light.GradientPressedEnd, DesignColours.Light.Chart1, DesignColours.Light.Chart2);

    private static void Use(Palette p)
    {
        Bg.Color = Rgb(p.Background); Card.Color = Rgb(p.Card); Raised.Color = Rgb(p.Raised); Inset.Color = Rgb(p.Inset);
        IconTile.Color = Rgb(p.IconTile); Line.Color = Rgb(p.Line); Line2.Color = Rgb(p.StrongLine);
        Text.Color = Rgb(p.Text); Dim.Color = Rgb(p.TextSecondary); Faint.Color = Rgb(p.TextFaint); Accent.Color = Rgb(p.Accent);
        Ink.Color = Rgb(p.TextOnGradient); Hover.Color = Rgb(p.Hover); Pressed.Color = Rgb(p.Pressed);
        Good.Color = Rgb(p.Good); Warn.Color = Rgb(p.Attention); Orange.Color = Rgb(p.Warning); Danger.Color = Rgb(p.Problem);
        Chart1.Color = Rgb(p.Chart1); Chart2.Color = Rgb(p.Chart2);
        GradFrom.Color = Rgb(p.GradientStart); GradTo.Color = Rgb(p.GradientEnd);
        GradHoverFrom.Color = Rgb(p.GradientHoverStart); GradHoverTo.Color = Rgb(p.GradientHoverEnd);
        GradPressedFrom.Color = Rgb(p.GradientPressedStart); GradPressedTo.Color = Rgb(p.GradientPressedEnd);
    }

    /// <summary>A guide colour (0xRRGGBB) as a WPF colour.</summary>
    public static Color Rgb(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>A binding to one of the shared brushes, for templates and style setters. Sealing a template or style
    /// freezes any brush put in directly, and a frozen shared brush makes the next <see cref="Apply"/> throw (#290).</summary>
    private static System.Windows.Data.Binding Live(Brush brush) => new() { Source = brush };

    private static SolidColorBrush Frozen(uint rgb)
    {
        var brush = new SolidColorBrush(Rgb(rgb));
        brush.Freeze();
        return brush;
    }

    // ---------- icons (Segoe Fluent Icons, one colour) ----------

    public static TextBlock Icon(string glyph, double size = 16, Brush? brush = null) => new()
    {
        Text = glyph,
        FontFamily = IconFont,
        FontSize = size,
        Foreground = brush ?? Accent,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    // ---------- components ----------

    /// <summary>
    /// A button: radius 10, 32 high (28 in headings and rows). <paramref name="primary"/> is the card's one gradient
    /// button for its main action; the others are raised with a strong edge.
    /// </summary>
    public static Border Btn(string text, bool primary, Action onClick, string? icon = null, bool compact = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (icon is not null)
        {
            var glyph = Icon(icon, 14, primary ? Ink : Accent);
            glyph.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(glyph);
        }

        row.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = BodySize,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = primary ? Ink : Text,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var button = new Border
        {
            Background = primary ? Grad : Raised,
            BorderBrush = primary ? Brushes.Transparent : Line2,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Height = compact ? 28 : 32,
            Padding = new Thickness(compact ? 11 : 14, 0, compact ? 11 : 14, 0),
            Cursor = Cursors.Hand,
            Child = row,
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.MouseLeftButtonUp += (_, _) => onClick();
        Keyboard(button, onClick, 10);
        HoverPress(button, () => primary ? Grad : Raised, primary ? GradHover : Hover, primary ? GradPressed : Pressed);
        return button;
    }

    /// <summary>
    /// Hover and press (design guide): the fill changes at once, without an animation. <paramref name="rest"/> gives
    /// the fill at rest; while <paramref name="skip"/> is true the element keeps its look (the picked tab).
    /// </summary>
    public static void HoverPress(Border element, Func<Brush> rest, Brush hover, Brush pressed, Func<bool>? skip = null)
    {
        var down = false;
        void Show()
        {
            if (skip?.Invoke() == true)
            {
                return;
            }

            element.Background = !element.IsMouseOver ? rest() : down ? pressed : hover;
        }

        element.MouseEnter += (_, _) => Show();
        element.MouseLeave += (_, _) => { down = false; Show(); };
        element.MouseLeftButtonDown += (_, _) => { down = true; Show(); };
        element.MouseLeftButtonUp += (_, _) => { down = false; Show(); };
    }

    /// <summary>
    /// Tooltips (design guide): as menus, but radius 4 and text at 12: the raised colour, the strong line and a soft
    /// shadow (4 down, 16 blur, black at 22 %).
    /// </summary>
    public static Style ToolTipStyle()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetBinding(Border.BackgroundProperty, Live(Raised));
        border.SetBinding(Border.BorderBrushProperty, Live(Line2));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(Border.PaddingProperty, new Thickness(8, 4, 8, 5));
        border.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 4, 12, 20));
        border.SetValue(UIElement.EffectProperty, MenuShadow());
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        border.AppendChild(content);
        var style = new Style(typeof(ToolTip));
        style.Setters.Add(new Setter(System.Windows.Controls.Control.ForegroundProperty, Live(Text)));
        style.Setters.Add(new Setter(System.Windows.Controls.Control.FontSizeProperty, 12.0));
        style.Setters.Add(new Setter(ToolTip.HasDropShadowProperty, false));
        style.Setters.Add(new Setter(System.Windows.Controls.Control.OverridesDefaultStyleProperty, true));
        style.Setters.Add(new Setter(System.Windows.Controls.Control.TemplateProperty, new ControlTemplate(typeof(ToolTip)) { VisualTree = border }));
        return style;
    }

    /// <summary>The soft shadow under menus, drop-down lists and tooltips (design guide).</summary>
    public static System.Windows.Media.Effects.DropShadowEffect MenuShadow() =>
        new() { Color = Colors.Black, Opacity = 0.22, BlurRadius = 16, ShadowDepth = 4, Direction = 270 };

    /// <summary>Keyboard (design guide): Tab reaches it, Enter or Space clicks it, the focus ring shows only for the keyboard,
    /// and while disabled it is at 40 % and can't be reached.</summary>
    public static void Keyboard(FrameworkElement element, Action click, double radius)
    {
        element.Focusable = true;
        element.FocusVisualStyle = FocusRing(radius);
        element.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space) || !element.IsEnabled) return;
            e.Handled = true;
            click();
        };
        element.IsEnabledChanged += (_, _) => element.Opacity = element.IsEnabled ? 1 : 0.4;
    }

    private static readonly Dictionary<double, Style> FocusRings = new();

    /// <summary>The focus ring (design guide): 2 px in the accent, 2 outside the control, following its corners.</summary>
    public static Style FocusRing(double radius)
    {
        if (FocusRings.TryGetValue(radius, out var cached)) return cached;
        var ring = new FrameworkElementFactory(typeof(Border));
        ring.SetValue(FrameworkElement.MarginProperty, new Thickness(-4));
        ring.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius + 4));
        ring.SetBinding(Border.BorderBrushProperty, Live(Accent));
        var style = new Style(typeof(System.Windows.Controls.Control));
        style.Setters.Add(new Setter(System.Windows.Controls.Control.TemplateProperty, new ControlTemplate(typeof(System.Windows.Controls.Control)) { VisualTree = ring }));
        style.Seal();
        return FocusRings[radius] = style;
    }

    /// <summary>Something appears (design guide): it fades in over 167 ms; a panel or menu also slides into place over 200 ms.
    /// With Windows' animation effects off it appears at once.</summary>
    public static void Appear(FrameworkElement element, bool slide)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        element.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(167)) { EasingFunction = ease });
        if (slide)
        {
            var move = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
            element.RenderTransform = move;
            move.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(-6, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        }
    }

    /// <summary>The text of a button made by <see cref="Btn"/>.</summary>
    public static TextBlock ButtonLabel(Border button) => (TextBlock)((Panel)button.Child).Children[^1];

    /// <summary>
    /// A card: radius 15, 1 px line, padding 20 × 18, no shadow. Heading: a 34 × 34 icon tile, the title, an optional
    /// line under it, and actions docked right in <paramref name="head"/>. Content goes in <paramref name="body"/>, 16
    /// below; <see cref="Fill"/> adds content that takes the rest of the card's height.
    /// </summary>
    public static Border CardShell(string icon, string title, string subtitle, out StackPanel body, out DockPanel head)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(15),
            Background = Card,
            BorderBrush = Line,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(20, 18, 20, 18),
        };
        var root = new DockPanel { LastChildFill = false };
        head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 16) };
        var tile = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(10),
            Background = IconTile,
            BorderBrush = Line,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Icon(icon, 16),
        };
        DockPanel.SetDock(tile, Dock.Left);
        head.Children.Add(tile);
        var titles = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = title, Foreground = Text, FontSize = CardTitleSize, FontWeight = FontWeights.SemiBold });
        var line = new TextBlock { Text = subtitle, Foreground = Dim, FontSize = DetailSize, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        CollapseWhenEmpty(line);
        titles.Children.Add(line);
        DockPanel.SetDock(titles, Dock.Left);
        head.Children.Add(titles);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        body = new StackPanel();
        DockPanel.SetDock(body, Dock.Top);
        root.Children.Add(body);
        card.Child = root;
        return card;
    }

    /// <summary>Puts <paramref name="content"/> below a card's body, taking the rest of its height.</summary>
    public static void Fill(Border card, UIElement content)
    {
        var root = (DockPanel)card.Child;
        root.LastChildFill = true;
        root.Children.Add(content);
    }

    /// <summary>Hides a text line while it is empty (a card's optional subtitle).</summary>
    public static void CollapseWhenEmpty(TextBlock block)
    {
        void Update() => block.Visibility = string.IsNullOrEmpty(block.Text) ? Visibility.Collapsed : Visibility.Visible;
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock)).AddValueChanged(block, (_, _) => Update());
        Update();
    }

    /// <summary>State: a dot and a word.</summary>
    public static StackPanel StatusBadge(string text, Brush color, out Border dot, out TextBlock label)
    {
        var badge = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        dot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = color,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        label = new TextBlock { Text = text, Foreground = Text, FontSize = DetailSize, VerticalAlignment = VerticalAlignment.Center };
        badge.Children.Add(dot);
        badge.Children.Add(label);
        return badge;
    }

    /// <summary>A row inside a card: an inset panel, radius 10.</summary>
    public static Border InsetRow(UIElement child) => new()
    {
        Margin = new Thickness(0, 0, 0, 8),
        Padding = new Thickness(14, 9, 14, 9),
        CornerRadius = new CornerRadius(10),
        Background = Inset,
        BorderBrush = Line,
        BorderThickness = new Thickness(1),
        Child = child,
    };

    public static TextBlock SmallLabel(string text) => new()
    {
        Text = text,
        FontSize = DetailSize,
        Foreground = Dim,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 10, 0),
    };

    private static readonly object SettingRowTag = new();

    /// <summary>
    /// A setting, as a plain row (design guide, Settings): the label at 14 with the note under it at 12 in secondary
    /// text, the control at the right edge; 12 above and below, and a 1 px line between rows. With
    /// <paramref name="below"/> the control goes under the label at full width (a control that needs the width).
    /// </summary>
    public static Border SettingRow(string label, string? note, UIElement control, bool below = false)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinWidth = 90 };
        text.Children.Add(new TextBlock { Text = label, FontSize = BodySize, Foreground = Text, TextWrapping = TextWrapping.Wrap });
        if (note is { Length: > 0 })
        {
            text.Children.Add(new TextBlock { Text = note, FontSize = NoteSize, Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        }

        UIElement content;
        if (below)
        {
            if (control is FrameworkElement wide)
            {
                wide.Margin = new Thickness(0, 10, 0, 0);
                wide.HorizontalAlignment = HorizontalAlignment.Stretch;
            }

            text.Children.Add(control);
            content = text;
        }
        else
        {
            var row = new DockPanel { LastChildFill = true };
            if (control is FrameworkElement fe)
            {
                fe.VerticalAlignment = VerticalAlignment.Center;
                fe.Margin = new Thickness(16, 0, 0, 0);
            }

            DockPanel.SetDock(control, Dock.Right);
            row.Children.Add(control);
            row.Children.Add(text);
            content = row;
        }

        var border = new Border { Padding = new Thickness(0, 12, 0, 12), BorderBrush = Line, Tag = SettingRowTag, Child = content };
        // the line goes between rows: on a row that follows another setting row
        border.Loaded += (_, _) =>
        {
            var follows = border.Parent is Panel panel && panel.Children.IndexOf(border) is > 0 and var i
                && panel.Children[i - 1] is Border { Tag: var tag } && ReferenceEquals(tag, SettingRowTag);
            border.BorderThickness = new Thickness(0, follows ? 1 : 0, 0, 0);
        };
        return border;
    }

    /// <summary>A text link in the accent colour.</summary>
    public static TextBlock Link(string text, Action onClick)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = DetailSize,
            Foreground = Accent,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
        };
        block.MouseLeftButtonUp += (_, _) => onClick();
        Keyboard(block, onClick, 2);
        block.MouseEnter += (_, _) => block.TextDecorations = TextDecorations.Underline;
        block.MouseLeave += (_, _) => block.TextDecorations = null;
        return block;
    }

    /// <summary>A warning line: icon and text in amber.</summary>
    public static DockPanel WarningLine(string text)
    {
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var icon = Icon(Glyph.Warning, 13, Warn);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 8, 0);
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = text, Foreground = Warn, FontSize = DetailSize, TextWrapping = TextWrapping.Wrap });
        return row;
    }

    /// <summary>A switch: 40 × 22 with a white 16 px knob; the gradient when on, the strong line's colour when off, no edge.</summary>
    public static Border Toggle(bool initial, Action<bool> changed)
    {
        var state = initial;
        var knob = new Border
        {
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var track = new Border
        {
            Width = 40,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Child = knob,
        };

        void Render()
        {
            track.Background = state ? Grad : Line2;
            knob.Width = knob.Height = 16;
            knob.CornerRadius = new CornerRadius(8);
            knob.Background = Brushes.White;
            knob.HorizontalAlignment = state ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            knob.Margin = new Thickness(3, 0, 3, 0);
        }

        Render();
        void Flip()
        {
            state = !state;
            Render();
            changed(state);
        }
        track.MouseLeftButtonUp += (_, _) => Flip();
        Keyboard(track, Flip, 11);
        return track;
    }
}

/// <summary>Segoe Fluent Icons code points (the same in Segoe MDL2 Assets, the fallback).</summary>
public static class Glyph
{
    public const string Fleet = "\uE968";
    public const string Dashboard = "\uECA5";
    public const string Cooling = "\uE9CA";
    public const string Lighting = "\uE790";
    public const string Screen = "\uE7F4";
    public const string Crop = "\uE7A8";
    public const string Devices = "\uE772";
    public const string Settings = "\uE713";
    public const string Cpu = "\uE950";
    public const string Gpu = "\uE7FC";
    public const string Curve = "\uE9D2";
    public const string History = "\uE81C";
    public const string Refresh = "\uE72C";
    public const string Undo = "\uE7A7";
    public const string Check = "\uE73E";
    public const string Warning = "\uE7BA";
    public const string ChevronDown = "\uE70D";
    public const string Minimize = "\uE921";
    public const string Maximize = "\uE922";
    public const string Restore = "\uE923";
    public const string Close = "\uE8BB";
    public const string Blocked = "\uE733";
    public const string Moon = "\uE708";
    public const string Personalize = "\uE771";
    public const string Sync = "\uE895";
    public const string Power = "\uE7E8";
    public const string Folder = "\uE838";
    public const string Photo = "\uE91B";
    public const string Home = "\uE80F";
    public const string Info = "\uE946";
}

/// <summary>Pick one of a few: one rounded bar with equal parts, the picked one in the gradient.</summary>
public sealed class DmSegmented : Border
{
    private readonly List<Border> _parts = [];

    public int SelectedIndex { get; private set; }

    public event Action<int>? SelectionChanged;

    public DmSegmented(IReadOnlyList<string> labels, int selectedIndex, double partWidth = 0, bool compact = false)
    {
        SelectedIndex = selectedIndex;
        CornerRadius = new CornerRadius(10);
        Background = Theme.Inset;
        BorderBrush = Theme.Line2;
        BorderThickness = new Thickness(1);
        Padding = new Thickness(2);
        Height = compact ? 28 : 32;
        VerticalAlignment = VerticalAlignment.Center;
        var grid = new UniformGrid { Rows = 1, Columns = labels.Count };
        for (var i = 0; i < labels.Count; i++)
        {
            var index = i;
            var part = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 0, 12, 0),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = labels[i],
                    FontSize = Theme.DetailSize,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            if (partWidth > 0)
            {
                part.MinWidth = partWidth;
            }

            part.MouseEnter += (_, _) => { if (index != SelectedIndex) part.Background = Theme.Hover; };
            part.MouseLeave += (_, _) => { if (index != SelectedIndex) part.Background = Brushes.Transparent; };
            part.MouseLeftButtonDown += (_, _) => { if (index != SelectedIndex) part.Background = Theme.Pressed; };
            void Pick()
            {
                if (index != SelectedIndex)
                {
                    Select(index);
                    SelectionChanged?.Invoke(index);
                }
            }
            part.MouseLeftButtonUp += (_, _) => Pick();
            Theme.Keyboard(part, Pick, 8);
            _parts.Add(part);
            grid.Children.Add(part);
        }

        Child = grid;
        Render();
    }

    /// <summary>Shows <paramref name="index"/> as picked without raising <see cref="SelectionChanged"/>.</summary>
    public void Select(int index)
    {
        SelectedIndex = index;
        Render();
    }

    private void Render()
    {
        for (var i = 0; i < _parts.Count; i++)
        {
            var picked = i == SelectedIndex;
            _parts[i].Background = picked ? Theme.Grad : Brushes.Transparent;
            var label = (TextBlock)_parts[i].Child;
            label.Foreground = picked ? Theme.Ink : Theme.Dim;
            label.FontWeight = picked ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}

/// <summary>A drop-down: radius 10, inset fill, the edge turns to the accent while it is open.</summary>
public sealed class DmDropdown : Border
{
    private readonly TextBlock _label;
    private readonly Popup _popup;
    private readonly StackPanel _list;
    private readonly List<string> _items;

    public int SelectedIndex { get; private set; }

    public event Action<int>? SelectionChanged;

    public DmDropdown(IEnumerable<string> items, int selectedIndex, double minWidth = 110)
    {
        _items = items.ToList();
        SelectedIndex = Math.Clamp(selectedIndex, 0, Math.Max(_items.Count - 1, 0));

        Background = Theme.Inset;
        BorderBrush = Theme.Line2;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(10);
        Padding = new Thickness(12, 0, 10, 0);
        Height = 32;
        Cursor = Cursors.Hand;
        MinWidth = minWidth;
        VerticalAlignment = VerticalAlignment.Center;

        var content = new DockPanel { LastChildFill = false, VerticalAlignment = VerticalAlignment.Center };
        _label = new TextBlock { Text = Current, Foreground = Theme.Text, FontSize = Theme.BodySize, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_label, Dock.Left);
        content.Children.Add(_label);
        var chevron = Theme.Icon(Glyph.ChevronDown, 11, Theme.Dim);
        chevron.Margin = new Thickness(12, 1, 0, 0);
        DockPanel.SetDock(chevron, Dock.Right);
        content.Children.Add(chevron);
        Child = content;

        _list = new StackPanel { Margin = new Thickness(4) };
        // The list (design guide): radius 8, the raised colour, the strong line and a soft shadow; the margin leaves
        // room for the shadow, and the offset keeps the list under the field.
        var listBox = new Border
        {
            Background = Theme.Raised,
            BorderBrush = Theme.Line2,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = _list,
            MinWidth = minWidth,
            Margin = new Thickness(16, 4, 16, 24),
            Effect = Theme.MenuShadow(),
        };
        _popup = new Popup
        {
            PlacementTarget = this,
            Placement = PlacementMode.Bottom,
            HorizontalOffset = -16,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = listBox,
        };
        _popup.Opened += (_, _) => Theme.Appear(listBox, slide: true);
        _popup.Opened += (_, _) => BorderBrush = Theme.Accent;
        _popup.Closed += (_, _) => BorderBrush = Theme.Line2;
        RebuildList();
        MouseLeftButtonUp += (_, _) => _popup.IsOpen = !_popup.IsOpen;
        // Keyboard (design guide): Enter or Space opens the list on the current choice, the arrows and Tab move through it,
        // and Esc closes it and puts focus back on the drop-down.
        Theme.Keyboard(this, () => _popup.IsOpen = !_popup.IsOpen, CornerRadius.TopLeft);
        _popup.Opened += (_, _) => { if (IsKeyboardFocused) Dispatcher.BeginInvoke(() => _selectedRow?.Focus()); };
        _popup.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            _popup.IsOpen = false;
            Focus();
        };
    }

    private Border? _selectedRow;

    private string Current => _items.Count > 0 ? _items[SelectedIndex] : "";

    /// <summary>Shows <paramref name="index"/> as the choice without raising <see cref="SelectionChanged"/> (settings changed elsewhere).</summary>
    public void Select(int index)
    {
        index = Math.Clamp(index, 0, Math.Max(_items.Count - 1, 0));
        if (index != SelectedIndex)
        {
            SelectedIndex = index;
            _label.Text = Current;
            RebuildList();
        }
    }

    private void RebuildList()
    {
        _list.Children.Clear();
        _selectedRow = null;
        for (var i = 0; i < _items.Count; i++)
        {
            var index = i;
            var picked = i == SelectedIndex;
            var row = new Border
            {
                Padding = new Thickness(10, 7, 10, 7),
                CornerRadius = new CornerRadius(7),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                Child = new TextBlock
                {
                    Text = _items[i],
                    Foreground = picked ? Theme.Accent : Theme.Text,
                    FontWeight = picked ? FontWeights.SemiBold : FontWeights.Normal,
                    FontSize = Theme.BodySize,
                },
            };
            row.MouseEnter += (_, _) => row.Background = Theme.Hover;
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonDown += (_, _) => row.Background = Theme.Pressed;
            void Pick()
            {
                var keyboard = row.IsKeyboardFocused;
                _popup.IsOpen = false;
                if (keyboard) Focus();
                if (SelectedIndex != index)
                {
                    SelectedIndex = index;
                    _label.Text = Current;
                    RebuildList();
                    SelectionChanged?.Invoke(index);
                }
            }
            row.MouseLeftButtonUp += (_, _) => Pick();
            Theme.Keyboard(row, Pick, 7);
            if (index == SelectedIndex) _selectedRow = row;
            _list.Children.Add(row);
        }
    }
}

/// <summary>A text field: radius 10, inset fill, the edge turns to the accent on focus.</summary>
public sealed class DmField : Border
{
    public TextBox Box { get; }

    public DmField(bool readOnly = false)
    {
        Box = new TextBox
        {
            IsReadOnly = readOnly,
            FontSize = Theme.BodySize,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = readOnly ? Theme.Dim : Theme.Text,
            CaretBrush = Theme.Text,
            SelectionBrush = Theme.Accent,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
        };
        Background = Theme.Inset;
        BorderBrush = Theme.Line2;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(10);
        Padding = new Thickness(10, 0, 10, 0);
        Height = 32;
        VerticalAlignment = VerticalAlignment.Center;
        Child = Box;
        Box.GotKeyboardFocus += (_, _) => BorderBrush = Theme.Accent;
        Box.LostKeyboardFocus += (_, _) => BorderBrush = Theme.Line2;
    }
}

/// <summary>Slider: a line-coloured track, gradient fill, draggable thumb, step snapping. Width 0 stretches.</summary>
public sealed class DmSlider : Grid
{
    private readonly Border _fill;
    private readonly Border _thumb;
    private double _value;

    public double Minimum { get; }
    public double Maximum { get; }
    public double Step { get; }

    public event Action<double>? ValueChanged;

    public DmSlider(double minimum, double maximum, double value, double width, double step = 5)
    {
        Minimum = minimum;
        Maximum = maximum;
        Step = step;
        if (width > 0)
        {
            Width = width;
        }

        Height = 32;
        Background = Brushes.Transparent; // hit-test the whole strip
        VerticalAlignment = VerticalAlignment.Center;
        Cursor = Cursors.Hand;

        var track = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = Theme.Line,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _fill = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = Theme.Grad,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        _thumb = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = Brushes.White,
            BorderBrush = Theme.Line2,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        Children.Add(track);
        Children.Add(_fill);
        Children.Add(_thumb);

        _value = Math.Clamp(value, minimum, maximum);
        SizeChanged += (_, _) => Render();
        MouseLeftButtonDown += (_, e) => { CaptureMouse(); SetFromPosition(e.GetPosition(this).X); };
        MouseMove += (_, e) =>
        {
            if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
            {
                SetFromPosition(e.GetPosition(this).X);
            }
        };
        MouseLeftButtonUp += (_, _) => ReleaseMouseCapture();
        // Keyboard (design guide): Tab reaches it, the arrows move it a step, Home and End to the ends.
        Focusable = true;
        FocusVisualStyle = Theme.FocusRing(6);
        KeyDown += (_, e) =>
        {
            var to = e.Key switch
            {
                Key.Left or Key.Down => _value - Step,
                Key.Right or Key.Up => _value + Step,
                Key.Home => Minimum,
                Key.End => Maximum,
                _ => double.NaN,
            };
            if (double.IsNaN(to)) return;
            e.Handled = true;
            to = Math.Clamp(to, Minimum, Maximum);
            if (Math.Abs(to - _value) < 0.001) return;
            _value = to;
            Render();
            ValueChanged?.Invoke(_value);
        };
    }

    public double Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(value, Minimum, Maximum);
            Render();
        }
    }

    public bool Enabled
    {
        set
        {
            IsHitTestVisible = value;
            Focusable = value;
            Opacity = value ? 1.0 : 0.4;   // disabled: 40 % (design guide)
        }
    }

    private void SetFromPosition(double x)
    {
        var fraction = Math.Clamp(x / Math.Max(ActualWidth, 1), 0, 1);
        var raw = Minimum + fraction * (Maximum - Minimum);
        var snapped = Math.Clamp(Math.Round(raw / Step) * Step, Minimum, Maximum);
        if (Math.Abs(snapped - _value) > 0.001)
        {
            _value = snapped;
            Render();
            ValueChanged?.Invoke(_value);
        }
    }

    private void Render()
    {
        if (ActualWidth <= 0)
        {
            return;
        }

        var fraction = (Maximum - Minimum) <= 0 ? 0 : (_value - Minimum) / (Maximum - Minimum);
        var thumbSize = _thumb.Width;
        _fill.Width = Math.Max(fraction * ActualWidth, 0);
        _thumb.Margin = new Thickness(
            Math.Clamp(fraction * ActualWidth - thumbSize / 2, 0, Math.Max(ActualWidth - thumbSize, 0)), 0, 0, 0);
    }
}

/// <summary>
/// Hosts a page so it never scrolls (DESIGN.md: one screen, no scrolling): the page gets the whole space, and when its
/// content needs more height than the window has, it is laid out wider and shrunk until it fits. With
/// <see cref="Horizontal"/> it does the same for width (the header on a narrow window).
/// </summary>
public sealed class FitPanel : Decorator
{
    private const double MinScale = 0.4;
    private double _scale = 1;

    public bool Horizontal { get; init; }

    protected override Size MeasureOverride(Size available)
    {
        if (Child is null)
        {
            return default;
        }

        if (double.IsInfinity(available.Width) || (!Horizontal && double.IsInfinity(available.Height)))
        {
            _scale = 1;
            Child.Measure(available);
            return Child.DesiredSize;
        }

        // The fitting direction is always measured unbounded, so the child's desired size is its natural size:
        // when its content grows later, its desired size changes and this panel is measured again.
        var scale = 1.0;
        MeasureAt(available, scale);
        for (var i = 0; i < 5; i++)
        {
            var need = (Horizontal ? Child.DesiredSize.Width : Child.DesiredSize.Height) * scale;
            var room = Horizontal ? available.Width : available.Height;
            if (need <= room + 0.5 || scale <= MinScale)
            {
                break;
            }

            scale = Math.Max(scale * room / need, MinScale);
            MeasureAt(available, scale);
        }

        _scale = scale;
        return Horizontal ? new Size(available.Width, Child.DesiredSize.Height * scale) : available;
    }

    private void MeasureAt(Size available, double scale) =>
        Child!.Measure(Horizontal
            ? new Size(double.PositiveInfinity, available.Height / scale)
            : new Size(available.Width / scale, double.PositiveInfinity));

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is { } child)
        {
            if (child.RenderTransform is not ScaleTransform current || Math.Abs(current.ScaleX - _scale) > 0.0001)
            {
                child.RenderTransform = _scale < 1 ? new ScaleTransform(_scale, _scale) : new ScaleTransform(1, 1);
            }

            child.Arrange(new Rect(0, 0, finalSize.Width / _scale, finalSize.Height / _scale));
        }

        return finalSize;
    }
}

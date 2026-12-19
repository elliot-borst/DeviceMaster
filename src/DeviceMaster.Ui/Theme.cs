using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace DeviceMaster.Ui;

/// <summary>Dark theme shared with StarMaster: palette, card shells, buttons, dropdowns, sliders.</summary>
public static class Theme
{
    public static SolidColorBrush B(string hex)
    {
        hex = hex.TrimStart('#');
        var brush = new SolidColorBrush(Color.FromRgb(
            Convert.ToByte(hex[..2], 16), Convert.ToByte(hex.Substring(2, 2), 16), Convert.ToByte(hex.Substring(4, 2), 16)));
        brush.Freeze();
        return brush;
    }

    // "Thermal" palette: cool steel neutrals, signal-orange accent, and a cold-blue -> hot-orange
    // gradient that matches the app icon (make_icon.py) and the headless web dashboard.
    public static readonly Brush Bg = B("#0f1115");
    public static readonly Brush Card = B("#171a20");
    public static readonly Brush Card2 = B("#1d2129");
    public static readonly Brush Line = B("#2a2f39");
    public static readonly Brush Line2 = B("#3c4351");
    public static readonly Brush Text = B("#eceef2");
    public static readonly Brush Dim = B("#a0a6b3");
    public static readonly Brush Faint = B("#6b7180");
    public static readonly Brush Accent = B("#ff7a45");
    public static readonly Brush Accent2 = B("#ffb08f");

    /// <summary>The gradient's cold end — for "running normally / idle" states next to the hot accent.</summary>
    public static readonly Brush Cool = B("#4f8cff");
    public static readonly Brush Good = B("#34d399");
    public static readonly Brush Warn = B("#fbbf24");
    public static readonly Brush Danger = B("#ef4444");
    public static readonly Brush Ink = B("#2a0e02");
    public static readonly Brush Inset = B("#0c0e12");
    public static readonly Brush TileBg = B("#1a1e26");
    public static readonly FontFamily Mono = new("Consolas");

    public static LinearGradientBrush AccentGrad()
    {
        // cold -> hot, through magenta so the middle doesn't go grey (same stops as the icon)
        var stops = new GradientStopCollection
        {
            new GradientStop(Color.FromRgb(0x4f, 0x8c, 0xff), 0),
            new GradientStop(Color.FromRgb(0xd0, 0x6c, 0xd8), 0.5),
            new GradientStop(Color.FromRgb(0xff, 0x7a, 0x45), 1),
        };
        var gradient = new LinearGradientBrush(stops, 0);
        gradient.Freeze();
        return gradient;
    }

    public static Border Btn(string text, bool primary, Action onClick)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = primary ? Ink : Text,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var button = new Border
        {
            Background = primary ? AccentGrad() : Card2,
            BorderBrush = primary ? Brushes.Transparent : Line2,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(13, 8, 13, 8),
            Cursor = Cursors.Hand,
            Child = label,
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.MouseLeftButtonUp += (_, _) => onClick();
        button.MouseEnter += (_, _) => button.Opacity = 0.85;
        button.MouseLeave += (_, _) => button.Opacity = 1.0;
        return button;
    }

    public static Border CardShell(string icon, string title, string subtitle, out StackPanel body, out DockPanel head)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(15),
            Background = Card,
            BorderBrush = Line,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(20, 18, 20, 18),
            VerticalAlignment = VerticalAlignment.Top,
        };
        var stack = new StackPanel();
        head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 15) };
        var tile = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(10),
            Background = TileBg,
            BorderBrush = Line2,
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = icon,
                FontSize = 16,
                Foreground = Accent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        DockPanel.SetDock(tile, Dock.Left);
        head.Children.Add(tile);
        var titles = new StackPanel { Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = title, Foreground = Text, FontSize = 15.5, FontWeight = FontWeights.SemiBold });
        titles.Children.Add(new TextBlock { Text = subtitle, Foreground = Faint, FontSize = 11.5 });
        DockPanel.SetDock(titles, Dock.Left);
        head.Children.Add(titles);
        stack.Children.Add(head);
        card.Child = stack;
        body = stack;
        return card;
    }

    public static StackPanel StatusBadge(string text, Brush color, out Border dot, out TextBlock label)
    {
        var badge = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        dot = new Border
        {
            Width = 9,
            Height = 9,
            CornerRadius = new CornerRadius(5),
            Background = color,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0),
        };
        label = new TextBlock { Text = text, Foreground = color, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        badge.Children.Add(dot);
        badge.Children.Add(label);
        return badge;
    }

    public static Border InsetRow(UIElement child) => new()
    {
        Margin = new Thickness(0, 0, 0, 7),
        Padding = new Thickness(12, 8, 12, 8),
        CornerRadius = new CornerRadius(10),
        Background = Inset,
        BorderBrush = Line,
        BorderThickness = new Thickness(1),
        Child = child,
    };

    public static TextBlock SmallLabel(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = Dim,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 8, 0),
    };

    /// <summary>StarMaster-style toggle switch (gradient track when on).</summary>
    public static Border Toggle(bool initial, Action<bool> changed)
    {
        var state = initial;
        var knob = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            Background = Text,
            Margin = new Thickness(3),
            HorizontalAlignment = initial ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        };
        var track = new Border
        {
            Width = 40,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Background = initial ? AccentGrad() : Line2,
            Child = knob,
        };
        track.MouseLeftButtonUp += (_, _) =>
        {
            state = !state;
            track.Background = state ? (Brush)AccentGrad() : Line2;
            knob.HorizontalAlignment = state ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            changed(state);
        };
        return track;
    }

    /// <summary>Slim dark scrollbar (the WPF default is light and clashes with the theme).</summary>
    public static Style DarkScrollBarStyle()
    {
        const string xaml = """
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                   TargetType="ScrollBar">
              <Setter Property="Background" Value="Transparent"/>
              <Setter Property="Width" Value="9"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="ScrollBar">
                    <Grid Background="Transparent">
                      <Track Name="PART_Track" IsDirectionReversed="True">
                        <Track.DecreaseRepeatButton>
                          <RepeatButton Command="ScrollBar.PageUpCommand" Opacity="0" Focusable="False"/>
                        </Track.DecreaseRepeatButton>
                        <Track.Thumb>
                          <Thumb>
                            <Thumb.Template>
                              <ControlTemplate TargetType="Thumb">
                                <Border Background="#323c5e" CornerRadius="4" Margin="2,1,1,1"/>
                              </ControlTemplate>
                            </Thumb.Template>
                          </Thumb>
                        </Track.Thumb>
                        <Track.IncreaseRepeatButton>
                          <RepeatButton Command="ScrollBar.PageDownCommand" Opacity="0" Focusable="False"/>
                        </Track.IncreaseRepeatButton>
                      </Track>
                    </Grid>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
              <Style.Triggers>
                <Trigger Property="Orientation" Value="Horizontal">
                  <Setter Property="Height" Value="9"/>
                  <Setter Property="Width" Value="Auto"/>
                </Trigger>
              </Style.Triggers>
            </Style>
            """;
        return (Style)System.Windows.Markup.XamlReader.Parse(xaml);
    }
}

/// <summary>Popup-based dropdown styled like StarMaster's (native ComboBox can't be themed from code).</summary>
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

        Background = Theme.Bg;
        BorderBrush = Theme.Line2;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(11, 7, 9, 7);
        Cursor = Cursors.Hand;
        MinWidth = minWidth;
        VerticalAlignment = VerticalAlignment.Center;

        var content = new DockPanel { LastChildFill = false };
        _label = new TextBlock { Text = Current, Foreground = Theme.Text, FontSize = 12.5 };
        DockPanel.SetDock(_label, Dock.Left);
        content.Children.Add(_label);
        var chevron = new TextBlock { Text = " ▾", Foreground = Theme.Faint, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(chevron, Dock.Right);
        content.Children.Add(chevron);
        Child = content;

        _list = new StackPanel();
        _popup = new Popup
        {
            PlacementTarget = this,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = new Border
            {
                Background = Theme.Card2,
                BorderBrush = Theme.Line2,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Child = _list,
                MinWidth = minWidth,
                Margin = new Thickness(0, 3, 0, 0),
            },
        };
        RebuildList();
        MouseLeftButtonUp += (_, _) => _popup.IsOpen = !_popup.IsOpen;
    }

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
        for (var i = 0; i < _items.Count; i++)
        {
            var index = i;
            var row = new Border
            {
                Padding = new Thickness(11, 7, 11, 7),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                Child = new TextBlock
                {
                    Text = _items[i],
                    Foreground = i == SelectedIndex ? Theme.Accent2 : Theme.Text,
                    FontSize = 12.5,
                },
            };
            row.MouseEnter += (_, _) => row.Background = Theme.TileBg;
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (_, _) =>
            {
                _popup.IsOpen = false;
                if (SelectedIndex != index)
                {
                    SelectedIndex = index;
                    _label.Text = Current;
                    RebuildList();
                    SelectionChanged?.Invoke(index);
                }
            };
            _list.Children.Add(row);
        }
    }
}

/// <summary>Minimal themed slider: inset track, gradient fill, draggable thumb, step snapping.</summary>
public sealed class DmSlider : Grid
{
    private readonly Border _track;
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
        Width = width;
        Height = 34;
        Background = Brushes.Transparent; // hit-test the whole strip
        VerticalAlignment = VerticalAlignment.Center;

        _track = new Border
        {
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Background = Theme.Inset,
            BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _fill = new Border
        {
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Background = Theme.AccentGrad(),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        _thumb = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Background = Theme.Text,
            BorderBrush = Theme.Line2,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        Children.Add(_track);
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
            Opacity = value ? 1.0 : 0.45;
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

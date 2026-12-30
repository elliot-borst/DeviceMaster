using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DeviceMaster.Ui;

/// <summary>
/// A dialog (design guide, Messages), never Windows' plain message box: only when the person has to decide before
/// anything goes on. It sits inside the window over the page dimmed with black at 50 %: the raised colour, the strong
/// line, the menu shadow, radius 15 and padding 24, at most 420 wide. The title asks the question, the text says what
/// will happen; the action is on the left and Cancel on the right, equally wide. The action says what it does. When
/// it destroys something it is solid red and the focus starts on Cancel. Esc or a click outside is Cancel.
/// </summary>
public static class Dialog
{
    public const double TitleSize = 20;
    private static readonly SolidColorBrush Scrim = MakeScrim();

    /// <summary>Asks; true when the action was chosen. With no window to show it in, the answer is Cancel.</summary>
    public static Task<bool> Ask(string title, string text, string action, bool destroy)
    {
        var done = new TaskCompletionSource<bool>();
        if (Application.Current?.MainWindow?.Content is not Grid root)
        {
            done.SetResult(false);
            return done.Task;
        }

        var back = System.Windows.Input.Keyboard.FocusedElement;
        var scrim = new Grid { Background = Scrim };
        Grid.SetRowSpan(scrim, Math.Max(1, root.RowDefinitions.Count));
        Grid.SetColumnSpan(scrim, Math.Max(1, root.ColumnDefinitions.Count));
        Panel.SetZIndex(scrim, 1000);

        void Finish(bool chosen)
        {
            if (!root.Children.Contains(scrim)) return;
            root.Children.Remove(scrim);
            back?.Focus();
            done.TrySetResult(chosen);
        }

        var heading = new TextBlock
        {
            Text = title,
            FontSize = TitleSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        AutomationProperties.SetLiveSetting(heading, AutomationLiveSetting.Assertive);
        var body = new StackPanel();
        body.Children.Add(heading);
        body.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = Theme.BodySize,
            Foreground = Theme.Dim,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 20),
        });

        var go = destroy ? DestroyButton(action, () => Finish(true)) : Theme.Btn(action, true, () => Finish(true));
        var cancel = Theme.Btn("Cancel", false, () => Finish(false));
        var buttons = new Grid();
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        go.Margin = new Thickness(0, 0, 5, 0);
        cancel.Margin = new Thickness(5, 0, 0, 0);
        Grid.SetColumn(cancel, 1);
        buttons.Children.Add(go);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);

        var box = new Border
        {
            Background = Theme.Raised,
            BorderBrush = Theme.Line2,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(24),
            MaxWidth = 420,
            MinWidth = 300,
            Margin = new Thickness(16),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Effect = Theme.MenuShadow(),
            Child = body,
        };
        AutomationProperties.SetName(box, title);
        KeyboardNavigation.SetTabNavigation(box, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(box, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetTabNavigation(scrim, KeyboardNavigationMode.Cycle);
        scrim.Children.Add(box);

        // modal: Esc cancels, a click on the dimmed page cancels, and nothing behind it can be reached
        scrim.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Finish(false);
        };
        scrim.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource == scrim) Finish(false);
        };

        root.Children.Add(scrim);
        Theme.Appear(box, slide: false);
        var first = destroy ? cancel : go;
        scrim.Dispatcher.BeginInvoke(() => System.Windows.Input.Keyboard.Focus(first), System.Windows.Threading.DispatcherPriority.Input);
        return done.Task;
    }

    /// <summary>The destroy action: solid red with white text, the same size and shape as <see cref="Theme.Btn"/>.</summary>
    private static Border DestroyButton(string text, Action onClick)
    {
        var button = new Border
        {
            Background = Theme.SolidRed,
            BorderBrush = Theme.SolidRed,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0),
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = text,
                FontSize = Theme.BodySize,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.OnSolidRed,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            },
        };
        AutomationProperties.SetName(button, text);
        button.MouseLeftButtonUp += (_, _) => onClick();
        Theme.Keyboard(button, onClick, 10);
        return button;
    }

    private static SolidColorBrush MakeScrim()
    {
        var brush = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0));
        brush.Freeze();
        return brush;
    }
}

using System.Drawing;
using System.Drawing.Drawing2D;
using WinForms = System.Windows.Forms;

namespace DeviceMaster.Ui;

/// <summary>
/// Draws the tray menu like the app's own menus (design guide): the raised colour with the strong line, rows at 14 px
/// with radius 7 and the hover colour, separators in the line colour. The colours are read from <see cref="Theme"/>
/// each time the menu opens, so it follows light and dark.
/// </summary>
internal sealed class TrayMenuRenderer : WinForms.ToolStripRenderer
{
    // 14 px at 96 DPI; WinForms scales it with the screen
    private static readonly Font MenuFont = new("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Point);

    private static Color C(System.Windows.Media.SolidColorBrush brush) =>
        Color.FromArgb(brush.Color.A, brush.Color.R, brush.Color.G, brush.Color.B);

    /// <summary>Sets the fonts, colours and row heights before the menu shows.</summary>
    public static void Style(WinForms.ContextMenuStrip menu)
    {
        menu.BackColor = C(Theme.Raised);
        foreach (WinForms.ToolStripItem item in menu.Items)
        {
            item.Font = MenuFont;
            item.ForeColor = C(Theme.Text);
            if (item is WinForms.ToolStripMenuItem)
            {
                item.Padding = new WinForms.Padding(6, 7, 24, 7);
                item.AutoSize = true;
            }
        }
    }

    protected override void OnRenderToolStripBackground(WinForms.ToolStripRenderEventArgs e)
    {
        using var back = new SolidBrush(C(Theme.Raised));
        e.Graphics.FillRectangle(back, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(WinForms.ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(C(Theme.Line2));
        var r = e.AffectedBounds;
        e.Graphics.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
    }

    protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled)
        {
            return;
        }

        var bounds = new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Rounded(bounds, 7);
        using var hover = new SolidBrush(C(Theme.Hover));
        e.Graphics.FillPath(hover, path);
    }

    protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = C(Theme.Text);
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(C(Theme.Line));
        var y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

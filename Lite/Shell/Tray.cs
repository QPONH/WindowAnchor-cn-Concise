using System.Drawing;
using System.Windows.Forms;

namespace WindowAnchor.Shell;

internal sealed class Tray : IDisposable
{
    private static Icon LoadIcon()
    {
        var path = new Uri("pack://application:,,,/Resources/windowanchor.ico");
        using var stream = System.Windows.Application.GetResourceStream(path)?.Stream;
        if (stream == null) return (Icon)SystemIcons.Application.Clone();
        using var image = new Icon(stream, SystemInformation.SmallIconSize);
        return (Icon)image.Clone();
    }

    private readonly Icon icon = LoadIcon();
    private readonly ContextMenuStrip menu = new() { ShowImageMargin = false };
    private readonly NotifyIcon notify;

    internal Tray(Action open, Action exit)
    {
        menu.Items.Add("打开 WindowAnchor", null, (_, _) => open());
        menu.Items.Add("退出程序", null, (_, _) => exit());
        notify = new NotifyIcon
        {
            Icon = icon,
            Text = "WindowAnchor · 虚拟桌面",
            ContextMenuStrip = menu,
            Visible = true
        };
        notify.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) open(); };
    }

    internal void Busy(bool working) =>
        notify.Text = working ? "WindowAnchor · 正在整理窗口" : "WindowAnchor · 虚拟桌面";

    internal void SetDark(bool dark)
    {
        menu.BackColor = dark ? Color.FromArgb(34, 47, 61) : Color.White;
        menu.ForeColor = dark ? Color.WhiteSmoke : Color.FromArgb(20, 40, 61);
        menu.Renderer = new MenuRenderer(dark);
        foreach (ToolStripItem item in menu.Items) item.ForeColor = menu.ForeColor;
    }

    private sealed class MenuRenderer(bool dark) : ToolStripProfessionalRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            => e.Graphics.Clear(e.ToolStrip.BackColor);

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected) return;
            using var brush = new SolidBrush(dark ? Color.FromArgb(47, 77, 82) : Color.FromArgb(218, 239, 235));
            e.Graphics.FillRectangle(brush, 0, 0, e.Item.Width, e.Item.Height);
        }
    }

    public void Dispose()
    {
        notify.Visible = false;
        notify.Dispose();
        menu.Dispose();
        icon.Dispose();
    }
}

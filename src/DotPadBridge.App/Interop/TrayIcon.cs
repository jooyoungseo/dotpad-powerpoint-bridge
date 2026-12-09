using System.Windows.Forms;
using DotPadBridge.Core.Localization;

namespace DotPadBridge.App.Interop;

/// <summary>
/// Notification-area icon (Win+B, arrow keys, then Enter, Shift+F10 or the Applications key).
/// It is one entry point among three, never the only one. No balloon or toast is used: toast
/// notifications can be disabled system-wide and would then fail silently.
/// The menu is written in the interface language; its access keys (O, D, X) are the same in
/// English and Korean.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _open;
    private readonly ToolStripMenuItem _disconnect;
    private readonly ToolStripMenuItem _exit;

    public TrayIcon(Action open, Action disconnect, Action exit, UiLanguage language)
    {
        _open = new ToolStripMenuItem(string.Empty, null, (_, _) => open());
        _disconnect = new ToolStripMenuItem(string.Empty, null, (_, _) => disconnect());
        _exit = new ToolStripMenuItem(string.Empty, null, (_, _) => exit());
        var menu = new ContextMenuStrip();
        menu.Items.Add(_open);
        menu.Items.Add(_disconnect);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_exit);
        SetLanguage(language);
        _icon = new NotifyIcon
        {
            Text = "DotPad PowerPoint Bridge",
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                open();
            }
        };
    }

    /// <summary>Rewrites the menu in <paramref name="language"/> (call on the UI thread).</summary>
    public void SetLanguage(UiLanguage language)
    {
        _open.Text = UiText.Get(TextId.TrayOpen, language);
        _disconnect.Text = UiText.Get(TextId.TrayDisconnect, language);
        _exit.Text = UiText.Get(TextId.TrayExit, language);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

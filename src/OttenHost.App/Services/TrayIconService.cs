using System.Drawing;
using Forms = System.Windows.Forms;

namespace OttenHost.Services;

/// <summary>
/// System-tray icon and quick-action context menu for OttenHost.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ToolStripMenuItem _statusItem;
    private readonly Icon? _appIcon;
    private bool _disposed;

    public TrayIconService(
        Action onOpenRequested,
        Action onStartAllRequested,
        Action onStopAllRequested,
        Action onExitRequested)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
                _appIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
        }
        catch
        {
            // Fallback handled below
        }

        var menu = new Forms.ContextMenuStrip();
        var openItem = new Forms.ToolStripMenuItem("OttenHost öffnen")
        {
            Font = new Font(menu.Font, FontStyle.Bold)
        };
        openItem.Click += (_, _) => onOpenRequested();

        _statusItem = new Forms.ToolStripMenuItem("0 / 0 Server online")
        {
            Enabled = false
        };

        var startAllItem = new Forms.ToolStripMenuItem("Alle Server starten");
        startAllItem.Click += (_, _) => onStartAllRequested();

        var stopAllItem = new Forms.ToolStripMenuItem("Alle Server stoppen");
        stopAllItem.Click += (_, _) => onStopAllRequested();

        var exitItem = new Forms.ToolStripMenuItem("OttenHost beenden");
        exitItem.Click += (_, _) => onExitRequested();

        menu.Items.Add(openItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(_statusItem);
        menu.Items.Add(startAllItem);
        menu.Items.Add(stopAllItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _appIcon ?? SystemIcons.Application,
            Text = "OttenHost – 0 / 0 Server online",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => onOpenRequested();
    }

    public void UpdateStatus(int onlineCount, int totalCount)
    {
        if (_disposed)
            return;

        var summary = $"{onlineCount} / {totalCount} Server online";
        _statusItem.Text = summary;
        var tooltip = $"OttenHost – {summary}";
        _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
    }

    public void ShowBalloon(string title, string text)
    {
        if (_disposed)
            return;

        _notifyIcon.ShowBalloonTip(2500, title, text, Forms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        _appIcon?.Dispose();
    }
}

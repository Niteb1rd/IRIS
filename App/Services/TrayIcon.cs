using System;
using System.Drawing;
using Forms = System.Windows.Forms;

namespace Iris.App.Services;

public sealed class TrayIcon : IDisposable
{
    private const string DefaultTooltip = "IRIS";
    private const int MaxTooltipLength = 63;
    private const int MaxBalloonLength = 200;

    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Forms.ToolStripMenuItem _disableOverlayItem;
    private bool _disposed;

    public TrayIcon(bool developer)
    {
        var settingsItem = new Forms.ToolStripMenuItem("Settings…");
        settingsItem.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);

        _disableOverlayItem = new Forms.ToolStripMenuItem("Disable Overlay");
        _disableOverlayItem.Click += (_, _) => ToggleOverlayRequested?.Invoke(this, EventArgs.Empty);

        var openLogItem = new Forms.ToolStripMenuItem("Open log");
        openLogItem.Click += (_, _) => OpenLogRequested?.Invoke(this, EventArgs.Empty);

        var openConfigItem = new Forms.ToolStripMenuItem("Open config location");
        openConfigItem.Click += (_, _) => OpenConfigLocationRequested?.Invoke(this, EventArgs.Empty);

        var quitItem = new Forms.ToolStripMenuItem("Quit");
        quitItem.Click += (_, _) => QuitRequested?.Invoke(this, EventArgs.Empty);

        _menu = new Forms.ContextMenuStrip();
        TrayMenuLook.Apply(_menu);
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(_disableOverlayItem);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(openLogItem);
        _menu.Items.Add(openConfigItem);
        if (developer)
        {
            var costRunItem = new Forms.ToolStripMenuItem("Start a cost run in the game (3 minutes)");
            costRunItem.Click += (_, _) => CostRunRequested?.Invoke(this, EventArgs.Empty);
            _menu.Items.Add(costRunItem);
        }
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(quitItem);
        _menu.Opened += (_, _) => KeepAboveTaskbar();

        _icon = new Forms.NotifyIcon
        {
            Icon = AppIcons.Tray,
            Text = DefaultTooltip,
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void KeepAboveTaskbar()
    {
        var bounds = _menu.Bounds;
        var area = Forms.Screen.FromPoint(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2)).WorkingArea;
        var x = Math.Max(area.Left, Math.Min(bounds.Left, area.Right - bounds.Width));
        var y = Math.Max(area.Top, Math.Min(bounds.Top, area.Bottom - bounds.Height));
        if (x != bounds.Left || y != bounds.Top)
            _menu.Location = new Point(x, y);
        NativeMethods.SetWindowPos(_menu.Handle, NativeMethods.HwndTopmost, 0, 0, 0, 0, NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
    }

    public event EventHandler? SettingsRequested;

    public event EventHandler? OpenLogRequested;

    public event EventHandler? OpenConfigLocationRequested;

    public event EventHandler? CostRunRequested;

    public event EventHandler? QuitRequested;

    public event EventHandler? ToggleOverlayRequested;

    public void SetOverlayDisabled(bool savedDisabled, bool disabled)
    {
        if (_disposed)
            return;
        _disableOverlayItem.Checked = savedDisabled;
        AppIcons.SetOverlayDisabled(disabled);
        _icon.Icon = AppIcons.Tray;
    }

    public void SetActivity(string? activity)
    {
        if (_disposed)
            return;
        SetTooltip(activity is null ? DefaultTooltip : DefaultTooltip + " - " + activity);
    }

    public void ShowBalloon(string text)
    {
        if (_disposed)
            return;
        var shown = text.Length <= MaxBalloonLength ? text : text.Substring(0, MaxBalloonLength - 2) + "..";
        _icon.ShowBalloonTip(8000, "IRIS", shown, Forms.ToolTipIcon.Info);
    }

    private void SetTooltip(string text)
    {
        _icon.Text = text.Length <= MaxTooltipLength ? text : text.Substring(0, MaxTooltipLength);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}

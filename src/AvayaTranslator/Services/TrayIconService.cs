using System.IO;
using System.Windows;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace AvayaTranslator.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Drawing.Icon _icon;
    private readonly WinForms.ToolStripMenuItem _openItem;
    private readonly WinForms.ToolStripMenuItem _settingsItem;
    private readonly WinForms.ToolStripMenuItem _checkUpdatesItem;
    private readonly WinForms.ToolStripMenuItem _exitItem;

    public event EventHandler? ToggleWindowRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? CheckUpdatesRequested;
    public event EventHandler? ExitRequested;

    public TrayIconService()
    {
        _icon = LoadAppIcon();

        var menu = new WinForms.ContextMenuStrip();
        _openItem = new WinForms.ToolStripMenuItem();
        _openItem.Click += (_, _) => ToggleWindowRequested?.Invoke(this, EventArgs.Empty);

        _settingsItem = new WinForms.ToolStripMenuItem();
        _settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke(this, EventArgs.Empty);

        _checkUpdatesItem = new WinForms.ToolStripMenuItem();
        _checkUpdatesItem.Click += (_, _) => CheckUpdatesRequested?.Invoke(this, EventArgs.Empty);

        _exitItem = new WinForms.ToolStripMenuItem();
        _exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        menu.Items.Add(_openItem);
        menu.Items.Add(_settingsItem);
        menu.Items.Add(_checkUpdatesItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_exitItem);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _icon,
            Text = "Avaya Translator",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                ToggleWindowRequested?.Invoke(this, EventArgs.Empty);
            }
        };

        RefreshLocalization();
        L.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        RefreshLocalization();
    }

    public void RefreshLocalization()
    {
        _openItem.Text = L.Get("Tray.ShowWindow");
        _settingsItem.Text = L.Get("Tray.Settings");
        _checkUpdatesItem.Text = L.Get("Tray.CheckUpdates");
        _exitItem.Text = L.Get("Tray.Exit");
    }

    public void ShowBalloonTip(string title, string text)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(2500, title, text, WinForms.ToolTipIcon.Info);
        }
        catch
        {
        }
    }

    private static Drawing.Icon LoadAppIcon()
    {
        try
        {
            var resourceInfo = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (resourceInfo?.Stream is not null)
            {
                using var ms = new MemoryStream();
                resourceInfo.Stream.CopyTo(ms);
                ms.Position = 0;
                return new Drawing.Icon(ms);
            }
        }
        catch
        {
        }

        return Drawing.SystemIcons.Application;
    }

    public void Dispose()
    {
        L.LanguageChanged -= OnLanguageChanged;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}

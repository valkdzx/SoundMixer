using System.Windows;
using Forms = System.Windows.Forms;

namespace SoundMixer;

public sealed class Tray : IDisposable
{
    private readonly Forms.NotifyIcon _icon;

    public Tray(MainWindow window)
    {
        System.Drawing.Icon icon;
        try
        {
            using var s = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"))!.Stream;
            icon = new System.Drawing.Icon(s, Forms.SystemInformation.SmallIconSize);
        }
        catch
        {
            icon = System.Drawing.SystemIcons.Application;
        }

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(Loc.T("Открыть SoundMixer"), null, (_, _) => window.ShowFromTray());
        menu.Items.Add(Loc.T("Остановить звук"), null, (_, _) => window.TrayStop());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Loc.T("Выход"), null, (_, _) => window.ExitApp());

        _icon = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = "SoundMixer",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) window.ShowFromTray();
        };
    }

    public void Balloon(string title, string text) => _icon.ShowBalloonTip(3000, title, text, Forms.ToolTipIcon.None);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "SoundMixer";

    private static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
                return k?.GetValue(Name) is string v && v.Contains(Path.GetFileName(Environment.ProcessPath ?? "SoundMixer.exe"), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool Set(bool on)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) k.SetValue(Name, Command);
            else k.DeleteValue(Name, false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

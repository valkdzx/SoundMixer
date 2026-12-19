using System.Windows;
using System.Windows.Threading;

namespace SoundMixer;

public partial class App : Application
{
    private const string MutexName = "SoundMixer_SingleInstance";
    public const string ShowEventName = "SoundMixer_Show";

    private Mutex? _mutex;


    public App()
    {
        _mutex = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                ev.Set();
            }
            catch
            {
            }
            Environment.Exit(0);
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandled;
        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;
        if (!e.Args.Contains("--tray")) window.Show();
        else window.PrerenderHidden();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mutex?.Dispose();
        base.OnExit(e);
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppConfig.Dir);
            File.AppendAllText(Path.Combine(AppConfig.Dir, "error.log"), $"{DateTime.Now:s} {e.Exception}\n\n");
        }
        catch
        {
        }
        MessageBox.Show(e.Exception.Message, "SoundMixer", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}

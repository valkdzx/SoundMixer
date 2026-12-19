using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using SoundMixer.Audio;
using NAudio.CoreAudioApi;

namespace SoundMixer;

public partial class FirstRun : UserControl
{
    private readonly MainWindow _host;
    private readonly FrameworkElement[] _pages;
    private int _page;
    private bool _busy;

    public event Action? Closed;

    public FirstRun(MainWindow host, int startPage = 0)
    {
        _host = host;
        InitializeComponent();
        _pages = new FrameworkElement[] { PageWelcome, PageMic, PageOut, PageGuide, PageDone };

        var mics = AudioEngine.CaptureDevices();
        MicPick.ItemsSource = mics;
        var installed = ApoInstaller.InstalledEndpoints();
        var defMic = AudioEngine.DefaultDeviceId(DataFlow.Capture);
        MicPick.SelectedItem = mics.FirstOrDefault(d => installed.Contains(ApoInstaller.EndpointKey(d.Id)))
                               ?? mics.FirstOrDefault(d => d.Id == defMic) ?? mics.FirstOrDefault();

        var outs = AudioEngine.RenderDevices();
        OutPick.ItemsSource = outs;
        var defOut = AudioEngine.DefaultDeviceId(DataFlow.Render);
        OutPick.SelectedItem = outs.FirstOrDefault(d => d.Id == host.Config.MonitorDeviceId)
                               ?? outs.FirstOrDefault(d => d.Id == defOut) ?? outs.FirstOrDefault();

        AutostartPick.IsChecked = Autostart.IsEnabled;
        TrayPick.IsChecked = host.Config.MinimizeToTray;

        UpdateApo();
        ShowPage(Math.Clamp(startPage, 0, _pages.Length - 1), animate: false);
        Loaded += (_, _) =>
        {
            Anim.To(this, OpacityProperty, 1, 200, from: 0);
            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
            Anim.To(CardScale, ScaleTransform.ScaleXProperty, 1, 300, from: 0.94, ease: ease);
            Anim.To(CardScale, ScaleTransform.ScaleYProperty, 1, 300, from: 0.94, ease: ease);
        };
    }

    private void ShowPage(int page, bool animate = true)
    {
        int dir = page > _page ? 1 : -1;
        _page = page;
        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;

        var accent = (Brush)FindResource("AccentFillColorDefaultBrush");
        var idle = (Brush)FindResource("ControlStrongFillColorDisabledBrush");
        for (int i = 0; i < Dots.Children.Count; i++)
        {
            var dot = (Rectangle)Dots.Children[i];
            dot.Fill = i <= page ? accent : idle;
            dot.Width = i == page ? 22 : 8;
        }

        BackButton.Visibility = page == 0 ? Visibility.Hidden : Visibility.Visible;
        NextButton.Content = page == 0 ? Loc.T("Начать") : page == _pages.Length - 1 ? Loc.T("Готово") : Loc.T("Далее");
        SkipLink.Visibility = page == _pages.Length - 1 ? Visibility.Hidden : Visibility.Visible;
        if (page == 1) UpdateApo();

        if (animate)
        {
            Anim.To(PagesShift, TranslateTransform.XProperty, 0, 260, from: 40 * dir, ease: new CubicEase { EasingMode = EasingMode.EaseOut });
            Anim.To(Pages, OpacityProperty, 1, 200, from: 0);
        }
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_page < _pages.Length - 1) ShowPage(_page + 1);
        else Finish();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _page == 0) return;
        ShowPage(_page - 1);
    }

    private void Skip_Click(object sender, MouseButtonEventArgs e)
    {
        if (_busy) return;
        Finish();
    }

    private void Finish()
    {
        _host.FinishFirstRun(AutostartPick.IsChecked == true, TrayPick.IsChecked == true);
        Anim.To(this, OpacityProperty, 0, 160, done: () => Closed?.Invoke());
    }

    private void MicPick_Changed(object sender, SelectionChangedEventArgs e) => UpdateApo();

    private void UpdateApo(string? message = null, bool error = false)
    {
        if (ApoTitle == null) return;
        var mic = MicPick.SelectedItem as AudioDevice;
        bool here = mic != null && ApoInstaller.IsInstalledOn(mic.Id);
        bool any = ApoInstaller.IsInstalledAnywhere;

        if (mic == null)
        {
            ApoDot.Fill = Brushes.Gray;
            ApoTitle.Text = Loc.T("Микрофон не найден");
            ApoText.Text = Loc.T("Подключите микрофон и откройте мастер снова.");
        }
        else if (here)
        {
            ApoDot.Fill = new SolidColorBrush(Color.FromRgb(0x6C, 0xCB, 0x5F));
            ApoTitle.Text = Loc.T("APO установлен");
            ApoText.Text = Loc.T("Звуки будут идти в этот микрофон.");
        }
        else
        {
            ApoDot.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x99, 0xA4));
            ApoTitle.Text = Loc.T("APO не установлен");
            ApoText.Text = any ? Loc.T("APO стоит на другом микрофоне. Можно поставить и на этот.") : Loc.T("Нажмите «Установить».");
        }
        if (message != null)
        {
            ApoText.Text = message;
            if (error) ApoDot.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x99, 0xA4));
        }

        ApoInstall.IsEnabled = mic != null && !_busy;
        ApoInstall.Content = here ? Loc.T("Переустановить") : Loc.T("Установить");
        ApoInstall.Appearance = here ? Wpf.Ui.Controls.ControlAppearance.Secondary : Wpf.Ui.Controls.ControlAppearance.Primary;
        ApoRemove.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        ApoRemove.IsEnabled = !_busy;
        ApoBusy.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        NextButton.IsEnabled = BackButton.IsEnabled = !_busy;
    }

    private async void ApoInstall_Click(object sender, RoutedEventArgs e)
    {
        if (MicPick.SelectedItem is not AudioDevice mic) return;
        await RunSetup(mic.Id, uninstall: false);
    }

    private async void ApoRemove_Click(object sender, RoutedEventArgs e)
    {
        await RunSetup(null, uninstall: true);
    }

    private async Task RunSetup(string? micId, bool uninstall)
    {
        _busy = true;
        UpdateApo(uninstall ? Loc.T("Удаляю APO...") : Loc.T("Устанавливаю APO. Подтвердите запрос Windows, звук пропадёт на пару секунд."));
        var (ok, msg) = await ApoInstaller.RunAsync(micId, uninstall);
        _busy = false;
        UpdateApo(ok ? null : msg, error: !ok);
        if (ok) _host.Toast(msg);
        await _host.RefreshMicsAsync();
    }

    private void OutPick_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (OutPick.SelectedItem is AudioDevice d) _host.SetMonitorDevice(d.Id);
    }

    private void TestSound_Click(object sender, RoutedEventArgs e) => _host.PlayTestSound();
}

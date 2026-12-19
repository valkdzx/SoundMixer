using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SoundMixer.Audio;

namespace SoundMixer;

public partial class SoundEditor : UserControl
{
    private readonly MainWindow _host;
    private readonly SoundItem _item;
    private readonly Clip _clip;
    private readonly DispatcherTimer _timer;
    private Clip? _preview;
    private long _previewStart;

    public event Action? Closed;

    public SoundEditor(MainWindow host, SoundItem item, Clip clip)
    {
        _host = host;
        _item = item;
        _clip = clip;
        InitializeComponent();
        SliderClick.Attach(GainSlider);
        SoundName.Text = item.Name;
        Wave.Source = clip;
        Wave.SelectionChanged += UpdateInfo;
        GainSlider.Value = 0;
        GainText.Text = Loc.T("0.0 дБ");
        UpdateInfo();
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
        _timer.Tick += (_, _) => UpdatePreview();
        Loaded += (_, _) =>
        {
            Anim.To(this, OpacityProperty, 1, 200, from: 0);
            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
            Anim.To(CardScale, ScaleTransform.ScaleXProperty, 1, 300, from: 0.94, ease: ease);
            Anim.To(CardScale, ScaleTransform.ScaleYProperty, 1, 300, from: 0.94, ease: ease);
            Focusable = true;
            Focus();
        };
        PreviewKeyDown += OnKey;
    }

    private float Gain => (float)Math.Pow(10, GainSlider.Value / 20);

    private static string Time(long frames)
    {
        double s = (double)frames / Audio.Clip.Rate;
        return $"{(int)(s / 60)}:{s % 60:00.00}";
    }

    private void UpdateInfo()
    {
        if (StartText == null) return;
        StartText.Text = Time(Wave.SelStart);
        EndText.Text = Time(Wave.SelEnd);
        LengthText.Text = Time(Wave.SelEnd - Wave.SelStart);
        float pk = ClipTools.Peak(_clip, Wave.SelStart, Wave.SelEnd) * Gain;
        PeakText.Text = pk <= 0 ? Loc.T("тишина") : Loc.F("{0:0.0} дБ", Math.Round(20 * Math.Log10(pk), 1) + 0.0).Replace("-0,0", "0,0").Replace("-0.0", "0.0");
        PeakText.Foreground = pk > 1f ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B))
                                      : (Brush)FindResource("TextFillColorPrimaryBrush");
        SaveButton.IsEnabled = Wave.SelEnd - Wave.SelStart > Audio.Clip.Rate / 100;
    }

    private void Gain_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (GainText == null) return;
        GainText.Text = Loc.F("{0}{1:0.0} дБ", (GainSlider.Value > 0 ? "+" : ""), GainSlider.Value);
        UpdateInfo();
    }

    private void Normalize_Click(object sender, RoutedEventArgs e)
    {
        float pk = ClipTools.Peak(_clip, Wave.SelStart, Wave.SelEnd);
        if (pk <= 0.0001f) return;
        GainSlider.Value = Math.Clamp(Math.Round((-1 - 20 * Math.Log10(pk)) * 2) / 2, GainSlider.Minimum, GainSlider.Maximum);
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (_preview != null)
        {
            StopPreview();
            return;
        }
        _previewStart = Wave.SelStart;
        _preview = ClipTools.Slice(_clip, Wave.SelStart, Wave.SelEnd, Gain, _item.Name);
        _host.Engine.Play(_preview, 0, noMic: true);
        if (!_host.Engine.SendToMonitor) _host.Toast(Loc.T("Наушники в плеере выключены: включите их, чтобы слышать прослушивание."));
        PreviewGlyph.Text = "\uF72B";
        PreviewText.Text = Loc.T("Остановить");
        _timer.Start();
    }

    private void UpdatePreview()
    {
        var engine = _host.Engine;
        if (_preview == null || engine.Current != _preview || !engine.IsPlaying)
        {
            StopPreview(stopEngine: false);
            return;
        }
        Wave.Playhead = _previewStart + (long)(engine.Position * Audio.Clip.Rate);
    }

    private void StopPreview(bool stopEngine = true)
    {
        if (stopEngine && _preview != null && _host.Engine.Current == _preview) _host.Engine.Stop();
        _preview = null;
        _timer.Stop();
        Wave.Playhead = -1;
        PreviewGlyph.Text = "\uF606";
        PreviewText.Text = Loc.T("Прослушать");
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        StopPreview();
        try
        {
            var result = ClipTools.Slice(_clip, Wave.SelStart, Wave.SelEnd, Gain, _item.Name);
            var path = ClipTools.UniquePath(Path.Combine(AppConfig.Dir, "Edited"), _item.Name, ".wav");
            ClipTools.SaveWav(result, path);
            _host.ApplyEdit(_item, path, result.Seconds);
            Close();
        }
        catch (Exception ex)
        {
            _host.Toast(Loc.F("Не удалось сохранить: {0}", ex.Message));
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Space)
        {
            Preview_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void Close()
    {
        StopPreview();
        Anim.To(this, OpacityProperty, 0, 150, done: () => Closed?.Invoke());
    }
}

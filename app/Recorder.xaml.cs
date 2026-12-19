using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using SoundMixer.Audio;

namespace SoundMixer;

public partial class Recorder : UserControl
{
    private readonly MainWindow _host;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _elapsed = new();
    private WasapiCapture? _capture;
    private WaveFileWriter? _writer;
    private readonly object _wlock = new();
    private string? _tempPath;
    private volatile float _peak;
    private bool _recording;
    private double _lastFrame;

    public event Action? Closed;

    public Recorder(MainWindow host)
    {
        _host = host;
        InitializeComponent();
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => Tick();
        FillDevices();
        Loaded += (_, _) =>
        {
            Anim.To(this, OpacityProperty, 1, 200, from: 0);
            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
            Anim.To(CardScale, ScaleTransform.ScaleXProperty, 1, 300, from: 0.94, ease: ease);
            Anim.To(CardScale, ScaleTransform.ScaleYProperty, 1, 300, from: 0.94, ease: ease);
            Focusable = true;
            Focus();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };
    }

    private void FillDevices()
    {
        bool mic = SourceMic.IsChecked == true;
        var list = mic ? AudioEngine.CaptureDevices() : AudioEngine.RenderDevices();
        var def = AudioEngine.DefaultDeviceId(mic ? DataFlow.Capture : DataFlow.Render);
        DevicePick.ItemsSource = list;
        DevicePick.SelectedItem = list.FirstOrDefault(d => d.Id == def) ?? list.FirstOrDefault();
        SourceHint.Text = mic
            ? Loc.T("Запишется то, что слышит микрофон.")
            : Loc.T("Запишется всё, что играет на выбранном устройстве: игра, видео, Discord.");
    }

    private void Source_Changed(object sender, RoutedEventArgs e)
    {
        if (DevicePick != null) FillDevices();
    }

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_recording) StopRecording();
        else StartRecording();
    }

    private void StartRecording()
    {
        if (DevicePick.SelectedItem is not AudioDevice dev || AudioEngine.GetDevice(dev.Id) is not { } device)
        {
            _host.Toast(Loc.T("Устройство не найдено."));
            return;
        }
        DeleteTemp();
        try
        {
            _capture = SourceMic.IsChecked == true ? new WasapiCapture(device) : new WasapiLoopbackCapture(device);
            _tempPath = Path.Combine(Path.GetTempPath(), $"SoundMixer-rec-{Environment.ProcessId}-{DateTime.Now.Ticks}.wav");
            _writer = new WaveFileWriter(_tempPath, _capture.WaveFormat);
            var fmt = _capture.WaveFormat;
            _capture.DataAvailable += (_, a) =>
            {
                lock (_wlock) _writer?.Write(a.Buffer, 0, a.BytesRecorded);
                _peak = Math.Max(_peak, PeakOf(a.Buffer, a.BytesRecorded, fmt));
            };
            _capture.RecordingStopped += (_, _) => Dispatcher.BeginInvoke(Finish);
            _capture.StartRecording();
        }
        catch (Exception ex)
        {
            _capture?.Dispose();
            _capture = null;
            _writer?.Dispose();
            _writer = null;
            _host.Toast(Loc.F("Не удалось начать запись: {0}", ex.Message));
            return;
        }
        _recording = true;
        _elapsed.Restart();
        _lastFrame = 0;
        _timer.Start();
        RecordGlyph.Text = "\uF773";
        RecordButton.ToolTip = Loc.T("Остановить запись");
        SetupPanel.IsEnabled = false;
        DonePanel.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        AddButton.IsEnabled = false;
    }

    private static float PeakOf(byte[] buf, int bytes, WaveFormat f)
    {
        float pk = 0;
        if (f.Encoding == WaveFormatEncoding.IeeeFloat || (f.Encoding == WaveFormatEncoding.Extensible && f.BitsPerSample == 32))
        {
            for (int i = 0; i + 3 < bytes; i += 4)
            {
                float v = Math.Abs(BitConverter.ToSingle(buf, i));
                if (v > pk) pk = v;
            }
        }
        else if (f.BitsPerSample == 16)
        {
            for (int i = 0; i + 1 < bytes; i += 2)
            {
                float v = Math.Abs(BitConverter.ToInt16(buf, i) / 32768f);
                if (v > pk) pk = v;
            }
        }
        return pk;
    }

    private void StopRecording()
    {
        _recording = false;
        _elapsed.Stop();
        RecordButton.IsEnabled = false;
        try
        {
            _capture?.StopRecording();
        }
        catch
        {
            Finish();
        }
    }

    private void Finish()
    {
        _timer.Stop();
        CloseWriter();
        _capture?.Dispose();
        _capture = null;
        _recording = false;
        RecordButton.IsEnabled = true;
        RecordGlyph.Text = "\uF66C";
        RecordButton.ToolTip = Loc.T("Начать запись");
        SetupPanel.IsEnabled = true;
        Meter.Update(0, 1);
        bool ok = _tempPath != null && File.Exists(_tempPath) && new FileInfo(_tempPath).Length > 1000;
        if (!ok)
        {
            _host.Toast(SourceSystem.IsChecked == true
                ? Loc.T("Запись пустая: на этом устройстве ничего не играло.")
                : Loc.T("Запись пустая."));
            return;
        }
        DonePanel.Visibility = Visibility.Visible;
        RetryButton.Visibility = Visibility.Visible;
        AddButton.IsEnabled = true;
        NameBox.Text = Loc.F("Запись {0:dd.MM HH-mm-ss}", DateTime.Now);
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void Tick()
    {
        double t = _elapsed.Elapsed.TotalSeconds;
        TimeText.Text = $"{(int)(t / 60)}:{t % 60:00.0}";
        float pk = _peak;
        _peak = 0;
        Meter.Update(pk, t - _lastFrame);
        _lastFrame = t;
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        DeleteTemp();
        DonePanel.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        AddButton.IsEnabled = false;
        TimeText.Text = "0:00.0";
        StartRecording();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_tempPath == null) return;
        try
        {
            var name = string.IsNullOrWhiteSpace(NameBox.Text) ? Loc.T("Запись") : NameBox.Text.Trim();
            var clip = Audio.Clip.Load(_tempPath, name);
            var path = ClipTools.UniquePath(Path.Combine(AppConfig.Dir, "Recordings"), name, ".wav");
            ClipTools.SaveWav(clip, path);
            _host.AddRecorded(path, name, clip.Seconds);
            Close();
        }
        catch (Exception ex)
        {
            _host.Toast(Loc.F("Не удалось сохранить запись: {0}", ex.Message));
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void CloseWriter()
    {
        lock (_wlock)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private void DeleteTemp()
    {
        if (_tempPath == null) return;
        try
        {
            File.Delete(_tempPath);
        }
        catch
        {
        }
        _tempPath = null;
    }

    private void Close()
    {
        if (_recording)
        {
            _recording = false;
            try
            {
                _capture?.StopRecording();
            }
            catch
            {
            }
        }
        _timer.Stop();
        CloseWriter();
        _capture?.Dispose();
        _capture = null;
        DeleteTemp();
        Anim.To(this, OpacityProperty, 0, 150, done: () => Closed?.Invoke());
    }
}

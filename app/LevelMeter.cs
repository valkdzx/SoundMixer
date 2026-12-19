using System.Windows;
using System.Windows.Media;

namespace SoundMixer;

public sealed class LevelMeter : FrameworkElement
{
    private const double MinDb = -60;
    private const double YellowDb = -20;
    private const double RedDb = -9;
    private const double FallPerSecond = 0.45;
    private const double PeakHoldSeconds = 1.0;

    private static readonly Brush Track = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)));
    private static readonly Color Green = Color.FromRgb(0x4C, 0xC2, 0x5A);
    private static readonly Color Yellow = Color.FromRgb(0xE8, 0xC5, 0x30);
    private static readonly Color Red = Color.FromRgb(0xE8, 0x48, 0x48);
    private static readonly Brush Fill = Freeze(MakeFill());

    private double _level;
    private double _peak;
    private double _peakAge;

    public bool IsIdle => _level <= 0 && _peak <= 0;

    public static double ToPosition(float amplitude)
    {
        if (amplitude <= 0) return 0;
        double db = 20 * Math.Log10(amplitude);
        return Math.Clamp((db - MinDb) / -MinDb, 0, 1);
    }

    public void Update(float amplitude, double dt)
    {
        double pos = ToPosition(amplitude);
        _level = pos >= _level ? pos : Math.Max(pos, _level - FallPerSecond * dt);
        if (pos >= _peak)
        {
            _peak = pos;
            _peakAge = 0;
        }
        else
        {
            _peakAge += dt;
            if (_peakAge > PeakHoldSeconds) _peak = Math.Max(_level, _peak - FallPerSecond * dt);
        }
        if (_level < 0.002) _level = 0;
        if (_peak < 0.002) _peak = 0;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double r = h / 2;
        dc.DrawRoundedRectangle(Track, null, new Rect(0, 0, w, h), r, r);
        if (_level > 0)
        {
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w * _level, h)));
            dc.DrawRoundedRectangle(Fill, null, new Rect(0, 0, w, h), r, r);
            dc.Pop();
        }
        if (_peak > 0)
        {
            double x = Math.Clamp(w * _peak - 1, 0, w - 2);
            var c = _peak >= Pos(RedDb) ? Red : _peak >= Pos(YellowDb) ? Yellow : Green;
            dc.DrawRectangle(new SolidColorBrush(c), null, new Rect(x, 0, 2, h));
        }
    }

    private static double Pos(double db) => (db - MinDb) / -MinDb;

    private static Brush MakeFill()
    {
        double y = Pos(YellowDb), rd = Pos(RedDb);
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        b.GradientStops.Add(new GradientStop(Green, 0));
        b.GradientStops.Add(new GradientStop(Green, y));
        b.GradientStops.Add(new GradientStop(Yellow, y));
        b.GradientStops.Add(new GradientStop(Yellow, rd));
        b.GradientStops.Add(new GradientStop(Red, rd));
        b.GradientStops.Add(new GradientStop(Red, 1));
        return b;
    }

    private static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }
}

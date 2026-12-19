using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SoundMixer.Audio;

namespace SoundMixer;

public sealed class WaveformView : FrameworkElement
{
    private Clip? _clip;
    private float[] _min = [], _max = [];
    private long _selStart, _selEnd;
    private long _playhead = -1;
    private int _drag;
    private long _anchor;

    private static readonly Brush WaveBrush = Frozen(Color.FromRgb(0x4C, 0xC2, 0xFF));
    private static readonly Brush WaveDim = Frozen(Color.FromArgb(0x70, 0x4C, 0xC2, 0xFF));
    private static readonly Brush ShadeBrush = Frozen(Color.FromArgb(0x90, 0x10, 0x10, 0x14));
    private static readonly Brush HandleBrush = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
    private static readonly Brush PlayBrush = Frozen(Color.FromRgb(0xFF, 0xC8, 0x40));
    private static readonly Brush BackBrush = Frozen(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
    private static readonly Pen MidPen = FrozenPen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF), 1);

    public event Action? SelectionChanged;

    public WaveformView()
    {
        Cursor = Cursors.IBeam;
        Focusable = false;
    }

    public Clip? Source
    {
        get => _clip;
        set
        {
            _clip = value;
            _selStart = 0;
            _selEnd = value?.Frames ?? 0;
            _min = _max = [];
            InvalidateVisual();
        }
    }

    public long SelStart => _selStart;
    public long SelEnd => _selEnd;

    public void SetSelection(long start, long end)
    {
        if (_clip == null) return;
        _selStart = Math.Clamp(Math.Min(start, end), 0, _clip.Frames);
        _selEnd = Math.Clamp(Math.Max(start, end), 0, _clip.Frames);
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    public long Playhead
    {
        get => _playhead;
        set
        {
            if (_playhead == value) return;
            _playhead = value;
            InvalidateVisual();
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        _min = _max = [];
    }

    private void BuildPeaks(int width)
    {
        _min = new float[width];
        _max = new float[width];
        if (_clip == null || width <= 0) return;
        var d = _clip.Data;
        long frames = _clip.Frames;
        for (int x = 0; x < width; x++)
        {
            long a = frames * x / width, b = Math.Max(a + 1, frames * (x + 1) / width);
            float lo = 0, hi = 0;
            long step = Math.Max(1, (b - a) / 400);
            for (long f = a; f < b && f < frames; f += step)
            {
                float v = (d[2 * f] + d[2 * f + 1]) * 0.5f;
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
            _min[x] = lo;
            _max[x] = hi;
        }
    }

    private double X(long frame) => _clip == null || _clip.Frames == 0 ? 0 : ActualWidth * frame / _clip.Frames;
    private long Frame(double x) => _clip == null ? 0 : Math.Clamp((long)(x / Math.Max(1, ActualWidth) * _clip.Frames), 0, _clip.Frames);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRoundedRectangle(BackBrush, null, new Rect(0, 0, w, h), 6, 6);
        if (_clip == null || w < 2) return;
        int width = (int)w;
        if (_min.Length != width) BuildPeaks(width);
        double mid = h / 2, amp = h / 2 - 4;
        dc.DrawLine(MidPen, new Point(0, mid), new Point(w, mid));
        double xs = X(_selStart), xe = X(_selEnd);
        for (int x = 0; x < width; x++)
        {
            double top = mid - _max[x] * amp, bottom = mid - _min[x] * amp;
            if (bottom - top < 1) bottom = top + 1;
            var brush = x >= xs && x <= xe ? WaveBrush : WaveDim;
            dc.DrawRectangle(brush, null, new Rect(x, top, 1, bottom - top));
        }
        if (xs > 0) dc.DrawRectangle(ShadeBrush, null, new Rect(0, 0, xs, h));
        if (xe < w) dc.DrawRectangle(ShadeBrush, null, new Rect(xe, 0, w - xe, h));
        DrawHandle(dc, xs, h);
        DrawHandle(dc, xe, h);
        if (_playhead >= 0) dc.DrawRectangle(PlayBrush, null, new Rect(Math.Clamp(X(_playhead) - 1, 0, w - 2), 0, 2, h));
    }

    private static void DrawHandle(DrawingContext dc, double x, double h)
    {
        dc.DrawRectangle(HandleBrush, null, new Rect(Math.Max(0, x - 1), 0, 2, h));
        dc.DrawRoundedRectangle(HandleBrush, null, new Rect(x - 5, h / 2 - 12, 10, 24), 3, 3);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_clip == null) return;
        double x = e.GetPosition(this).X;
        double xs = X(_selStart), xe = X(_selEnd);
        if (Math.Abs(x - xs) <= 8 && Math.Abs(x - xs) <= Math.Abs(x - xe)) _drag = 1;
        else if (Math.Abs(x - xe) <= 8) _drag = 2;
        else
        {
            _drag = 3;
            _anchor = Frame(x);
            _selStart = _selEnd = _anchor;
        }
        CaptureMouse();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        double x = e.GetPosition(this).X;
        if (_drag == 0)
        {
            if (_clip != null)
                Cursor = Math.Abs(x - X(_selStart)) <= 8 || Math.Abs(x - X(_selEnd)) <= 8 ? Cursors.SizeWE : Cursors.IBeam;
            return;
        }
        long f = Frame(x);
        switch (_drag)
        {
            case 1: _selStart = Math.Min(f, _selEnd); break;
            case 2: _selEnd = Math.Max(f, _selStart); break;
            default:
                _selStart = Math.Min(_anchor, f);
                _selEnd = Math.Max(_anchor, f);
                break;
        }
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag == 0) return;
        if (_drag == 3 && _clip != null && _selEnd - _selStart < Audio.Clip.Rate / 50)
        {
            _selStart = 0;
            _selEnd = _clip.Frames;
        }
        _drag = 0;
        ReleaseMouseCapture();
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen FrozenPen(Color c, double t)
    {
        var p = new Pen(new SolidColorBrush(c), t);
        p.Freeze();
        return p;
    }
}

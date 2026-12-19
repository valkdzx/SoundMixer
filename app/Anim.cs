using System.Windows;
using System.Windows.Media.Animation;

namespace SoundMixer;

public static class Anim
{
    private static readonly IEasingFunction DefaultEase = new CubicEase { EasingMode = EasingMode.EaseOut };

    public static void To(IAnimatable target, DependencyProperty prop, double to, int ms,
                          double? from = null, IEasingFunction? ease = null, Action? done = null)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease ?? DefaultEase };
        if (from is { } f) a.From = f;
        if (done != null) a.Completed += (_, _) => done();
        target.BeginAnimation(prop, a, HandoffBehavior.SnapshotAndReplace);
    }
}

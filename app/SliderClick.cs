using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace SoundMixer;

public static class SliderClick
{
    public static void Attach(Slider s) => s.PreviewMouseLeftButtonDown += (_, e) => Jump(s, e);

    public static bool OnThumb(MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is Thumb) return true;
        return false;
    }

    public static bool Jump(Slider s, MouseButtonEventArgs e)
    {
        if (!s.IsEnabled || OnThumb(e) || s.Template?.FindName("PART_Track", s) is not Track track) return false;
        s.Value = Math.Clamp(track.ValueFromPoint(e.GetPosition(track)), s.Minimum, s.Maximum);
        e.Handled = true;
        return true;
    }
}

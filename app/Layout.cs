using System.ComponentModel;
using System.Windows;

namespace SoundMixer;

public sealed class Layout : INotifyPropertyChanged
{
    public static Layout Instance { get; } = new();

    private GridLength _key = new(150), _cat = new(140), _plays = new(80), _dur = new(70);

    public GridLength KeyWidth { get => _key; private set => Set(ref _key, value, nameof(KeyWidth)); }
    public GridLength CatWidth { get => _cat; private set => Set(ref _cat, value, nameof(CatWidth)); }
    public GridLength PlaysWidth { get => _plays; private set => Set(ref _plays, value, nameof(PlaysWidth)); }
    public GridLength DurWidth { get => _dur; private set => Set(ref _dur, value, nameof(DurWidth)); }

    public void Update(double width)
    {
        double free = width - 48 - 40 - 220;
        double Take(double w)
        {
            if (free < w) return 0;
            free -= w;
            return w;
        }
        DurWidth = new GridLength(Take(70));
        KeyWidth = new GridLength(Take(150));
        PlaysWidth = new GridLength(Take(80));
        CatWidth = new GridLength(Take(140));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set(ref GridLength f, GridLength v, string name)
    {
        if (f == v) return;
        f = v;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

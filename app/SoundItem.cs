using System.ComponentModel;
using System.Runtime.CompilerServices;
using SoundMixer.Input;

namespace SoundMixer;

public sealed class SoundItem : INotifyPropertyChanged
{
    private string _name;
    private Hotkey? _hotkey;
    private bool _isPlaying, _isPaused, _favorite;
    private string _category;
    private int _playCount, _index;
    private DateTime? _lastPlayed;
    private double _seconds;
    private int _volume;
    private string _path;

    public SoundItem(SoundEntry e)
    {
        _path = e.Path;
        _volume = Math.Clamp(e.Volume, 0, 200);
        _name = string.IsNullOrWhiteSpace(e.Name) ? System.IO.Path.GetFileNameWithoutExtension(e.Path) : e.Name;
        _hotkey = Input.Hotkey.Parse(e.Hotkey);
        _category = e.Category ?? "";
        _favorite = e.Favorite;
        _playCount = e.PlayCount;
        _lastPlayed = e.LastPlayed;
        _seconds = e.Seconds;
        Added = e.Added;
        Mics = e.Mics is { Count: > 0 } m ? m.ToList() : null;
    }

    public List<string>? Mics { get; set; }

    public string Path
    {
        get => _path;
        set
        {
            Set(ref _path, value);
            OnChanged(nameof(Extension));
        }
    }

    public int Volume
    {
        get => _volume;
        set
        {
            Set(ref _volume, Math.Clamp(value, 0, 200));
            OnChanged(nameof(VolumeText));
        }
    }

    public string VolumeText => _volume == 100 ? "" : $"{_volume}%";
    public DateTime Added { get; }

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public int Index
    {
        get => _index;
        set => Set(ref _index, value);
    }

    public Hotkey? Hotkey
    {
        get => _hotkey;
        set
        {
            Set(ref _hotkey, value);
            OnChanged(nameof(HotkeyText));
            OnChanged(nameof(HasHotkey));
        }
    }

    public string HotkeyText => _hotkey?.Display ?? "";
    public bool HasHotkey => _hotkey != null;

    public string Category
    {
        get => _category;
        set => Set(ref _category, value ?? "");
    }

    public bool Favorite
    {
        get => _favorite;
        set => Set(ref _favorite, value);
    }

    public int PlayCount
    {
        get => _playCount;
        set => Set(ref _playCount, value);
    }

    public DateTime? LastPlayed
    {
        get => _lastPlayed;
        set => Set(ref _lastPlayed, value);
    }

    public double Seconds
    {
        get => _seconds;
        set
        {
            Set(ref _seconds, value);
            OnChanged(nameof(DurationText));
        }
    }

    public string DurationText => _seconds <= 0 ? "" : Format(_seconds);

    public static string Format(double s)
    {
        if (s < 0) s = 0;
        var t = TimeSpan.FromSeconds(Math.Floor(s));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    public string Extension => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
    public bool Exists => File.Exists(Path);

    public bool IsPlaying
    {
        get => _isPlaying;
        set => Set(ref _isPlaying, value);
    }

    public bool IsPaused
    {
        get => _isPaused;
        set => Set(ref _isPaused, value);
    }

    public SoundEntry ToEntry() => new()
    {
        Path = Path,
        Name = Name,
        Hotkey = _hotkey?.ToString() ?? "",
        Category = _category,
        Favorite = _favorite,
        PlayCount = _playCount,
        LastPlayed = _lastPlayed,
        Added = Added,
        Seconds = _seconds,
        Volume = _volume,
        Mics = Mics is { Count: > 0 } ? Mics.ToList() : null,
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnChanged(name);
    }
}

public sealed class NavItem : INotifyPropertyChanged
{
    private int _count;
    private string _title;

    public NavItem(string kind, string title, string glyph, string? category = null)
    {
        Kind = kind;
        _title = title;
        Glyph = glyph;
        Category = category;
    }

    public string Kind { get; }
    public string Glyph { get; }
    public string? Category { get; set; }
    public bool IsCategory => Kind == "cat";

    public string Title
    {
        get => _title;
        set
        {
            _title = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
        }
    }

    public int Count
    {
        get => _count;
        set
        {
            _count = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

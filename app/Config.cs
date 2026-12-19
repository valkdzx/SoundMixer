using System.Text.Json;
using System.Text.Json.Serialization;

namespace SoundMixer;

public sealed class SoundEntry
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string Hotkey { get; set; } = "";
    public string Category { get; set; } = "";
    public bool Favorite { get; set; }
    public int PlayCount { get; set; }
    public DateTime? LastPlayed { get; set; }
    public DateTime Added { get; set; } = DateTime.Now;
    public double Seconds { get; set; }
    public int Volume { get; set; } = 100;
    public List<string>? Mics { get; set; }
}

public sealed class MicOutput
{
    public string Key { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int Volume { get; set; } = 100;
}

public sealed class AppConfig
{
    public List<SoundEntry> Sounds { get; set; } = new();

    public bool Monitor { get; set; } = true;
    public string? MonitorDeviceId { get; set; }

    public double MicVolume { get; set; } = 100;
    public double MonitorVolume { get; set; } = 50;

    public List<string> Categories { get; set; } = new();
    public List<MicOutput> MicOutputs { get; set; } = new();

    public bool SendToMic { get; set; } = true;
    public string Repeat { get; set; } = "off";
    public bool Overlay { get; set; }
    public bool PttEnabled { get; set; }
    public string PttKey { get; set; } = "";
    public string Language { get; set; } = "";
    public bool CheckUpdates { get; set; } = true;

    public string StopHotkey { get; set; } = "";
    public string PauseHotkey { get; set; } = "";
    public string NextHotkey { get; set; } = "";
    public string PrevHotkey { get; set; } = "";
    public string RandomHotkey { get; set; } = "";

    public bool MinimizeToTray { get; set; } = true;
    public bool Autostart { get; set; }
    public string SortBy { get; set; } = "";
    public bool SortDesc { get; set; }

    public double WindowWidth { get; set; } = 1120;
    public double WindowHeight { get; set; } = 720;
    public bool SettingsOpen { get; set; }
    public bool SidebarCollapsed { get; set; }
    public bool FirstRunDone { get; set; }

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Dir { get; } = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SoundMixer");

    private static string FilePath => System.IO.Path.Combine(Dir, "config.json");

    public static AppConfig Load()
    {
        var cfg = LoadRaw();
        Loc.Init(cfg.Language);
        return cfg;
    }

    private static AppConfig LoadRaw()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath), Options) ?? new AppConfig();
        }
        catch
        {
        }
        return new AppConfig();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch
        {
        }
    }
}

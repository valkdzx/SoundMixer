using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SoundMixer.Audio;

public sealed record AudioDevice(string Id, string Name)
{
    public override string ToString() => Name;
}

public sealed class AudioEngine : IDisposable
{
    private readonly object _playLock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _nextId;

    private volatile Voice[] _voices = [];
    private Voice? _current;
    private (Clip Clip, double Position, bool NoMic, float Gain, string[]? Mics)? _paused;

    private WasapiOut? _monitorOut;
    private ClipPlayer? _monitorPlayer;

    private readonly Dictionary<string, Clip> _cache = new();
    private readonly LinkedList<string> _cacheOrder = new();

    private readonly object _micLock = new();
    private Dictionary<string, ApoLink> _mics = new();
    private Dictionary<string, (bool Enabled, float Volume)> _micSettings = new();

    private float _micVolume = 1f, _monitorVolume = 0.5f;

    public AudioEngine()
    {
    }

    public IReadOnlyCollection<string> MicKeys => _mics.Keys;

    public void SetMics(IEnumerable<string> keys)
    {
        var want = keys.Select(ApoLink.KeyOf).ToHashSet();
        lock (_micLock)
        {
            var next = new Dictionary<string, ApoLink>();
            foreach (var (k, link) in _mics)
            {
                if (want.Contains(k)) next[k] = link;
                else link.Dispose();
            }
            foreach (var k in want)
                if (!next.ContainsKey(k)) next[k] = new ApoLink(k, () => Now);
            _mics = next;
            ApplyMicVolumes();
        }
        lock (_playLock) SyncApo();
    }

    public void SetMicSettings(IEnumerable<(string Key, bool Enabled, float Volume)> settings)
    {
        lock (_micLock)
        {
            _micSettings = settings.ToDictionary(x => ApoLink.KeyOf(x.Key), x => (x.Enabled, x.Volume));
            ApplyMicVolumes();
        }
        lock (_playLock) SyncApo();
    }

    private (bool Enabled, float Volume) MicSetting(string key) =>
        _micSettings.TryGetValue(key, out var v) ? v : (true, 1f);

    private void ApplyMicVolumes()
    {
        foreach (var (k, link) in _mics) link.Volume = _micVolume * MicSetting(k).Volume;
    }

    public bool IsMicActive(string key) => _mics.TryGetValue(ApoLink.KeyOf(key), out var l) && l.IsActive;
    public bool IsMicOpen(string key) => _mics.TryGetValue(ApoLink.KeyOf(key), out var l) && l.IsOpen;

    internal double Now => _clock.Elapsed.TotalSeconds;
    internal Voice[] Voices => _voices;

    public float MicVolume
    {
        get => _micVolume;
        set
        {
            _micVolume = value;
            lock (_micLock) ApplyMicVolumes();
        }
    }

    public float MonitorVolume
    {
        get => _monitorVolume;
        set => _monitorVolume = value;
    }

    public static List<AudioDevice> RenderDevices() => Enumerate(DataFlow.Render);
    public static List<AudioDevice> CaptureDevices() => Enumerate(DataFlow.Capture);

    public static string? DefaultDeviceId(DataFlow flow)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            return en.GetDefaultAudioEndpoint(flow, Role.Multimedia).ID;
        }
        catch
        {
            return null;
        }
    }

    private static List<AudioDevice> Enumerate(DataFlow flow)
    {
        var list = new List<AudioDevice>();
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
                list.Add(new AudioDevice(d.ID, d.FriendlyName));
        }
        catch
        {
        }
        return list;
    }

    internal static MMDevice? GetDevice(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        try
        {
            using var en = new MMDeviceEnumerator();
            return en.GetDevice(id);
        }
        catch
        {
            return null;
        }
    }

    public List<string> Configure(string? monitorDeviceId)
    {
        CloseOutputs();
        var errors = new List<string>();
        if (GetDevice(monitorDeviceId) is { } mon)
        {
            _monitorPlayer = new ClipPlayer(this);
            _monitorOut = OpenOutput(mon, _monitorPlayer, errors);
        }
        return errors;
    }

    private static WasapiOut? OpenOutput(MMDevice device, ISampleProvider stereo48k, List<string> errors)
    {
        try
        {
            var mix = device.AudioClient.MixFormat;
            ISampleProvider p = stereo48k;
            if (mix.SampleRate != Clip.Rate) p = new WdlResamplingSampleProvider(p, mix.SampleRate);
            p = Channels.FromStereo(p, mix.Channels);
            var output = new WasapiOut(device, AudioClientShareMode.Shared, true, 40);
            output.Init(new SampleToWaveProvider(p));
            output.Play();
            return output;
        }
        catch (Exception e)
        {
            errors.Add($"{device.FriendlyName}: {e.Message}");
            return null;
        }
    }

    private void CloseOutputs()
    {
        try
        {
            _monitorOut?.Stop();
            _monitorOut?.Dispose();
        }
        catch
        {
        }
        _monitorOut = null;
        _monitorPlayer = null;
    }

    public Clip GetClip(string path, string name)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(path, out var c))
            {
                _cacheOrder.Remove(path);
                _cacheOrder.AddLast(path);
                return c;
            }
        }
        var clip = Clip.Load(path, name);
        lock (_cache)
        {
            _cache[path] = clip;
            _cacheOrder.AddLast(path);
            while (_cacheOrder.Count > 40)
            {
                _cache.Remove(_cacheOrder.First!.Value);
                _cacheOrder.RemoveFirst();
            }
        }
        return clip;
    }

    public void Forget(string path)
    {
        lock (_cache)
        {
            if (_cache.Remove(path)) _cacheOrder.Remove(path);
        }
    }

    private void SyncApo()
    {
        Dictionary<string, ApoLink> mics;
        Dictionary<string, (bool Enabled, float Volume)> settings;
        lock (_micLock)
        {
            mics = _mics;
            settings = _micSettings;
        }
        var voices = _voices;
        foreach (var (key, link) in mics)
        {
            bool enabled = !settings.TryGetValue(key, out var st) || st.Enabled;
            Voice[] list = SendToMic
                ? voices.Where(v => !v.NoMic && (v.Mics is { Length: > 0 } m ? m.Contains(key) : enabled)).ToArray()
                : [];
            link.Sync(list);
        }
    }

    public void Play(Clip clip, double startSeconds = 0, bool noMic = false, float gain = 1f, bool overlay = false, string[]? mics = null)
    {
        if (mics is { Length: 0 }) mics = null;
        else if (mics != null) mics = mics.Select(ApoLink.KeyOf).ToArray();
        long start = Math.Clamp((long)(startSeconds * Clip.Rate), 0, clip.Frames);
        lock (_playLock)
        {
            _paused = null;
            var now = Now;
            var v = new Voice(Interlocked.Increment(ref _nextId), clip, start, now, gain, noMic, mics);
            Voice[] keep = overlay ? _voices.Where(x => x.EndTime > now).ToArray() : [];
            _voices = [.. keep, v];
            _current = v;
            SyncApo();
        }
    }

    public void Stop()
    {
        lock (_playLock)
        {
            _paused = null;
            _current = null;
            _voices = [];
            SyncApo();
        }
    }

    public void Pause()
    {
        lock (_playLock)
        {
            var c = _current;
            if (c == null) return;
            _paused = (c.Clip, c.PositionAt(Now), c.NoMic, c.Gain, c.Mics);
            _current = null;
            _voices = _voices.Where(v => v != c).ToArray();
            SyncApo();
        }
    }

    public void Resume()
    {
        var p = _paused;
        if (p is { } v) Play(v.Clip, v.Position, v.NoMic, v.Gain, overlay: true, v.Mics);
    }

    public void Seek(double seconds)
    {
        lock (_playLock)
        {
            if (_paused is { } p)
            {
                _paused = (p.Clip, Math.Clamp(seconds, 0, p.Clip.Seconds), p.NoMic, p.Gain, p.Mics);
                return;
            }
            var c = _current;
            if (c == null) return;
            long start = Math.Clamp((long)(seconds * Clip.Rate), 0, c.Clip.Frames);
            var v = new Voice(Interlocked.Increment(ref _nextId), c.Clip, start, Now, c.Gain, c.NoMic, c.Mics);
            _voices = [.. _voices.Where(x => x != c), v];
            _current = v;
            SyncApo();
        }
    }

    public void SetRouting(bool toMic, bool toMonitor)
    {
        bool micChanged = toMic != SendToMic;
        SendToMic = toMic;
        SendToMonitor = toMonitor;
        if (!micChanged) return;
        lock (_playLock) SyncApo();
    }

    public bool SendToMic { get; private set; } = true;
    public bool SendToMonitor { get; private set; } = true;

    public (float Mic, float Monitor) Peaks(double windowSeconds = 0.05)
    {
        var voices = _voices;
        if (voices.Length == 0) return (0, 0);
        double now = Now;
        int window = (int)(windowSeconds * Clip.Rate);
        float micPk = 0, monPk = 0;
        for (int i = 0; i < window; i++)
        {
            float mic = 0, mon = 0;
            foreach (var v in voices)
            {
                long f = v.FrameAt(now) - window + i;
                if (f < 0 || f >= v.Clip.Frames) continue;
                float a = Math.Max(Math.Abs(v.Clip.Data[2 * f]), Math.Abs(v.Clip.Data[2 * f + 1])) * v.Gain;
                mon += a;
                if (!v.NoMic) mic += a;
            }
            if (mic > micPk) micPk = mic;
            if (mon > monPk) monPk = mon;
        }
        return (SendToMic ? micPk * _micVolume : 0, SendToMonitor ? monPk * _monitorVolume : 0);
    }

    public bool IsPlaying => _current != null;
    public bool IsPaused => _paused != null;
    public bool AnyPlaying => _voices.Length > 0;
    public int VoiceCount => _voices.Length;
    public bool NoMic => _current?.NoMic ?? _paused?.NoMic ?? false;

    public bool MicBusy
    {
        get
        {
            if (!SendToMic) return false;
            double now = Now;
            foreach (var v in _voices)
                if (!v.NoMic && v.EndTime > now) return true;
            return false;
        }
    }

    public Clip? Current => _current?.Clip ?? _paused?.Clip;

    public double Position => _current is { } c ? c.PositionAt(Now) : _paused?.Position ?? 0;

    public bool CheckEnded()
    {
        lock (_playLock)
        {
            double now = Now;
            var voices = _voices;
            if (voices.Length == 0 || voices.All(v => v.EndTime > now)) return false;
            _voices = voices.Where(v => v.EndTime > now).ToArray();
            var c = _current;
            if (c == null || c.EndTime > now) return false;
            _current = null;
            return true;
        }
    }

    public void Dispose()
    {
        CloseOutputs();
        lock (_micLock)
        {
            foreach (var l in _mics.Values) l.Dispose();
            _mics = new();
        }
    }

    private sealed class ClipPlayer(AudioEngine engine) : ISampleProvider
    {
        private readonly Dictionary<int, long> _pos = new();

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Clip.Rate, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            for (int i = 0; i < count; i++) buffer[offset + i] = 0f;
            var voices = engine.Voices;
            if (voices.Length == 0)
            {
                _pos.Clear();
                return count;
            }
            double now = engine.Now;
            int frames = count / 2;
            float master = engine.SendToMonitor ? engine.MonitorVolume : 0f;
            foreach (var v in voices)
            {
                if (!_pos.TryGetValue(v.Id, out long p)) p = Math.Clamp(v.FrameAt(now), 0, v.Clip.Frames);
                var data = v.Clip.Data;
                long n = Math.Clamp(v.Clip.Frames - p, 0, frames);
                float g = v.Gain * master;
                long src = p * 2;
                for (long i = 0; i < n * 2; i++) buffer[offset + i] += data[src + i] * g;
                _pos[v.Id] = p + n;
            }
            if (_pos.Count > voices.Length)
                foreach (var id in _pos.Keys.Where(id => voices.All(v => v.Id != id)).ToList()) _pos.Remove(id);
            for (int i = 0; i < count; i++) buffer[offset + i] = Math.Clamp(buffer[offset + i], -1f, 1f);
            return count;
        }
    }
}

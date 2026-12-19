using System.Diagnostics;
using System.IO.MemoryMappedFiles;

namespace SoundMixer.Audio;

public sealed unsafe class ApoLink : IDisposable
{
    private const uint Magic = 0x4142534D;
    private const uint Version = 3;
    private const int HeaderSize = 64;
    public const int DefaultCapacity = Clip.Rate * 4;
    private const long TotalSize = HeaderSize + (long)DefaultCapacity * 2 * sizeof(float);
    private const string SectionPrefix = @"Global\SoundMixerAPO_v3_";

    public string Key { get; }
    private string SectionName => SectionPrefix + Key;
    private string SharedPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SoundMixer", $"shm_{Key}.bin");

    public static string KeyOf(string mmDeviceIdOrKey)
    {
        int dot = mmDeviceIdOrKey.LastIndexOf('.');
        var k = dot >= 0 ? mmDeviceIdOrKey[(dot + 1)..] : mmDeviceIdOrKey;
        return k.Trim('{', '}').ToLowerInvariant();
    }

    private readonly object _lock = new();
    private readonly Thread _thread;
    private volatile bool _running = true;

    private FileStream? _file;
    private MemoryMappedFile? _map;
    private MemoryMappedViewAccessor? _view;
    private byte* _base;
    private long _capacity = DefaultCapacity;

    private readonly Func<double> _now;
    private readonly Stopwatch _ownClock = Stopwatch.StartNew();
    private (Clip Clip, long Shift, float Gain)[] _voices = [];
    private bool _streaming;
    private double _origin;
    private long _total;
    private long _written;

    private long _lastHeartbeat = -1;
    private long _lastHeartbeatChange;

    public float Volume { get; set; } = 1f;

    public string Mode { get; private set; } = "none";

    public ApoLink(string key, Func<double>? clock = null)
    {
        Key = KeyOf(key);
        _now = clock ?? (() => _ownClock.Elapsed.TotalSeconds);
        _thread = new Thread(Loop) { IsBackground = true, Name = "ApoLink " + Key, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private uint* U32 => (uint*)_base;
    private long* I64 => (long*)_base;
    private float* F32 => (float*)_base;
    private float* Data => (float*)(_base + HeaderSize);

    public bool IsOpen => _base != null;

    public bool IsActive
    {
        get
        {
            if (_base == null) return false;
            long hb = Volatile.Read(ref I64[6]);
            long now = Environment.TickCount64;
            if (hb != _lastHeartbeat)
            {
                _lastHeartbeat = hb;
                _lastHeartbeatChange = now;
            }
            return now - _lastHeartbeatChange < 1500;
        }
    }

    private bool TryOpenSection()
    {
        try
        {
            _map = MemoryMappedFile.OpenExisting(SectionName, MemoryMappedFileRights.ReadWrite);
            _view = _map.CreateViewAccessor(0, TotalSize, MemoryMappedFileAccess.ReadWrite);
            Attach("memory");
            return true;
        }
        catch
        {
            CloseMap();
            return false;
        }
    }

    private bool TryOpenFile()
    {
        try
        {
            if (!File.Exists(SharedPath) || new FileInfo(SharedPath).Length < TotalSize) return false;
            _file = new FileStream(SharedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            _map = MemoryMappedFile.CreateFromFile(_file, null, 0, MemoryMappedFileAccess.ReadWrite,
                HandleInheritability.None, leaveOpen: false);
            _view = _map.CreateViewAccessor(0, TotalSize, MemoryMappedFileAccess.ReadWrite);
            Attach("file");
            return true;
        }
        catch
        {
            CloseMap();
            return false;
        }
    }

    private void Attach(string mode)
    {
        byte* p = null;
        _view!.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        _base = p + _view.PointerOffset;
        EnsureHeader();
        Mode = mode;
        if (_streaming) _written = 0;
    }

    private void CloseMap()
    {
        if (_view != null && _base != null) _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _base = null;
        _view?.Dispose();
        _map?.Dispose();
        _file?.Dispose();
        _view = null;
        _map = null;
        _file = null;
        Mode = "none";
    }

    private void EnsureHeader()
    {
        if (U32[0] == Magic && U32[1] == Version && U32[2] is > 0 and <= DefaultCapacity)
        {
            _capacity = U32[2];
            return;
        }
        U32[0] = 0;
        Thread.MemoryBarrier();
        U32[1] = Version;
        U32[2] = DefaultCapacity;
        I64[3] = 0;
        I64[4] = 0;
        F32[10] = Volume;
        Thread.MemoryBarrier();
        U32[0] = Magic;
        _capacity = DefaultCapacity;
    }

    public void Play(Clip clip, long startFrame = 0)
    {
        lock (_lock) _streaming = false;
        Sync([new Voice(0, clip, Math.Clamp(startFrame, 0, clip.Frames), _now(), 1f, false)]);
    }

    public void Stop() => Sync([]);

    public void Sync(IReadOnlyList<Voice> voices)
    {
        lock (_lock)
        {
            double now = _now();
            if (voices.Count == 0)
            {
                _voices = [];
                if (!_streaming) return;
                _streaming = false;
                if (_base == null) return;
                Volatile.Write(ref I64[4], 0);
                Volatile.Write(ref I64[3], 0);
                Interlocked.Increment(ref I64[2]);
                return;
            }
            long elapsed = (long)((now - _origin) * Clip.Rate);
            bool restart = !_streaming || elapsed >= _total;
            if (restart)
            {
                _origin = now;
                elapsed = 0;
                _written = 0;
            }
            var list = new (Clip, long, float)[voices.Count];
            long total = 0;
            for (int i = 0; i < voices.Count; i++)
            {
                var v = voices[i];
                long shift = v.StartFrame + (long)Math.Round((_origin - v.StartTime) * Clip.Rate);
                list[i] = (v.Clip, shift, v.Gain);
                total = Math.Max(total, v.Clip.Frames - shift);
            }
            _voices = list;
            _total = Math.Max(total, 0);
            _streaming = true;
            if (!restart) _written = Math.Min(_written, Math.Max(elapsed, 0));
            if (_base == null) return;
            if (restart)
            {
                Volatile.Write(ref I64[4], 0);
                Volatile.Write(ref I64[3], 0);
                Volatile.Write(ref I64[7], 0);
                Interlocked.Increment(ref I64[2]);
            }
            Fill();
        }
    }

    private void Fill()
    {
        if (!_streaming) return;
        long frames = _total;
        long elapsed = (long)((_now() - _origin) * Clip.Rate);
        if (elapsed > frames + Clip.Rate / 2)
        {
            _streaming = false;
            _voices = [];
            Volatile.Write(ref I64[4], 0);
            return;
        }
        Volatile.Write(ref I64[7], Math.Clamp(elapsed, 0, frames));
        long cap = _capacity;
        long target = Math.Min(frames, elapsed + cap / 2);
        long w = Math.Max(_written, elapsed - cap / 2);
        var voices = _voices;
        float* ring = Data;
        while (w < target)
        {
            long pos = w % cap;
            long n = Math.Min(target - w, cap - pos);
            float* dst = ring + pos * 2;
            new Span<float>(dst, (int)(n * 2)).Clear();
            foreach (var (clip, shift, gain) in voices)
            {
                long from = Math.Max(w, -shift), to = Math.Min(w + n, clip.Frames - shift);
                if (from >= to) continue;
                fixed (float* data = clip.Data)
                {
                    float* src = data + (from + shift) * 2;
                    float* d = dst + (from - w) * 2;
                    long cnt = (to - from) * 2;
                    for (long k = 0; k < cnt; k++) d[k] += src[k] * gain;
                }
            }
            if (voices.Length > 1)
                for (long k = 0; k < n * 2; k++) dst[k] = Math.Clamp(dst[k], -1f, 1f);
            w += n;
        }
        if (w != Volatile.Read(ref I64[3]) || Volatile.Read(ref I64[4]) != frames)
        {
            _written = w;
            Thread.MemoryBarrier();
            Volatile.Write(ref I64[3], w);
            Volatile.Write(ref I64[4], frames);
        }
        else _written = w;
    }

    private void Loop()
    {
        long nextOpenTry = 0;
        while (_running)
        {
            try
            {
                if (Mode != "memory" && Environment.TickCount64 >= nextOpenTry)
                {
                    nextOpenTry = Environment.TickCount64 + 1000;
                    lock (_lock)
                    {
                        if (Mode == "file")
                        {
                            try
                            {
                                using var probe = MemoryMappedFile.OpenExisting(SectionName, MemoryMappedFileRights.ReadWrite);
                                CloseMap();
                            }
                            catch
                            {
                            }
                        }
                        if (_base == null && !TryOpenSection()) TryOpenFile();
                    }
                }
                if (_base != null)
                {
                    lock (_lock)
                    {
                        if (_base != null)
                        {
                            F32[10] = Volume;
                            Fill();
                        }
                    }
                }
            }
            catch
            {
            }
            Thread.Sleep(20);
        }
    }

    public void Dispose()
    {
        _running = false;
        _thread.Join(500);
        lock (_lock) CloseMap();
    }
}

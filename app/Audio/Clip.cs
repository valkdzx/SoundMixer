using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SoundMixer.Audio;

public sealed class Clip
{
    public const int Rate = 48000;

    public Clip(string name, float[] data)
    {
        Name = name;
        Data = data;
    }

    public string Name { get; }
    public float[] Data { get; }
    public int Frames => Data.Length / 2;
    public double Seconds => (double)Frames / Rate;

    public static Clip Chime()
    {
        int n = (int)(Rate * 0.9);
        var d = new float[n * 2];
        (double f, double at)[] notes = [(880, 0.0), (1318.5, 0.18)];
        foreach (var (f, at) in notes)
        {
            int start = (int)(at * Rate);
            for (int i = start; i < n; i++)
            {
                double t = (double)(i - start) / Rate;
                double env = Math.Min(1, t / 0.005) * Math.Exp(-t * 6);
                float v = (float)(0.22 * env * Math.Sin(2 * Math.PI * f * t));
                d[2 * i] += v;
                d[2 * i + 1] += v;
            }
        }
        return new Clip(Loc.T("Проверка звука"), d);
    }

    public static readonly string[] Extensions =
        [".wav", ".mp3", ".ogg", ".flac", ".aif", ".aiff", ".m4a", ".aac", ".wma"];

    public static bool IsSupported(string path) =>
        Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private static WaveStream Open(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".ogg" => new VorbisWaveReader(path),
        ".wav" or ".mp3" or ".aif" or ".aiff" => new AudioFileReader(path),
        _ => new MediaFoundationReader(path),
    };

    public static double ProbeSeconds(string path)
    {
        try
        {
            using var r = Open(path);
            return r.TotalTime.TotalSeconds;
        }
        catch
        {
            return 0;
        }
    }

    public static Clip Load(string path, string name)
    {
        using WaveStream reader = Open(path);
        ISampleProvider sp = reader as ISampleProvider ?? reader.ToSampleProvider();
        sp = Channels.ToStereo(sp);
        if (sp.WaveFormat.SampleRate != Rate)
            sp = new WdlResamplingSampleProvider(sp, Rate);

        var data = new List<float>(Rate * 2 * 10);
        var buf = new float[Rate * 2];
        int n;
        while ((n = sp.Read(buf, 0, buf.Length)) > 0)
            data.AddRange(new ReadOnlySpan<float>(buf, 0, n));
        if (data.Count % 2 == 1) data.Add(0f);
        return new Clip(name, data.ToArray());
    }
}

public static class Channels
{
    public static ISampleProvider ToStereo(ISampleProvider sp) => sp.WaveFormat.Channels switch
    {
        1 => new MonoToStereoSampleProvider(sp),
        2 => sp,
        _ => new ChannelMap(sp, 2),
    };

    public static ISampleProvider FromStereo(ISampleProvider sp, int channels) => channels switch
    {
        2 => sp,
        1 => new StereoToMonoSampleProvider(sp) { LeftVolume = 0.5f, RightVolume = 0.5f },
        _ => new ChannelMap(sp, channels),
    };

    private sealed class ChannelMap(ISampleProvider source, int outChannels) : ISampleProvider
    {
        private float[] _buf = [];
        public WaveFormat WaveFormat { get; } =
            WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, outChannels);

        public int Read(float[] buffer, int offset, int count)
        {
            int inCh = source.WaveFormat.Channels;
            int frames = count / outChannels;
            if (_buf.Length < frames * inCh) _buf = new float[frames * inCh];
            int got = source.Read(_buf, 0, frames * inCh) / inCh;
            int copy = Math.Min(inCh, outChannels);
            for (int f = 0; f < got; f++)
                for (int c = 0; c < outChannels; c++)
                    buffer[offset + f * outChannels + c] = c < copy ? _buf[f * inCh + c] : 0f;
            return got * outChannels;
        }
    }
}

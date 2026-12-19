using NAudio.Wave;

namespace SoundMixer.Audio;

public static class ClipTools
{
    public static Clip Slice(Clip c, long start, long end, float gain, string? name = null)
    {
        start = Math.Clamp(start, 0, c.Frames);
        end = Math.Clamp(end, start, c.Frames);
        var d = new float[(end - start) * 2];
        var src = c.Data;
        for (long i = 0; i < d.Length; i++) d[i] = Math.Clamp(src[start * 2 + i] * gain, -1f, 1f);
        return new Clip(name ?? c.Name, d);
    }

    public static float Peak(Clip c, long start, long end)
    {
        var d = c.Data;
        float pk = 0;
        for (long i = Math.Max(0, start) * 2; i < Math.Min(end, c.Frames) * 2; i++)
        {
            float a = Math.Abs(d[i]);
            if (a > pk) pk = a;
        }
        return pk;
    }

    public static void SaveWav(Clip c, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var w = new WaveFileWriter(path, new WaveFormat(Clip.Rate, 16, 2));
        var buf = new byte[c.Data.Length * 2];
        for (int i = 0; i < c.Data.Length; i++)
        {
            short v = (short)Math.Round(Math.Clamp(c.Data[i], -1f, 1f) * 32767);
            buf[2 * i] = (byte)v;
            buf[2 * i + 1] = (byte)(v >> 8);
        }
        w.Write(buf, 0, buf.Length);
    }

    public static string UniquePath(string dir, string baseName, string ext)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(baseName.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        if (safe.Length == 0) safe = "sound";
        if (safe.Length > 80) safe = safe[..80];
        var path = Path.Combine(dir, safe + ext);
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(dir, $"{safe} ({i}){ext}");
        return path;
    }
}

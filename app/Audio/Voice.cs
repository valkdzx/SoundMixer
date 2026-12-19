namespace SoundMixer.Audio;

public sealed class Voice(int id, Clip clip, long startFrame, double startTime, float gain, bool noMic, string[]? mics = null)
{
    public int Id { get; } = id;
    public Clip Clip { get; } = clip;
    public long StartFrame { get; } = startFrame;
    public double StartTime { get; } = startTime;
    public float Gain { get; } = gain;
    public bool NoMic { get; } = noMic;
    public string[]? Mics { get; } = mics;

    public long FrameAt(double time) => StartFrame + (long)Math.Round((time - StartTime) * Clip.Rate);
    public double EndTime => StartTime + (double)(Clip.Frames - StartFrame) / Clip.Rate;
    public double PositionAt(double time) => Math.Clamp((double)FrameAt(time) / Clip.Rate, 0, Clip.Seconds);
}

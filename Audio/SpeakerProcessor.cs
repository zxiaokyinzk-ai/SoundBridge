using NAudio.Wave;

namespace AudioRouter.Audio;

public enum SpeakerChannel { Stereo, Left, Right, Mono }

// One processor per output. Settings are exchanged atomically; only the render thread owns the delay line.
internal sealed class SpeakerProcessor(ISampleProvider source) : ISampleProvider
{
    private sealed record Settings(SpeakerChannel Channel, int DelayMs);
    private Settings _settings = new(SpeakerChannel.Stereo, 0);
    private Settings? _applied;
    private float[] _delay = [];
    private int _position;
    public WaveFormat WaveFormat => source.WaveFormat;

    internal void Configure(SpeakerChannel channel, int delayMs)
    {
        if (!Enum.IsDefined(channel) || delayMs is < 0 or > 500) throw new ArgumentOutOfRangeException(nameof(delayMs));
        Volatile.Write(ref _settings, new(channel, delayMs));
    }

    public int Read(Span<float> buffer)
    {
        int count = source.Read(buffer);
        var settings = Volatile.Read(ref _settings);
        if (_applied?.DelayMs != settings.DelayMs)
        {
            _delay = new float[settings.DelayMs * 48 * 2];
            _position = 0;
        }
        _applied = settings;
        for (int i = 0; i + 1 < count; i += 2)
        {
            float left = buffer[i], right = buffer[i + 1];
            switch (settings.Channel)
            {
                case SpeakerChannel.Left: right = left; break;
                case SpeakerChannel.Right: left = right; break;
                case SpeakerChannel.Mono: left = right = (left + right) * .5f; break;
            }
            if (_delay.Length > 0)
            {
                buffer[i] = _delay[_position];
                buffer[i + 1] = _delay[_position + 1];
                _delay[_position] = left;
                _delay[_position + 1] = right;
                _position = (_position + 2) % _delay.Length;
            }
            else { buffer[i] = left; buffer[i + 1] = right; }
        }
        return count;
    }
}

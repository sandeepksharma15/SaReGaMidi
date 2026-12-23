using System;
using System.Collections.Generic;
using System.Linq;
using NAudio.Wave;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

[Flags]
internal enum StemChannels
{
    None = 0,
    Vocals = 1,
    Drums = 2,
    Bass = 4,
    Other = 8,
    Recording = 16,
    Accompaniment = Bass | Other
}

internal sealed class StemMix(WaveFormat? format = null) : ISampleProvider, IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<StemChannels, DemucsStemWave> _sources = [];
    private float[] _scratch = [];
    private StemChannels _playing;
    private int _frame;

    public WaveFormat WaveFormat { get; } = format ?? DemucsStemWave.Format;

    internal int Frames { get; private set; }

    internal static StemChannels Channel(RecordingStem stem) => stem switch
    {
        RecordingStem.Vocals => StemChannels.Vocals,
        RecordingStem.Drums => StemChannels.Drums,
        RecordingStem.Bass => StemChannels.Bass,
        RecordingStem.Other => StemChannels.Other,
        _ => throw new ArgumentOutOfRangeException(nameof(stem))
    };

    internal void SetSources(IEnumerable<(StemChannels Channel, string Path)> sources)
    {
        Dictionary<StemChannels, DemucsStemWave> opened = [];
        try
        {
            foreach ((StemChannels channel, string path) in sources)
                opened.Add(channel, new DemucsStemWave(path, WaveFormat));

            lock (_gate)
            {
                foreach ((StemChannels channel, DemucsStemWave reader) in opened)
                {
                    if (_sources.Remove(channel, out DemucsStemWave? previous))
                        previous.Dispose();
                    _sources.Add(channel, reader);
                }
                opened.Clear();
                Frames = _sources.Count == 0 ? 0 : _sources.Values.Max(reader => reader.Frames);
            }
        }
        finally
        {
            foreach (DemucsStemWave reader in opened.Values)
                reader.Dispose();
        }
    }

    internal void Select(StemChannels playing)
    {
        lock (_gate)
            _playing = playing;
    }

    internal void Seek(int frame)
    {
        lock (_gate)
            _frame = Math.Clamp(frame, 0, Frames);
    }

    public int Read(float[] buffer, int offset, int count)
        => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> buffer)
    {
        lock (_gate)
        {
            int channels = WaveFormat.Channels;
            int frameCount = Math.Min(buffer.Length / channels, Math.Max(0, Frames - _frame));
            int count = frameCount * channels;
            if (count == 0)
                return 0;

            Span<float> destination = buffer[..count];
            destination.Clear();
            if (_scratch.Length < count)
                _scratch = new float[count];

            foreach ((StemChannels channel, DemucsStemWave reader) in _sources)
            {
                if ((_playing & channel) == StemChannels.None)
                    continue;

                int read = reader.ReadAt(_frame, _scratch.AsSpan(0, count));
                for (int i = 0; i < read; i++)
                    destination[i] += _scratch[i];
            }

            // Fixed gain keeps the level of any already playing channel steady as others join.
            for (int i = 0; i < count; i++)
                destination[i] = Math.Clamp(destination[i] * 0.65f, -1, 1);

            _frame += frameCount;
            return count;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (DemucsStemWave reader in _sources.Values)
                reader.Dispose();
            _sources.Clear();
            _playing = StemChannels.None;
            Frames = _frame = 0;
        }
    }
}

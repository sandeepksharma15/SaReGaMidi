using System;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace SaReGaMidi.UI;

internal sealed class RecordingAudioPlayback : IDisposable
{
    private readonly MediaFoundationReader _reader;
    private readonly MediaFoundationResampler? _resampler;
    private readonly IWavePlayer _output;
    private readonly double _start;

    internal RecordingAudioPlayback(string path, double start, double end, float volume, Action<Exception> failed,
        Func<IWavePlayer>? createOutput = null)
    {
        MediaFoundationApi.Startup();
        _reader = new MediaFoundationReader(path);
        _output = createOutput?.Invoke() ?? new WaveOut { BufferMilliseconds = 40, NumberOfBuffers = 3 };
        try
        {
            _reader.CurrentTime = TimeSpan.FromSeconds(start);
            _start = _reader.CurrentTime.TotalSeconds;
            _resampler = new MediaFoundationResampler(_reader, new WaveFormat(44100, 16, 2));
            _output.PlaybackStopped += (_, e) =>
            {
                if (e.Exception is not null)
                    failed(e.Exception);
            };
            _output.Init(new PassageAudio(_resampler, Math.Min(end, _reader.TotalTime.TotalSeconds) - _start));
            _output.Volume = volume;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal double Position => _start + ((IWavePosition)_output).GetPosition() / (double)_output.OutputWaveFormat.AverageBytesPerSecond;
    internal bool Playing => _output.PlaybackState == PlaybackState.Playing;
    internal void Play() => _output.Play();
    internal void SetVolume(float volume) => _output.Volume = volume;

    public void Dispose()
    {
        try
        {
            _output.Dispose();
        }
        finally
        {
            try
            {
                _resampler?.Dispose();
            }
            finally
            {
                _reader.Dispose();
            }
        }
    }

    private sealed class PassageAudio(IWaveProvider reader, double lengthSeconds) : IWaveProvider
    {
        private long _remaining = (long)Math.Ceiling(Math.Max(0, lengthSeconds) * reader.WaveFormat.SampleRate)
            * reader.WaveFormat.BlockAlign;

        public WaveFormat WaveFormat => reader.WaveFormat;

        public int Read(byte[] buffer, int offset, int count)
            => Read(buffer.AsSpan(offset, count));

        public int Read(Span<byte> buffer)
        {
            if (_remaining == 0)
                return 0;
            int bytes = reader.Read(buffer[..(int)Math.Min(buffer.Length, _remaining)]);
            _remaining -= bytes;
            return bytes;
        }
    }
}

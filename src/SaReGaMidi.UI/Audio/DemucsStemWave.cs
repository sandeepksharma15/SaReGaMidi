using System;
using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace SaReGaMidi.UI;

internal sealed class DemucsStemWave : IDisposable
{
    internal static readonly WaveFormat Format = WaveFormat.CreateIeeeFloatWaveFormat(DemucsSeparation.SampleRate, 1);
    private readonly WaveFileReader _reader;

    internal DemucsStemWave(string path)
    {
        _reader = new WaveFileReader(path);
        if (!_reader.WaveFormat.Equals(Format) || _reader.Length % sizeof(float) != 0)
        {
            _reader.Dispose();
            throw new InvalidDataException("The Demucs stem is not a 44.1 kHz mono float WAV.");
        }
    }

    internal int Frames => checked((int)(_reader.Length / sizeof(float)));

    internal int ReadAt(int position, Span<float> samples)
    {
        if (position >= Frames)
            return 0;

        long offset = (long)position * sizeof(float);
        if (_reader.Position != offset)
            _reader.Position = offset;

        return _reader.Read(MemoryMarshal.AsBytes(samples)) / sizeof(float);
    }

    public void Dispose() => _reader.Dispose();
}

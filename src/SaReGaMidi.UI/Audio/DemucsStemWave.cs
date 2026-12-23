using System;
using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace SaReGaMidi.UI;

internal sealed class DemucsStemWave : IDisposable
{
    internal static readonly WaveFormat Format = WaveFormat.CreateIeeeFloatWaveFormat(DemucsSeparation.SampleRate, 1);
    private readonly WaveFileReader _reader;
    private readonly int _blockAlign;

    internal DemucsStemWave(string path, WaveFormat? format = null)
    {
        format ??= Format;
        _blockAlign = format.BlockAlign;
        _reader = new WaveFileReader(path);
        if (!_reader.WaveFormat.Equals(format) || _reader.Length % _blockAlign != 0)
        {
            _reader.Dispose();
            throw new InvalidDataException("The WAV format does not match the playback timeline.");
        }
    }

    internal int Frames => checked((int)(_reader.Length / _blockAlign));

    internal int ReadAt(int position, Span<float> samples)
    {
        if (position >= Frames)
            return 0;

        long offset = (long)position * _blockAlign;
        if (_reader.Position != offset)
            _reader.Position = offset;

        return _reader.Read(MemoryMarshal.AsBytes(samples)) / sizeof(float);
    }

    public void Dispose() => _reader.Dispose();
}

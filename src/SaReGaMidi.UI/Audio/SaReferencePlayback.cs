using System;
using System.IO;
using NAudio.Wave;

namespace SaReGaMidi.UI;

internal sealed class SaReferencePlayback : IDisposable
{
    private RawSourceWaveStream? _wave;
    private WaveOut? _output;

    internal void Play(int midi, double cents)
    {
        Dispose();
        const int rate = 22050;
        const int length = rate * 3 / 2;
        double hertz = 440 * Math.Pow(2, (midi - 69 + cents / 100) / 12);
        MemoryStream wave = new(length * sizeof(short));
        using (BinaryWriter writer = new(wave, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            for (int sample = 0; sample < length; sample++)
            {
                double envelope = Math.Min(1, Math.Min(sample, length - sample) / (rate * .04));
                writer.Write((short)(7200 * envelope * Math.Sin(2 * Math.PI * hertz * sample / rate)));
            }
        }
        wave.Position = 0;
        _wave = new RawSourceWaveStream(wave, new WaveFormat(rate, 16, 1));
        _output = new WaveOut();
        try
        {
            _output.Init(_wave);
            _output.Play();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        WaveOut? output = _output;
        RawSourceWaveStream? wave = _wave;
        _output = null;
        _wave = null;
        try
        {
            output?.Dispose();
        }
        finally
        {
            wave?.Dispose();
        }
    }
}

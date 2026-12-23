using System;
using System.IO;
using System.Linq;
using System.Threading;
using NAudio.Dsp;
using NAudio.Wave;

namespace SaReGaMidi.UI;

internal readonly record struct RecordingCleanup(bool RemoveDc, int HumHz)
{
    internal bool IsEnabled => RemoveDc || HumHz != 0;
}

internal sealed record RecordingQuality(int Frames, double[] Peaks, double[] Rms, double[] Dc,
    long FullScaleSamples, bool PossibleHum50, bool PossibleHum60);

internal static class RecordingPreparation
{
    internal const string PreparedFile = "prepared.wav";
    internal const int Rate = DemucsSeparation.SampleRate;

    internal static WaveFormat PreviewFormat(int sourceChannels) =>
        WaveFormat.CreateIeeeFloatWaveFormat(Rate, Math.Clamp(sourceChannels, 1, 2));

    internal static RecordingQuality Check(string source, string before, WaveFormat format, int maximumMinutes,
        CancellationToken token)
    {
        RecordingQualityMeter meter = new(format.Channels);
        RecordingQuality? quality = null;
        WriteAtomic(before, format, token, writer =>
        {
            RecordingAudio.ReadBlocks(source, format.SampleRate, format.Channels, maximumMinutes, token, (samples, count) =>
            {
                meter.Add(samples.AsSpan(0, count));
                writer.WriteSamples(samples, 0, count);
            });
            quality = meter.Result();
        });
        return quality!;
    }

    internal static void Clean(string before, string after, WaveFormat format, RecordingQuality quality,
        RecordingCleanup options, CancellationToken token)
    {
        if (!options.IsEnabled || options.HumHz is not (0 or 50 or 60))
            throw new ArgumentException("Select DC removal or a supported hum frequency.", nameof(options));

        using DemucsStemWave original = new(before, format);
        int channels = format.Channels;
        // A narrow notch preserves low percussion and bass away from the selected hum frequency.
        BiQuadFilter[] filters = options.HumHz > 0
            ? Enumerable.Range(0, channels).Select(_ => BiQuadFilter.NotchFilter(format.SampleRate, options.HumHz, 30)).ToArray()
            : [];
        float[] buffer = new float[4096 * channels];
        WriteAtomic(after, format, token, writer =>
        {
            for (int frame = 0; frame < original.Frames; frame += buffer.Length / channels)
            {
                token.ThrowIfCancellationRequested();
                int count = original.ReadAt(frame, buffer);
                if (count <= 0)
                    throw new EndOfStreamException("The preparation WAV ended unexpectedly.");

                for (int i = 0; i < count; i += channels)
                {
                    for (int channel = 0; channel < channels; channel++)
                    {
                        float sample = buffer[i + channel];
                        if (options.RemoveDc)
                            sample -= (float)quality.Dc[channel];
                        if (filters.Length > 0)
                            sample = filters[channel].Transform(sample);
                        buffer[i + channel] = sample;
                    }
                }
                writer.WriteSamples(buffer, 0, count);
            }
        });
    }

    private static void WriteAtomic(string path, WaveFormat format, CancellationToken token, Action<WaveFileWriter> write)
    {
        string incomplete = path + ".part";
        try
        {
            using (WaveFileWriter writer = new(incomplete, format))
                write(writer);
            token.ThrowIfCancellationRequested();
            File.Move(incomplete, path);
        }
        finally
        {
            File.Delete(incomplete);
        }
    }
}

internal sealed class RecordingQualityMeter(int channels)
{
    private const int Rate = RecordingPreparation.Rate;
    private static readonly double[] _coefficients = new[] { 47, 50, 53, 57, 60, 63 }
        .Select(frequency => 2 * Math.Cos(Math.Tau * frequency / Rate)).ToArray();

    private readonly double[] _peak = new double[channels];
    private readonly double[] _sum = new double[channels];
    private readonly double[] _squares = new double[channels];
    private readonly double[] _previous = new double[_coefficients.Length * channels];
    private readonly double[] _earlier = new double[_coefficients.Length * channels];
    private int _frames;
    private long _fullScale;
    private int _measuredSeconds;
    private int _hum50;
    private int _hum60;

    internal void Add(ReadOnlySpan<float> samples)
    {
        for (int i = 0; i < samples.Length; i += channels)
        {
            bool measureHum = (_frames / Rate) % 4 == 0;
            for (int channel = 0; channel < channels; channel++)
            {
                float sample = samples[i + channel];
                double magnitude = Math.Abs(sample);
                _peak[channel] = Math.Max(_peak[channel], magnitude);
                _sum[channel] += sample;
                _squares[channel] += sample * (double)sample;
                if (magnitude >= 0.999)
                    _fullScale++;

                if (measureHum)
                {
                    int offset = channel * _coefficients.Length;
                    for (int bin = 0; bin < _coefficients.Length; bin++)
                    {
                        int index = offset + bin;
                        double next = sample + (_coefficients[bin] * _previous[index]) - _earlier[index];
                        _earlier[index] = _previous[index];
                        _previous[index] = next;
                    }
                }
            }

            _frames++;
            if (measureHum && _frames % Rate == 0)
                FinishHumMeasurement();
        }
    }

    internal RecordingQuality Result()
    {
        if (_frames == 0)
            throw new InvalidDataException("The recording contained no decodable audio.");

        return new RecordingQuality(_frames, _peak.ToArray(), _squares.Select(sum => Math.Sqrt(sum / _frames)).ToArray(),
            _sum.Select(sum => sum / _frames).ToArray(), _fullScale,
            _hum50 >= 2 && _hum50 * 5 >= _measuredSeconds * 3,
            _hum60 >= 2 && _hum60 * 5 >= _measuredSeconds * 3);
    }

    private void FinishHumMeasurement()
    {
        bool has50 = false;
        bool has60 = false;
        for (int offset = 0; offset < _previous.Length; offset += _coefficients.Length)
        {
            has50 |= IsProminent(1);
            has60 |= IsProminent(4);

            bool IsProminent(int bin)
            {
                const double powerFloor = (0.003 * Rate / 2) * (0.003 * Rate / 2);
                return Power(bin) >= powerFloor && Power(bin) >= 16 * Math.Max(Power(bin - 1), Power(bin + 1));
            }

            double Power(int bin)
            {
                double previous = _previous[offset + bin];
                double earlier = _earlier[offset + bin];
                return (previous * previous) + (earlier * earlier) - (_coefficients[bin] * previous * earlier);
            }
        }
        _measuredSeconds++;
        if (has50)
            _hum50++;
        if (has60)
            _hum60++;
        Array.Clear(_previous);
        Array.Clear(_earlier);
    }
}

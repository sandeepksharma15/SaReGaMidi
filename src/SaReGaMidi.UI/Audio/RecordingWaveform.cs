using System;
using System.IO;
using System.Threading;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace SaReGaMidi.UI;

internal static class RecordingWaveform
{
    internal static float[] Read(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        MediaFoundationApi.Startup();
        using MediaFoundationReader reader = new(path);
        ISampleProvider samples = reader.ToSampleProvider();
        float[] peaks = new float[600];
        int channels = samples.WaveFormat.Channels;
        double expectedSamples = Math.Max(1, reader.TotalTime.TotalSeconds * samples.WaveFormat.SampleRate * channels);
        float[] buffer = new float[16384];
        Span<float> frames = buffer.AsSpan(0, buffer.Length - buffer.Length % channels);
        long position = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int count = samples.Read(frames);
            if (count == 0)
                break;

            for (int index = 0; index < count; index++)
            {
                int bin = (int)Math.Min(peaks.Length - 1, (position + index) * peaks.Length / expectedSamples);
                float sample = buffer[index];
                if (float.IsFinite(sample))
                    peaks[bin] = Math.Max(peaks[bin], Math.Abs(sample));
            }
            position += count;
        }

        if (position == 0)
            throw new InvalidDataException("The recording contains no audio samples.");

        float maximum = 0.001f;
        foreach (float peak in peaks)
            maximum = Math.Max(maximum, peak);
        for (int index = 0; index < peaks.Length; index++)
            peaks[index] /= maximum;
        return peaks;
    }
}

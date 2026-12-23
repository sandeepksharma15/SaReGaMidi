using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace SaReGaMidi.UI;

internal static class RecordingAudio
{
    internal static float[] Decode(string path, int sampleRate, int channels, int maximumMinutes,
        CancellationToken cancellationToken)
    {
        List<float> samples = [];
        ReadBlocks(path, sampleRate, channels, maximumMinutes, cancellationToken,
            (buffer, count) => samples.AddRange(buffer.AsSpan(0, count)));
        return samples.ToArray();
    }

    internal static void ReadBlocks(string path, int sampleRate, int channels, int maximumMinutes,
        CancellationToken cancellationToken, Action<float[], int> consume)
    {
        MediaFoundationApi.Startup();
        using MediaFoundationReader reader = new(path);
        using MediaFoundationResampler resampler = new(reader,
            WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels))
        {
            ResamplerQuality = 60
        };

        float[] samples = new float[2048 * channels];
        Span<byte> buffer = MemoryMarshal.AsBytes(samples.AsSpan());
        int total = 0;
        int bytes;
        while ((bytes = resampler.Read(buffer)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (bytes % (sizeof(float) * channels) != 0)
                throw new InvalidDataException("The decoder returned a partial audio frame.");
            int count = bytes / sizeof(float);
            total += count;
            if (total > sampleRate * channels * 60 * maximumMinutes)
                throw new InvalidDataException($"Choose a recording of {maximumMinutes} minutes or less for this import mode.");
            for (int i = 0; i < count; i++)
            {
                if (!float.IsFinite(samples[i]))
                    samples[i] = 0;
            }
            consume(samples, count);
        }
    }
    internal static void WriteStem(string path, float[] samples, CancellationToken token)
    {
        string temporary = path + ".part";
        try
        {
            using (WaveFileWriter writer = new(temporary, WaveFormat.CreateIeeeFloatWaveFormat(DemucsSeparation.SampleRate, 1)))
            {
                for (int offset = 0; offset < samples.Length; offset += 8192)
                {
                    token.ThrowIfCancellationRequested();
                    writer.WriteSamples(samples, offset, Math.Min(8192, samples.Length - offset));
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

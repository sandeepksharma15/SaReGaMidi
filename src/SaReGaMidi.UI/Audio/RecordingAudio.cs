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
        MediaFoundationApi.Startup();
        using MediaFoundationReader reader = new(path);
        using MediaFoundationResampler resampler = new(reader,
            WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels))
        {
            ResamplerQuality = 60
        };

        byte[] buffer = new byte[8192];
        List<float> samples = [];
        int count;
        while ((count = resampler.Read(buffer.AsSpan())) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (float sample in MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, count)))
                samples.Add(float.IsFinite(sample) ? sample : 0);

            if (samples.Count > sampleRate * channels * 60 * maximumMinutes)
                throw new InvalidDataException($"Choose a recording of {maximumMinutes} minutes or less for this import mode.");
        }
        return samples.ToArray();
    }
}

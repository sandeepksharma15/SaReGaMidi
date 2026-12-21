using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.MediaFoundation;
using NAudio.Wave;
using SaReGaMidi.Music.Audio;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

internal static class RecordingAudio
{
    internal static CompositionScore Analyze(string path, string title, string? vocalModel,
        CancellationToken cancellationToken)
    {
        float[]? pulseSource = null;
        if (vocalModel is not null)
        {
            pulseSource = Decode(path, RecordingTranscription.SampleRate, 1, 10, cancellationToken);
            float[] stereo = Decode(path, VocalSeparation.SampleRate, 2, 10, cancellationToken);
            float[] vocal = VocalSeparation.Extract(stereo, vocalModel, cancellationToken);
            path = Path.Combine(Path.GetDirectoryName(path)!, "vocals.wav");
            using WaveFileWriter writer = new(path, WaveFormat.CreateIeeeFloatWaveFormat(VocalSeparation.SampleRate, 1));
            writer.WriteSamples(vocal, 0, vocal.Length);
        }

        float[] samples = Decode(path, RecordingTranscription.SampleRate, 1, 30, cancellationToken);
        return RecordingTranscription.Create(samples, title, cancellationToken, pulseSource);
    }

    private static float[] Decode(string path, int sampleRate, int channels, int maximumMinutes,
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

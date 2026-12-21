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
    internal static CompositionScore Analyze(string path, string title, string? modelFolder,
        CancellationToken cancellationToken)
    {
        if (modelFolder is null)
        {
            float[] solo = Decode(path, RecordingTranscription.SampleRate, 1, 30, cancellationToken);
            return RecordingTranscription.Create(solo, title, cancellationToken);
        }

        if (!DemucsSeparation.HasAllModels(modelFolder))
            throw new InvalidDataException("Select a local folder containing all four HT-Demucs specialists.");

        float[] pulseSource = Decode(path, RecordingTranscription.SampleRate, 1, 10, cancellationToken);
        float[] stereo = Decode(path, DemucsSeparation.SampleRate, 2, 10, cancellationToken);
        string folder = Path.GetDirectoryName(path)!;
        Dictionary<RecordingStem, float[]> separated = [];
        foreach (RecordingStem stem in Enum.GetValues<RecordingStem>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            float[] samples = DemucsSeparation.Extract(stereo, DemucsSeparation.ModelPath(modelFolder, stem),
                stem, cancellationToken);
            string wavPath = Path.Combine(folder, $"{DemucsSeparation.StemName(stem)}.wav");
            using (WaveFileWriter writer = new(wavPath, WaveFormat.CreateIeeeFloatWaveFormat(DemucsSeparation.SampleRate, 1)))
                writer.WriteSamples(samples, 0, samples.Length);

            separated.Add(stem, Decode(wavPath, RecordingTranscription.SampleRate, 1, 10, cancellationToken));
        }

        float[] vocal = separated[RecordingStem.Vocals];
        separated.Remove(RecordingStem.Vocals);
        return RecordingTranscription.Create(vocal, title, cancellationToken, pulseSource, separated);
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

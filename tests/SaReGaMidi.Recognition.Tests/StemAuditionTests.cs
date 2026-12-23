using System;
using System.IO;
using System.Linq;
using System.Threading;
using SaReGaMidi.Music.Score;
using SaReGaMidi.UI;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class StemAuditionTests
{
    [Fact]
    public void Mixer_AddsAndSwapsStemsAtTheCurrentFrame()
    {
        StemMix mix = new();
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            float[] drums = Enumerable.Range(0, 12).Select(frame => frame * 0.01f).ToArray();
            float[] bass = drums.Select(sample => sample * 2).ToArray();
            float[] recovered = drums.Select(sample => sample * 3).ToArray();
            string Write(string name, float[] samples)
            {
                string path = Path.Combine(folder.FullName, name);
                RecordingAudio.WriteStem(path, samples, TestContext.Current.CancellationToken);
                return path;
            }

            mix.SetSources([(StemChannels.Drums, Write("drums.wav", drums)), (StemChannels.Bass, Write("bass.wav", bass))]);
            mix.Seek(4);
            mix.Select(StemChannels.Drums);
            float[] actual = new float[2];
            Assert.Equal(2, mix.Read(actual));
            Assert.Equal(drums[4] * 0.65f, actual[0]);

            mix.Select(StemChannels.Drums | StemChannels.Bass);
            Assert.Equal(2, mix.Read(actual));
            Assert.Equal((drums[6] + bass[6]) * 0.65f, actual[0]);

            mix.SetSources([(StemChannels.Drums, Write("recovered.wav", recovered))]);
            Assert.Equal(2, mix.Read(actual));
            Assert.Equal((recovered[8] + bass[8]) * 0.65f, actual[0]);

            mix.Select(StemChannels.Bass);
            Assert.Equal(2, mix.Read(actual));
            Assert.Equal(bass[10] * 0.65f, actual[0]);
            Assert.Equal(0, mix.Read(actual));
        }
        finally
        {
            mix.Dispose();
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Recovery_TransfersAttacksAndPreservesTheBackingSampleBySample()
    {
        const int rate = DemucsSeparation.SampleRate;
        float[] drums = new float[3 * rate];
        float[] bass = new float[drums.Length];
        float[] other = new float[drums.Length];
        for (int frame = 0; frame < drums.Length; frame++)
        {
            double time = frame / (double)rate;
            bass[frame] = (float)(0.02 * Math.Sin(Math.Tau * 140 * time));
            other[frame] = (float)(0.02 * Math.Sin(Math.Tau * 550 * time));
            bass[frame] += Stroke(time - 1, 90, 0.23);
            other[frame] += Stroke(time - 2, 980, 0.27);
        }

        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            string result = Directory.CreateDirectory(Path.Combine(folder.FullName, "recovered")).FullName;
            string PathFor(RecordingStem stem) => Path.Combine(folder.FullName, $"{DemucsSeparation.StemName(stem)}.wav");
            CancellationToken token = TestContext.Current.CancellationToken;
            RecordingAudio.WriteStem(PathFor(RecordingStem.Drums), drums, token);
            RecordingAudio.WriteStem(PathFor(RecordingStem.Bass), bass, token);
            RecordingAudio.WriteStem(PathFor(RecordingStem.Other), other, token);

            int attacks = TablaRecovery.Write(PathFor, result, new Progress<RecordingProgress>(), token);
            float[] newDrums = Read(RecordingStem.Drums);
            float[] newBass = Read(RecordingStem.Bass);
            float[] newOther = Read(RecordingStem.Other);

            Assert.True(attacks >= 2);
            Assert.True(newDrums.Skip(rate).Take(rate / 10).Max(Math.Abs) > 0.02);
            Assert.True(newDrums.Skip(2 * rate).Take(rate / 10).Max(Math.Abs) > 0.02);
            Assert.All(newDrums.Take(rate / 2), sample => Assert.Equal(0f, sample));
            for (int i = 0; i < drums.Length; i++)
                Assert.InRange(Math.Abs(newDrums[i] + newBass[i] + newOther[i] - bass[i] - other[i]), 0, 1e-7);
            float[] Read(RecordingStem stem)
            {
                using DemucsStemWave wave = new(Path.Combine(result, Path.GetFileName(PathFor(stem))));
                float[] samples = new float[wave.Frames];
                Assert.Equal(drums.Length, wave.ReadAt(0, samples));
                return samples;
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        static float Stroke(double time, double frequency, double amplitude) =>
            time is >= 0 and < 0.16 ? (float)(amplitude * Math.Exp(-26 * time) * Math.Sin(Math.Tau * frequency * time)) : 0;
    }
}

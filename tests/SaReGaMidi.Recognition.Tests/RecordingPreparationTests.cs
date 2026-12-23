using System;
using System.IO;
using System.Threading;
using NAudio.Wave;
using SaReGaMidi.UI;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class RecordingPreparationTests
{
    [Fact]
    public void Cleanup_RemovesSelectedHumAndDcWithoutMovingStereoFrames()
    {
        const int rate = RecordingPreparation.Rate;
        const int channels = 2;
        const int duration = 6;
        float[] stereo = new float[duration * rate * channels];
        for (int frame = 0; frame < stereo.Length / channels; frame++)
        {
            double time = (double)frame / rate;
            stereo[2 * frame] = (float)(0.02 + (0.12 * Math.Sin(Math.Tau * 50 * time))
                + (0.24 * Math.Sin(Math.Tau * 380 * time)));
            stereo[2 * frame + 1] = (float)(-0.04 + (0.09 * Math.Sin(Math.Tau * 50 * time))
                + (0.32 * Math.Sin(Math.Tau * 620 * time)));
        }
        stereo[2 * rate] = 1f;
        RecordingQualityMeter meter = new(channels);
        meter.Add(stereo);
        RecordingQuality quality = meter.Result();
        Assert.True(quality.PossibleHum50);
        Assert.False(quality.PossibleHum60);
        Assert.Equal(1, quality.FullScaleSamples);
        Assert.InRange(quality.Dc[0], .019, .021);
        Assert.InRange(quality.Dc[1], -.041, -.039);

        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            string before = Path.Combine(folder.FullName, "before.wav");
            string after = Path.Combine(folder.FullName, "after.wav");
            WaveFormat format = RecordingPreparation.PreviewFormat(channels);
            using (WaveFileWriter writer = new(before, format))
                writer.WriteSamples(stereo, 0, stereo.Length);
            CancellationToken token = TestContext.Current.CancellationToken;

            RecordingPreparation.Clean(before, after, format, quality, new RecordingCleanup(true, 50), token);
            using DemucsStemWave cleaned = new(after, format);
            Assert.Equal(quality.Frames, cleaned.Frames);
            float[] excerpt = new float[rate * channels];
            Assert.Equal(excerpt.Length, cleaned.ReadAt(4 * rate, excerpt));

            for (int channel = 0; channel < channels; channel++)
            {
                double wave = 0;
                double dc = 0;
                double hum = 0;
                int frequency = channel == 0 ? 380 : 620;
                for (int frame = 0; frame < rate; frame++)
                {
                    float sample = excerpt[(channels * frame) + channel];
                    double time = (double)frame / rate;
                    dc += sample;
                    hum += sample * Math.Sin(Math.Tau * 50 * time);
                    wave += sample * Math.Sin(Math.Tau * frequency * time);
                }
                Assert.InRange(Math.Abs(dc / rate), 0, .001);
                Assert.InRange(Math.Abs(2 * hum / rate), 0, .01);
                double amplitude = channel == 0 ? .24 : .32;
                Assert.InRange(2 * wave / rate, amplitude - .002, amplitude + .002);
            }

            using StemMix mix = new(format);
            mix.SetSources([(StemChannels.Recording, before)]);
            mix.Select(StemChannels.Recording);
            mix.Seek(4 * rate);
            Assert.Equal(4, mix.Read(new float[4]));
            mix.SetSources([(StemChannels.Recording, after)]);
            float[] switched = new float[4];
            Assert.Equal(4, mix.Read(switched));
            for (int sample = 0; sample < switched.Length; sample++)
                Assert.Equal(excerpt[4 + sample] * .65f, switched[sample]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NAudio.Midi;
using SaReGaMidi.UI;
using SaReGaMidi.Music.Audio;
using SaReGaMidi.Music.Score;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class RecordingTranscriptionTests
{
    [Fact]
    public void Create_GlideAndGrace_PreservesEditableMeendAndKan()
    {
        List<float> samples = [];
        double phase = 0;
        Append(0.20, 0, 0);
        Append(0.90, 60, 60);
        Append(0.28, 60, 65);
        Append(0.60, 65, 65);
        Append(0.20, 0, 0);
        Append(0.09, 63, 63);
        Append(0.65, 65, 65);
        Append(0.15, 0, 0);

        CompositionScore score = RecordingTranscription.Create(samples.ToArray(), "Glide and grace",
            TestContext.Current.CancellationToken);
        ScoreMaatra[] maatras = Assert.Single(score.Sections).Maatras.ToArray();
        SwaraEvent[] notes = maatras.SelectMany(maatra => maatra.Swaras).ToArray();

        Assert.Contains(notes, note => note.MeendToNext);
        Assert.Contains(notes, note => note.KanSwara.HasValue);
        Assert.Contains(notes, note => note.Kind == SwaraEventKind.Sustain);
        Assert.Contains(notes, note => note.Kind == SwaraEventKind.Silence);
        Assert.All(maatras, maatra =>
        {
            Assert.Equal(0, maatra.SourcePage);
            string written = MaatraNotation.Format(maatra.Swaras);
            Assert.Equal(written, MaatraNotation.Format(MaatraNotation.Parse(written)));
        });

        void Append(double seconds, double startNote, double endNote)
        {
            int length = (int)(seconds * RecordingTranscription.SampleRate);
            for (int index = 0; index < length; index++)
            {
                double midi = startNote + ((endNote - startNote) * index / length);
                double hertz = 440 * Math.Pow(2, (midi - 69) / 12);
                phase += 2 * Math.PI * hertz / RecordingTranscription.SampleRate;
                samples.Add(startNote == 0 ? 0 : (float)(0.3 * Math.Sin(phase)));
            }
        }
    }

    [Fact]
    public async Task Create_PulseChanges_ExportsAndReopensTempoMap()
    {
        const int rate = RecordingTranscription.SampleRate;
        float[] vocal = Enumerable.Range(0, rate * 17)
            .Select(sample => (float)(0.18 * Math.Sin(2 * Math.PI * 220 * sample / rate))).ToArray();
        float[] mix = (float[])vocal.Clone();
        for (int index = 0; index < 24; index++)
        {
            double seconds = 0.2 + (index < 10 ? index : 10 + (index - 10) * 0.5);
            int start = (int)(seconds * rate);
            for (int sample = start; sample < Math.Min(start + 100, mix.Length); sample++)
                mix[sample] += sample % 2 == 0 ? 0.7f : -0.7f;
        }

        CompositionScore score = RecordingTranscription.Create(vocal, "Changing pulse",
            TestContext.Current.CancellationToken, mix);
        Assert.Equal(2, score.Sections.Count);
        Assert.InRange(score.Sections[0].RecordingBpm!.Value, 57, 62);
        Assert.InRange(score.Sections[1].RecordingBpm!.Value, 117, 123);

        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            ScoreFile file = new(folder.FullName, 0);
            await file.SaveAsync(score);
            CompositionScore loaded = Assert.IsType<CompositionScore>(await file.LoadAsync());
            int boundary = loaded.Sections[0].Maatras.Count;
            int end = loaded.Sections[1].Maatras.Count;
            MidiFile complete = WriteMidi(loaded, new ScorePass("Whole recording", 0, boundary + end));
            TempoEvent[] tempos = complete.Events[0].OfType<TempoEvent>().ToArray();
            Assert.Equal([0, boundary * 960L, (boundary + end - 1) * 960L], tempos.Select(item => item.AbsoluteTime));
            Assert.InRange(tempos[0].MicrosecondsPerQuarterNote, 960000, 1050000);
            Assert.InRange(tempos[1].MicrosecondsPerQuarterNote, 480000, 520000);
            Assert.Contains(complete.Events[0].OfType<NoteOnEvent>(),
                note => note.Velocity > 0 && note.AbsoluteTime < tempos[1].AbsoluteTime && note.OffEvent.AbsoluteTime > tempos[1].AbsoluteTime);

            MidiFile latter = WriteMidi(loaded, new ScorePass("Second section", boundary, end));
            TempoEvent initial = latter.Events[0].OfType<TempoEvent>().First();
            Assert.Equal(0, initial.AbsoluteTime);
            Assert.Equal(tempos[1].MicrosecondsPerQuarterNote, initial.MicrosecondsPerQuarterNote);
            double encodedSeconds = (tempos[0].MicrosecondsPerQuarterNote * boundary
                + tempos[1].MicrosecondsPerQuarterNote * (end - 1) + tempos[2].MicrosecondsPerQuarterNote) / 1_000_000d;
            Assert.Equal(17, encodedSeconds, 5);
            Assert.Contains(latter.Events[0].OfType<NoteOnEvent>(), note => note.Velocity > 0 && note.AbsoluteTime == 0);
            Assert.Contains("layakari", loaded.Sections[1].Maatras[0].Annotation, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        static MidiFile WriteMidi(CompositionScore score, ScorePass passage)
            => new(new MemoryStream(MidiScoreExport.Render(score, passage, score.RecordingSa!.Value, 90)), true);
    }

    [Theory]
    [InlineData(2.2, 0.25, "andolan")]
    [InlineData(5.0, 0.3, "vibrato")]
    [InlineData(5.0, 0.8, "gamak")]
    public void Create_OscillatingPitch_LabelsLikelyOrnament(double oscillationHertz, double semitones, string expected)
    {
        const int rate = RecordingTranscription.SampleRate;
        float[] samples = new float[rate * 3];
        double phase = 0;
        for (int sample = 0; sample < samples.Length; sample++)
        {
            double offset = semitones * Math.Sin(2 * Math.PI * oscillationHertz * sample / rate);
            phase += 2 * Math.PI * 220 * Math.Pow(2, offset / 12) / rate;
            samples[sample] = (float)(0.25 * Math.Sin(phase));
        }

        CompositionScore score = RecordingTranscription.Create(samples, "Oscillation", TestContext.Current.CancellationToken);
        ScoreSection section = Assert.Single(score.Sections);
        Assert.Null(section.RecordingBpm);
        Assert.Contains(section.Maatras, maatra => maatra.Annotation.Contains($"Possible {expected}.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Create_SeparatedStems_RoundTripsAndExportsIndependentChannels()
    {
        const int rate = RecordingTranscription.SampleRate;
        float[] drums = new float[rate * 3];
        for (int pulse = 2000; pulse < drums.Length; pulse += 4000)
        {
            for (int frame = 0; frame < 200; frame++)
                drums[pulse + frame] = (float)(0.7 * Math.Sin(2 * Math.PI * 76 * frame / rate) * (200 - frame) / 200);
        }

        Dictionary<RecordingStem, float[]> stems = new()
        {
            [RecordingStem.Bass] = Tone(55),
            [RecordingStem.Drums] = drums,
            [RecordingStem.Other] = Tone(329.628)
        };
        CompositionScore score = RecordingTranscription.Create(new float[drums.Length], "Instrumental recording",
            TestContext.Current.CancellationToken, accompaniment: stems);

        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            ScoreFile file = new(folder.FullName, 0);
            await file.SaveAsync(score);
            CompositionScore loaded = Assert.IsType<CompositionScore>(await file.LoadAsync());
            Assert.True(loaded.HasRecordingStems);
            Assert.Equal(60, loaded.RecordingSa);
            int length = loaded.Sections.Sum(section => section.Maatras.Count);
            byte[] rendered = MidiScoreExport.Render(loaded, new ScorePass("Whole recording", 0, length), 62, 90);
            MidiFile midi = new(new MemoryStream(rendered), true);
            Assert.Equal(4, midi.Tracks);
            Assert.Empty(Attacks(midi, 0));
            Assert.NotEmpty(Attacks(midi, 1));
            Assert.All(Attacks(midi, 1), note =>
            {
                Assert.Equal(10, note.Channel);
                Assert.Equal(36, note.NoteNumber);
            });
            Assert.Contains(Attacks(midi, 2), note => note.Channel == 2 && note.NoteNumber == 66);
            Assert.Contains(Attacks(midi, 3), note => note.Channel == 3 && note.NoteNumber == 35);

            byte[] excerpt = MidiScoreExport.Render(loaded, new ScorePass("Excerpt", 1, 1), 60, 90);
            MidiFile excerptFile = new(new MemoryStream(excerpt), true);
            Assert.Contains(Attacks(excerptFile, 3), note => note.NoteNumber == 33
                && note.AbsoluteTime == 0 && note.NoteLength <= 960);
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        static float[] Tone(double hertz) => Enumerable.Range(0, rate * 3)
            .Select(sample => (float)(0.3 * Math.Sin(2 * Math.PI * hertz * sample / rate))).ToArray();

        static IEnumerable<NoteOnEvent> Attacks(MidiFile midi, int track)
            => midi.Events[track].OfType<NoteOnEvent>().Where(note => note.Velocity > 0);
    }

    [Fact]
    public void Create_Silence_RejectsTheEmptyDraft()
        => Assert.Throws<ArgumentException>(() => RecordingTranscription.Create(
            new float[RecordingTranscription.SampleRate], "Silence", TestContext.Current.CancellationToken));
}

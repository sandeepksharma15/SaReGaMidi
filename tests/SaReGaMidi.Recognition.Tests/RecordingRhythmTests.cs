using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NAudio.Midi;
using SaReGaMidi.Music.Audio;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;
using SaReGaMidi.UI;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class RecordingRhythmTests
{
    [Fact]
    public void Analyze_DadraAndWesternSixPulseSections_RankTheirOwnPatterns()
    {
        const int cycles = 8;
        const double pulseSeconds = .25;
        const int length = 6 * cycles;
        float[] dadra = Groove([.78, .54, .00, .23, .00, .00], [.38, .31, .54, .51, .51, .48], cycles, pulseSeconds);
        float[] compound = Groove([.8, .04, .04, .54, .04, .04], [.36, .17, .19, .30, .17, .19], cycles, pulseSeconds);
        CompositionScore score = Score(Section("Dadra phrase", length, 0), Section("Compound phrase", length, length * pulseSeconds))
            with { RecordingEndSeconds = 2 * length * pulseSeconds };

        CompositionScore reviewed = RecordingRhythmAnalysis.Analyze(score, dadra.Concat(compound).ToArray(),
            RhythmEvidenceSource.Drums, TestContext.Current.CancellationToken);

        SectionRhythmEvidence indian = Assert.IsType<SectionRhythmEvidence>(reviewed.Sections[0].RhythmEvidence);
        SectionRhythmEvidence western = Assert.IsType<SectionRhythmEvidence>(reviewed.Sections[1].RhythmEvidence);
        Assert.Equal("Dadra", indian.Taals[0].Rhythm.TaalName);
        Assert.Equal(new WesternMeter(6, 8), western.Meters[0].Rhythm.Meter);
        Assert.DoesNotContain(western.Taals, candidate => candidate.Rhythm.TaalName == "Dadra");
        Assert.All(reviewed.Sections, section => Assert.Null(section.Rhythm));
    }

    [Fact]
    public void Analyze_AsymmetricKhaliAndTwoPulsesPerMaatra_RetainsTheWrittenTempo()
    {
        const int cycles = 8;
        const double pulseSeconds = .25;
        float[] audio = Groove([0, 0, 0, .68, 0, .61, 0], [.72, .46, .39, .43, .48, .41, .46], cycles, pulseSeconds);
        int maatras = 7 * cycles / 2;
        CompositionScore original = Score(Section("Asymmetric", maatras, 0)) with { RecordingEndSeconds = 7 * cycles * pulseSeconds };

        CompositionScore result = RecordingRhythmAnalysis.Analyze(original, audio, RhythmEvidenceSource.Drums,
            TestContext.Current.CancellationToken);

        RhythmCandidate rupak = Assert.Single(result.Sections[0].RhythmEvidence!.Taals,
            candidate => candidate.Rhythm.TaalName == "Rupak");
        Assert.Equal(2, rupak.Rhythm.PulsesPerMaatra);
        Assert.Equal(0, rupak.Rhythm.Downbeat, 2);
        Assert.Equal("X·0", Assert.Single(rupak.Rhythm.Marks(0)).Mark);
        Assert.Equal(RecordingTimingMap.Create(original).Points, RecordingTimingMap.Create(result).Points);
    }

    [Fact]
    public void Analyze_ThreeAgainstTwoSubdivisionAndSilentIntro_LeavesFreeTimeUnclassified()
    {
        const int cycles = 9;
        float[] compound = Groove([.78, .03, .03, .53, .03, .03], [.37, .2, .2, .31, .2, .2], cycles, .25);
        int rate = RecordingTranscription.SampleRate;
        float[] intro = new float[rate * 2];
        CompositionScore original = Score(Section("Alap", 4, 0) with { RecordingTiming = RecordingTimingKind.Free },
            Section("Three over two", 6 * cycles * 2 / 3, 2)) with { RecordingEndSeconds = 2 + (6 * cycles * .25) };
        CompositionScore result = RecordingRhythmAnalysis.Analyze(original, intro.Concat(compound).ToArray(),
            RhythmEvidenceSource.Drums, TestContext.Current.CancellationToken);
        SectionRhythmEvidence opening = result.Sections[0].RhythmEvidence!;
        Assert.Empty(opening.Taals);
        Assert.Empty(opening.Meters);
        RhythmCandidate candidate = Assert.Single(result.Sections[1].RhythmEvidence!.Meters, item => item.Rhythm.Meter == new WesternMeter(6, 8));
        Assert.Equal(1.5, candidate.Rhythm.PulsesPerMaatra);
    }

    [Fact]
    public void Analyze_AbsentPercussionOrUniformClicks_Abstains()
    {
        const int count = 80;
        CompositionScore score = Score(Section("Soft", count, 0)) with { RecordingEndSeconds = count * .25 };
        foreach (float[] audio in new[] { new float[RecordingTranscription.SampleRate * 20], Groove([.4], [.4], count, .25) })
        {
            CompositionScore reviewed = RecordingRhythmAnalysis.Analyze(score, audio, RhythmEvidenceSource.Original,
                TestContext.Current.CancellationToken);
            SectionRhythmEvidence evidence = reviewed.Sections[0].RhythmEvidence!;
            Assert.Empty(evidence.Meters);
            Assert.Empty(evidence.Taals);
        }
    }

    [Fact]
    public async Task SavedChoices_SetMidiMeterAndPickupWhileKeepingSourceTime()
    {
        CompositionScore score = Score(
            Section("Pickup", 8, 0) with { Rhythm = new SectionRhythm("Dadra", null, 1, 2) },
            Section("Compound", 12, 4) with { Rhythm = new SectionRhythm(null, new WesternMeter(6, 8), 1, 0) },
            Section("Open", 4, 10) with { Rhythm = SectionRhythm.Unknown, RecordingTiming = RecordingTimingKind.Free })
            with { RecordingEndSeconds = 12 };

        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            ScoreFile file = new(folder.FullName, 0);
            await file.SaveAsync(score);
            CompositionScore reopened = Assert.IsType<CompositionScore>(await file.LoadAsync());
            Assert.Equal(score.Sections.Select(section => section.Rhythm), reopened.Sections.Select(section => section.Rhythm));

            MidiFile midi = Render(reopened, 0, 24);
            TimeSignatureEvent[] signatures = midi.Events[0].OfType<TimeSignatureEvent>().ToArray();
            Assert.Equal([(0L, 2, 2), (1920L, 6, 2), (7680L, 6, 3), (13440L, 4, 2)],
                signatures.Select(e => (e.AbsoluteTime, e.Numerator, e.Denominator)));
            Assert.Contains(midi.Events[0].OfType<TextEvent>(), e => e.AbsoluteTime == 1920 && e.Text == "Sam");
            Assert.True(Math.Abs(SecondsAt(midi, 13440) - 10) < .00001);
            double[] times = midi.Events[0].OfType<NoteOnEvent>().Where(note => note.Velocity > 0)
                .Select(note => SecondsAt(midi, note.AbsoluteTime)).ToArray();
            Assert.Equal(24, times.Length);
            for (int index = 0; index < times.Length; index++)
                Assert.Equal(index * .5, times[index], 5);

            MidiFile excerpt = Render(reopened, 9, 9);
            Assert.Equal([(0L, 5, 3), (2400L, 6, 3)], excerpt.Events[0].OfType<TimeSignatureEvent>()
                .Select(e => (e.AbsoluteTime, e.Numerator, e.Denominator)));
            Assert.Equal(2.5, SecondsAt(excerpt, 2400), 5);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static ScoreSection Section(string name, int count, double start)
        => new(name, 1, Enumerable.Range(0, count).Select(index =>
            new ScoreMaatra(0, MaatraNotation.Parse("Sa"), "", "")
            {
                RecordingAnchors = index == 0 ? [new RecordingAnchor(0, start)] : null
            }).ToArray()) { RecordingTiming = RecordingTimingKind.Metered };

    private static CompositionScore Score(params ScoreSection[] sections)
        => new("Rhythm", TaalCatalog.RecordingGrid.Name, sections) { RecordingSa = 60, RecordingTempo = 120 };

    private static MidiFile Render(CompositionScore score, int start, int count)
    {
        using MemoryStream stream = new(MidiScoreExport.Render(score, new ScorePass("Test", start, count), 60, 120));
        return new MidiFile(stream, true);
    }

    private static double SecondsAt(MidiFile file, long tick)
    {
        int tempo = 500_000;
        long prior = 0;
        double elapsed = 0;
        foreach (TempoEvent item in file.Events[0].OfType<TempoEvent>().TakeWhile(e => e.AbsoluteTime < tick))
        {
            elapsed += (item.AbsoluteTime - prior) * (double)tempo;
            prior = item.AbsoluteTime;
            tempo = item.MicrosecondsPerQuarterNote;
        }
        elapsed += (tick - prior) * (double)tempo;
        return elapsed / (file.DeltaTicksPerQuarterNote * 1_000_000);
    }

    private static float[] Groove(double[] bass, double[] upper, int cycles, double secondsPerPulse)
    {
        const int rate = RecordingTranscription.SampleRate;
        int samplesPerPulse = (int)Math.Round(secondsPerPulse * rate);
        float[] samples = new float[cycles * bass.Length * samplesPerPulse];
        for (int index = 0; index < cycles * bass.Length; index++)
        {
            int slot = index % bass.Length;
            for (int i = 0; i < rate / 14; i++)
            {
                double time = i / (double)rate;
                samples[index * samplesPerPulse + i] = (float)(Math.Exp(-75 * time)
                    * (bass[slot] * Math.Sin(2 * Math.PI * 65 * time) + upper[slot] * Math.Sin(2 * Math.PI * 1600 * time)));
            }
        }
        return samples;
    }
}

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

public sealed class RecordingTimingTests
{
    [Fact]
    public async Task Timing_FreeIntroPickupAndTwoTempi_RoundTripAndAlignAfterSeekAndLoop()
    {
        CompositionScore draft = new("Timing fixture", TaalCatalog.RecordingGrid.Name,
        [
            new ScoreSection("Open", 1, [Cell("Sa", 0), Cell("Re", 1.83)]) { RecordingTiming = RecordingTimingKind.Free },
            new ScoreSection("Pickup", 3, [Cell("Ga", 3.2), Cell("Ma"), Cell("Pa")])
            {
                RecordingTiming = RecordingTimingKind.Metered,
                RecordingBpm = 75
            },
            new ScoreSection("Faster", 1, [Cell("Dha", 5.6), Cell("Ni"), Cell("Sa")])
            {
                RecordingTiming = RecordingTimingKind.Metered,
                RecordingBpm = 120
            }
        ])
        {
            RecordingSa = 60,
            RecordingTempo = 90,
            RecordingEndSeconds = 7.1,
            Passes = [new ScorePass("Repeat pickup", 2, 4)]
        };

        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            ScoreFile file = new(folder.FullName, 0);
            await file.SaveAsync(draft);
            CompositionScore score = Assert.IsType<CompositionScore>(await file.LoadAsync());
            RecordingTimingMap map = RecordingTimingMap.Create(score);
            double[] expected = [0, 1.83, 3.2, 4.0, 4.8, 5.6, 6.1, 6.6, 7.1];

            Assert.Equal(RecordingTimingKind.Free, score.Sections[0].RecordingTiming);
            Assert.Equal(3, score.Sections[1].StartBeat);
            Assert.Equal(1, score.Sections[2].StartBeat);
            for (int maatra = 0; maatra < expected.Length; maatra++)
            {
                Assert.Equal(expected[maatra], map.SourceSeconds(maatra), 9);
                Assert.Equal(maatra, map.WrittenMaatra(expected[maatra]), 9);
            }

            byte[] whole = MidiScoreExport.Render(score, new ScorePass("Whole", 0, 8), 60, 90);
            RecordingMidiPlayback playback = new(whole);
            List<int> messages = [];
            for (int maatra = 0; maatra < 8; maatra++)
            {
                playback.Advance(expected[maatra] + .000002, messages.Add);
                Assert.Equal(maatra + 1, Attacks(messages).Count());
            }

            // A device seek/loop resets MIDI. Seeking to the pickup's midpoint restores the held swara.
            foreach (double start in new[] { 3.5, 5.6, 3.2, 3.5 })
            {
                messages.Clear();
                playback.Seek(start, messages.Add);
                playback.Advance(start + .000002, messages.Add);
                Assert.Contains(PitchAt(map, start), Attacks(messages));
            }

            byte[] phrase = MidiScoreExport.Render(score, Assert.Single(score.Passes), 60, 90);
            MidiFile midi = new(new MemoryStream(phrase), true);
            Assert.Equal([0, 2880L], midi.Events[0].OfType<TempoEvent>().Select(tempo => tempo.AbsoluteTime));
            Assert.Equal(64, midi.Events[0].OfType<NoteOnEvent>().First().NoteNumber);
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        static int PitchAt(RecordingTimingMap map, double seconds)
        {
            int[] pitches = [60, 62, 64, 65, 67, 69, 71, 60];
            return pitches[(int)Math.Round(map.WrittenMaatra(seconds), 7)];
        }
    }

    [Fact]
    public void Timing_SubdivisionAnchorAndSourceCursor_MapsFractionalWrittenPosition()
    {
        ScoreMaatra first = Cell("Sa Re", 0) with { RecordingAnchors = [new(0, 0.2), new(.5, .9)] };
        CompositionScore score = new("Subdivision", TaalCatalog.RecordingGrid.Name, [new ScoreSection("Free", 1, [first, Cell("Ga", 1.1)])])
        {
            RecordingSa = 60,
            RecordingEndSeconds = 1.7
        };
        RecordingTimingMap map = RecordingTimingMap.Create(score);
        Assert.Equal(.9, map.SourceSeconds(.5), 9);
        Assert.Equal(.75, map.WrittenMaatra(1), 9);

        RecordingMidiPlayback playback = new(MidiScoreExport.Render(score, new ScorePass("Whole", 0, 2), 60, 90));
        List<int> messages = [];
        playback.Advance(.699, messages.Add);
        Assert.Equal([60], Attacks(messages));
        playback.Advance(.700002, messages.Add);
        Assert.Equal([60, 62], Attacks(messages));

        ScoreMaatra reversed = Cell("Ga", .5);
        Assert.Throws<InvalidDataException>(() => RecordingTimingMap.Create(score with
        {
            Sections = [new ScoreSection("Invalid", 1, [first, reversed])]
        }));
    }

    [Fact]
    public void Transcription_PartialLastMaatra_PreservesEarlierSourceBeats()
    {
        float[] audio = Enumerable.Range(0, RecordingTranscription.SampleRate * 21 / 10)
            .Select(sample => (float)(0.2 * Math.Sin(2 * Math.PI * 220 * sample / RecordingTranscription.SampleRate)))
            .ToArray();

        CompositionScore score = RecordingTranscription.Create(audio, "Short final maatra", TestContext.Current.CancellationToken);
        RecordingTimingMap map = RecordingTimingMap.Create(score);
        Assert.Equal(2, map.SourceSeconds(3), 9);
        Assert.Equal(2.1, map.EndSeconds, 9);
        Assert.Equal(3.5, map.WrittenMaatra(2.05), 9);
    }

    [Fact]
    public void Transcription_IntroWithoutPulse_KeepsIndependentMeteredRegions()
    {
        const int rate = RecordingTranscription.SampleRate;
        float[] melody = Enumerable.Range(0, 21 * rate)
            .Select(sample => (float)(0.18 * Math.Sin(2 * Math.PI * 220 * sample / rate))).ToArray();
        float[] mix = (float[])melody.Clone();
        for (int click = 0; click < 25; click++)
        {
            double seconds = 3.2 + (click < 10 ? click : 10 + (click - 10) * .5);
            int frame = (int)Math.Round(seconds * rate);
            for (int sample = frame; sample < frame + 80; sample++)
                mix[sample] += sample % 2 == 0 ? .7f : -.7f;
        }

        CompositionScore score = RecordingTranscription.Create(melody, "Uncertain opening",
            TestContext.Current.CancellationToken, mix);
        RecordingTimingMap map = RecordingTimingMap.Create(score);
        Assert.Equal([RecordingTimingKind.Uncertain, RecordingTimingKind.Metered, RecordingTimingKind.Metered],
            score.Sections.Select(section => section.RecordingTiming!.Value));
        int intro = score.Sections[0].Maatras.Count;
        Assert.InRange(map.SourceSeconds(intro), 3.18, 3.22);
        Assert.InRange(map.SourceSeconds(intro + score.Sections[1].Maatras.Count), 13.18, 13.22);
    }

    private static ScoreMaatra Cell(string notation, double? seconds = null)
        => new(0, MaatraNotation.Parse(notation), string.Empty, string.Empty)
        {
            RecordingAnchors = seconds.HasValue ? [new RecordingAnchor(0, seconds.Value)] : null
        };

    private static IEnumerable<int> Attacks(IEnumerable<int> messages)
        => messages.Where(message => (message & 0xF0) == 0x90 && message >> 16 > 0)
            .Select(message => (message >> 8) & 127);
}

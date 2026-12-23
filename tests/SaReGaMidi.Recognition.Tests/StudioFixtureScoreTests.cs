using System.IO;
using System.Linq;
using NAudio.Midi;
using SaReGaMidi.Music.Score;
using SaReGaMidi.UI;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class StudioFixtureScoreTests
{
    [Fact]
    public void ScanFollowsReorderedPagesAndRendersMIDI()
    {
        CompositionScore score = StudioFixtureScore.Scan([2, 1]);

        Assert.Equal("अन्तरा", score.Sections[0].Name);
        Assert.All(score.Sections[0].Maatras, maatra => Assert.Equal(1, maatra.SourcePage));
        Assert.All(score.Sections[1].Maatras, maatra => Assert.Equal(2, maatra.SourcePage));

        MidiFile midi = Render(score);
        Assert.Equal(4, midi.Tracks);
        Assert.Contains(midi.Events[0].OfType<NoteOnEvent>(), note => note.Velocity > 0);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 4)]
    public void RecordingKeepsChosenSaAndTwoTemposAndExportsItsParts(bool mixed, int trackCount)
    {
        CompositionScore score = StudioFixtureScore.Recording(mixed ? StudioSource.Mixed : StudioSource.Solo,
            new StudioReview(61, 84, 96, "Recording grid", "Original", "Free time"));

        Assert.Equal(61, score.RecordingSa);
        Assert.Equal(mixed, score.HasRecordingStems);
        Assert.Contains("Free time", score.Sections[0].Maatras[0].Annotation);
        Assert.Equal(RecordingTimingKind.Free, score.Sections[0].RecordingTiming);
        RecordingTimingMap timing = RecordingTimingMap.Create(score);
        Assert.Equal(5.714, timing.SourceSeconds(8), 6);
        Assert.Equal(10.714, timing.EndSeconds, 6);

        MidiFile midi = Render(score);
        Assert.Equal(trackCount, midi.Tracks);
        Assert.Equal(65, midi.Events[0].OfType<NoteOnEvent>().First(note => note.Velocity > 0).NoteNumber);
        Assert.Equal([714250, 625000], midi.Events[0].OfType<TempoEvent>().Select(tempo => tempo.MicrosecondsPerQuarterNote));
    }

    private static MidiFile Render(CompositionScore score)
    {
        int count = score.Sections.Sum(section => section.Maatras.Count);
        byte[] bytes = MidiScoreExport.Render(score, new ScorePass("Fixture", 0, count), score.RecordingSa ?? 60, 90);
        using MemoryStream stream = new(bytes);
        return new MidiFile(stream, true);
    }
}

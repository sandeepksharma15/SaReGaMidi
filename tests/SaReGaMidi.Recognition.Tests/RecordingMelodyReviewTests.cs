using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NAudio.Midi;
using SaReGaMidi.Music;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;
using SaReGaMidi.UI;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class RecordingMelodyReviewTests
{
    [Fact]
    public void PhraseCleanup_ReducesOnlyTheSelectedMaatraAndPreservesOrnamentsAndTiming()
    {
        Guid destination = Guid.NewGuid();
        ScoreMaatra[] cells =
        [
            new(0, MaatraNotation.Parse("Sa:1/20 Re:1/5 Ma:1/4 Pa:1/4 Dha:1/4"), "a", ""),
            new(0, MaatraNotation.Parse($"Pa:1/20 Dha~{destination:N}:1/5 Ma:1/4 Pa:1/4 Ga>Ni#{destination:N}:1/4"), "b", "")
                { RecordingAnchors = [new(0, 1)], StemNotes = [new(RecordingStem.Drums, 36, 90, 0, 2)] }
        ];
        CompositionScore original = PhraseScore(cells);
        RecordingMelodyReview before = new(original);

        RecordingPhraseSuggestion preview = RecordingPhraseCleanup.Suggest(before, 0, 1);
        RecordingMelodyReview after = new(preview.Score);

        Assert.Equal(1, preview.ReducedAttacks);
        Assert.Empty(preview.CrowdedMaatras);
        Assert.Equal(5, cells[0].Swaras.Count);
        ScoreMaatra cleaned = preview.Score.Sections[0].Maatras[0];
        Assert.Equal(4, cleaned.Swaras.Count(note => note.Kind == SwaraEventKind.Note));
        Assert.Equal(new SwaraPitch(Swara.Sa), cleaned.Swaras[0].KanSwara);
        Assert.Equal("a", cleaned.Lyrics);
        Assert.Same(cells[1], preview.Score.Sections[0].Maatras[1]);
        Assert.Equal(before.Timing.Points, after.Timing.Points);
        Assert.Equal(before.Notes[2].Start, after.Notes[1].Start);
        Assert.Equal(destination, after.CurrentMeendTarget(5)?.Original.AnchorId);
        Assert.Equal(cleaned.Swaras.ToArray(), MaatraNotation.Parse(MaatraNotation.Format(cleaned.Swaras)).ToArray());

        Assert.Same(original, RecordingPhraseCleanup.Suggest(before, 0, 1, limit: 5).Score);
        Assert.Same(original, RecordingPhraseCleanup.Suggest(before, 0, 1, limit: null).Score);
        Assert.Same(original, RecordingPhraseCleanup.Suggest(before, .025, 1).Score);
        RecordingPhraseSuggestion protectedPhrase = RecordingPhraseCleanup.Suggest(before, 1, 2);
        Assert.Same(original, protectedPhrase.Score);
        Assert.Equal([1], protectedPhrase.CrowdedMaatras.ToArray());
    }

    [Fact]
    public void PhraseCleanup_MergesAWeakPitchFragmentAndKeepsDeliberateFastAttacksAndFreeTime()
    {
        ScoreMaatra dense = new(0, MaatraNotation.Parse("Re:1/5 Ga:1/20 Re:1/4 Ma:1/4 Pa:1/4"), "", "");
        ScoreMaatra deliberate = new(0, MaatraNotation.Parse("Sa Re Ga Ma Pa"), "", "");
        CompositionScore original = PhraseScore([dense, deliberate]) with
        {
            LeadEvidence = new RecordingLeadEvidence(RecordingLead.Original, 60, 0, Enumerable.Repeat(62f, 50).ToArray())
        };

        RecordingPhraseSuggestion preview = RecordingPhraseCleanup.Suggest(new RecordingMelodyReview(original), 0, 2);

        IReadOnlyList<SwaraEvent> first = preview.Score.Sections[0].Maatras[0].Swaras;
        Assert.Equal(1, preview.ReducedAttacks);
        Assert.Equal(new MaatraFraction(1, 4), first[0].Duration);
        Assert.Equal(new SwaraPitch(Swara.Re), first[1].Pitch);
        Assert.Null(first[1].KanSwara);
        Assert.Same(deliberate, preview.Score.Sections[0].Maatras[1]);
        Assert.Equal([1], preview.CrowdedMaatras.ToArray());

        CompositionScore free = original with { Sections = [original.Sections[0] with { RecordingTiming = RecordingTimingKind.Free }] };
        RecordingPhraseSuggestion freePreview = RecordingPhraseCleanup.Suggest(new RecordingMelodyReview(free), 0, 2);
        Assert.Same(free, freePreview.Score);
        Assert.Empty(freePreview.CrowdedMaatras);
    }

    [Fact]
    public async Task ReviewedOrnaments_KeepSourceTimingAndReachTheSavedScoreAndMidi()
    {
        ScoreMaatra[] cells =
        [
            new(0, [Note(Swara.Sa, 2) with { MeendToNext = true }, Rest(SwaraEventKind.Sustain)], "a", ""),
            new(0, [Note(Swara.Re, 1)], "", "") { RecordingAnchors = [new(0, .8)] },
            new(0, [Note(Swara.Ga, 2), Rest(SwaraEventKind.Silence)], "", "") { RecordingAnchors = [new(0, 1.7)] },
            new(0, [Note(Swara.Pa, 1)], "", "")
        ];
        CompositionScore original = new("Ornament phrase", TaalCatalog.RecordingGrid.Name, [new ScoreSection("Melody", 1, cells)])
        {
            RecordingSa = 60,
            RecordingTempo = 90,
            RecordingEndSeconds = 3.2,
            LeadEvidence = new RecordingLeadEvidence(RecordingLead.Original, 60, 0, [60, 60.2f, 60.8f, 62])
        };
        RecordingMelodyReview review = new(original);
        Assert.Equal(.8, review.Notes[0].End, 9);
        Assert.Equal(1, review.CurrentMeendTarget(0)?.Index);

        Assert.Throws<ArgumentException>(() => review.SetMeend(0, 3));
        review.SetMeend(0, 2);
        review.SetKan(0, new SwaraPitch(Swara.Ni, Saptak.Mandra));
        Assert.Equal(2, review.CurrentMeendTarget(0)?.Index);
        Assert.NotNull(review.CurrentNote(2).AnchorId);
        Assert.True(original.Sections[0].Maatras[0].Swaras[0].MeendToNext);
        Assert.Null(original.Sections[0].Maatras[0].Swaras[0].KanSwara);

        foreach (ScoreMaatra maatra in review.Score.Sections[0].Maatras)
            Assert.Equal(maatra.Swaras.ToArray(), MaatraNotation.Parse(MaatraNotation.Format(maatra.Swaras)).ToArray());

        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            ScoreFile file = new(folder.FullName, 0);
            await file.SaveAsync(review.Score);
            CompositionScore saved = Assert.IsType<CompositionScore>(await file.LoadAsync());
            RecordingMelodyReview reopened = new(saved);
            Assert.Equal(review.Timing.Points, reopened.Timing.Points);
            Assert.Equal(2, reopened.CurrentMeendTarget(0)?.Index);
            Assert.Equal(new SwaraPitch(Swara.Ni, Saptak.Mandra), reopened.CurrentNote(0).KanSwara);
            Assert.Equal("a", saved.Sections[0].Maatras[0].Lyrics);
            Assert.Equal(original.LeadEvidence!.Contour, saved.LeadEvidence!.Contour);

            ScorePass whole = new("Whole", 0, cells.Length);
            byte[] midi = MidiScoreExport.Render(saved, whole, 60, 90);
            MidiFile fileContents = new(new MemoryStream(midi), true);
            var attacks = fileContents.Events[0].OfType<NoteOnEvent>().Where(note => note.Velocity > 0).ToArray();
            Assert.Equal([59, 60, 64, 67], attacks.Select(note => note.NoteNumber).ToArray());
            Assert.Equal(1920L, attacks[2].AbsoluteTime);
            Assert.Contains(fileContents.Events[0], item => item is PitchWheelChangeEvent bend && bend.Pitch != 8192);

            reopened.SetMeend(0, null);
            reopened.SetKan(0, null);
            Assert.Null(reopened.CurrentMeendTarget(0));
            Assert.Null(reopened.CurrentNote(0).KanSwara);
            MidiFile cleared = new(new MemoryStream(MidiScoreExport.Render(reopened.Score, whole, 60, 90)), true);
            Assert.Equal([60, 62, 64, 67], cleared.Events[0].OfType<NoteOnEvent>()
                .Where(note => note.Velocity > 0).Select(note => note.NoteNumber).ToArray());
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        static SwaraEvent Note(Swara swara, int duration) =>
            new(SwaraEventKind.Note, new SwaraPitch(swara), new MaatraFraction(1, duration));
        static SwaraEvent Rest(SwaraEventKind kind) => new(kind, null, new MaatraFraction(1, 2));
    }

    private static CompositionScore PhraseScore(ScoreMaatra[] cells) => new("A/B phrase", TaalCatalog.RecordingGrid.Name,
        [new ScoreSection("Melody", 1, cells)])
    {
        RecordingSa = 60,
        RecordingTempo = 60,
        RecordingEndSeconds = cells.Length
    };
}

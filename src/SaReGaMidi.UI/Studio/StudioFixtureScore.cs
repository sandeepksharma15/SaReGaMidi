using System;
using System.Collections.Generic;
using System.Linq;
using SaReGaMidi.Music;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

internal sealed record StudioReview(int Sa, int FirstTempo, int SecondTempo, string Taal, string Lead, string Opening);

internal static class StudioFixtureScore
{
    internal const int SampleRate = 8000;

    internal static int SamplesPerMaatra(int tempo) => SampleRate * 60 / tempo;

    private static readonly string[][] _notes =
    [
        ["Ma", "Ma", "Ga Ma", "Sa", "-", "Ga", "Re Ga", "Sa"],
        ["Ma", "Ga Ma", "Sa", "-", "Ga", "Re Ga", "Sa", "Ma"]
    ];
    private static readonly string[] _lyrics = ["अ", "प", "नी", "S", "धु", "न", "में", "S"];

    internal static CompositionScore Scan(IReadOnlyList<int> order)
        => new("Apni dhun mein · Scan demo", "Keharwa",
            order.Select((page, index) => CreateSection(page - 1, index + 1)).ToArray());

    internal static CompositionScore Recording(StudioSource source, StudioReview review)
    {
        bool mixed = source == StudioSource.Mixed;
        double secondStart = 8d * SamplesPerMaatra(review.FirstTempo) / SampleRate;
        double end = secondStart + 8d * SamplesPerMaatra(review.SecondTempo) / SampleRate;
        Taal rhythm = TaalCatalog.FindByName(review.Taal) ?? TaalCatalog.RecordingGrid;
        return new CompositionScore("Apni dhun mein · Recording demo", rhythm.Name,
        [
            PrepareSection(0, review.FirstTempo),
            PrepareSection(1, review.SecondTempo)
        ])
        {
            RecordingSa = review.Sa,
            RecordingTempo = review.FirstTempo,
            RecordingEndSeconds = end,
            HasRecordingStems = mixed
        };

        ScoreSection PrepareSection(int phrase, int tempo)
        {
            ScoreSection section = CreateSection(phrase, 0);
            ScoreMaatra[] maatras = section.Maatras.Select((maatra, index) => maatra with
            {
                Swaras = review.Lead == "Other instruments"
                    ? [new SwaraEvent(SwaraEventKind.Note, RelativePitch(60 + index % 5), new MaatraFraction(1, 1))]
                    : maatra.Swaras.Select(note => note.Pitch is SwaraPitch pitch
                        ? note with { Pitch = RelativePitch(PitchConverter.GetMidiNote(pitch, 60)) } : note).ToArray(),
                StemNotes = mixed ?
                [
                    new RecordingStemNote(RecordingStem.Drums, index % 2 == 0 ? 36 : 38, 88, 0, 2),
                    new RecordingStemNote(RecordingStem.Bass, 40 + index % 4, 72, 0, 9),
                    new RecordingStemNote(RecordingStem.Other, 60 + index % 5, 66, 2, 7)
                ] : null,
                Annotation = index == 0 ? $"Demo lead: {review.Lead}. Opening: {review.Opening}." : maatra.Annotation,
                RecordingAnchors = index == 0 ? [new RecordingAnchor(0, phrase == 0 ? 0 : secondStart)] : null
            }).ToArray();
            return section with
            {
                Maatras = maatras,
                RecordingBpm = tempo,
                RecordingTiming = phrase != 0 ? RecordingTimingKind.Metered
                    : string.Equals(review.Opening, "Free time", StringComparison.OrdinalIgnoreCase)
                        ? RecordingTimingKind.Free : RecordingTimingKind.Uncertain
            };
        }

        SwaraPitch RelativePitch(int midi)
        {
            int shifted = midi - review.Sa + 12;
            return new SwaraPitch((Swara)(shifted % 12), (Saptak)(shifted / 12 - 1));
        }
    }

    private static ScoreSection CreateSection(int phrase, int sourcePage)
    {
        ScoreMaatra[] maatras = _notes[phrase].Select((text, index) =>
            new ScoreMaatra(sourcePage, MaatraNotation.Parse(text), _lyrics[index],
                index == 2 ? "Review the swaras in this phrase." : string.Empty)).ToArray();
        return new ScoreSection(phrase == 0 ? "स्थायी" : "अन्तरा", 1, maatras);
    }
}

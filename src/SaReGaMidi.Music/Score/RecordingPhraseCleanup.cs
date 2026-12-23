using System;
using System.Collections.Generic;
using System.Linq;

namespace SaReGaMidi.Music.Score;

/// <summary>Suggests a less crowded written melody on the existing source timeline.</summary>
public static class RecordingPhraseCleanup
{
    public const int DefaultLimit = 4;
    private const double TimeTolerance = .000001;

    public static RecordingPhraseSuggestion Suggest(RecordingMelodyReview review, double from, double to,
        int? limit = DefaultLimit)
    {
        if (limit is < 1)
            throw new ArgumentOutOfRangeException(nameof(limit));
        if (!double.IsFinite(from) || !double.IsFinite(to) || to <= from)
            throw new ArgumentOutOfRangeException(nameof(to), "Choose an increasing phrase range.");

        CompositionScore source = review.Score;
        if (limit is null)
            return new RecordingPhraseSuggestion(source, 0, []);

        ILookup<int, RecordingMelodyNote> attacks = review.Notes.ToLookup(note => note.Maatra);
        HashSet<int> borrowed = source.Sections.SelectMany(section => section.Maatras)
            .Where(cell => cell.BorrowedFrom.HasValue).Select(cell => cell.BorrowedFrom!.Value).ToHashSet();
        HashSet<int> protectedNotes = ProtectedNotes(review);
        List<int> crowded = [];
        int removed = 0;
        int index = 0;
        ScoreSection[] sections = source.Sections.ToArray();
        for (int section = 0; section < sections.Length; section++)
        {
            ScoreSection region = sections[section];
            ScoreMaatra[]? changed = null;
            for (int cell = 0; cell < region.Maatras.Count; cell++, index++)
            {
                double start = review.Timing.SourceSeconds(index);
                double end = review.Timing.SourceSeconds(index + 1);
                if (start >= to - TimeTolerance || end <= from + TimeTolerance || region.RecordingTiming == RecordingTimingKind.Free)
                    continue;

                ScoreMaatra maatra = region.Maatras[cell];
                int count = attacks[index].Count();
                if (maatra.BorrowedFrom is null && !borrowed.Contains(index) && (count == 2 || count > limit.Value))
                {
                    IReadOnlyList<SwaraEvent> notes = Simplify(source, maatra.Swaras, attacks[index], protectedNotes,
                        from, to, Math.Min(.1, .15 * (end - start)), limit.Value);
                    if (!ReferenceEquals(notes, maatra.Swaras))
                    {
                        changed ??= region.Maatras.ToArray();
                        changed[cell] = maatra with { Swaras = notes };
                        int after = notes.Count(note => note.Kind == SwaraEventKind.Note);
                        removed += count - after;
                        count = after;
                    }
                }
                if (count > limit.Value)
                    crowded.Add(index);
            }
            if (changed is not null)
                sections[section] = region with { Maatras = changed };
        }
        return new RecordingPhraseSuggestion(removed == 0 ? source : source with { Sections = sections }, removed, crowded.AsReadOnly());
    }

    private static HashSet<int> ProtectedNotes(RecordingMelodyReview review)
    {
        HashSet<int> result = [];
        int meendEnd = -1;
        foreach (RecordingMelodyNote item in review.Notes)
        {
            SwaraEvent note = review.CurrentNote(item.Index);
            if (note.MeendToNext || note.MeendTargetId.HasValue)
            {
                result.Add(item.Index);
                meendEnd = Math.Max(meendEnd, review.CurrentMeendTarget(item.Index)?.Index ?? -1);
            }
            if (item.Index <= meendEnd || note.KanSwara.HasValue || note.Khatka || note.AnchorId.HasValue)
                result.Add(item.Index);
        }
        return result;
    }

    private static IReadOnlyList<SwaraEvent> Simplify(CompositionScore source, IReadOnlyList<SwaraEvent> swaras,
        IEnumerable<RecordingMelodyNote> attacks, HashSet<int> protectedNotes, double from, double to, double threshold, int limit)
    {
        Dictionary<int, RecordingMelodyNote> byEvent = attacks.ToDictionary(note => note.SwaraIndex);
        List<PhraseEvent> events = swaras.Select((swara, index) => new PhraseEvent(swara, byEvent.GetValueOrDefault(index))).ToList();
        int count = byEvent.Count;
        foreach (RecordingMelodyNote candidate in byEvent.Values.OrderBy(note => note.End - note.Start))
        {
            if (count != 2 && count <= limit)
                break;
            if (candidate.Start < from - TimeTolerance || candidate.End > to + TimeTolerance
                || candidate.End - candidate.Start > threshold + TimeTolerance || protectedNotes.Contains(candidate.Index))
                continue;

            int index = events.FindIndex(entry => entry.Attack == candidate);
            if (index < 0 || events[index].Swara != swaras[candidate.SwaraIndex] || index + 1 >= events.Count
                || events[index + 1] is not { Attack: { } next } right
                || next.Start > to - TimeTolerance || next.End - next.Start < 2 * (candidate.End - candidate.Start))
                continue;

            SwaraEvent shortNote = events[index].Swara;
            bool merged = false;
            if (count > limit && index > 0 && events[index - 1] is { Attack: { } previous } left
                && previous.Start >= from - TimeTolerance && !protectedNotes.Contains(previous.Index)
                && left.Swara.Pitch == right.Swara.Pitch && !HasSteadyPitch(source, candidate, shortNote.Pitch!.Value))
            {
                merged = TryExtend(events, index - 1, shortNote.Duration, left.Swara);
            }
            bool leadInWithoutContour = source.LeadEvidence?.Contour is not { Count: > 0 }
                && (index == 0 || events[index - 1].Swara.Kind == SwaraEventKind.Silence);
            if (!merged && !protectedNotes.Contains(next.Index) && right.Swara.KanSwara is null
                && Math.Abs(PitchConverter.GetMidiNote(shortNote.Pitch!.Value, source.RecordingSa!.Value)
                    - PitchConverter.GetMidiNote(right.Swara.Pitch!.Value, source.RecordingSa!.Value)) is 1 or 2
                && (count == 2 || leadInWithoutContour || !HasSteadyPitch(source, candidate, shortNote.Pitch.Value)))
            {
                merged = TryExtend(events, index + 1, shortNote.Duration, right.Swara with { KanSwara = shortNote.Pitch });
            }
            if (merged)
            {
                events.RemoveAt(index);
                count--;
            }
        }
        return events.Count == swaras.Count ? swaras : events.Select(entry => entry.Swara).ToArray();
    }

    private static bool TryExtend(List<PhraseEvent> events, int index, MaatraFraction extra, SwaraEvent note)
    {
        PlaybackTime sum = new PlaybackTime(note.Duration.Numerator, note.Duration.Denominator).Add(extra);
        if (sum.Denominator > int.MaxValue)
            return false;

        events[index] = events[index] with { Swara = note with { Duration = new MaatraFraction((int)sum.Numerator, (int)sum.Denominator) } };
        return true;
    }

    private static bool HasSteadyPitch(CompositionScore score, RecordingMelodyNote note, SwaraPitch pitch)
    {
        if (score.LeadEvidence?.Contour is not { Count: > 0 } contour)
            return true;

        int rate = RecordingLeadEvidence.FramesPerSecond;
        double target = PitchConverter.GetMidiNote(pitch, score.RecordingSa!.Value) + score.RecordingSaCents.GetValueOrDefault() / 100;
        int first = Math.Clamp((int)Math.Ceiling(note.Start * rate), 0, contour.Count);
        int end = Math.Clamp((int)Math.Ceiling(note.End * rate), first, contour.Count);
        for (int frame = first + 1; frame < end; frame++)
            if (Math.Abs(contour[frame - 1] - target) < .45 && Math.Abs(contour[frame] - target) < .45)
                return true;
        return false;
    }

    private sealed record PhraseEvent(SwaraEvent Swara, RecordingMelodyNote? Attack);
}

public sealed record RecordingPhraseSuggestion(CompositionScore Score, int ReducedAttacks, IReadOnlyList<int> CrowdedMaatras);

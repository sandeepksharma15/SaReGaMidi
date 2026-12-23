using System;
using System.Collections.Generic;
using System.Linq;

namespace SaReGaMidi.Music.Score;

/// <summary>Reviews the written melody against the recording without changing its timing.</summary>
public sealed class RecordingMelodyReview
{
    private readonly int[] _sectionEnds;
    private readonly (int Section, int Cell)[] _cells;

    public RecordingMelodyReview(CompositionScore score, double? legacyDuration = null)
    {
        Timing = RecordingTimingMap.Create(score, legacyDuration);
        Score = score;
        _cells = score.Sections.SelectMany((section, index) => section.Maatras.Select((_, cell) => (index, cell))).ToArray();
        _sectionEnds = new int[score.Sections.Count];
        int end = 0;
        for (int index = 0; index < _sectionEnds.Length; index++)
        {
            end += score.Sections[index].Maatras.Count;
            _sectionEnds[index] = end;
        }

        PlaybackTimeline timeline = ScorePerformance.BuildTimeline(score, [new ScorePass("Recording", 0, Timing.MaatraCount)]);
        Notes = timeline.Notes.Select((item, index) =>
        {
            double starts = (double)item.Start.Numerator / (double)item.Start.Denominator;
            double ends = (double)item.End.Numerator / (double)item.End.Denominator;
            ends = Math.Min(_sectionEnds[_cells[item.Beat.WrittenIndex].Section], ends);
            return new RecordingMelodyNote(index, item.Beat.WrittenIndex, item.Beat.SwaraSourceIndex, item.SwaraIndex,
                item.Swara, Timing.SourceSeconds(starts), Timing.SourceSeconds(ends));
        }).ToArray();
    }

    public CompositionScore Score { get; private set; }
    public RecordingTimingMap Timing { get; }
    public IReadOnlyList<RecordingMelodyNote> Notes { get; }

    public IEnumerable<RecordingMelodyNote> MeendTargets(int index)
    {
        for (int next = index + 1; next < Notes.Count; next++)
        {
            RecordingMelodyNote target = Notes[next];
            if (Math.Abs(Notes[next - 1].End - target.Start) > .0000001)
                yield break;
            if (target.IsEditable)
                yield return target;
        }
    }

    public SwaraEvent CurrentNote(int index)
    {
        RecordingMelodyNote note = Notes[index];
        (int section, int cell) = _cells[note.WrittenSource];
        return Score.Sections[section].Maatras[cell].Swaras[note.SwaraIndex];
    }

    public RecordingMelodyNote? CurrentMeendTarget(int index)
    {
        SwaraEvent source = CurrentNote(index);
        if (source.MeendTargetId is Guid id)
            return Notes.FirstOrDefault(note => note.Index > index && CurrentNote(note.Index).AnchorId == id);

        return source.MeendToNext && index + 1 < Notes.Count ? Notes[index + 1] : null;
    }

    public void SetMeend(int index, int? targetIndex)
    {
        RequireEditable(index);
        SwaraEvent note = CurrentNote(index);
        Guid? targetId = null;
        if (targetIndex is int target)
        {
            if (!MeendTargets(index).Any(candidate => candidate.Index == target))
                throw new ArgumentException("Choose a later swara connected without a rest.", nameof(targetIndex));

            SwaraEvent end = CurrentNote(target);
            targetId = end.AnchorId ?? Guid.NewGuid();
            UpdateNote(target, end with { AnchorId = targetId });
        }

        UpdateNote(index, note with { MeendToNext = false, MeendTargetId = targetId });
    }

    public void SetKan(int index, SwaraPitch? pitch)
    {
        RequireEditable(index);
        if (pitch is { } kan && (!Enum.IsDefined(kan.Swara) || !Enum.IsDefined(kan.Saptak)))
            throw new ArgumentException("Choose a valid swara and saptak.", nameof(pitch));
        UpdateNote(index, CurrentNote(index) with { KanSwara = pitch });
    }

    private void RequireEditable(int index)
    {
        if (!Notes[index].IsEditable)
            throw new InvalidOperationException("Edit the original written swara for this borrowed maatra.");
    }

    private void UpdateNote(int index, SwaraEvent updated)
    {
        RecordingMelodyNote note = Notes[index];
        if (CurrentNote(index) == updated)
            return;

        (int section, int cell) = _cells[note.WrittenSource];
        ScoreSection[] sections = Score.Sections.ToArray();
        ScoreMaatra[] maatras = sections[section].Maatras.ToArray();
        SwaraEvent[] notes = maatras[cell].Swaras.ToArray();
        notes[note.SwaraIndex] = updated;
        maatras[cell] = maatras[cell] with { Swaras = notes };
        sections[section] = sections[section] with { Maatras = maatras };
        Score = Score with { Sections = sections };
    }
}

public sealed record RecordingMelodyNote(int Index, int Maatra, int WrittenSource, int SwaraIndex,
    SwaraEvent Original, double Start, double End)
{
    public bool IsEditable => Maatra == WrittenSource;
}

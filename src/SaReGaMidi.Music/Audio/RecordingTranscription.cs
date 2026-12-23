using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.Music.Audio;

/// <summary>Builds an editable monophonic draft from a solo or isolated melody recording.</summary>
public static class RecordingTranscription
{
    public const int SampleRate = 8000;
    public const int DraftTempo = 90;

    private const int Hop = SampleRate / RecordingPulse.FramesPerSecond;
    private const int FramesPerMinute = 60 * RecordingPulse.FramesPerSecond;
    private const int Window = 320;
    private const int MinLag = 8;
    private const int MaxLag = 123;
    private const int UnitsPerMaatra = RecordingStemNote.UnitsPerMaatra;
    private static readonly double[] _layakariRatios = [1.5, 2, 4];

    public static CompositionScore Create(float[] samples, string title, CancellationToken cancellationToken = default,
        float[]? pulseSource = null, IReadOnlyDictionary<RecordingStem, float[]>? accompaniment = null,
        RecordingLead lead = RecordingLead.Original)
    {
        if ((pulseSource ?? samples).Length == 0)
            throw new ArgumentException("The recording contains no audio samples.", nameof(samples));
        if (accompaniment?.Keys.Any(stem => stem is not (RecordingStem.Bass or RecordingStem.Drums or RecordingStem.Other)) == true)
            throw new ArgumentException("The accompaniment must contain bass, drums or other stems.", nameof(accompaniment));

        double[] pitches = RecordingOrnaments.Smooth(TrackPitch(samples, cancellationToken));
        List<PitchRun> runs = GroupPitches(pitches);
        RecordingLeadEvidence evidence = EstimateLead(lead, pitches, runs);
        bool hasMelody = evidence.SuggestedSa.HasValue;
        if (!hasMelody && accompaniment is null)
            throw new ArgumentException("No sustained melody pitch was found. Try a clear solo voice or isolated instrumental track.");

        int sa = evidence.SuggestedSa ?? 60;
        if (!hasMelody)
            runs = [new PitchRun(null, 0, pitches.Length)];
        IReadOnlyList<RecordingPulse.PulseZone> zones = RecordingPulse.Detect(pulseSource ?? samples, cancellationToken);
        bool hasIntro = zones.Count > 0 && zones[0].StartFrame > 1.5 * FramesPerMinute / zones[0].Bpm;
        List<(int Frame, int FirstBeat, double Bpm, RecordingTimingKind Kind)> timing =
        [
            (0, 0, zones.Count == 0 || hasIntro ? DraftTempo : zones[0].Bpm,
                zones.Count == 0 || hasIntro ? RecordingTimingKind.Uncertain : RecordingTimingKind.Metered)
        ];
        if (hasIntro)
            AddRegion(zones[0].StartFrame, zones[0].Bpm, RecordingTimingKind.Metered);

        for (int index = 1; index < zones.Count; index++)
        {
            var zone = zones[index];
            var priorZone = zones[index - 1];
            if (zone.StartFrame - priorZone.EndFrame > 2.5 * FramesPerMinute / priorZone.Bpm)
                AddRegion(priorZone.EndFrame + (int)Math.Round(FramesPerMinute / priorZone.Bpm),
                    DraftTempo, RecordingTimingKind.Uncertain);
            if (timing[^1].Kind == RecordingTimingKind.Uncertain
                || Math.Abs(zone.Bpm - timing[^1].Bpm) > timing[^1].Bpm * 0.12)
                AddRegion(zone.StartFrame, zone.Bpm, RecordingTimingKind.Metered);
        }

        if (zones.Count > 0 && pitches.Length - zones[^1].EndFrame > 2.5 * FramesPerMinute / zones[^1].Bpm)
            AddRegion(zones[^1].EndFrame + (int)Math.Round(FramesPerMinute / zones[^1].Bpm),
                DraftTempo, RecordingTimingKind.Uncertain);

        void AddRegion(int frame, double bpm, RecordingTimingKind kind)
        {
            var previous = timing[^1];
            if (frame <= previous.Frame || frame >= pitches.Length)
                return;
            int regionBeats = Math.Max(1, (int)Math.Round((frame - previous.Frame) * previous.Bpm / FramesPerMinute));
            double alignedBpm = regionBeats * (double)FramesPerMinute / (frame - previous.Frame);
            timing[^1] = previous with { Bpm = alignedBpm };
            timing.Add((frame, previous.FirstBeat + regionBeats, bpm, kind));
        }

        double GridPosition(double frame)
        {
            int left = 0;
            int right = timing.Count - 1;
            while (left < right)
            {
                int middle = (left + right + 1) / 2;
                if (timing[middle].Frame <= frame)
                    left = middle;
                else
                    right = middle - 1;
            }
            var region = timing[left];
            return region.FirstBeat + (frame - region.Frame) * region.Bpm / FramesPerMinute;
        }

        double sourceSeconds = (pulseSource ?? samples).Length / (double)SampleRate;
        double gridEnd = GridPosition(sourceSeconds * RecordingPulse.FramesPerSecond);
        int beatCount = Math.Max(1, (int)Math.Ceiling(gridEnd - 0.000001));
        int lastBeat = beatCount - 1;
        double lastBeatSeconds = timing[^1].Frame / (double)RecordingPulse.FramesPerSecond
            + (lastBeat - timing[^1].FirstBeat) * 60 / timing[^1].Bpm;

        // Fit the final, possibly partial maatra without stretching the earlier beat grid.
        int Quantize(int frame)
        {
            double beat = GridPosition(frame);
            if (beat > lastBeat)
                beat = lastBeat + Math.Clamp((beat - lastBeat) / (gridEnd - lastBeat), 0, 1);
            return (int)Math.Round(beat * UnitsPerMaatra);
        }

        List<SwaraEvent>[] beats = WriteLead(pitches, runs, sa, beatCount, Quantize, cancellationToken, out var cues);

        List<RecordingStemNote>?[] partNotes = new List<RecordingStemNote>?[beats.Length];
        if (accompaniment is not null)
        {
            foreach ((RecordingStem stem, float[] audio) in accompaniment)
            {
                IEnumerable<StemEvent> events = stem == RecordingStem.Drums
                    ? RecordingPercussion.Detect(audio, cancellationToken)
                    : ReadPitchedStem(audio, stem, cancellationToken);
                foreach (StemEvent note in events)
                {
                    int start = Quantize(note.Start);
                    int end = Math.Min(Quantize(note.End), beats.Length * UnitsPerMaatra);
                    if (stem == RecordingStem.Drums && end == start && start < beats.Length * UnitsPerMaatra)
                        end++;
                    if (start < end)
                    {
                        (partNotes[start / UnitsPerMaatra] ??= []).Add(new RecordingStemNote(
                            stem, note.Note, note.Velocity, start % UnitsPerMaatra, end - start));
                    }
                }
            }
        }

        string firstCue = hasMelody ? "Review estimated Sa, timing and ornaments against the recording."
            : "No sustained pitch was detected in the lead. Review the separated accompaniment.";
        ScoreMaatra[] maatras = beats.Select((events, index) =>
            new ScoreMaatra(0, events, string.Empty, cues.GetValueOrDefault(index)
                ?? (index == 0 ? firstCue : string.Empty))
            {
                StemNotes = partNotes[index]
            }).ToArray();
        if (lastBeat > timing[^1].FirstBeat && Math.Abs(gridEnd - beatCount) > 0.000001)
            maatras[lastBeat] = maatras[lastBeat] with { RecordingAnchors = [new RecordingAnchor(0, lastBeatSeconds)] };
        List<ScoreSection> sections = [];
        for (int index = 0; index < timing.Count; index++)
        {
            var region = timing[index];
            int end = index + 1 < timing.Count ? timing[index + 1].FirstBeat : maatras.Length;
            if (end <= region.FirstBeat)
                continue;

            int cycleBeat = region.FirstBeat % TaalCatalog.RecordingGrid.MaatraCount + 1;
            string name = timing.Count == 1 ? "Melody" : $"Melody {index + 1}";
            if (index > 0 && region.Kind == RecordingTimingKind.Metered && timing[index - 1].Kind == RecordingTimingKind.Metered)
            {
                double previous = timing[index - 1].Bpm;
                double ratio = Math.Max(previous, region.Bpm) / Math.Min(previous, region.Bpm);
                if (_layakariRatios.Any(factor => Math.Abs(ratio - factor) <= 0.08 * factor))
                {
                    ScoreMaatra first = maatras[region.FirstBeat];
                    maatras[region.FirstBeat] = first with
                    {
                        Annotation = (first.Annotation + " Check whether the changed pulse is layakari.").TrimStart()
                    };
                }
            }
            maatras[region.FirstBeat] = maatras[region.FirstBeat] with
            {
                RecordingAnchors = [new RecordingAnchor(0, region.Frame / (double)RecordingPulse.FramesPerSecond)]
            };
            sections.Add(new ScoreSection(name, cycleBeat, maatras[region.FirstBeat..end])
            {
                RecordingBpm = region.Kind == RecordingTimingKind.Metered ? region.Bpm : null,
                RecordingTiming = region.Kind
            });
        }
        return new CompositionScore(title, TaalCatalog.RecordingGrid.Name, sections)
        {
            RecordingSa = sa,
            RecordingSaCents = evidence.Cents,
            LeadEvidence = evidence,
            HasRecordingStems = accompaniment is not null,
            RecordingTempo = Math.Clamp((int)Math.Round(timing[0].Bpm), 20, 400),
            RecordingEndSeconds = sourceSeconds
        };
    }

    /// <summary>Transcribes a different local lead onto the original score's timing map.</summary>
    public static CompositionScore ReplaceLead(CompositionScore score, float[] samples, RecordingLead source,
        bool useSuggestedSa = false, CancellationToken cancellationToken = default, double? legacyDuration = null)
    {
        RecordingTimingMap timing = RecordingTimingMap.Create(score, legacyDuration);
        double[] pitches = RecordingOrnaments.Smooth(TrackPitch(samples, cancellationToken));
        List<PitchRun> runs = GroupPitches(pitches);
        RecordingLeadEvidence evidence = EstimateLead(source, pitches, runs);
        if (evidence.SuggestedSa is not int suggestion)
            throw new ArgumentException("No sustained pitch was found in this lead. Try a different source.");

        int sa = useSuggestedSa ? suggestion : score.RecordingSa!.Value;
        int Quantize(int frame)
            => (int)Math.Round(timing.WrittenMaatra(frame / (double)RecordingPulse.FramesPerSecond) * UnitsPerMaatra);

        List<SwaraEvent>[] notes = WriteLead(pitches, runs, sa, timing.MaatraCount, Quantize, cancellationToken, out var cues);
        if (!notes.Any(cell => cell.Any(note => note.Pitch.HasValue)))
            throw new ArgumentException("The new lead falls outside the written octaves for the current Sa.");

        int index = 0;
        return score with
        {
            RecordingSa = sa,
            RecordingSaCents = useSuggestedSa ? evidence.Cents : score.RecordingSaCents,
            LeadEvidence = evidence,
            Sections = score.Sections.Select(section => section with
            {
                Maatras = section.Maatras.Select(maatra =>
                {
                    int cell = index++;
                    string annotation = maatra.Annotation;
                    if (cues.TryGetValue(cell, out string? cue) && !annotation.Contains(cue, StringComparison.Ordinal))
                        annotation = (annotation + " " + cue).Trim();
                    return maatra with { Swaras = notes[cell], BorrowedFrom = null, Annotation = annotation };
                }).ToArray()
            }).ToArray()
        };
    }

    public static CompositionScore ReplaceBassParts(CompositionScore score, float[] movingBass, float[] drone,
        CancellationToken cancellationToken = default)
    {
        RecordingTimingMap timing = RecordingTimingMap.Create(score);
        List<RecordingStemNote>?[] parts = new List<RecordingStemNote>?[timing.MaatraCount];
        Add(movingBass, isDrone: false);
        Add(drone, isDrone: true);

        int index = 0;
        return score with
        {
            HasDrone = true,
            Sections = score.Sections.Select(section => section with
            {
                Maatras = section.Maatras.Select(maatra => maatra with
                {
                    StemNotes = (maatra.StemNotes ?? []).Where(note => note.Stem != RecordingStem.Bass)
                        .Concat(parts[index++] ?? []).ToArray()
                }).ToArray()
            }).ToArray()
        };

        void Add(float[] samples, bool isDrone)
        {
            foreach (StemEvent item in ReadPitchedStem(samples, RecordingStem.Bass, cancellationToken))
            {
                int start = UnitAt(item.Start);
                int end = UnitAt(item.End);
                if (start < end)
                {
                    (parts[start / UnitsPerMaatra] ??= []).Add(new RecordingStemNote(
                        RecordingStem.Bass, item.Note, item.Velocity, start % UnitsPerMaatra, end - start) { IsDrone = isDrone });
                }
            }
        }

        int UnitAt(int frame) => (int)Math.Round(timing.WrittenMaatra(frame / (double)RecordingPulse.FramesPerSecond) * UnitsPerMaatra);
    }

    private static RecordingLeadEvidence EstimateLead(RecordingLead source, double[] pitches, List<PitchRun> runs)
    {
        const int stride = RecordingPulse.FramesPerSecond / RecordingLeadEvidence.FramesPerSecond;
        float[] contour = pitches.Where((_, index) => index % stride == 0).Select(note => (float)Math.Round(note, 3)).ToArray();
        PitchRun[] stable = runs.Where(run => run.Note.HasValue && run.Length >= 10).ToArray();
        if (stable.Length == 0 && RecordingOrnaments.FindOscillations(pitches).Count > 0)
            stable = runs.Where(run => run.Note.HasValue).ToArray();
        if (stable.Length == 0)
            return new RecordingLeadEvidence(source, null, null, contour);

        int center = stable.Select(run => run.Note!.Value).Order().ElementAt(stable.Length / 2);
        var dominant = stable.GroupBy(run => (run.Note!.Value % 12 + 12) % 12)
            .MaxBy(group => group.Sum(run => run.Length))!;
        int sa = Enumerable.Range(48, 36).Where(note => note % 12 == dominant.Key)
            .OrderBy(note => stable.Sum(run => run.Note < note - 12 || run.Note > note + 23 ? run.Length : 0))
            .ThenBy(note => Math.Abs(note - center)).First();
        double[] offsets = dominant.SelectMany(run => pitches[run.Start..run.End])
            .Where(pitch => pitch > 0).Select(pitch => (pitch - Math.Round(pitch)) * 100).Order().ToArray();
        double? cents = offsets.Length == 0 ? null : Math.Round(offsets[offsets.Length / 2], 1);
        return new RecordingLeadEvidence(source, sa, cents, contour);
    }

    private static List<SwaraEvent>[] WriteLead(double[] pitches, List<PitchRun> runs, int sa, int beatCount,
        Func<int, int> quantize, CancellationToken cancellationToken, out Dictionary<int, string> cues)
    {
        List<SwaraEvent>[] beats = Enumerable.Range(0, beatCount).Select(_ => new List<SwaraEvent>()).ToArray();
        int position = 0;
        cues = [];
        foreach (var oscillation in RecordingOrnaments.FindOscillations(pitches))
            cues.TryAdd(quantize(oscillation.Start) / UnitsPerMaatra, $"Possible {oscillation.Name}. Compare with the recording.");
        for (int index = 0; index < runs.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PitchRun run = runs[index];
            SwaraPitch? pitch = ToSwara(run.Note, sa);
            SwaraEventKind kind = pitch.HasValue ? SwaraEventKind.Note : SwaraEventKind.Silence;
            SwaraPitch? grace = null;
            bool meend = false;
            bool khatka = false;

            if (pitch.HasValue && run.Length is >= 4 and <= 13
                && (index == 0 || runs[index - 1].Note is null))
            {
                int target = FindGraceTarget(runs, index);
                if (target > index && ToSwara(runs[target].Note, sa) is SwaraPitch principal)
                {
                    grace = pitch;
                    pitch = principal;
                    run = runs[target];
                    index = target;
                }
            }

            if (pitch.HasValue && index + 3 < runs.Count && run.Note is int centerNote
                && runs[index + 1] is { Note: int upper, Length: >= 3 and <= 9 }
                && runs[index + 2] is { Note: int lower, Length: >= 3 and <= 9 }
                && runs[index + 3] is { Note: int returning, Length: >= 4 }
                && upper - centerNote is >= 1 and <= 2 && centerNote - lower is >= 1 and <= 2
                && returning == centerNote && run.Length <= 12)
            {
                khatka = true;
                index += 3;
                run = run with { End = runs[index].End };
            }

            if (pitch.HasValue && run.Length >= 10)
            {
                int target = FindGlideTarget(runs, index);
                if (target > index && ToSwara(runs[target].Note, sa).HasValue
                    && RecordingOrnaments.IsGlide(pitches, run.End - 1, runs[target].Start))
                {
                    meend = true;
                    run = run with { End = runs[target - 1].End };
                    index = target - 1;
                }
            }

            int end = quantize(run.End);
            if (end <= position)
                continue;

            while (position < end)
            {
                int beat = position / UnitsPerMaatra;
                int length = Math.Min(end - position, UnitsPerMaatra - position % UnitsPerMaatra);
                beats[beat].Add(new SwaraEvent(kind, pitch, new MaatraFraction(length, UnitsPerMaatra))
                {
                    KanSwara = grace,
                    Khatka = khatka,
                    MeendToNext = meend
                });
                position += length;
                if (kind == SwaraEventKind.Note)
                {
                    kind = SwaraEventKind.Sustain;
                    pitch = null;
                    grace = null;
                    khatka = false;
                    meend = false;
                }
            }
        }

        int remaining = beats.Length * UnitsPerMaatra - position;
        while (remaining > 0)
        {
            int length = Math.Min(remaining, UnitsPerMaatra - position % UnitsPerMaatra);
            beats[position / UnitsPerMaatra].Add(new SwaraEvent(SwaraEventKind.Silence, null, new MaatraFraction(length, UnitsPerMaatra)));
            position += length;
            remaining -= length;
        }
        return beats;

    }

    private static SwaraPitch? ToSwara(int? midi, int sa)
    {
        int? offset = midi - sa;
        if (offset is not (>= -12 and <= 23))
            return null;

        int shifted = offset.Value + 12;
        return new SwaraPitch((Swara)(shifted % 12), (Saptak)(shifted / 12 - 1));
    }

    private static IEnumerable<StemEvent> ReadPitchedStem(float[] audio, RecordingStem stem,
        CancellationToken cancellationToken)
    {
        foreach (PitchRun run in GroupPitches(TrackPitch(audio, cancellationToken, stem == RecordingStem.Bass)))
        {
            if (run.Length >= 8 && run.Note is >= 0 and <= 127)
                yield return new StemEvent(run.Start, run.End, run.Note.Value, 82);
        }
    }

    private static double[] TrackPitch(float[] samples, CancellationToken cancellationToken, bool bass = false)
    {
        int window = bass ? 480 : Window;
        int minLag = bass ? 24 : MinLag;
        int maxLag = bass ? 270 : MaxLag;
        double[] pitches = new double[(samples.Length + Hop - 1) / Hop];
        double[] difference = new double[maxLag + 1];
        for (int frame = 0; frame < pitches.Length; frame++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int start = frame * Hop - window / 2;
            if (start < 0 || start + window + maxLag > samples.Length)
                continue;

            double power = 0;
            for (int index = 0; index < Window; index++)
                power += samples[start + index] * samples[start + index];
            if (power < window * 0.000004)
                continue;

            double sum = 0;
            for (int lag = 1; lag <= maxLag; lag++)
            {
                double error = 0;
                for (int index = start; index < start + window; index++)
                {
                    double delta = samples[index] - samples[index + lag];
                    error += delta * delta;
                }
                sum += error;
                difference[lag] = sum > 0 ? error * lag / sum : 1;

                int candidate = lag - 1;
                if (candidate < minLag || difference[candidate] > 0.16 || difference[candidate] > difference[lag]
                    || difference[candidate] > difference[candidate - 1])
                    continue;

                double left = difference[candidate - 1];
                double right = difference[lag];
                double bottom = difference[candidate];
                double adjustment = left + right > 2 * bottom
                    ? Math.Clamp((left - right) / (2 * (left + right - 2 * bottom)), -0.5, 0.5)
                    : 0;
                pitches[frame] = 69 + 12 * Math.Log2(SampleRate / ((candidate + adjustment) * 440));
                break;
            }
        }
        return pitches;
    }

    private static List<PitchRun> GroupPitches(double[] pitches)
    {
        List<PitchRun> runs = [];
        for (int index = 0; index < pitches.Length; index++)
        {
            double value = pitches[index];
            int? note = value == 0 ? null : (int)Math.Round(value);
            if (index > 0 && index + 1 < pitches.Length && pitches[index - 1] != 0 && pitches[index + 1] != 0
                && Math.Round(pitches[index - 1]) == Math.Round(pitches[index + 1]))
                note = (int)Math.Round(pitches[index - 1]);

            if (runs.Count > 0 && runs[^1].Note == note)
                runs[^1] = runs[^1] with { End = index + 1 };
            else
                runs.Add(new PitchRun(note, index, index + 1));
        }
        return runs;
    }

    private static int FindGraceTarget(List<PitchRun> runs, int start)
    {
        int origin = runs[start].Note!.Value;
        for (int index = start + 1; index < runs.Count; index++)
        {
            PitchRun run = runs[index];
            if (run.Note is not int note || Math.Abs(note - origin) > 2 || run.Start - runs[start].End > 4)
                break;
            if (run.Length >= 16)
                return index;
            if (run.Length > 4)
                break;
        }
        return start;
    }

    private static int FindGlideTarget(List<PitchRun> runs, int start)
    {
        if (start + 2 >= runs.Count || runs[start + 1].Note is not int first)
            return start;

        int origin = runs[start].Note!.Value;
        int direction = Math.Sign(first - origin);
        int previous = origin;
        for (int index = start + 1; index < runs.Count; index++)
        {
            PitchRun run = runs[index];
            if (run.Note is not int note || note - previous != direction || Math.Abs(note - origin) > 7
                || run.Start - runs[start].End > 35)
                break;
            if (run.Length >= 10)
                return index > start + 1 ? index : start;
            previous = note;
        }
        return start;
    }

    private readonly record struct PitchRun(int? Note, int Start, int End)
    {
        internal int Length => End - Start;
    }
}

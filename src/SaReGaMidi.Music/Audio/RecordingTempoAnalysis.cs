using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.Music.Audio;

public static class RecordingTempoAnalysis
{
    private const int FramesPerMinute = 60 * RecordingPulse.FramesPerSecond;
    private const double MinimumRegionSeconds = .20;
    private const double MaatraEpsilon = .000001;
    private static readonly double[] _layakariRatios = [1.5, 2, 4];

    public static CompositionScore Detect(float[] samples, string title, CancellationToken token = default)
    {
        if (samples.Length == 0)
            throw new ArgumentException("The recording contains no audio samples.", nameof(samples));

        double duration = samples.Length / (double)RecordingTranscription.SampleRate;
        int frames = (int)Math.Ceiling(duration * RecordingPulse.FramesPerSecond);
        IReadOnlyList<RecordingPulse.PulseZone> zones = RecordingPulse.Detect(samples, token);
        bool hasIntro = zones.Count > 0 && zones[0].StartFrame > 1.5 * FramesPerMinute / zones[0].Bpm;
        double draftTempo = RecordingTranscription.DraftTempo;
        List<TempoRegion> regions =
        [
            new(0, 0, zones.Count == 0 || hasIntro ? draftTempo : zones[0].Bpm,
                zones.Count == 0 || hasIntro ? RecordingTimingKind.Uncertain : RecordingTimingKind.Metered)
        ];
        if (hasIntro)
            AddRegion(zones[0].StartFrame, zones[0].Bpm, RecordingTimingKind.Metered);

        for (int index = 1; index < zones.Count; index++)
        {
            RecordingPulse.PulseZone zone = zones[index];
            RecordingPulse.PulseZone prior = zones[index - 1];
            if (zone.StartFrame - prior.EndFrame > 2.5 * FramesPerMinute / prior.Bpm)
                AddRegion(prior.EndFrame + (int)Math.Round(FramesPerMinute / prior.Bpm), draftTempo, RecordingTimingKind.Uncertain);
            if (regions[^1].Kind == RecordingTimingKind.Uncertain
                || Math.Abs(zone.Bpm - regions[^1].Bpm) > regions[^1].Bpm * 0.12)
                AddRegion(zone.StartFrame, zone.Bpm, RecordingTimingKind.Metered);
        }

        if (zones.Count > 0 && frames - zones[^1].EndFrame > 2.5 * FramesPerMinute / zones[^1].Bpm)
            AddRegion(zones[^1].EndFrame + (int)Math.Round(FramesPerMinute / zones[^1].Bpm),
                draftTempo, RecordingTimingKind.Uncertain);

        ScoreSection[] sections = new ScoreSection[regions.Count];
        for (int index = 0; index < regions.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            TempoRegion region = regions[index];
            double start = region.Frame / (double)RecordingPulse.FramesPerSecond;
            double end = index + 1 < regions.Count
                ? regions[index + 1].Frame / (double)RecordingPulse.FramesPerSecond : duration;
            int startBeat = region.FirstMaatra % TaalCatalog.RecordingGrid.MaatraCount + 1;
            string titleForSection = regions.Count == 1 ? "Melody" : $"Melody {index + 1}";
            string cue = index > 0 && MayBeLayakari(regions[index - 1], region) ? "Check whether the changed pulse is layakari." : "";
            sections[index] = BuildRegion(titleForSection, startBeat, start, end, region.Kind, region.Bpm, cue);
        }

        return new CompositionScore(title, TaalCatalog.RecordingGrid.Name, sections)
        {
            RecordingSa = 60,
            RecordingTempo = Math.Clamp((int)Math.Round(regions[0].Bpm), 20, 400),
            RecordingEndSeconds = duration
        };

        void AddRegion(int frame, double bpm, RecordingTimingKind kind)
        {
            TempoRegion previous = regions[^1];
            if (frame <= previous.Frame || frame >= frames)
                return;
            int maatras = Math.Max(1, (int)Math.Round((frame - previous.Frame) * previous.Bpm / FramesPerMinute));
            regions[^1] = previous with { Bpm = maatras * (double)FramesPerMinute / (frame - previous.Frame) };
            regions.Add(new TempoRegion(frame, previous.FirstMaatra + maatras, bpm, kind));
        }
    }

    public static CompositionScore ReviseRegion(CompositionScore timing, int index, RecordingTimingKind kind, double? bpm)
    {
        RequireTimingDraft(timing);
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        ScoreSection existing = timing.Sections[index];
        if (existing.RecordingTiming == kind
            && (kind != RecordingTimingKind.Metered || (bpm is double requested && existing.RecordingBpm is double prior
                && Math.Abs(requested - prior) < .005)))
            return timing;

        ScoreSection updated = existing with { RecordingTiming = kind, RecordingBpm = null, Rhythm = null, RhythmEvidence = null };
        if (kind == RecordingTimingKind.Metered)
        {
            if (bpm is not double tempo || !double.IsFinite(tempo) || tempo is < 20 or > 400)
                throw new ArgumentException("Enter a tempo between 20 and 400 BPM.", nameof(bpm));

            (double start, double end) = Bounds(timing, index);
            updated = BuildRegion(existing.Name, existing.StartBeat, start, end, kind, tempo);
        }

        ScoreSection[] sections = timing.Sections.ToArray();
        sections[index] = updated;
        return timing with { Sections = sections };
    }

    public static CompositionScore SplitRegion(CompositionScore timing, int index, double seconds)
    {
        RequireTimingDraft(timing);
        (double start, double end) = Bounds(timing, index);
        if (!double.IsFinite(seconds) || seconds - start < MinimumRegionSeconds || end - seconds < MinimumRegionSeconds)
            throw new ArgumentException("Place the playhead inside the section, at least 0.2 seconds from either edge.", nameof(seconds));

        ScoreSection section = timing.Sections[index];
        RecordingTimingKind kind = section.RecordingTiming ?? RecordingTimingKind.Uncertain;
        double bpm = section.RecordingBpm ?? 60 * section.Maatras.Count / (end - start);
        ScoreSection first = BuildRegion(section.Name, section.StartBeat, start, seconds, kind, bpm);
        int nextBeat = (section.StartBeat - 1 + first.Maatras.Count) % TaalCatalog.RecordingGrid.MaatraCount + 1;
        ScoreSection second = BuildRegion(section.Name, nextBeat, seconds, end, kind, bpm);
        return timing with
        {
            Sections = timing.Sections.Take(index).Concat([first, second]).Concat(timing.Sections.Skip(index + 1))
                .Select((item, itemIndex) => item with { Name = $"Melody {itemIndex + 1}" }).ToArray()
        };
    }

    private static (double Start, double End) Bounds(CompositionScore timing, int index)
    {
        RecordingTimingMap map = RecordingTimingMap.Create(timing);
        int first = timing.Sections.Take(index).Sum(section => section.Maatras.Count);
        return (map.SourceSeconds(first), map.SourceSeconds(first + timing.Sections[index].Maatras.Count));
    }

    private static ScoreSection BuildRegion(string name, int startBeat, double start, double end, RecordingTimingKind kind,
        double bpm, string cue = "")
    {
        double beats = (end - start) * bpm / 60;
        int count = Math.Max(1, (int)Math.Ceiling(beats - MaatraEpsilon));
        ScoreMaatra[] cells = new ScoreMaatra[count];
        Array.Fill(cells, new ScoreMaatra(0, [], "", ""));
        cells[0] = cells[0] with { RecordingAnchors = [new RecordingAnchor(0, start)], Annotation = cue };
        if (count > 1 && Math.Abs(count - beats) > MaatraEpsilon)
        {
            double lastStart = start + (count - 1) * 60 / bpm;
            cells[^1] = cells[^1] with { RecordingAnchors = [new RecordingAnchor(0, lastStart)] };
        }

        return new ScoreSection(name, startBeat, cells)
        {
            RecordingTiming = kind,
            RecordingBpm = kind == RecordingTimingKind.Metered ? bpm : null
        };
    }

    private static void RequireTimingDraft(CompositionScore timing)
    {
        if (timing.RecordingEndSeconds is null || timing.LeadEvidence is not null || timing.HasRecordingStems
            || timing.Sections.Any(section => section.Maatras.Any(cell => cell.Swaras.Count != 0 || cell.StemNotes is { Count: > 0 })))
            throw new ArgumentException("Tempo grid edits require a timing draft before melody analysis.", nameof(timing));
    }

    private static bool MayBeLayakari(TempoRegion previous, TempoRegion region)
    {
        if (previous.Kind != RecordingTimingKind.Metered || region.Kind != RecordingTimingKind.Metered)
            return false;

        double ratio = Math.Max(previous.Bpm, region.Bpm) / Math.Min(previous.Bpm, region.Bpm);
        return _layakariRatios.Any(factor => Math.Abs(ratio - factor) <= 0.08 * factor);
    }

    private readonly record struct TempoRegion(int Frame, int FirstMaatra, double Bpm, RecordingTimingKind Kind);
}

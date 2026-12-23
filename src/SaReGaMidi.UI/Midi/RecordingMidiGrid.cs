using System;
using System.Collections.Generic;
using System.Linq;
using NAudio.Midi;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

/// <summary>Translates written maatra ticks to MIDI ticks without moving the source-time anchors.</summary>
internal sealed class RecordingMidiGrid
{
    private readonly List<Segment> _segments = [];
    private readonly int _resolution;

    internal RecordingMidiGrid(CompositionScore score, ScorePass passage, int resolution)
    {
        _resolution = resolution;
        int start = 0;
        int end = passage.StartMaatra + passage.MaatraCount;
        long nextTick = 0;
        foreach (ScoreSection section in score.Sections)
        {
            int endSection = start + section.Maatras.Count;
            int from = Math.Max(start, passage.StartMaatra);
            int to = Math.Min(endSection, end);
            if (from < to)
            {
                SectionRhythm rhythm = section.RecordingTiming == RecordingTimingKind.Free
                    ? SectionRhythm.Unknown : section.Rhythm ?? SectionRhythm.Unknown;
                double scale = rhythm.PulsesPerMaatra * 4 / (rhythm.Meter?.Denominator ?? 4);
                long firstTick = (from - passage.StartMaatra) * (long)resolution;
                _segments.Add(new Segment(firstTick, nextTick, from - start, to - start, scale, rhythm, section));
                nextTick += (long)Math.Round((to - from) * resolution * scale);
            }
            start = endSection;
        }
    }

    internal IEnumerable<long> Boundaries => _segments.Select(segment => segment.FirstTick);

    internal long MidiTick(long tick)
    {
        int low = 0;
        int high = _segments.Count;
        while (high - low > 1)
        {
            int middle = (high + low) / 2;
            if (_segments[middle].FirstTick <= tick)
                low = middle;
            else
                high = middle;
        }
        Segment segment = _segments[low];
        return segment.MidiStart + (long)Math.Round((tick - segment.FirstTick) * segment.Scale);
    }

    internal void WriteRhythm(IList<MidiEvent> melody, int fallbackNumerator)
    {
        foreach (Segment segment in _segments)
        {
            SectionRhythm chosen = segment.Rhythm;
            if (chosen.IsUnknown())
            {
                string label = segment.Section.RecordingTiming == RecordingTimingKind.Free ? "Free time"
                    : segment.Section.Rhythm is null ? "Rhythm unconfirmed" : "Rhythm unknown";
                melody.Add(new TextEvent($"{segment.Section.Name}: {label}", MetaEventType.Marker, segment.FirstTick));
                melody.Add(new TimeSignatureEvent(segment.FirstTick, fallbackNumerator, 2, 24, 8));
                continue;
            }

            int denominator = chosen.Meter?.Denominator ?? 4;
            int denominatorPower = System.Numerics.BitOperations.Log2((uint)denominator);
            int pulses = chosen.CyclePulses();
            int click = denominator == 8 && pulses is 6 or 9 or 12 ? 36 : 96 / denominator;
            double firstDownbeat = chosen.NextDownbeat(segment.LocalStart);
            double pickup = firstDownbeat - segment.LocalStart;
            long downbeat = segment.FirstTick + (long)Math.Round(pickup * _resolution);
            bool hasDownbeat = firstDownbeat < segment.LocalEnd;
            melody.Add(new TextEvent($"{segment.Section.Name}: {chosen.Label()}", MetaEventType.Marker, segment.FirstTick));

            if (pickup > .0000001)
            {
                melody.Add(new TextEvent("Pickup", MetaEventType.Marker, segment.FirstTick));
                // A short integral pickup can be represented as a partial bar without adding silence.
                double pickupPulses = pickup * chosen.PulsesPerMaatra;
                int count = (int)Math.Round(pickupPulses);
                if (hasDownbeat && count > 0 && Math.Abs(count - pickupPulses) < .00001)
                    melody.Add(new TimeSignatureEvent(segment.FirstTick, count, denominatorPower, click, 8));
                else
                    melody.Add(new TimeSignatureEvent(segment.FirstTick, pulses, denominatorPower, click, 8));
            }

            if (hasDownbeat)
            {
                melody.Add(new TimeSignatureEvent(downbeat, pulses, denominatorPower, click, 8));
                melody.Add(new TextEvent(chosen.TaalName is null ? "Downbeat" : "Sam", MetaEventType.Marker, downbeat));
            }
        }
    }

    private sealed record Segment(long FirstTick, long MidiStart, int LocalStart, int LocalEnd, double Scale,
        SectionRhythm Rhythm, ScoreSection Section);
}

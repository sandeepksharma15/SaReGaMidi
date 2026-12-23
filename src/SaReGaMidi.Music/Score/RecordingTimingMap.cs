using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SaReGaMidi.Music.Score;

/// <summary>Maps the linear written recording draft to its original audio clock.</summary>
public sealed class RecordingTimingMap
{
    private readonly TimingPoint[] _points;

    private RecordingTimingMap(TimingPoint[] points) => _points = points;

    public IReadOnlyList<TimingPoint> Points => _points;
    public double StartSeconds => _points[0].Seconds;
    public double EndSeconds => _points[^1].Seconds;
    public int MaatraCount => (int)_points[^1].Maatra;

    public double SourceSeconds(double maatra) => Interpolate(maatra, toSource: true);
    public double WrittenMaatra(double seconds) => Interpolate(seconds, toSource: false);

    public static bool HasExplicitTiming(CompositionScore score)
    {
        if (score.RecordingEndSeconds.HasValue)
            return true;

        foreach (ScoreSection section in score.Sections)
            foreach (ScoreMaatra maatra in section.Maatras)
                if (maatra.RecordingAnchors is { Count: > 0 })
                    return true;

        return false;
    }

    public static RecordingTimingMap Create(CompositionScore score, double? legacyDuration = null)
    {
        if (score.RecordingSa is null || score.Sections.Count == 0)
            throw new InvalidDataException("Source timing needs a recording score.");

        List<TimingPoint> basis = [new(0, 0)];
        List<TimingPoint> anchors = [];
        int index = 0;
        double nominal = 0;
        foreach (ScoreSection section in score.Sections)
        {
            double period = 60 / (section.RecordingBpm ?? score.RecordingTempo ?? 90);
            if (!double.IsFinite(period) || period <= 0)
                throw new InvalidDataException("A timing region needs a positive tempo.");

            foreach (ScoreMaatra maatra in section.Maatras)
            {
                foreach (RecordingAnchor anchor in maatra.RecordingAnchors ?? [])
                {
                    if (!double.IsFinite(anchor.Offset) || anchor.Offset is < 0 or >= 1
                        || !double.IsFinite(anchor.Seconds) || anchor.Seconds < 0
                        || (anchors.Count > 0 && (anchor.Seconds <= anchors[^1].Seconds
                            || index + anchor.Offset <= anchors[^1].Maatra)))
                    {
                        throw new InvalidDataException($"Timing anchors must increase in score order. Check maatra {index + 1}.");
                    }
                    anchors.Add(new TimingPoint(index + anchor.Offset, anchor.Seconds));
                }
                index++;
            }
            nominal += section.Maatras.Count * period;
            basis.Add(new TimingPoint(index, nominal));
        }

        if (index == 0)
            throw new InvalidDataException("Source timing needs at least one maatra.");

        if (anchors.Count == 0 || anchors[0].Maatra != 0)
            anchors.Insert(0, new TimingPoint(0, 0));
        if (anchors.Count > 1 && anchors[1].Seconds <= anchors[0].Seconds)
            throw new InvalidDataException("The first two timing anchors must have different source times.");

        double? end = score.RecordingEndSeconds ?? legacyDuration;
        TimingPoint[] nominalPoints = basis.ToArray();
        double lastAnchor = anchors[^1].Seconds;
        double endSeconds = end ?? (lastAnchor + nominal - At(nominalPoints, anchors[^1].Maatra, true));
        if (!double.IsFinite(endSeconds) || endSeconds <= lastAnchor)
            throw new InvalidDataException("The recording end must follow the last timing anchor.");

        // Legacy scores used a fixed grid through the final (possibly partial) maatra.
        if (!HasExplicitTiming(score) && legacyDuration is double duration)
        {
            double lastMaatra = At(nominalPoints, index - 1, true);
            foreach (TimingPoint section in basis.Skip(1).SkipLast(1).TakeWhile(point => point.Seconds < duration))
                anchors.Add(section);
            if (lastMaatra > anchors[^1].Seconds && lastMaatra < duration)
                anchors.Add(new TimingPoint(index - 1, lastMaatra));
        }
        anchors.Add(new TimingPoint(index, endSeconds));

        double[] positions = basis.Concat(anchors).Select(point => point.Maatra).Distinct().Order().ToArray();
        TimingPoint[] result = new TimingPoint[positions.Length];
        int span = 0;
        for (int i = 0; i < positions.Length; i++)
        {
            double maatra = positions[i];
            while (span + 1 < anchors.Count - 1 && anchors[span + 1].Maatra < maatra)
                span++;

            TimingPoint left = anchors[span];
            TimingPoint right = anchors[span + 1];
            if (maatra == left.Maatra)
            {
                result[i] = left;
                continue;
            }
            if (maatra == right.Maatra)
            {
                result[i] = right;
                continue;
            }

            double start = At(nominalPoints, left.Maatra, true);
            double fraction = (At(nominalPoints, maatra, true) - start) / (At(nominalPoints, right.Maatra, true) - start);
            result[i] = new TimingPoint(maatra, left.Seconds + fraction * (right.Seconds - left.Seconds));
        }
        return new RecordingTimingMap(result);
    }

    private double Interpolate(double value, bool toSource) => At(_points, value, toSource);

    private static double At(TimingPoint[] points, double value, bool toSource)
    {
        double Key(TimingPoint point) => toSource ? point.Maatra : point.Seconds;
        double Result(TimingPoint point) => toSource ? point.Seconds : point.Maatra;

        if (value <= Key(points[0]))
            return Result(points[0]);
        if (value >= Key(points[^1]))
            return Result(points[^1]);

        int low = 0;
        int high = points.Length - 1;
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            if (Key(points[middle]) <= value)
                low = middle;
            else
                high = middle;
        }

        double fraction = (value - Key(points[low])) / (Key(points[high]) - Key(points[low]));
        return Result(points[low]) + fraction * (Result(points[high]) - Result(points[low]));
    }

    public readonly record struct TimingPoint(double Maatra, double Seconds);
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SaReGaMidi.Music.Audio;

/// <summary>Recognizes sustained local pulse changes using Clefer's minimum zone length and merge tolerance.</summary>
internal static class RecordingPulse
{
    internal const int FramesPerSecond = 100;
    private const int SamplesPerFrame = RecordingTranscription.SampleRate / FramesPerSecond;
    private const int MinimumIntervals = 7;
    private const double MergeTolerance = 0.12;

    internal static IReadOnlyList<PulseZone> Detect(float[] samples, CancellationToken cancellationToken)
    {
        double[] envelope = new double[samples.Length / SamplesPerFrame];
        double previous = 0;
        double baseline = 0;
        for (int frame = 0; frame < envelope.Length; frame++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double power = 0;
            int start = frame * SamplesPerFrame;
            for (int index = start; index < start + SamplesPerFrame; index++)
            {
                double value = samples[index];
                double difference = value - previous;
                power += difference * difference;
                previous = value;
            }
            double energy = Math.Sqrt(power / SamplesPerFrame);
            envelope[frame] = Math.Max(0, energy - baseline);
            baseline += (energy - baseline) * 0.12;
        }

        if (envelope.Length < FramesPerSecond * 3)
            return [];

        double[] sorted = (double[])envelope.Clone();
        Array.Sort(sorted);
        double floor = Math.Max(0.002, sorted[sorted.Length * 3 / 4] * 4);
        List<int> onsets = [];
        for (int frame = 1; frame < envelope.Length - 1; frame++)
        {
            if (envelope[frame] < floor || envelope[frame] < envelope[frame - 1] || envelope[frame] <= envelope[frame + 1])
                continue;

            if (onsets.Count == 0 || frame - onsets[^1] >= 18)
                onsets.Add(frame);
            else if (envelope[frame] > envelope[onsets[^1]])
                onsets[^1] = frame;
        }

        IReadOnlyList<PulseZone> zones = Group(onsets);
        // Sparse periodic excerpts do not establish a pulse for the full recording.
        return zones.Sum(zone => zone.EndFrame - zone.StartFrame) >= envelope.Length * 0.65 ? zones : [];
    }

    private static IReadOnlyList<PulseZone> Group(List<int> onsets)
    {
        List<PulseZone> zones = [];
        int index = 0;
        while (index + MinimumIntervals < onsets.Count)
        {
            int first = index;
            int period = onsets[index + 1] - onsets[index];
            index++;
            if (period is < 23 or > 150)
                continue;

            while (index + 1 < onsets.Count)
            {
                double average = (onsets[index] - onsets[first]) / (double)(index - first);
                if (Math.Abs(onsets[index + 1] - onsets[index] - average) > average * 0.10)
                    break;
                index++;
            }

            if (index - first < MinimumIntervals)
                continue;
            PulseZone zone = new(onsets[first], onsets[index], index - first);
            if (zones.Count > 0 && zone.StartFrame == zones[^1].EndFrame
                && Math.Abs(zone.Bpm - zones[^1].Bpm) <= zones[^1].Bpm * MergeTolerance)
            {
                PulseZone previous = zones[^1];
                zones[^1] = new PulseZone(previous.StartFrame, zone.EndFrame, previous.Intervals + zone.Intervals);
            }
            else
            {
                zones.Add(zone);
            }
        }
        return zones;
    }

    internal readonly record struct PulseZone(int StartFrame, int EndFrame, int Intervals)
    {
        internal double Bpm => 60.0 * FramesPerSecond * Intervals / (EndFrame - StartFrame);
    }
}

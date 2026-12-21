using System;
using System.Collections.Generic;

namespace SaReGaMidi.Music.Audio;

/// <summary>Uses Clefer's pitch excursion and oscillation-rate approach on the local pitch contour.</summary>
internal static class RecordingOrnaments
{
    private const double MinimumExcursion = 0.24;
    private const int FramesPerSecond = RecordingPulse.FramesPerSecond;

    internal static double[] Smooth(double[] pitches)
    {
        double[] contour = (double[])pitches.Clone();
        for (int index = 1; index < pitches.Length - 1; index++)
        {
            double left = pitches[index - 1];
            double center = pitches[index];
            double right = pitches[index + 1];
            if (left != 0 && center != 0 && right != 0)
                contour[index] = Math.Clamp(center, Math.Min(left, right), Math.Max(left, right));
        }
        return contour;
    }

    internal static IReadOnlyList<Oscillation> FindOscillations(double[] pitches)
    {
        List<(int Frame, double Pitch)> extrema = [];
        int direction = 0;
        int extreme = 0;
        List<Oscillation> results = [];
        for (int index = 0; index < pitches.Length; index++)
        {
            if (pitches[index] == 0)
            {
                extrema.Clear();
                direction = 0;
                extreme = index + 1;
                continue;
            }

            double difference = pitches[index] - pitches[extreme];
            if (direction == 0)
            {
                if (Math.Abs(difference) >= MinimumExcursion)
                {
                    direction = Math.Sign(difference);
                    extreme = index;
                }
                continue;
            }

            if (difference * direction >= 0)
            {
                extreme = index;
                continue;
            }
            if (Math.Abs(difference) < MinimumExcursion)
                continue;

            extrema.Add((extreme, pitches[extreme]));
            direction = -direction;
            extreme = index;
            if (extrema.Count < 5)
                continue;
            if (extrema.Count > 5)
                extrema.RemoveAt(0);

            int first = extrema[0].Frame;
            int last = extrema[^1].Frame;
            double firstPeriod = extrema[2].Frame - first;
            double secondPeriod = last - extrema[2].Frame;
            double rate = 2 * FramesPerSecond / (firstPeriod + secondPeriod);
            if (rate is < 0.8 or > 9 || Math.Abs(firstPeriod - secondPeriod) > 0.3 * Math.Max(firstPeriod, secondPeriod))
                continue;

            double amplitude = 0;
            double narrowest = double.PositiveInfinity;
            for (int i = 1; i < extrema.Count; i++)
            {
                double excursion = Math.Abs(extrema[i].Pitch - extrema[i - 1].Pitch);
                amplitude += excursion;
                narrowest = Math.Min(narrowest, excursion);
            }
            amplitude /= extrema.Count - 1;
            if (narrowest < amplitude * 0.6)
                continue;

            string? name = rate >= 4 ? amplitude > 1 ? "gamak" : "vibrato"
                : rate <= 3.5 && amplitude <= 0.65 ? "andolan" : null;
            if (name is null)
                continue;
            if (results.Count == 0 || first > results[^1].End)
                results.Add(new Oscillation(first, last, name));
            else if (results[^1].Name == name)
                results[^1] = results[^1] with { End = last };
        }
        return results;
    }

    internal readonly record struct Oscillation(int Start, int End, string Name);

    internal static bool IsGlide(double[] pitches, int start, int end)
    {
        if (end - start < 5)
            return false;
        double travel = 0;
        for (int index = start + 1; index <= end; index++)
        {
            if (pitches[index] == 0)
                return false;
            travel += Math.Abs(pitches[index] - pitches[index - 1]);
        }
        double shift = Math.Abs(pitches[end] - pitches[start]);
        return shift >= 0.75 && shift >= 0.75 * travel;
    }
}

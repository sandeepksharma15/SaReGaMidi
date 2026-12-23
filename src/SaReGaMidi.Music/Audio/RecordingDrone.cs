using System;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace SaReGaMidi.Music.Audio;

/// <summary>Extracts a persistent Sa or Pa harmonic component from a separated bass waveform.</summary>
public static class RecordingDrone
{
    private const int Block = RecordingTranscription.SampleRate / 4;
    private const int MinimumBlocks = 8;
    private const double MinimumAmplitude = 0.008;
    private static readonly double[] _weights = Enumerable.Range(0, Block)
        .Select(index => (1 - Math.Cos(2 * Math.PI * index / Block)) * (2d / Block)).ToArray();

    public static float[]? Extract(float[] bass, int sa, double cents, CancellationToken cancellationToken = default)
    {
        int blocks = bass.Length / Block;
        if (blocks < MinimumBlocks)
            return null;

        int bestNote = 0;
        double bestEnergy = 0;
        bool[]? bestRuns = null;
        Complex[]? bestTones = null;
        for (int note = 23; note <= 46; note++)
        {
            int degree = (note - sa + 120) % 12;
            if (degree is not (0 or 7))
                continue;

            Complex[] tones = Measure(bass, blocks, Frequency(note, cents), cancellationToken);
            bool[] runs = StableRuns(tones, MinimumAmplitude);
            if (runs.Count(keep => keep) < Math.Max(MinimumBlocks, blocks / 3))
                continue;

            double energy = tones.Where((_, index) => runs[index]).Sum(tone => tone.Magnitude * tone.Magnitude);
            if (energy <= bestEnergy)
                continue;

            bestEnergy = energy;
            bestNote = note;
            bestRuns = runs;
            bestTones = tones;
        }
        if (bestRuns is null || bestTones is null)
            return null;

        double frequency = Frequency(bestNote, cents);
        float[] drone = new float[bass.Length];
        AddPart(drone, frequency, bestTones, bestRuns, cancellationToken);
        for (int harmonic = 2; harmonic <= 4; harmonic++)
        {
            Complex[] tones = Measure(bass, blocks, frequency * harmonic, cancellationToken);
            bool[] runs = StableRuns(tones, MinimumAmplitude / 2);
            AddPart(drone, frequency * harmonic, tones, runs.Zip(bestRuns, (stable, fundamental) => stable && fundamental).ToArray(),
                cancellationToken);
        }
        return drone;
    }

    private static Complex[] Measure(float[] samples, int blocks, double hertz, CancellationToken token)
    {
        Complex step = Rotation(-hertz);
        Complex carrier = Complex.One;
        Complex[] tones = new Complex[blocks];
        for (int index = 0, sample = 0; index < blocks; index++)
        {
            token.ThrowIfCancellationRequested();
            Complex sum = Complex.Zero;
            for (int frame = 0; frame < Block; frame++, sample++)
            {
                sum += (samples[sample] * _weights[frame]) * carrier;
                carrier *= step;
            }
            tones[index] = sum;
        }
        return tones;
    }

    private static bool[] StableRuns(Complex[] tones, double minimum)
    {
        bool[] keep = new bool[tones.Length];
        int start = 0;
        for (int end = 1; end <= tones.Length; end++)
        {
            if (end < tones.Length)
            {
                Complex prior = tones[end - 1];
                Complex next = tones[end];
                double smaller = Math.Min(prior.Magnitude, next.Magnitude);
                double larger = Math.Max(prior.Magnitude, next.Magnitude);
                if (smaller >= minimum && smaller >= larger * 0.65
                    && (Complex.Conjugate(prior) * next).Real >= 0.75 * (smaller * larger))
                    continue;
            }

            if (end - start >= MinimumBlocks)
                Array.Fill(keep, true, start, end - start);
            start = end;
        }
        return keep;
    }

    private static void AddPart(float[] target, double hertz, Complex[] tones, bool[] keep, CancellationToken token)
    {
        Complex step = Rotation(hertz);
        Complex carrier = Complex.One;
        for (int sample = 0; sample < target.Length; sample++)
        {
            if (sample % Block == 0)
                token.ThrowIfCancellationRequested();

            double position = sample / (double)Block - 0.5;
            int left = (int)Math.Floor(position);
            double fraction = position - left;
            Complex from = left >= 0 && left < tones.Length && keep[left] ? tones[left] : Complex.Zero;
            int right = left + 1;
            Complex to = right < tones.Length && keep[right] ? tones[right] : Complex.Zero;
            target[sample] += (float)((from + (to - from) * fraction) * carrier).Real;
            carrier *= step;
        }
    }

    private static Complex Rotation(double hertz)
        => Complex.FromPolarCoordinates(1, 2 * Math.PI * hertz / RecordingTranscription.SampleRate);

    private static double Frequency(int note, double cents) => 440 * Math.Pow(2, (note - 69 + cents / 100) / 12);
}

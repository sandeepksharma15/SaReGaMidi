using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NAudio.Dsp;
using NAudio.Wave;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

internal static class TablaRecovery
{
    private const int Rate = DemucsSeparation.SampleRate;
    private const int FftOrder = 12;
    private const int FftSize = 1 << FftOrder;
    private const int Hop = 256;
    private const int BlockSize = 12 * Rate;
    private const int Padding = Rate;
    private const float Floor = 1e-12f;

    private static readonly float[] _window = Enumerable.Range(0, FftSize)
        .Select(i => (float)(0.5 - (0.5 * Math.Cos(Math.Tau * i / FftSize)))).ToArray();
    private static readonly Band _bayan = new(56, 225, 36, 48, 215, 285, 4.5f, 0.155f);
    private static readonly Band _dayan = new(450, 2700, 240, 350, 2800, 4400, 5, 0.115f);

    internal static int Write(Func<RecordingStem, string> stemPath, string outputFolder,
        IProgress<RecordingProgress> progress, CancellationToken token)
    {
        using DemucsStemWave drums = new(stemPath(RecordingStem.Drums));
        using DemucsStemWave bass = new(stemPath(RecordingStem.Bass));
        using DemucsStemWave other = new(stemPath(RecordingStem.Other));
        int frames = drums.Frames;
        if (frames == 0 || bass.Frames != frames || other.Frames != frames)
            throw new InvalidDataException("Tabla recovery requires aligned Demucs stems of the same length.");

        using WaveFileWriter drumOutput = Open(RecordingStem.Drums);
        using WaveFileWriter bassOutput = Open(RecordingStem.Bass);
        using WaveFileWriter otherOutput = Open(RecordingStem.Other);

        int attacks = 0;
        for (int start = 0; start < frames; start += BlockSize)
        {
            token.ThrowIfCancellationRequested();
            int length = Math.Min(BlockSize, frames - start);
            int contextStart = Math.Max(0, start - Padding);
            int contextLength = Math.Min(frames, start + length + Padding) - contextStart;
            int inset = start - contextStart;
            float[] drumBlock = Read(drums);
            float[] bassBlock = Read(bass);
            float[] otherBlock = Read(other);

            progress.Report(new RecordingProgress(1,
                $"Checking tabla leakage · {start / Rate} of {(frames + Rate - 1) / Rate} seconds"));
            Complex[][] drumSpectrum = Transform(drumBlock, token);
            Complex[][] bassSpectrum = Transform(bassBlock, token);
            Complex[][] otherSpectrum = Transform(otherBlock, token);
            float[] recoveredBass = Recover(_bayan, bassSpectrum, otherSpectrum, drumSpectrum, inset, length, token, ref attacks);
            float[] recoveredOther = Recover(_dayan, otherSpectrum, bassSpectrum, drumSpectrum, inset, length, token, ref attacks);

            for (int i = 0; i < length; i++)
            {
                // Taper the short transfer at block boundaries. The original stems stay continuous.
                float taper = Math.Min(1, Math.Min(i, length - 1 - i) / (0.025f * Rate));
                float fromBass = recoveredBass[i] * taper;
                float fromOther = recoveredOther[i] * taper;
                drumBlock[inset + i] += fromBass + fromOther;
                bassBlock[inset + i] -= fromBass;
                otherBlock[inset + i] -= fromOther;
            }

            drumOutput.WriteSamples(drumBlock, inset, length);
            bassOutput.WriteSamples(bassBlock, inset, length);
            otherOutput.WriteSamples(otherBlock, inset, length);

            float[] Read(DemucsStemWave stem)
            {
                float[] samples = new float[contextLength];
                if (stem.ReadAt(contextStart, samples) != samples.Length)
                    throw new EndOfStreamException("A Demucs stem ended while reading the recovery block.");
                return samples;
            }
        }
        token.ThrowIfCancellationRequested();
        return attacks;

        WaveFileWriter Open(RecordingStem stem) => new(Path.Combine(outputFolder,
            $"{DemucsSeparation.StemName(stem)}.wav"), DemucsStemWave.Format);
    }

    private static Complex[][] Transform(float[] samples, CancellationToken token)
    {
        int count = 1 + (samples.Length + Hop - 1) / Hop;
        int bins = 1 + Bin(_dayan.StopHigh);
        Complex[][] result = new Complex[count][];
        Complex[] buffer = new Complex[FftSize];
        for (int frame = 0; frame < count; frame++)
        {
            token.ThrowIfCancellationRequested();
            int start = (frame * Hop) - (FftSize / 2);
            buffer.AsSpan().Clear();
            for (int i = Math.Max(0, -start); i < Math.Min(FftSize, samples.Length - start); i++)
                buffer[i].X = samples[start + i] * _window[i];

            FastFourierTransform.FFT(true, FftOrder, buffer);
            result[frame] = buffer[..bins];
        }
        return result;
    }

    private static float[] Recover(Band band, Complex[][] guide, Complex[][] other, Complex[][] drums,
        int inset, int length, CancellationToken token, ref int attackCount)
    {
        int first = Math.Max(1, (inset - (int)(0.15 * Rate)) / Hop);
        int last = Math.Min((inset + length + (int)(0.05 * Rate)) / Hop, guide.Length - 2);
        float[] sourceLevel = Levels(guide, band);
        float[] drumLevel = Levels(drums, band);
        float[] residualLevel = Levels(guide, band, other);
        float sourceCutoff = Percentile(sourceLevel, first, last + 1, 0.64f);
        float residualCutoff = Percentile(residualLevel, first, last + 1, 0.54f);

        List<(int Frame, float Score)> peaks = [];
        float[] novelty = new float[sourceLevel.Length];
        Span<float> scratch = stackalloc float[95];
        for (int frame = Math.Max(0, first - 1); frame <= last + 1; frame++)
        {
            int from = Math.Max(0, frame - 47);
            int to = Math.Min(sourceLevel.Length, frame + 48);
            sourceLevel.AsSpan(from, to - from).CopyTo(scratch);
            Span<float> neighborhood = scratch[..(to - from)];
            neighborhood.Sort();
            novelty[frame] = Decibels(sourceLevel[frame], neighborhood[(int)(0.35f * (neighborhood.Length - 1))]);
        }

        for (int frame = first; frame <= last; frame++)
        {
            if (novelty[frame] < band.MinRise || novelty[frame] < novelty[frame - 1] || novelty[frame] <= novelty[frame + 1])
                continue;

            float attack = Average(sourceLevel, frame - 3, frame + 7);
            float ratio = Decibels(Average(drumLevel, frame - 3, frame + 7), attack);
            if (attack < sourceCutoff || ratio > -3
                || Average(residualLevel, frame - 3, frame + 7) < residualCutoff
                || Decibels(attack, Average(sourceLevel, frame - 16, frame - 8)) < 3)
                continue;

            peaks.Add((frame, novelty[frame] - (0.5f * Math.Max(-12, ratio)) + (0.35f * Decibels(attack, sourceCutoff))));
        }

        List<int> selected = [];
        foreach ((int frame, _) in peaks.OrderByDescending(peak => peak.Score))
        {
            if (selected.Any(peak => Math.Abs(peak - frame) * Hop < 0.24 * Rate)
                || CoherentFraction(frame) < 0.25f)
                continue;

            selected.Add(frame);
            if (selected.Count == 8)
                break;
        }

        attackCount += selected.Count(frame => frame * Hop >= inset && frame * Hop < inset + length);
        float[] result = new float[length];
        Complex[] inverse = new Complex[FftSize];
        for (int frame = first - Math.Min(first, 9); frame < Math.Min(guide.Length, last + 29); frame++)
        {
            token.ThrowIfCancellationRequested();
            float gain = 0;
            foreach (int peak in selected)
            {
                float time = (frame - peak) * Hop / (float)Rate;
                float fadeIn = (time + 0.050f) / 0.026f;
                float fadeOut = (band.Release - time) / (band.Release - 0.019f);
                gain = Math.Max(gain, Math.Clamp(Math.Min(fadeIn, fadeOut), 0, 1));
            }
            if (gain <= 0)
                continue;

            inverse.AsSpan().Clear();
            for (int bin = Bin(band.StopLow); bin <= Bin(band.StopHigh); bin++)
            {
                float frequency = bin * Rate / (float)FftSize;
                float weight = Math.Min((frequency - band.StopLow) / (band.PassLow - band.StopLow),
                    (band.StopHigh - frequency) / (band.StopHigh - band.PassHigh));
                float mask = MaskAt(frame, bin) * gain * 0.72f * Math.Clamp(weight, 0, 1);
                Complex source = guide[frame][bin];
                inverse[bin] = new Complex { X = source.X * mask, Y = source.Y * mask };
                inverse[FftSize - bin] = new Complex { X = inverse[bin].X, Y = -inverse[bin].Y };
            }

            FastFourierTransform.FFT(false, FftOrder, inverse);
            int windowStart = (frame * Hop) - (FftSize / 2) - inset;
            // The squared periodic Hann windows sum to 3/8 per hop overlap.
            const float normalization = 8f * Hop / (3 * FftSize);
            for (int i = Math.Max(0, -windowStart); i < Math.Min(FftSize, length - windowStart); i++)
                result[windowStart + i] += inverse[i].X * _window[i] * normalization;
        }
        return result;

        float MaskAt(int frame, int bin)
        {
            Complex source = guide[frame][bin];
            Complex residual = Sum(source, other[frame][bin]);
            float sourcePower = Power(source);
            float agreement = (source.X * residual.X) + (source.Y * residual.Y);
            float coherence = Math.Clamp(agreement / Math.Max(Floor, MathF.Sqrt(sourcePower * Power(residual))), 0, 1);
            float share = Math.Clamp(agreement / Math.Max(Floor, Power(residual)), 0, 1);
            float missing = sourcePower / Math.Max(Floor, sourcePower + (1.4f * Power(drums[frame][bin])));

            Span<float> history = stackalloc float[9];
            for (int i = 0; i < history.Length; i++)
            {
                int nearby = Math.Clamp(frame + ((i - 4) * 13), 0, guide.Length - 1);
                history[i] = Power(guide[nearby][bin]);
            }
            history.Sort();
            float transient = Math.Max(0, 1 - (1.4f * MathF.Sqrt(history[3] / Math.Max(Floor, sourcePower))));
            return coherence * share * missing * transient;
        }

        float CoherentFraction(int frame)
        {
            float residualPower = 0;
            float transferrablePower = 0;
            for (int time = Math.Max(0, frame - 3); time < Math.Min(guide.Length, frame + 7); time++)
            {
                for (int bin = Bin(band.ProbeLow); bin <= Bin(band.ProbeHigh); bin++)
                {
                    residualPower += Power(Sum(guide[time][bin], other[time][bin]));
                    float fraction = MaskAt(time, bin);
                    transferrablePower += Power(guide[time][bin]) * fraction * fraction;
                }
            }
            return MathF.Sqrt(transferrablePower / Math.Max(Floor, residualPower));
        }
    }

    private static float[] Levels(Complex[][] spectrum, Band band, Complex[][]? other = null)
    {
        float[] levels = new float[spectrum.Length];
        for (int frame = 0; frame < levels.Length; frame++)
        {
            float power = 0;
            for (int bin = Bin(band.ProbeLow); bin <= Bin(band.ProbeHigh); bin++)
                power += Power(other is null ? spectrum[frame][bin] : Sum(spectrum[frame][bin], other[frame][bin]));
            levels[frame] = MathF.Sqrt(power);
        }
        return levels;
    }

    private static float Percentile(float[] values, int first, int end, float percentile)
    {
        if (first >= end)
            return 0;

        float[] span = values[first..end];
        Array.Sort(span);
        return span[(int)(percentile * (span.Length - 1))];
    }

    private static float Average(float[] values, int first, int end)
    {
        float sum = 0;
        first = Math.Max(0, first);
        end = Math.Clamp(end, first, values.Length);
        for (int i = first; i < end; i++)
            sum += values[i] * values[i];

        return MathF.Sqrt(sum / Math.Max(1, end - first));
    }

    private static int Bin(int frequency) => frequency * FftSize / Rate;
    private static float Power(Complex sample) => (sample.X * sample.X) + (sample.Y * sample.Y);
    private static Complex Sum(Complex first, Complex second) => new() { X = first.X + second.X, Y = first.Y + second.Y };
    private static float Decibels(float first, float second) =>
        20 * MathF.Log10(Math.Max(Floor, first) / Math.Max(Floor, second));

    private sealed record Band(int ProbeLow, int ProbeHigh, int StopLow, int PassLow, int PassHigh, int StopHigh,
        float MinRise, float Release);
}

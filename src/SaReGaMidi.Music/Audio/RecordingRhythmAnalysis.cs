using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.Music.Audio;

/// <summary>Ranks cyclic percussive accent patterns against each section's existing source-time map.</summary>
public static class RecordingRhythmAnalysis
{
    private static readonly Pattern[] _patterns = TaalCatalog.All.Select(IndianPattern).Concat(
    [
        Western(2, 4, [1, .4], [1, .18], [.25, 1]),
        Western(3, 4, [1, .38, .4], [1, .24, .28], [.65, .48, .5]),
        Western(4, 4, [1, .58, .75, .58], [1, .14, .78, .14], [.32, 1, .32, .93]),
        Western(5, 4, [1, .3, .64, .25, .28], [1, .18, .68, .16, .16], [.8, .38, .68, .36, .36]),
        Western(6, 8, [1, .24, .31, .68, .24, .31], [1, .1, .1, .65, .1, .1], [.72, .28, .37, .62, .28, .37]),
        Western(7, 8, [1, .25, .66, .25, .62, .23, .23], [1, .14, .65, .14, .61, .13, .13], [.8, .38, .69, .38, .63, .38, .38]),
        Western(7, 8, [1, .25, .25, .65, .25, .59, .25], [1, .14, .14, .66, .13, .6, .13], [.8, .34, .34, .68, .34, .64, .34]),
        Western(9, 8, [1, .25, .25, .68, .25, .25, .64, .25, .25], [1, .12, .12, .65, .12, .12, .62, .12, .12],
            [.8, .3, .3, .66, .3, .3, .62, .3, .3]),
        Western(12, 8, [1, .25, .25, .6, .25, .25, .78, .25, .25, .61, .25, .25],
            [1, .14, .14, .4, .14, .14, .75, .14, .14, .42, .14, .14], [.4, .25, .25, 1, .25, .25, .43, .25, .25, .93, .25, .25])
    ]).ToArray();

    public static CompositionScore Analyze(CompositionScore score, float[] samples, RhythmEvidenceSource source,
        CancellationToken cancellationToken = default, double? sourceDuration = null, bool onlyMissing = false)
    {
        RecordingTimingMap map = RecordingTimingMap.Create(score, sourceDuration);
        int maatra = 0;
        ScoreSection[] sections = new ScoreSection[score.Sections.Count];
        for (int index = 0; index < sections.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScoreSection section = score.Sections[index];
            int from = ToSample(map.SourceSeconds(maatra));
            int start = maatra;
            maatra += section.Maatras.Count;
            if (onlyMissing && section.RhythmEvidence?.Source == source)
            {
                sections[index] = section;
                continue;
            }
            int to = ToSample(map.SourceSeconds(maatra));
            SectionRhythmEvidence evidence = new(source, 0, [], []);
            if (section.RecordingTiming != RecordingTimingKind.Free && to > from)
            {
                PulseAttack[] attacks = RecordingPercussion.ReadAttacks(samples.AsSpan(from, to - from), cancellationToken)
                    .Select(item => new PulseAttack(map.WrittenMaatra(from / (double)RecordingTranscription.SampleRate
                        + item.Frame / (double)RecordingPulse.FramesPerSecond) - start, item.Strength, item.Bass, item.Upper)).ToArray();
                evidence = Rank(attacks, section.Maatras.Count, source, cancellationToken);
            }
            sections[index] = section with { RhythmEvidence = evidence };
        }
        return score with { Sections = sections };

        int ToSample(double seconds) => Math.Clamp((int)Math.Round(seconds * RecordingTranscription.SampleRate), 0, samples.Length);
    }

    private static SectionRhythmEvidence Rank(PulseAttack[] attacks, int maatras, RhythmEvidenceSource source, CancellationToken token)
    {
        if (attacks.Length < 5 || !HasMeasuredAccentContrast(attacks))
            return new SectionRhythmEvidence(source, attacks.Length, [], []);

        List<RhythmCandidate> candidates = [];
        double totalStrength = attacks.Sum(attack => attack.Strength);
        foreach (double rate in SectionRhythm.PulseRates)
        {
            foreach (double phase in new[] { 0d, .25, .5, .75 })
            {
                token.ThrowIfCancellationRequested();
                int length = (int)Math.Ceiling(maatras * rate - phase);
                PulseAttack[] grid = new PulseAttack[Math.Max(0, length)];
                foreach (PulseAttack attack in attacks)
                {
                    double position = attack.Position * rate - phase;
                    int slot = (int)Math.Round(position);
                    if (slot < 0 || slot >= grid.Length || Math.Abs(position - slot) > .29)
                        continue;
                    if (attack.Strength > grid[slot].Strength)
                        grid[slot] = attack;
                }
                double aligned = grid.Sum(attack => attack.Strength) / totalStrength;
                int occupied = grid.Count(attack => attack.Strength > 0);
                double coverage = occupied / (double)Math.Max(1, grid.Length);
                double attackShare = occupied / (double)attacks.Length;
                if (aligned < .46 || coverage < .32 || attackShare < .52)
                    continue;

                foreach (Pattern pattern in _patterns)
                {
                    int cycle = pattern.Accents.Length;
                    for (int first = 0; first < cycle; first++)
                    {
                        int cycles = (grid.Length - first) / cycle;
                        if (cycles < 2 || (source == RhythmEvidenceSource.Original && cycles < 3))
                            continue;
                        double fit = Match(grid, first, cycles, pattern, aligned);
                        if (fit <= 0)
                            continue;

                        // Penalize grids that explain only the strong attacks or invent empty subdivisions.
                        fit -= .24 * (1 - attackShare) + .12 * (1 - coverage);
                        fit -= Math.Log2(Math.Max(rate, 1 / rate)) * .017;
                        candidates.Add(new RhythmCandidate(new SectionRhythm(pattern.Taal, pattern.Meter, rate, (first + phase) / rate), fit));
                    }
                }
            }
        }

        return new SectionRhythmEvidence(source, attacks.Length, Best(true), Best(false));

        RhythmCandidate[] Best(bool indian)
        {
            double threshold = source == RhythmEvidenceSource.Drums ? .56 : .66;
            return candidates.Where(candidate => (candidate.Rhythm.TaalName is not null) == indian && candidate.Fit >= threshold)
                .GroupBy(candidate => candidate.Rhythm.Label())
                .Select(group => group.OrderByDescending(candidate => candidate.Fit).First())
                .OrderByDescending(candidate => candidate.Fit).Take(3)
                .Select(candidate => candidate with { Fit = Math.Round(candidate.Fit, 3) }).ToArray();
        }
    }

    private static bool HasMeasuredAccentContrast(PulseAttack[] attacks)
    {
        double[] levels = attacks.Select(attack => attack.Strength).Order().ToArray();
        double[] bass = attacks.Select(attack => attack.Bass / attack.Strength).Order().ToArray();
        int lower = levels.Length / 10;
        int upper = Math.Min(levels.Length - 1, levels.Length * 9 / 10);
        return levels[lower] < levels[upper] * .80 || bass[upper] - bass[lower] > .12;
    }

    private static double Match(PulseAttack[] grid, int first, int cycles, Pattern pattern, double aligned)
    {
        int length = pattern.Accents.Length;
        Span<double> even = stackalloc double[length];
        Span<double> odd = stackalloc double[length];
        Span<double> bass = stackalloc double[length];
        Span<double> upper = stackalloc double[length];
        Span<double> accents = stackalloc double[length];
        even.Clear();
        odd.Clear();
        bass.Clear();
        upper.Clear();
        accents.Clear();
        for (int cycle = 0; cycle < cycles; cycle++)
        {
            for (int pulse = 0; pulse < length; pulse++)
            {
                PulseAttack attack = grid[first + cycle * length + pulse];
                (cycle % 2 == 0 ? even : odd)[pulse] += attack.Strength;
                accents[pulse] += attack.Strength;
                bass[pulse] += attack.Bass;
                upper[pulse] += attack.Upper;
            }
        }

        double repeat = Math.Max(Correlation(even, odd), BassRepeat(grid, first, cycles, length));
        double accentFit = Correlation(accents, pattern.Accents);
        double bassFit = Correlation(bass, pattern.Bass);
        double upperFit = Correlation(upper, pattern.Upper);
        double peak = Max(accents);
        if (repeat < .38 || accents[0] < .45 * peak || (!HasAccentContrast(accents) && !HasAccentContrast(bass)))
            return 0;

        if (pattern.Taal is not null)
        {
            // Indian estimates require positive low-band and upper-stroke evidence.
            int writtenStrokes = 0;
            int supportedStrokes = 0;
            for (int index = 0; index < length; index++)
            {
                if (pattern.Accents[index] <= 0)
                    continue;
                writtenStrokes++;
                if (accents[index] >= .10 * peak)
                    supportedStrokes++;
            }
            if (supportedStrokes < writtenStrokes * .65 || bassFit < .46 || upperFit < .24 || accentFit < .2
                || !BassArticulation(bass, accents, pattern.Bass))
                return 0;
            return .32 * bassFit + .24 * upperFit + .16 * accentFit + .20 * repeat + .08 * aligned;
        }

        if (accentFit < .45 || Math.Max(bassFit, upperFit) < .38)
            return 0;
        double recurrence = PhaseConsistency(grid, first, cycles, accents);
        return .33 * accentFit + .15 * Math.Max(bassFit, upperFit) + .16 * repeat + .28 * recurrence + .08 * aligned;
    }

    private static double PhaseConsistency(PulseAttack[] grid, int first, int cycles, ReadOnlySpan<double> profile)
    {
        double mean = 0;
        foreach (double sum in profile)
            mean += sum;
        mean /= profile.Length * cycles;

        double variance = 0;
        double residual = 0;
        for (int cycle = 0; cycle < cycles; cycle++)
        {
            for (int pulse = 0; pulse < profile.Length; pulse++)
            {
                double level = grid[first + cycle * profile.Length + pulse].Strength;
                double difference = level - mean;
                double error = level - profile[pulse] / cycles;
                variance += difference * difference;
                residual += error * error;
            }
        }
        return variance > 1e-16 ? Math.Clamp(1 - residual / variance, 0, 1) : 0;
    }

    private static double BassRepeat(PulseAttack[] grid, int first, int cycles, int length)
    {
        // Upper strokes can be equally loud in every slot while a repeated low-band pattern carries the cycle.
        Span<double> even = stackalloc double[length];
        Span<double> odd = stackalloc double[length];
        even.Clear();
        odd.Clear();
        for (int cycle = 0; cycle < cycles; cycle++)
            for (int pulse = 0; pulse < length; pulse++)
                (cycle % 2 == 0 ? even : odd)[pulse] += grid[first + cycle * length + pulse].Bass;
        return Correlation(even, odd);
    }

    private static bool BassArticulation(ReadOnlySpan<double> bass, ReadOnlySpan<double> accents, ReadOnlySpan<double> pattern)
    {
        Span<double> share = stackalloc double[bass.Length];
        double strongest = Max(accents);
        for (int i = 0; i < share.Length; i++)
            share[i] = accents[i] > .04 * strongest ? bass[i] / accents[i] : 0;

        // Evidence includes a change in the bass share at played strokes, not only silence between accents.
        int contrasts = 0;
        for (int i = 0; i < share.Length; i++)
            for (int j = 0; j < share.Length; j++)
                if (pattern[i] - pattern[j] > .35 && accents[j] > .18 * strongest && share[i] - share[j] > .13)
                    contrasts++;

        return contrasts >= 2 && Correlation(share, pattern) >= .40;
    }

    private static double Max(ReadOnlySpan<double> values)
    {
        double max = 0;
        foreach (double value in values)
            max = Math.Max(max, value);
        return max;
    }

    private static bool HasAccentContrast(ReadOnlySpan<double> values)
    {
        double min = double.MaxValue;
        foreach (double value in values)
            min = Math.Min(min, value);
        return min < Max(values) * .78;
    }

    private static double Correlation(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        double sumA = 0, sumB = 0, squareA = 0, squareB = 0, product = 0;
        for (int i = 0; i < a.Length; i++)
        {
            sumA += a[i];
            sumB += b[i];
            squareA += a[i] * a[i];
            squareB += b[i] * b[i];
            product += a[i] * b[i];
        }
        double variance = Math.Max(0, squareA - sumA * sumA / a.Length) * Math.Max(0, squareB - sumB * sumB / a.Length);
        return variance <= 1e-16 ? 0 : Math.Clamp((product - sumA * sumB / a.Length) / Math.Sqrt(variance), -1, 1);
    }

    private static Pattern Western(int numerator, int denominator, double[] accents, double[] bass, double[] upper)
        => new(null, new WesternMeter(numerator, denominator), accents, bass, upper);

    private static Pattern IndianPattern(Taal taal)
    {
        List<double> accents = [];
        List<double> bass = [];
        List<double> upper = [];
        foreach (Vibhaag division in taal.Vibhaags)
        {
            for (int pulse = 0; pulse < division.Theka.Count; pulse++)
            {
                string? bol = division.Theka[pulse];
                bool lowStroke = bol is "धा" or "धिं" or "धी" or "धागे" or "गे" or "गदि" or "गन";
                double weight = accents.Count == 0 ? 1 : pulse == 0 ? .8 : .60;
                if (bol is null)
                    weight = 0;
                accents.Add(weight);
                bass.Add(weight * (lowStroke ? division.IsKhali ? .36 : .95 : .08));
                upper.Add(weight * (bol == "गे" ? .20 : lowStroke ? .60 : 1));
            }
        }
        return new Pattern(taal.Name, null, accents.ToArray(), bass.ToArray(), upper.ToArray());
    }

    private readonly record struct PulseAttack(double Position, double Strength, double Bass, double Upper);
    private sealed record Pattern(string? Taal, WesternMeter? Meter, double[] Accents, double[] Bass, double[] Upper);
}

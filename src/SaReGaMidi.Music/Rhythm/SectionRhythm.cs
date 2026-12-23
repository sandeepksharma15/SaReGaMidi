using System;
using System.Collections.Generic;
using System.Linq;

namespace SaReGaMidi.Music.Rhythm;

public readonly record struct WesternMeter(int Numerator, int Denominator)
{
    public bool IsValid() => Numerator is >= 1 and <= 32 && Denominator is 2 or 4 or 8 or 16;
    public override string ToString() => $"{Numerator}/{Denominator}";
}

/// <summary>Describes notation over the existing source-time grid. Downbeat is measured from the section start, in written maatras.</summary>
public sealed record SectionRhythm(string? TaalName, WesternMeter? Meter, double PulsesPerMaatra, double Downbeat)
{
    public static SectionRhythm Unknown { get; } = new(null, null, 1, 0);
    public static IReadOnlyList<double> PulseRates { get; } = Array.AsReadOnly<double>([0.5, 1, 1.5, 2, 3]);

    public bool IsUnknown() => TaalName is null && Meter is null;

    public Taal? Taal() => string.IsNullOrWhiteSpace(TaalName) ? null : TaalCatalog.FindByName(TaalName);

    public string Label() => Taal()?.Name ?? Meter?.ToString() ?? "Unknown";

    public int CyclePulses() => Taal()?.MaatraCount ?? Meter?.Numerator ?? 4;

    public bool IsValid()
        => PulseRates.Contains(PulsesPerMaatra) && double.IsFinite(Downbeat) && Downbeat >= 0
            && (IsUnknown() ? PulsesPerMaatra == 1 && Downbeat == 0
                : Downbeat < CyclePulses() / PulsesPerMaatra
                    && (TaalName is not null ? Meter is null && Taal() is { } taal && taal != TaalCatalog.RecordingGrid
                        : Meter is { } meter && meter.IsValid()));

    public SectionRhythm WithSectionStart(double maatrasLater)
    {
        if (IsUnknown())
            return this;

        double length = CyclePulses() / PulsesPerMaatra;
        return this with { Downbeat = Modulo(Downbeat - maatrasLater, length) };
    }

    /// <summary>Returns the first sam or downbeat at or after the given position in this section.</summary>
    public double NextDownbeat(double maatra)
    {
        double length = CyclePulses() / PulsesPerMaatra;
        return maatra + Modulo(Downbeat - maatra, length);
    }

    /// <summary>Returns cycle marks and their relative offsets in a written maatra.</summary>
    public IEnumerable<(double Offset, string Mark)> Marks(int maatra)
    {
        if (IsUnknown())
            yield break;

        int length = CyclePulses();
        double from = (maatra - Downbeat) * PulsesPerMaatra;
        int first = (int)Math.Ceiling(from - 0.0000001);
        int end = (int)Math.Ceiling(from + PulsesPerMaatra - 0.0000001);
        Taal? taal = Taal();
        for (int pulse = first; pulse < end; pulse++)
        {
            int beat = (pulse % length + length) % length;
            string? mark = null;
            if (taal is null)
            {
                if (beat == 0)
                    mark = "1";
            }
            else
            {
                int divisionStart = 0;
                foreach (Vibhaag division in taal.Vibhaags)
                {
                    if (divisionStart == beat)
                    {
                        mark = beat == 0 && division.IsKhali ? "X·0" : division.Mark;
                        break;
                    }
                    divisionStart += division.Theka.Count;
                }
            }
            if (!string.IsNullOrEmpty(mark))
                yield return (Math.Max(0, (pulse - from) / PulsesPerMaatra), mark);
        }
    }

    private static double Modulo(double value, double modulus)
    {
        double result = (value % modulus + modulus) % modulus;
        return result <= 0.0000001 || modulus - result <= 0.0000001 ? 0 : result;
    }
}

public enum RhythmEvidenceSource
{
    Original,
    Drums
}

public sealed record RhythmCandidate(SectionRhythm Rhythm, double Fit);

public sealed record SectionRhythmEvidence(RhythmEvidenceSource Source, int Attacks,
    IReadOnlyList<RhythmCandidate> Taals, IReadOnlyList<RhythmCandidate> Meters);

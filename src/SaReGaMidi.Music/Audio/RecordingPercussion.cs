using System;
using System.Collections.Generic;
using System.Threading;

namespace SaReGaMidi.Music.Audio;

internal readonly record struct StemEvent(int Start, int End, int Note, int Velocity);

internal static class RecordingPercussion
{
    internal static IEnumerable<StemEvent> Detect(float[] samples, CancellationToken cancellationToken)
    {
        const int hop = RecordingTranscription.SampleRate / RecordingPulse.FramesPerSecond;
        (double Onset, int Note)[] attacks = new (double, int)[samples.Length / hop];
        double low = 0;
        double upper = 0;
        double baseline = 0;
        double strongest = 0;
        for (int frame = 0; frame < attacks.Length; frame++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double lowPower = 0;
            double midPower = 0;
            double highPower = 0;
            for (int i = frame * hop; i < (frame + 1) * hop; i++)
            {
                double sample = samples[i];
                low += 0.13 * (sample - low);
                upper += 0.73 * (sample - upper);
                double middle = upper - low;
                double high = sample - upper;
                lowPower += low * low;
                midPower += middle * middle;
                highPower += high * high;
            }

            double energy = Math.Sqrt((lowPower + midPower + highPower) / hop);
            double onset = Math.Max(0, energy - baseline * 1.4);
            baseline += (energy - baseline) * 0.35;
            int note = lowPower > midPower * 1.4 && lowPower > highPower * 2 ? 36
                : highPower > midPower * 1.2 && highPower > lowPower ? 42 : 38;
            attacks[frame] = (onset, note);
            strongest = Math.Max(strongest, onset);
        }

        double threshold = Math.Max(0.007, strongest * 0.055);
        int previous = -5;
        for (int frame = 0; frame < attacks.Length; frame++)
        {
            (double onset, int note) = attacks[frame];
            if (onset < threshold || frame - previous < 5
                || (frame > 0 && onset <= attacks[frame - 1].Onset)
                || (frame + 1 < attacks.Length && onset < attacks[frame + 1].Onset))
                continue;

            int velocity = 42 + (int)Math.Round(75 * Math.Sqrt(onset / strongest));
            yield return new StemEvent(frame, frame + 5, note, velocity);
            previous = frame;
        }
    }
}

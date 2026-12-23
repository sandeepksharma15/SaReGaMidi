using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SaReGaMidi.Music;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

internal sealed record RecordingLeadOption(RecordingLead Source, string Label);

internal static class RecordingReview
{
    internal static IReadOnlyList<RecordingLeadOption> Options(bool vocals, bool other)
    {
        List<RecordingLeadOption> options = [];
        if (vocals)
            options.Add(new RecordingLeadOption(RecordingLead.Vocals, "Vocals"));
        if (other)
            options.Add(new RecordingLeadOption(RecordingLead.Other, "Other instruments (dominant pitch)"));
        options.Add(new RecordingLeadOption(RecordingLead.Original, "Original recording"));
        return options;
    }

    internal static bool TryReadCents(string text, out double cents)
        => double.TryParse(text, out cents) && double.IsFinite(cents) && Math.Abs(cents) <= 50;

    internal static string Suggestion(RecordingLeadEvidence? evidence)
        => evidence?.SuggestedSa is int sa
            ? $"Suggested Sa · {WesternNoteNames.Format(sa)} {evidence.Cents.GetValueOrDefault():+0.0;-0.0;0} cents"
            : "No confident Sa estimate for this lead.";

    internal static void DrawContour(Canvas canvas, TextBlock caption, RecordingLeadEvidence? evidence, double? from = null)
    {
        canvas.Children.Clear();
        if (evidence is null || evidence.Contour.Count == 0)
        {
            caption.Text = "Pitch contour unavailable for this draft.";
            return;
        }

        IReadOnlyList<float> samples = evidence.Contour;
        int rate = RecordingLeadEvidence.FramesPerSecond;
        int start = from is double seconds ? (int)(seconds * rate)
            : Math.Max(0, samples.TakeWhile(pitch => pitch == 0).Count() - rate / 2);
        start = Math.Clamp(start, 0, samples.Count - 1);
        int count = Math.Min(rate * 8, samples.Count - start);
        float[] voiced = samples.Skip(start).Take(count).Where(pitch => pitch > 0).ToArray();
        if (voiced.Length == 0)
        {
            caption.Text = $"No voiced pitch from {start / (double)rate:0.0} s.";
            return;
        }

        int low = Math.Max(0, (int)Math.Floor(voiced.Min()) - 1);
        int high = Math.Min(127, (int)Math.Ceiling(voiced.Max()) + 1);
        double range = Math.Max(2, high - low);
        caption.Text = $"Lead pitch · {start / (double)rate:0.0}–{(start + count) / (double)rate:0.0} s"
            + $" · {WesternNoteNames.Format(low)} to {WesternNoteNames.Format(high)}";

        DrawPitchTrace(canvas, samples, start, start + count, index =>
            (index - start) * canvas.Width / Math.Max(1, count - 1), pitch => canvas.Height * (1 - (pitch - low) / range));
    }

    internal static void DrawPitchTrace(Canvas canvas, IReadOnlyList<float> samples, int start, int end,
        Func<int, double> x, Func<float, double> y)
    {
        StreamGeometry geometry = new();
        using (StreamGeometryContext drawing = geometry.Open())
        {
            bool gap = true;
            for (int index = start; index < end; index++)
            {
                float pitch = samples[index];
                if (pitch <= 0)
                {
                    gap = true;
                    continue;
                }
                Point point = new(x(index), y(pitch));
                if (gap)
                {
                    drawing.BeginFigure(point, false, false);
                    drawing.LineTo(new Point(point.X + 1, point.Y), true, false);
                }
                else
                    drawing.LineTo(point, true, false);
                gap = false;
            }
        }
        geometry.Freeze();
        Path curve = new() { Data = geometry, StrokeThickness = 1.5 };
        curve.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
        canvas.Children.Add(curve);
    }
}

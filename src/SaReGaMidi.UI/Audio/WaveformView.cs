using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SaReGaMidi.UI;

public sealed class WaveformView : Control
{
    private float[]? _peaks;
    private double _progress;

    internal float[]? Peaks
    {
        get => _peaks;
        set
        {
            _peaks = value;
            InvalidateVisual();
        }
    }

    internal double Progress
    {
        get => _progress;
        set
        {
            _progress = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0)
            return;

        Rect bounds = new(0, 0, width, height);
        drawing.PushClip(new RectangleGeometry(bounds, 7, 7));
        drawing.DrawRectangle(Background, null, bounds);
        Pen grid = new(BorderBrush, 1);
        for (int division = 1; division < 12; division++)
        {
            double x = width * division / 12;
            drawing.DrawLine(grid, new Point(x, 0), new Point(x, height));
        }
        drawing.DrawLine(grid, new Point(0, height / 2), new Point(width, height / 2));

        if (_peaks is { Length: > 0 } peaks)
            DrawPeaks(drawing, peaks, width, height);

        if (_progress > 0)
        {
            double playhead = Math.Clamp(_progress * width, 1, Math.Max(1, width - 1));
            drawing.DrawLine(new Pen(Foreground, 2), new Point(playhead, 0), new Point(playhead, height));
        }
        drawing.Pop();
    }

    private void DrawPeaks(DrawingContext drawing, float[] peaks, double width, double height)
    {
        int columns = Math.Clamp((int)(width / 3), 1, peaks.Length);
        double spacing = width / columns;
        double center = height / 2;
        double barWidth = Math.Clamp(spacing * 0.55, 1, 3);
        for (int column = 0; column < columns; column++)
        {
            float peak = 0;
            for (int bin = column * peaks.Length / columns; bin < (column + 1) * peaks.Length / columns; bin++)
                peak = Math.Max(peak, peaks[bin]);

            double x = (column + 0.5) * spacing;
            double amplitude = Math.Max(1, peak * center * 0.85);
            drawing.PushOpacity(x <= width * _progress ? 1 : 0.65);
            drawing.DrawRectangle(Foreground, null, new Rect(x - barWidth / 2, center - amplitude, barWidth, amplitude * 2));
            drawing.Pop();
        }
    }
}

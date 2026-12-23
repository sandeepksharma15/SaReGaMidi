using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public partial class RecordingTimingWindow : Window
{
    private readonly double _playhead;
    private readonly int _cycleLength;
    private readonly Func<RecordingTimingEdit, string?> _apply;

    internal RecordingTimingWindow(int index, IReadOnlyList<RecordingAnchor> anchors, RecordingTimingKind kind,
        int? entryBeat, int cycleLength, double start, double end, double playhead, Func<RecordingTimingEdit, string?> apply)
    {
        _playhead = playhead;
        _cycleLength = cycleLength;
        _apply = apply;

        InitializeComponent();
        MaatraHeading.Text = $"Timing · maatra {index + 1}";
        AnchorSummary.Text = anchors.Count == 0 ? "No saved anchors in this maatra."
            : "Saved anchors · " + string.Join(", ", anchors.Select(anchor => $"{anchor.Offset:0.###} → {anchor.Seconds:0.###} s"));
        AnchorSeconds.Text = start.ToString("0.########");
        EndSeconds.Text = end.ToString("0.########");
        EntryBeat.Text = entryBeat?.ToString() ?? string.Empty;
        TimingKind.ItemsSource = Enum.GetValues<RecordingTimingKind>();
        TimingKind.SelectedItem = kind;
    }

    private void UsePlayhead_Click(object sender, RoutedEventArgs e) => AnchorSeconds.Text = _playhead.ToString("0.########");

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(AnchorOffset.Text, out double offset) || !double.IsFinite(offset) || offset is < 0 or >= 1)
        {
            ValidationText.Text = "Enter a maatra position from 0 up to (but less than) 1.";
            return;
        }

        double? seconds = null;
        if (RemoveAnchor.IsChecked != true)
        {
            if (!double.TryParse(AnchorSeconds.Text, out double time) || !double.IsFinite(time) || time < 0)
            {
                ValidationText.Text = "Enter a nonnegative source time in seconds.";
                return;
            }
            seconds = time;
        }

        int? beat = null;
        if (!string.IsNullOrWhiteSpace(EntryBeat.Text))
        {
            if (!int.TryParse(EntryBeat.Text, out int entry) || entry < 1 || entry > _cycleLength)
            {
                ValidationText.Text = $"Enter a beat from 1 to {_cycleLength}.";
                return;
            }
            beat = entry;
        }

        if (!double.TryParse(EndSeconds.Text, out double end) || !double.IsFinite(end) || end <= 0)
        {
            ValidationText.Text = "Enter a positive source end in seconds.";
            return;
        }

        string? error = _apply(new RecordingTimingEdit(offset, seconds, (RecordingTimingKind)TimingKind.SelectedItem, beat, end));
        if (error is null)
            DialogResult = true;
        else
            ValidationText.Text = error;
    }
}

internal readonly record struct RecordingTimingEdit(double Offset, double? Seconds, RecordingTimingKind Kind, int? Beat, double End);

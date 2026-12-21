using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SaReGaMidi.Music;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public partial class TranscriptionWindow
{
    private void AnalysisSa_Changed(object sender, SelectionChangedEventArgs e) => RefreshAnalysis();

    private void ApplyRecordingSa_Click(object sender, RoutedEventArgs e)
    {
        if (_recordingSa is not int previous || AnalysisSa.SelectedIndex < 0 || !CommitGrid())
            return;

        int sa = AnalysisSa.SelectedIndex + 48;
        if (sa == previous)
            return;
        try
        {
            string[] rewritten = _rows.Select(row => string.IsNullOrWhiteSpace(row.Swaras)
                ? row.Swaras
                : MaatraNotation.Format(MaatraNotation.Parse(row.Swaras).Select(note => note with
                {
                    Pitch = Rebase(note.Pitch),
                    KanSwara = Rebase(note.KanSwara)
                }).ToArray())).ToArray();
            for (int index = 0; index < _rows.Count; index++)
                _rows[index].Swaras = rewritten[index];

            _recordingSa = sa;
            _sa = sa;
            _dirty = true;
            _playbackCancellation?.Cancel();
            UpdateBeats();
            StatusText.Text = $"Recording Sa set to {WesternNoteNames.Format(sa)}. Save to keep the revised notation.";
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            StatusText.Text = exception.Message;
        }

        SwaraPitch? Rebase(SwaraPitch? pitch)
        {
            if (pitch is not SwaraPitch note)
                return null;
            int offset = PitchConverter.GetMidiNote(note, previous) - sa + 12;
            if (offset is < 0 or > 35)
                throw new ArgumentException("That Sa puts a swara outside the editor’s three octaves.");
            return new SwaraPitch((Swara)(offset % 12), (Saptak)(offset / 12 - 1));
        }
    }

    private void RareCutoff_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => RefreshAnalysis();

    private void RefreshAnalysis()
    {
        if (ScoreTabs?.SelectedIndex != 2 || AnalysisResults is null || AnalysisSa.SelectedIndex < 0)
            return;

        AnalysisResults.Children.Clear();
        IReadOnlyList<SwaraUsage> usage;
        try
        {
            usage = ScaleAnalysis.CountNotes(_rows.Where(row => !string.IsNullOrWhiteSpace(row.Swaras))
                .SelectMany(row => MaatraNotation.Parse(row.Swaras)));
        }
        catch (FormatException exception)
        {
            AnalysisSummary.Text = $"Check the written swaras before analysing the score. {exception.Message}";
            return;
        }

        int total = usage.Sum(note => note.Count);
        if (total == 0)
        {
            AnalysisSummary.Text = "Add melody notes to see the scale.";
            return;
        }

        int tonic = AnalysisSa.SelectedIndex + 48;
        int cutoff = (int)RareCutoff.Value;
        AnalysisSummary.Text = $"{total} written melody-note attacks across all octaves. Kan swaras are counted separately.";
        SwaraUsage[] frequent = usage.Where(note => note.IsFrequent(total, cutoff)).ToArray();
        AddAnalysisGroup("Frequent swaras", frequent, tonic);
        string? scale = ScaleAnalysis.MatchWesternScale(frequent.Select(note => note.Swara));
        TextBlock match = new() { TextWrapping = TextWrapping.Wrap, Text = scale is null
            ? "No exact Western scale match in the catalogue."
            : $"Western scale · {WesternNoteNames.Format(tonic, includeOctave: false)} {scale}" };
        AnalysisResults.Children.Add(match);
        AddAnalysisGroup("Rare swaras", usage.Where(note => note.Count > 0 && !note.IsFrequent(total, cutoff)), tonic);
        SwaraUsage[] ornaments = usage.Where(note => note.Count == 0 && note.KanCount > 0).ToArray();
        if (ornaments.Length > 0)
            AddAnalysisGroup("Kan-only swaras", ornaments, tonic);
    }

    private void AddAnalysisGroup(string title, IEnumerable<SwaraUsage> notes, int tonic)
    {
        AnalysisResults.Children.Add(new TextBlock
        {
            Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 6)
        });
        WrapPanel row = new();
        AnalysisResults.Children.Add(row);
        foreach (SwaraUsage note in notes)
        {
            StackPanel pair = new() { MinWidth = 42, HorizontalAlignment = HorizontalAlignment.Center };
            pair.Children.Add(SwaraGlyph.Create(new SwaraPitch(note.Swara), 20));
            pair.Children.Add(new TextBlock { Text = WesternNoteNames.Format(tonic, note.Swara), HorizontalAlignment = HorizontalAlignment.Center });
            Border card = new()
            {
                Child = pair, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
                Padding = new Thickness(3, 4, 3, 6), Margin = new Thickness(0, 0, 6, 6),
                ToolTip = $"{note.Swara} · melody attacks {note.Count} · kan occurrences {note.KanCount}"
            };
            card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            row.Children.Add(card);
        }
        if (row.Children.Count == 0)
            row.Children.Add(new TextBlock { Text = "None at this cutoff." });
    }
}

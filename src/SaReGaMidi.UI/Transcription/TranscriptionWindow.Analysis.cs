using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SaReGaMidi.Music;
using SaReGaMidi.Music.Audio;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public partial class TranscriptionWindow
{
    private readonly SaReferencePlayback _editorSaTone = new();

    private void AnalysisSa_Changed(object sender, SelectionChangedEventArgs e) => RefreshAnalysis();

    private bool TryEditorSa(out int sa, out double cents)
    {
        sa = AnalysisSa.SelectedIndex + 48;
        if (RecordingReview.TryReadCents(AnalysisSaCents.Text, out cents) && AnalysisSa.SelectedIndex >= 0)
            return true;
        StatusText.Text = "Choose a Sa and enter tuning from -50 to 50 cents.";
        return false;
    }

    private void HearEditorSa_Click(object sender, RoutedEventArgs e)
    {
        if (!TryEditorSa(out int sa, out double cents))
            return;
        RunRecordingAction(() =>
        {
            StopRecording();
            _editorSaTone.Play(sa, cents);
            StatusText.Text = "Playing the local Sa reference tone.";
        });
    }

    private void ApplyRecordingSa_Click(object sender, RoutedEventArgs e)
    {
        if (_recordingSa is not int previous || !CommitGrid() || !TryEditorSa(out int sa, out double cents))
            return;

        if (sa == previous && _recordingSaCents == cents)
            return;
        try
        {
            string[] rewritten = _rows.Select(row => string.IsNullOrWhiteSpace(row.Swaras)
                ? row.Swaras
                : MaatraNotation.Format(MaatraNotation.Parse(row.Swaras).Select(note =>
                    RecordingPitchReference.Relabel(note, previous, sa)).ToArray())).ToArray();
            for (int index = 0; index < _rows.Count; index++)
                _rows[index].Swaras = rewritten[index];

            _recordingSa = sa;
            _sa = sa;
            _recordingSaCents = cents;
            MarkEdited();
            UpdateBeats();
            StatusText.Text = $"Recording Sa set to {WesternNoteNames.Format(sa)}. Save to keep the revised notation.";
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            StatusText.Text = exception.Message;
        }
    }

    private void ReviewSavedMelody_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_canEdit || _workspace.RecordingPath is not string original || !CommitGrid())
            return;

        try
        {
            if (_recordingTimer.IsEnabled)
                SetRecordingPosition(RecordingClock());
            StopRecording();
            _editorSaTone.Dispose();
            CompositionScore score = BuildScore();
            RecordingLead lead = score.LeadEvidence?.Source ?? RecordingLead.Original;
            string path = RecordingAnalysisJob.ResolveLeadPath(original, lead);
            RecordingTimingMap timing = RecordingTimingMap.Create(score, _sourceDuration);
            double? focus = _recordingPosition > timing.StartSeconds ? _recordingPosition
                : MaatraGrid.SelectedIndex > 0 ? timing.SourceSeconds(MaatraGrid.SelectedIndex) : null;
            MelodyPhraseWindow dialog = new(score, path, SelectedPhrase(), focus, _sourceDuration) { Owner = this };
            if (dialog.ShowDialog() != true || ReferenceEquals(dialog.ReviewedScore, score))
                return;

            IReadOnlyList<SwaraEvent>[] before = score.Sections.SelectMany(section => section.Maatras)
                .Select(maatra => maatra.Swaras).ToArray();
            IReadOnlyList<SwaraEvent>[] after = dialog.ReviewedScore.Sections.SelectMany(section => section.Maatras)
                .Select(maatra => maatra.Swaras).ToArray();
            for (int index = 0; index < after.Length; index++)
            {
                if (!ReferenceEquals(before[index], after[index]))
                    _rows[index].Swaras = MaatraNotation.Format(after[index]);
            }
            MarkEdited();
            UpdateBeats();
            StatusText.Text = "Ornaments updated. Save the score to keep the changes.";
        }
        catch (Exception error) when (IsRecordingError(error))
        {
            StatusText.Text = $"Could not review the melody. {error.Message}";
        }
    }

    private async void ReplaceEditorLead_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_canEdit || _workspace.RecordingPath is not string original || !CommitGrid()
            || EditorLeadBox.SelectedItem is not RecordingLeadOption lead)
            return;

        _busy = true;
        UpdateActions();
        try
        {
            StopRecording();
            CompositionScore current = BuildScore();
            string path = RecordingAnalysisJob.ResolveLeadPath(original, lead.Source);
            StatusText.Text = "Transcribing the selected lead against the saved timing…";
            CompositionScore updated = await Task.Run(() =>
            {
                float[] audio = RecordingAudio.Decode(path, RecordingTranscription.SampleRate, 1, 30, CancellationToken.None);
                return RecordingTranscription.ReplaceLead(current, audio, lead.Source, legacyDuration: _sourceDuration);
            });
            await _scoreFile.BackupAsync("lead", current);
            InvalidateRecordingTiming();
            int selection = MaatraGrid.SelectedIndex;
            DisplayScore(updated, restoreReferenceLayout: false);
            MaatraGrid.SelectedIndex = Math.Clamp(selection, 0, _rows.Count - 1);
            _dirty = true;
            RefreshAnalysis();
            StatusText.Text = "Melody updated. The previous score is in revisions. Save to keep the new lead.";
        }
        catch (Exception exception) when (IsRecordingError(exception))
        {
            StatusText.Text = exception.Message;
        }
        finally
        {
            _busy = false;
            UpdateActions();
        }
    }

    private async void AnalyzeSavedBass_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_canEdit || _workspace.RecordingPath is not string original || !CommitGrid())
            return;

        string source = Path.GetDirectoryName(original)!;
        Guid revision = Guid.NewGuid();
        string folder = RecordingBassSplit.AudioFolder(source, revision);
        bool saved = false;
        _busy = true;
        UpdateActions();
        try
        {
            StopRecording();
            CompositionScore current = BuildScore();
            StatusText.Text = "Checking the local bass for a sustained drone…";
            string bass = Path.Combine(source, "bass.wav");
            CompositionScore? split = await Task.Run(() =>
                RecordingBassSplit.Create(current, bass, folder, RecordingAudio.Decode, CancellationToken.None));
            if (split is null)
            {
                StatusText.Text = "No stable Sa or Pa component was found in this bass stem.";
                return;
            }

            split = split with { DroneRevision = revision };
            await _scoreFile.BackupAsync("drone", current);
            await _scoreFile.SaveAsync(split);
            saved = true;
            InvalidateRecordingTiming();
            int selection = MaatraGrid.SelectedIndex;
            DisplayScore(split, restoreReferenceLayout: false);
            MaatraGrid.SelectedIndex = Math.Clamp(selection, 0, _rows.Count - 1);
            _dirty = false;
            Saved = true;
            StatusText.Text = "Moving bass and drone saved. Audition them from the source track list.";
        }
        catch (Exception exception) when (IsRecordingError(exception))
        {
            StatusText.Text = exception.Message;
        }
        finally
        {
            if (!saved)
                RecordingBassSplit.Discard(folder);
            _busy = false;
            UpdateActions();
        }
    }

    private void RefreshLeadContour()
    {
        if (_workspace.RecordingPath is null || ScoreTabs?.SelectedIndex != 2 || AnalysisContour is null)
            return;
        AnalysisSaSuggestion.Text = RecordingReview.Suggestion(_leadEvidence);
        RecordingReview.DrawContour(AnalysisContour, AnalysisContourCaption, _leadEvidence,
            _recordingPosition > 0 ? _recordingPosition : null);
    }

    private void RareCutoff_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => RefreshAnalysis();

    private void RefreshAnalysis()
    {
        if (ScoreTabs?.SelectedIndex != 2 || AnalysisResults is null || AnalysisSa.SelectedIndex < 0)
            return;

        RefreshLeadContour();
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

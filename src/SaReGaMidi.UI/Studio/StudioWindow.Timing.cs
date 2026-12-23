using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SaReGaMidi.Music.Audio;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public partial class StudioWindow
{
    private CompositionScore? _timingDraft;
    private int _timingIndex = -1;
    private bool _updatingTiming;
    private bool _timingDirty;

    private bool CanEditTiming => _timingDraft is not null && _nextRecordingStep == RecordingStep.Timing
        && _liveCancellation is null && StageList.SelectedIndex == (int)RecordingStep.Timing;

    private void RefreshTimingRegions(int selection)
    {
        if (_timingDraft is not { } timing)
            return;

        RecordingTimingMap map = RecordingTimingMap.Create(timing);
        int first = 0;
        List<TimingRegionChoice> rows = [];
        foreach (ScoreSection section in timing.Sections)
        {
            double start = map.SourceSeconds(first);
            first += section.Maatras.Count;
            double end = map.SourceSeconds(first);
            string pulse = section.RecordingTiming switch
            {
                RecordingTimingKind.Free => "Free time",
                RecordingTimingKind.Metered => $"{section.RecordingBpm:0.##} BPM",
                _ => "Uncertain pulse"
            };
            string rhythm = section.RecordingTiming == RecordingTimingKind.Free ? "" : $" · {RhythmSummary(section)}";
            rows.Add(new TimingRegionChoice($"{start:0.00}–{end:0.00} s · Section {rows.Count + 1} · {pulse}{rhythm}", start));
        }

        _updatingTiming = true;
        TimingRegions.ItemsSource = rows;
        TimingRegions.SelectedIndex = Math.Clamp(selection, 0, rows.Count - 1);
        _updatingTiming = false;
        ShowTimingFields();
    }

    private void TimingRegion_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingTiming || _timingDraft is null || TimingRegions.SelectedIndex < 0)
            return;

        if (_timingDirty)
        {
            _updatingTiming = true;
            TimingRegions.SelectedIndex = _timingIndex;
            _updatingTiming = false;
            StatusText.Text = "Apply or reset the edits before choosing another section.";
            return;
        }
        ShowTimingFields();
    }

    private void ShowTimingFields()
    {
        _timingIndex = TimingRegions.SelectedIndex;
        if (_timingDraft is not { } timing || _timingIndex < 0)
            return;

        ScoreSection section = timing.Sections[_timingIndex];
        _updatingTiming = true;
        TimingKindBox.SelectedItem = TimingKindBox.Items.OfType<TimingKindChoice>()
            .First(item => item.Kind == (section.RecordingTiming ?? RecordingTimingKind.Uncertain));
        TimingBpmBox.Text = (section.RecordingBpm ?? RecordingTranscription.DraftTempo).ToString("0.##");
        _updatingTiming = _timingDirty = false;
        UpdateTimingControls();
    }

    private void TimingInputs_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingTiming || _timingDraft is null)
            return;

        _timingDirty = true;
        UpdateTimingControls();
    }

    private void UpdateTimingControls()
    {
        bool selected = _timingIndex >= 0;
        bool editable = selected && CanEditTiming;
        TimingKindBox.IsEnabled = editable;
        TimingBpmBox.IsEnabled = editable && TimingKindBox.SelectedItem is TimingKindChoice { Kind: RecordingTimingKind.Metered };
        ApplyTimingRegionButton.IsEnabled = ResetTimingFieldsButton.IsEnabled = editable && _timingDirty;
        SplitTimingRegionButton.IsEnabled = ReviewTimingRhythmButton.IsEnabled = editable && !_timingDirty;
        JumpToTimingSectionButton.IsEnabled = selected;
    }

    private void ResetTimingFields_Click(object sender, RoutedEventArgs e) => ShowTimingFields();

    private void JumpToTimingSection_Click(object sender, RoutedEventArgs e)
    {
        if (TimingRegions.SelectedItem is TimingRegionChoice selected)
            WizardTimingPreview.CursorSeconds = selected.Start;
    }

    private async void ApplyTimingRegion_Click(object sender, RoutedEventArgs e) => await ApplyWizardTimingAsync();

    internal async Task ApplyWizardTimingAsync()
    {
        if (!CanEditTiming || !_timingDirty || _timingIndex < 0 || TimingKindBox.SelectedItem is not TimingKindChoice option)
            return;

        double? bpm = null;
        if (option.Kind == RecordingTimingKind.Metered)
        {
            if (!double.TryParse(TimingBpmBox.Text, out double tempo) || !double.IsFinite(tempo) || tempo is < 20 or > 400)
            {
                StatusText.Text = "Enter a tempo between 20 and 400 BPM.";
                return;
            }
            bpm = tempo;
        }

        await UpdateWizardTimingAsync(timing => RecordingTempoAnalysis.ReviseRegion(timing, _timingIndex, option.Kind, bpm),
            _timingIndex, "Section timing updated. Review its taal or meter again if needed.");
    }

    private async void SplitTimingRegion_Click(object sender, RoutedEventArgs e) => await SplitWizardTimingAsync();

    internal async Task SplitWizardTimingAsync()
    {
        if (!CanEditTiming || _timingDirty || _timingIndex < 0)
            return;

        double split = WizardTimingPreview.CursorSeconds;
        await UpdateWizardTimingAsync(timing => RecordingTempoAnalysis.SplitRegion(timing, _timingIndex, split),
            _timingIndex + 1, "Section split at the playhead. Set the timing for each part.");
    }

    private async Task UpdateWizardTimingAsync(Func<CompositionScore, CompositionScore> edit, int selection, string message)
    {
        if (_liveJob is not { } job || _timingDraft is not { } timing)
            return;

        using CancellationTokenSource cancellation = new();
        _liveCancellation = cancellation;
        _liveProgress = new RecordingProgress(2, "Updating rhythm evidence for the edited sections.");
        ShowScreen();
        try
        {
            CompositionScore edited = edit(timing);
            CompositionScore checkedRhythm = await job.RefreshTimingRhythmAsync(edited, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            _timingDraft = checkedRhythm;
            RefreshTimingRegions(selection);
            StatusText.Text = message;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Timing update cancelled. The previously reviewed timing is still available.";
        }
        catch (Exception error) when (IsLiveError(error))
        {
            StatusText.Text = error.Message;
        }
        finally
        {
            _liveCancellation = null;
            _liveProgress = null;
            ShowScreen();
        }
    }

    private void ReviewTimingRhythm_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditTiming || _timingDirty || _timingDraft is not { } timing || _liveJob is not { } job || _timingIndex < 0)
            return;

        try
        {
            double playhead = WizardTimingPreview.CursorSeconds;
            WizardTimingPreview.PausePlayback();
            RecordingRhythmWindow dialog = new(timing, RecordingTimingMap.Create(timing), job.CachedSource,
                job.IsMixed ? job.ActiveStemPath(RecordingStem.Drums) : null, _timingIndex, playhead) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                _timingDraft = timing with
                {
                    Sections = timing.Sections.Select((section, index) => section with { Rhythm = dialog.Choices[index] }).ToArray()
                };
                RefreshTimingRegions(_timingIndex);
                StatusText.Text = "Taal, meter and downbeat choices updated.";
            }
        }
        catch (Exception error) when (IsLiveError(error))
        {
            StatusText.Text = $"Could not review section rhythm. {error.Message}";
        }
    }

    private void ResetTimingReview()
    {
        WizardTimingPreview.ClearSource();
        _timingDraft = null;
        _timingIndex = -1;
        _timingDirty = false;
        TimingRegions.ItemsSource = null;
    }

    private sealed record TimingRegionChoice(string Label, double Start);
    private sealed record TimingKindChoice(RecordingTimingKind Kind, string Label);
}

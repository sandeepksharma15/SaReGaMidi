using System;
using System.IO;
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
    private enum RecordingStep { Preparation, Separation, Timing, Analysis, Review }

    private static readonly string[] _liveStages = ["Import & preparation", "Source separation", "Tempo & rhythm", "Sa & melody", "Musical review"];
    private readonly StemPlayback _stemPlayback;
    private bool _tablaReady;
    private bool _tablaRunning;
    private RecordingStep _nextRecordingStep;
    private RecordingProgress? _liveProgress;
    private bool _livePaused;
    private bool _liveFailed;
    private bool _refreshingWizardLabels;

    private void ConfigureRecordingWizard()
    {
        WizardIntroduction.Visibility = WizardStepPosition.Visibility = BackToWizardButton.Visibility = ContinueWizardButton.Visibility = Visibility.Visible;
        ReviewButton.Visibility = StemButtons.Visibility = Visibility.Collapsed;
        WizardLeadBox.DisplayMemberPath = nameof(RecordingLeadOption.Label);
        WizardTimingPreview.EnablePreciseSeeking();
        TimingKindBox.ItemsSource = new[]
        {
            new TimingKindChoice(RecordingTimingKind.Uncertain, "Uncertain"),
            new TimingKindChoice(RecordingTimingKind.Metered, "Metered"),
            new TimingKindChoice(RecordingTimingKind.Free, "Free time")
        };
        foreach (RecordingStem stem in Enum.GetValues<RecordingStem>())
            StemPreview(stem).Player.SharePlayback(_stemPlayback, StemMix.Channel(stem));
        _stemPlayback.Changed += (_, _) =>
        {
            PlayPercussionButton.Content = _stemPlayback.IsPlaying(StemChannels.Drums)
                ? "Ⅱ  Pause _percussion" : "▶  Play _percussion";
            PlayAccompanimentButton.Content = _stemPlayback.IsPlaying(StemChannels.Accompaniment)
                ? "Ⅱ  Pause acco_mpaniment" : "▶  Play acco_mpaniment";
        };
        _stemPlayback.Failed += error => StatusText.Text = $"Stem playback failed. {error.Message}";
    }

    private void OpenRecordingWizard()
    {
        if (_liveCancellation is not null || _trackPath is null || _trackInfo is null || !UpdateLiveIntake())
            return;

        StudioSource source = SoloChoice.IsChecked == true ? StudioSource.Solo : StudioSource.Mixed;
        if (_liveJob is not null && _flow.Source != source)
            ResetRecordingWizard();

        _flow.ChangeTrackSource(source);
        _flow.Process();
        if (_liveJob is null)
        {
            _liveJob = new RecordingAnalysisJob(_trackPath, Path.Combine(TemporaryFolder, Guid.NewGuid().ToString("N")),
                source == StudioSource.Mixed ? Path.Combine(AppContext.BaseDirectory, "Models") : null);
            WizardLeadBox.ItemsSource = RecordingReview.Options(_liveJob.IsMixed, _liveJob.IsMixed);
            WizardLeadBox.SelectedIndex = 0;
            StageList.SelectedIndex = 0;
            _ = WizardOriginal.SetSourceAsync(_trackPath, _trackInfo.Duration);
            StatusText.Text = "Ready to prepare the recording offline.";
        }
        ShowScreen();
    }

    private void BackToWizard_Click(object sender, RoutedEventArgs e) => Navigate(StudioScreen.Processing);

    private async void ContinueWizard_Click(object sender, RoutedEventArgs e) => await ContinueRecordingWizardAsync();

    internal async Task ContinueRecordingWizardAsync()
    {
        if (_liveJob is null || _liveCancellation is not null || _flow.Screen != StudioScreen.Processing)
            return;

        int selected = StageList.SelectedIndex;
        if (selected < (int)_nextRecordingStep)
        {
            StageList.SelectedIndex = (int)_nextRecordingStep;
            return;
        }
        if (selected != (int)_nextRecordingStep)
            return;

        if (_nextRecordingStep == RecordingStep.Review)
        {
            Navigate(StudioScreen.MusicalReview);
            return;
        }
        if (_nextRecordingStep == RecordingStep.Timing && _timingDirty)
        {
            StatusText.Text = "Apply or reset the section edits before confirming the timing.";
            return;
        }
        await RunRecordingStepAsync(_liveJob, _nextRecordingStep);
    }

    private async Task RunRecordingStepAsync(RecordingAnalysisJob job, RecordingStep step)
    {
        StopWizardPreviews();
        if (_flow.Job == StudioJobState.Cancelled)
            _flow.PauseOrResume();

        using CancellationTokenSource cancellation = new();
        _liveCancellation = cancellation;
        _liveFailed = _livePaused = false;
        _liveProgress = null;
        job.SetPaused(false);
        StatusText.Text = $"{_liveStages[(int)step]} is running offline.";
        ShowScreen();
        Progress<RecordingProgress> progress = new(item =>
        {
            if (_liveCancellation != cancellation)
                return;
            _liveProgress = item;
            if (item.CompletedStem is RecordingStem stem)
                PublishStemPreview(job, stem);
            UpdateLiveProcessing();
        });

        try
        {
            switch (step)
            {
                case RecordingStep.Preparation:
                    if (job.Quality is null)
                    {
                        await job.CheckPreparationAsync(_trackInfo!.Channels, progress, cancellation.Token);
                        OpenPreparationComparison(job);
                        StatusText.Text = "Recording checks complete. Preview optional cleanup or continue.";
                        break;
                    }
                    bool useCleanup = CleanupMatchesOptions && UseCleanupBox.IsChecked == true;
                    job.ChoosePreparedSource(useCleanup);
                    _nextRecordingStep = job.IsMixed ? RecordingStep.Separation : RecordingStep.Timing;
                    StatusText.Text = useCleanup ? "The cleaned recording is ready for processing." : "The original recording is ready for processing.";
                    break;
                case RecordingStep.Separation:
                    await job.SeparateAsync(progress, cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    _nextRecordingStep = RecordingStep.Timing;
                    StatusText.Text = "Four stems are ready. Listen and compare before detecting tempo and rhythm.";
                    break;
                case RecordingStep.Timing:
                    if (_timingDraft is null)
                    {
                        job.UseTablaRecovery(UseRecoveredTablaBox.IsChecked == true);
                        _timingDraft = await job.AnalyzeTimingAsync(progress, cancellation.Token);
                        RefreshTimingRegions(0);
                        _ = WizardTimingPreview.SetSourceAsync(job.CachedSource, _trackInfo!.Duration);
                        StatusText.Text = "Timing is ready for review. Check sections and downbeats before transcribing melody.";
                        break;
                    }
                    _nextRecordingStep = RecordingStep.Analysis;
                    StatusText.Text = "Timing confirmed. Continue to Sa and melody when ready.";
                    break;
                case RecordingStep.Analysis:
                    RecordingLead lead = (WizardLeadBox.SelectedItem as RecordingLeadOption)?.Source ?? RecordingLead.Original;
                    CompositionScore draft = await job.AnalyzePreparedAsync(lead, progress, cancellation.Token, _timingDraft);
                    cancellation.Token.ThrowIfCancellationRequested();
                    _liveDraft = draft;
                    _nextRecordingStep = RecordingStep.Review;
                    _flow.FinishRecording();
                    var leads = RecordingReview.Options(draft.HasRecordingStems, draft.HasRecordingStems);
                    LeadBox.ItemsSource = leads;
                    LeadBox.SelectedItem = leads.First(option => option.Source == (draft.LeadEvidence?.Source ?? lead));
                    SetSuggestedReference(draft);
                    SplitDroneBox.IsChecked = true;
                    StatusText.Text = "Melody drafted. Review a phrase or continue to musical review.";
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            _flow.Cancel();
            StatusText.Text = "Step cancelled. Retry will reuse completed files.";
        }
        catch (Exception error) when (IsLiveError(error))
        {
            _liveFailed = true;
            _flow.Cancel();
            StatusText.Text = $"This step failed. Completed files are available for retry. {error.Message}";
        }
        finally
        {
            _liveCancellation = null;
            _livePaused = false;
            if (step == RecordingStep.Separation)
            {
                foreach (RecordingStem stem in Enum.GetValues<RecordingStem>())
                    PublishStemPreview(job, stem);
            }
            ShowScreen();
        }
    }

    private void PauseOrResumeLiveSeparation()
    {
        if (_nextRecordingStep != RecordingStep.Separation || _liveCancellation is null || _liveCancellation.IsCancellationRequested)
            return;

        _livePaused = !_livePaused;
        _liveJob?.SetPaused(_livePaused);
        UpdateLiveProcessing();
    }

    private void UpdateLiveProcessing()
    {
        bool mixed = _liveJob?.IsMixed == true;
        bool running = _liveCancellation is not null;
        int selected = Math.Max(0, StageList.SelectedIndex);
        _refreshingWizardLabels = true;
        for (int index = 0; index < _liveStages.Length; index++)
        {
            RecordingStep step = (RecordingStep)index;
            string state = step == RecordingStep.Separation && !mixed ? "Skipped"
                : step < _nextRecordingStep ? "Complete"
                : step > _nextRecordingStep ? "Upcoming"
                : _flow.Job == StudioJobState.Cancelled ? _liveFailed ? "Failed" : "Cancelled"
                : _livePaused ? "Pausing between windows"
                : running && !_tablaRunning ? "Running" : "Ready";
            string label = $"{_liveStages[index]} · {state}";
            if (_stageLabels[index] != label)
                _stageLabels[index] = label;
        }
        if (StageList.SelectedIndex < 0)
            StageList.SelectedIndex = selected;
        _refreshingWizardLabels = false;

        int skipped = mixed || _nextRecordingStep < RecordingStep.Timing ? 0 : 1;
        int completed = (int)_nextRecordingStep - skipped;
        int total = mixed ? 4 : 3;
        StageProgress.Maximum = total;
        StageProgress.Value = completed;
        ProgressText.Text = running && _liveProgress is not null ? _liveProgress.Detail : $"{completed} of {total} processing stages complete";
        PauseButton.Content = _livePaused ? "_Resume" : "_Pause";
        PauseButton.Visibility = running && _nextRecordingStep == RecordingStep.Separation ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.IsEnabled = _liveCancellation is { IsCancellationRequested: false };
        CancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = _liveCancellation is { IsCancellationRequested: false };
        ShowLiveStageDetails();
    }

    private void ShowLiveStageDetails()
    {
        int index = StageList.SelectedIndex;
        if (index < 0 || index >= _liveStages.Length)
            return;

        RecordingStep step = (RecordingStep)index;
        bool mixed = _liveJob?.IsMixed == true;
        bool running = _liveCancellation is not null;
        WizardStepPosition.Text = $"Step {index + 1} of {_liveStages.Length}";
        StageTitle.Text = _liveStages[index];
        StageDetail.Text = step switch
        {
            RecordingStep.Preparation => "Check the recording for clipping, channel levels and hum before choosing optional cleanup.",
            RecordingStep.Separation when mixed => "Play any combination of stems on a shared timeline. Use any waveform to seek and check your melody lead.",
            RecordingStep.Separation => "Solo and isolated recordings go directly to tempo and rhythm.",
            RecordingStep.Timing => "Listen to the recording, correct section tempi and mark the first sam or downbeat before transcribing.",
            RecordingStep.Analysis when _liveDraft is not null => "Loop a phrase, compare its pitch contour with written swaras, and review ornaments.",
            RecordingStep.Analysis => "Draft Sa, melody and accompaniment on the confirmed timing map.",
            _ => "Check the proposed Sa, timing and section rhythm before building the score."
        };

        if (_trackInfo is { } info)
        {
            string input = mixed ? $"Separation uses stereo at {DemucsSeparation.SampleRate / 1000d:0.##} kHz. " : string.Empty;
            WizardPreparationFormat.Text = $"{FormatRecordingDetails(info)}\n{input}Analysis uses mono at {RecordingTranscription.SampleRate / 1000d:0.##} kHz.";
        }
        WizardPreparation.Visibility = step == RecordingStep.Preparation ? Visibility.Visible : Visibility.Collapsed;
        UpdatePreparationControls(running);
        WizardStemPreviews.Visibility = step == RecordingStep.Separation && mixed ? Visibility.Visible : Visibility.Collapsed;
        bool allStemsReady = mixed && _nextRecordingStep >= RecordingStep.Timing;
        bool canChooseRecovery = _nextRecordingStep == RecordingStep.Timing && _timingDraft is null;
        WizardTablaRecovery.Visibility = allStemsReady ? Visibility.Visible : Visibility.Collapsed;
        RecoverTablaButton.Visibility = _tablaReady ? Visibility.Collapsed : Visibility.Visible;
        RecoverTablaButton.IsEnabled = !running && canChooseRecovery;
        TablaVersionControls.Visibility = UseRecoveredTablaBox.Visibility = _tablaReady ? Visibility.Visible : Visibility.Collapsed;
        TablaVersionControls.IsEnabled = !running;
        UseRecoveredTablaBox.IsEnabled = !running && canChooseRecovery;
        WizardLeadControls.Visibility = mixed && _nextRecordingStep >= RecordingStep.Timing && _nextRecordingStep <= RecordingStep.Analysis
            && step is RecordingStep.Separation or RecordingStep.Analysis ? Visibility.Visible : Visibility.Collapsed;
        WizardLeadBox.IsEnabled = !running;
        WizardTiming.Visibility = step == RecordingStep.Timing && _timingDraft is not null ? Visibility.Visible : Visibility.Collapsed;
        UpdateTimingControls();
        WizardMelodyReview.Visibility = step == RecordingStep.Analysis && _liveDraft is not null ? Visibility.Visible : Visibility.Collapsed;
        WizardSaSuggestion.Text = RecordingReview.Suggestion(_liveDraft?.LeadEvidence);
        ContinueWizardButton.IsEnabled = !running && _liveJob is not null && step <= _nextRecordingStep;
        ContinueWizardButton.Content = step < _nextRecordingStep ? $"_Go to {_liveStages[(int)_nextRecordingStep]} →"
            : _flow.Job == StudioJobState.Cancelled ? "_Retry this step →"
            : step switch
            {
                RecordingStep.Preparation => _liveJob?.Quality is null ? "_Check recording" : "_Confirm preparation →",
                RecordingStep.Separation => "_Separate sources →",
                RecordingStep.Timing => _timingDraft is null ? "_Detect tempo and rhythm" : "_Confirm timing →",
                RecordingStep.Analysis => "_Analyze Sa and melody →",
                _ => "_Review musical map →"
            };
    }

    private void PublishStemPreview(RecordingAnalysisJob job, RecordingStem stem)
    {
        string path = job.StemPath(stem);
        if (!File.Exists(path) || !_readyStems.Add(stem))
            return;

        try
        {
            _stemPlayback.SetSources([(StemMix.Channel(stem), path)]);
        }
        catch (Exception error) when (IsLiveError(error))
        {
            _readyStems.Remove(stem);
            StatusText.Text = $"Could not open the stem preview. {error.Message}";
            return;
        }
        (FrameworkElement row, RecordingPreview player) = StemPreview(stem);
        row.Visibility = Visibility.Visible;
        _ = player.SetSourceAsync(path, TimeSpan.FromSeconds(_stemPlayback.Duration));
    }

    private (FrameworkElement Row, RecordingPreview Player) StemPreview(RecordingStem stem) =>
        stem switch
        {
            RecordingStem.Vocals => (WizardVocals, WizardVocalPreview),
            RecordingStem.Drums => (WizardDrums, WizardDrumPreview),
            RecordingStem.Bass => (WizardBass, WizardBassPreview),
            _ => (WizardOther, WizardOtherPreview)
        };

    private async void RecoverTabla_Click(object sender, RoutedEventArgs e) => await RecoverWizardTablaAsync();

    internal async Task RecoverWizardTablaAsync()
    {
        if (_liveJob is not { IsMixed: true } job || _tablaReady || _liveCancellation is not null
            || _nextRecordingStep != RecordingStep.Timing || _timingDraft is not null
            || StageList.SelectedIndex != (int)RecordingStep.Separation)
            return;

        using CancellationTokenSource cancellation = new();
        _liveCancellation = cancellation;
        _tablaRunning = true;
        _liveProgress = null;
        Progress<RecordingProgress> progress = new(item =>
        {
            if (_liveCancellation == cancellation)
            {
                _liveProgress = item;
                UpdateLiveProcessing();
            }
        });
        StatusText.Text = "Checking the completed Demucs stems for likely tabla leakage.";
        ShowScreen();
        try
        {
            int attacks = await job.RecoverTablaAsync(progress, cancellation.Token);
            _tablaReady = true;
            StatusText.Text = attacks > 0
                ? $"Recovery checked {attacks} candidate attacks. Compare A and B before choosing which stems to use."
                : "No convincing tabla leakage was detected. A and B use the same audio.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Tabla recovery cancelled. The original Demucs stems are ready to use.";
        }
        catch (Exception error) when (IsLiveError(error))
        {
            StatusText.Text = $"Could not complete tabla recovery. The original Demucs stems are ready to use. {error.Message}";
        }
        finally
        {
            _liveCancellation = null;
            _tablaRunning = false;
            _liveProgress = null;
            ShowScreen();
        }
    }

    private void TablaVersion_Changed(object sender, RoutedEventArgs e)
    {
        if (!_tablaReady || _liveJob is not { } job)
            return;

        bool recovered = TablaVersionB.IsChecked == true;
        RecordingStem[] adjusted = [RecordingStem.Drums, RecordingStem.Bass, RecordingStem.Other];
        try
        {
            _stemPlayback.SetSources(adjusted.Select(stem => (StemMix.Channel(stem), job.ComparisonStemPath(stem, recovered))));
        }
        catch (Exception error) when (IsLiveError(error) || error is NAudio.MmException)
        {
            StatusText.Text = $"Could not switch the tabla comparison. {error.Message}";
            return;
        }
        foreach (RecordingStem stem in adjusted)
            _ = StemPreview(stem).Player.SetSourceAsync(job.ComparisonStemPath(stem, recovered),
                TimeSpan.FromSeconds(_stemPlayback.Duration));
    }

    private void PlayPercussion_Click(object sender, RoutedEventArgs e) => ToggleComparisonStem(StemChannels.Drums);

    private void PlayAccompaniment_Click(object sender, RoutedEventArgs e) => ToggleComparisonStem(StemChannels.Accompaniment);

    private void ToggleComparisonStem(StemChannels channel)
    {
        try
        {
            _stemPlayback.Toggle(channel);
        }
        catch (Exception error) when (IsLiveError(error) || error is NAudio.MmException)
        {
            StatusText.Text = $"Could not play the comparison. {error.Message}";
        }
    }

    private void StopWizardPreviews()
    {
        WizardOriginal.Stop();
        WizardTimingPreview.Stop();
        _preparationPlayback?.Stop();
        _stemPlayback.Stop();
    }

    private void ResetRecordingWizard()
    {
        _stemPlayback.Clear();
        WizardOriginal.ClearSource();
        ResetPreparationComparison();
        ResetTimingReview();
        foreach (RecordingStem stem in Enum.GetValues<RecordingStem>())
            StemPreview(stem).Player.ClearSource();
        _tablaReady = false;
        TablaVersionA.IsChecked = true;
        UseRecoveredTablaBox.IsChecked = false;
        WizardVocals.Visibility = WizardDrums.Visibility = WizardBass.Visibility = WizardOther.Visibility = Visibility.Collapsed;
        _readyStems.Clear();
        _liveJob?.Dispose();
        _liveJob = null;
        _liveDraft = null;
        _melodyReviewed = false;
        _liveProgress = null;
        _nextRecordingStep = RecordingStep.Preparation;
        _livePaused = _liveFailed = false;
    }
}

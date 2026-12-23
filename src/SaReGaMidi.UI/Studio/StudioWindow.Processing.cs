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
    private enum RecordingStep { Preparation, Separation, Analysis, Review }

    private static readonly string[] _liveStages = ["Import & preparation", "Source separation", "Tempo, Sa & melody", "Musical review"];
    private RecordingPreview[] _wizardPreviews = [];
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
        _wizardPreviews = [WizardOriginal, WizardVocalPreview, WizardDrumPreview, WizardBassPreview, WizardOtherPreview];
        foreach (RecordingPreview preview in _wizardPreviews)
            preview.PlaybackStarting += PauseOtherWizardPreviews;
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
                    await job.PrepareAsync(progress, cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    _ = WizardOriginal.SetSourceAsync(job.CachedSource, _trackInfo!.Duration);
                    _nextRecordingStep = job.IsMixed ? RecordingStep.Separation : RecordingStep.Analysis;
                    StatusText.Text = "The local source copy is ready.";
                    break;
                case RecordingStep.Separation:
                    await job.SeparateAsync(progress, cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    _nextRecordingStep = RecordingStep.Analysis;
                    StatusText.Text = "Four stems are ready. Listen and select the melody lead before running analysis.";
                    break;
                case RecordingStep.Analysis:
                    RecordingLead lead = (WizardLeadBox.SelectedItem as RecordingLeadOption)?.Source ?? RecordingLead.Original;
                    CompositionScore draft = await job.AnalyzePreparedAsync(lead, progress, cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    _liveDraft = draft;
                    _nextRecordingStep = RecordingStep.Review;
                    _flow.FinishRecording();
                    var leads = RecordingReview.Options(draft.HasRecordingStems, draft.HasRecordingStems);
                    LeadBox.ItemsSource = leads;
                    LeadBox.SelectedItem = leads.First(option => option.Source == (draft.LeadEvidence?.Source ?? lead));
                    SetSuggestedReference(draft);
                    SplitDroneBox.IsChecked = true;
                    StatusText.Text = "Draft ready for musical review.";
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
                : running ? "Running" : "Ready";
            string label = $"{_liveStages[index]} · {state}";
            if (_stageLabels[index] != label)
                _stageLabels[index] = label;
        }
        if (StageList.SelectedIndex < 0)
            StageList.SelectedIndex = selected;
        _refreshingWizardLabels = false;

        int skipped = mixed || _nextRecordingStep < RecordingStep.Analysis ? 0 : 1;
        int completed = (int)_nextRecordingStep - skipped;
        int total = mixed ? 3 : 2;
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
            RecordingStep.Preparation => "Listen to the source and check its format before creating a local working copy.",
            RecordingStep.Separation when mixed => "Listen to each available stem. Instruments can bleed between parts, so check the melody before choosing a lead.",
            RecordingStep.Separation => "Solo and isolated recordings go directly to musical analysis.",
            RecordingStep.Analysis => "Build a draft of the pulse, Sa, melody, and accompaniment from the chosen lead and available rhythm evidence.",
            _ => "Check the proposed Sa, timing and section rhythm before building the score."
        };

        if (_trackInfo is { } info)
        {
            string input = mixed ? $"Separation uses stereo at {DemucsSeparation.SampleRate / 1000d:0.##} kHz. " : string.Empty;
            WizardPreparationFormat.Text = $"{FormatRecordingDetails(info)}\n{input}Analysis uses mono at {RecordingTranscription.SampleRate / 1000d:0.##} kHz. The working copy preserves the source audio.";
        }
        WizardPreparation.Visibility = step == RecordingStep.Preparation ? Visibility.Visible : Visibility.Collapsed;
        WizardStemPreviews.Visibility = step == RecordingStep.Separation && mixed ? Visibility.Visible : Visibility.Collapsed;
        WizardLeadControls.Visibility = mixed && _nextRecordingStep == RecordingStep.Analysis
            && step is RecordingStep.Separation or RecordingStep.Analysis ? Visibility.Visible : Visibility.Collapsed;
        WizardLeadBox.IsEnabled = !running;
        ContinueWizardButton.IsEnabled = !running && _liveJob is not null && step <= _nextRecordingStep;
        ContinueWizardButton.Content = step < _nextRecordingStep ? $"_Go to {_liveStages[(int)_nextRecordingStep]} →"
            : _flow.Job == StudioJobState.Cancelled ? "_Retry this step →"
            : step switch
            {
                RecordingStep.Preparation => "_Prepare local copy →",
                RecordingStep.Separation => "_Separate sources →",
                RecordingStep.Analysis => "_Analyze recording →",
                _ => "_Review musical map →"
            };
    }

    private void PublishStemPreview(RecordingAnalysisJob job, RecordingStem stem)
    {
        string path = job.StemPath(stem);
        if (!File.Exists(path) || !_readyStems.Add(stem))
            return;

        (FrameworkElement row, RecordingPreview player) = stem switch
        {
            RecordingStem.Vocals => (WizardVocals, WizardVocalPreview),
            RecordingStem.Drums => (WizardDrums, WizardDrumPreview),
            RecordingStem.Bass => (WizardBass, WizardBassPreview),
            _ => (WizardOther, WizardOtherPreview)
        };
        row.Visibility = Visibility.Visible;
        _ = player.SetSourceAsync(path, _trackInfo!.Duration);
    }

    private void PauseOtherWizardPreviews(object? sender, EventArgs e)
    {
        foreach (RecordingPreview preview in _wizardPreviews)
        {
            if (preview != sender)
                preview.Pause();
        }
    }

    private void StopWizardPreviews()
    {
        foreach (RecordingPreview preview in _wizardPreviews)
            preview.Stop();
    }

    private void ResetRecordingWizard()
    {
        foreach (RecordingPreview preview in _wizardPreviews)
            preview.ClearSource();
        WizardVocals.Visibility = WizardDrums.Visibility = WizardBass.Visibility = WizardOther.Visibility = Visibility.Collapsed;
        _readyStems.Clear();
        _liveJob?.Dispose();
        _liveJob = null;
        _liveDraft = null;
        _liveProgress = null;
        _nextRecordingStep = RecordingStep.Preparation;
        _livePaused = _liveFailed = false;
    }
}

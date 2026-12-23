using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.ML.OnnxRuntime;
using Microsoft.Win32;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public partial class StudioWindow
{
    private readonly HashSet<RecordingStem> _readyStems = [];
    private readonly SaReferencePlayback _reviewSaTone = new();
    private CancellationTokenSource? _liveCancellation;
    private RecordingAnalysisJob? _liveJob;
    private RecordingInput? _trackInfo;
    private CompositionScore? _liveDraft;
    private bool _melodyReviewed;
    private string? _trackPath;

    private void ConfigureLiveStudio()
    {
        Title = "SaReGaMidi · Composition studio";
        Width = Math.Min(1680, SystemParameters.WorkArea.Width * 0.94);
        Height = Math.Min(940, SystemParameters.WorkArea.Height * 0.94);
        ModeLabel.Visibility = Visibility.Collapsed;
        RecentHeading.Text = "Recent workspaces";
        ExitStudioButton.Visibility = Visibility.Collapsed;
        LiveAppActions.Visibility = Visibility.Visible;
        BrowseWorkspaceButton.Visibility = Visibility.Visible;
        LiveScanOptions.Visibility = ChooseTrackButton.Visibility = Visibility.Visible;
        ScanDescription.Text = "Arrange the pages and choose a taal before generating a local OCR draft.";
        ScanTaalBox.ItemsSource = TaalCatalog.All.Where(taal =>
            taal.Vibhaags.Select(division => division.Theka.Count).Distinct().Count() == 1).ToArray();
        ScanTaalBox.SelectedItem = TaalCatalog.FindByName("Dadra");
        ProcessGraph.Visibility = DemoRegions.Visibility = DemoTempoControls.Visibility = DemoRhythmControls.Visibility = Visibility.Collapsed;
        LiveLeadControls.Visibility = Visibility.Visible;
        Grid.SetColumnSpan(LeadReviewCard, 3);
        LeadBox.DisplayMemberPath = nameof(RecordingLeadOption.Label);
        ActualRegions.Visibility = ActualReviewSummary.Visibility = LiveRhythmReview.Visibility = Visibility.Visible;
        ConfigureRecordingWizard();
        UpdateLiveIntake();
    }

    private void ClearLiveSelection()
    {
        SourcePreview.ClearSource();
        ResetRecordingWizard();
        _trackPath = null;
        _trackInfo = null;
        UpdateLiveIntake();
    }

    private async void AddLivePages_Click(object sender, RoutedEventArgs e)
    {
        if (_demo || _busy || _liveCancellation is not null)
            return;

        OpenFileDialog dialog = new()
        {
            Title = "Choose notation pages in reading order",
            Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff|All files|*.*",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        _busy = true;
        IsEnabled = false;
        try
        {
            int firstNumber = _pages.Count == 0 ? 1 : _pages.Max(page => page.Number) + 1;
            StudioPage[] pages = await Task.Run(() => dialog.FileNames.Select((source, index) =>
            {
                string folder = Path.Combine(TemporaryFolder, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                string target = Path.Combine(folder, Path.GetFileName(source));
                File.Copy(source, target);
                return new StudioPage(firstNumber + index, target, SourcePage.Load(target).Preview, Path.GetFileName(source));
            }).ToArray());
            foreach (StudioPage page in pages)
                _pages.Add(page);
            if (string.IsNullOrWhiteSpace(ScanTitleBox.Text))
                ScanTitleBox.Text = Path.GetFileNameWithoutExtension(dialog.FileNames[0]);
            PagesList.SelectedIndex = _pages.Count - pages.Length;
            StatusText.Text = $"{_pages.Count} pages ready.";
        }
        catch (Exception error) when (IsWorkspaceError(error) || error is NotSupportedException)
        {
            StatusText.Text = $"Could not read the selected pages. {error.Message}";
        }
        finally
        {
            _busy = false;
            IsEnabled = true;
            UpdatePagePreview();
        }
    }

    private void RemoveLivePage_Click(object sender, RoutedEventArgs e)
    {
        int index = PagesList.SelectedIndex;
        if (_liveCancellation is not null || index < 0)
            return;
        _pages.RemoveAt(index);
        PagesList.SelectedIndex = Math.Min(index, _pages.Count - 1);
        UpdatePagePreview();
    }

    private async void OpenManualScan_Click(object sender, RoutedEventArgs e) => await ImportLiveScansAsync(recognize: false);

    private async Task ImportLiveScansAsync(bool recognize = true)
    {
        if (_liveCancellation is not null)
        {
            _liveCancellation.Cancel();
            return;
        }

        if (_pages.Count == 0 || ScanTaalBox.SelectedItem is not Taal taal)
            return;

        string title = ScanTitleBox.Text.Trim();
        if (recognize && title.Length == 0)
        {
            StatusText.Text = "Enter a title for the scanned composition.";
            ScanTitleBox.Focus();
            return;
        }

        using CancellationTokenSource cancellation = new();
        _liveCancellation = cancellation;
        LiveAppActions.IsEnabled = false;
        LiveScanOptions.IsEnabled = false;
        PagesList.IsEnabled = false;
        BuildScanButton.Content = "_Cancel scan import";
        SourcePage[] pages = _pages.Select(page =>
            new SourcePage(page.Path, Path.GetFileName(page.Path), page.Preview)).ToArray();
        Progress<string> progress = new(message =>
        {
            if (_liveCancellation == cancellation)
                StatusText.Text = message;
        });
        RecognitionDraft? result = null;
        try
        {
            StatusText.Text = "Saving the ordered scans locally.";
            _workspace = await CompositionWorkspace.ImportAsync(_workFolder, pages, recognize ? GenerateAsync : null, cancellation.Token);
            _flow.OpenScore(StudioSource.Scan);
            StatusText.Text = result is null ? "Scans saved. Open the editor to enter the score."
                : $"Draft saved · {result.ReviewCount} flagged maatras · {result.MissingPages.Count} unread pages.";
            RememberWorkspace(_workspace);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Recognition cancelled. The ordered pages are ready to retry.";
            return;
        }
        catch (Exception error) when (IsLiveError(error))
        {
            StatusText.Text = $"Could not generate the OCR draft. {error.Message}";
            return;
        }
        finally
        {
            _liveCancellation = null;
            LiveAppActions.IsEnabled = true;
            LiveScanOptions.IsEnabled = true;
            PagesList.IsEnabled = true;
            BuildScanButton.Content = "_Build OCR draft";
            UpdatePagePreview();
        }

        OpenEditor();

        async Task<CompositionScore> GenerateAsync(IReadOnlyList<SourcePage> staged, CancellationToken token)
        {
            result = await Task.Run(() => ScanRecognition.GenerateAsync(staged, taal, title, token, progress), token)
                .ConfigureAwait(false);
            return result.Score;
        }
    }

    private async void ChooseTrack_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _liveCancellation is not null)
            return;

        SourcePreview.Stop();
        OpenFileDialog dialog = new()
        {
            Title = "Choose a local recording",
            Filter = "Audio recordings|*.wav;*.mp3;*.m4a;*.aac;*.flac;*.wma|All files|*.*"
        };
        if (dialog.ShowDialog(this) == true)
            await LoadRecordingAsync(dialog.FileName);
    }

    internal async Task LoadRecordingAsync(string path)
    {
        if (_busy || _liveCancellation is not null)
            return;

        StopAudition();
        ClearLiveSelection();
        ClearTemporaryFolder();
        _flow.Start(StudioSource.Mixed);
        _busy = true;
        IsEnabled = false;
        TrackName.Text = Path.GetFileName(path);
        TrackDetails.Text = "Checking local decoding support…";
        try
        {
            _trackInfo = await Task.Run(() => RecordingAnalysisJob.Inspect(path));
            _trackPath = path;
            _ = SourcePreview.SetSourceAsync(_trackPath, _trackInfo.Duration);
            StatusText.Text = string.Empty;
        }
        catch (Exception error) when (IsLiveError(error))
        {
            StatusText.Text = $"Could not open this recording. {error.Message}";
        }
        finally
        {
            _busy = false;
            IsEnabled = true;
            UpdateLiveIntake();
            ShowScreen();
        }
    }

    private void LiveMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;

        if (_demo)
        {
            if (_flow.Screen == StudioScreen.TrackIntake)
                LoadDemoPreview();
        }
        else
        {
            UpdateLiveIntake();
        }
    }

    private bool UpdateLiveIntake()
    {
        if (_trackInfo is not RecordingInput info)
        {
            TrackName.Text = "Choose a recording";
            TrackDetails.Text = "The studio checks audio support before processing.";
            PreflightText.Text = string.Empty;
            StartProcessingButton.IsEnabled = false;
            return false;
        }

        bool solo = SoloChoice.IsChecked == true;
        int maximum = solo ? 30 : 10;
        TrackName.Text = Path.GetFileName(_trackPath);
        TrackDetails.Text = FormatRecordingDetails(info);
        string? issue = info.Duration <= TimeSpan.Zero || info.Duration > TimeSpan.FromMinutes(maximum)
            ? $"Choose a recording up to {maximum} minutes for this mode." : null;
        string modelFolder = Path.Combine(AppContext.BaseDirectory, "Models");
        if (!solo && Enum.GetValues<RecordingStem>().Any(stem =>
        {
            FileInfo model = new(DemucsSeparation.ModelPath(modelFolder, stem));
            return !model.Exists || model.Length < 1024;
        }))
            issue ??= "Local stem models are missing. Use the complete offline build or restore the repository’s Git LFS files.";

        int previewChannels = Math.Clamp(info.Channels, 1, 2);
        int stemCopies = solo ? 0 : 8;
        long estimated = 2 * info.Bytes + (long)((previewChannels + stemCopies) * sizeof(float)
            * DemucsSeparation.SampleRate * info.Duration.TotalSeconds);
        string available = string.Empty;
        try
        {
            DriveInfo drive = new(Path.GetPathRoot(_workFolder)!);
            long capacity = drive.AvailableFreeSpace;
            available = $" · {capacity / (1024d * 1024 * 1024):0.#} GiB free";
            if (capacity < estimated)
                issue ??= "The work folder has insufficient free space for the local source and stem copies.";
        }
        catch (Exception error) when (IsLiveError(error))
        {
            issue ??= $"Could not check free space in the work folder. {error.Message}";
        }

        PreflightText.Text = issue ?? (solo ? "Solo mode skips separation." : "All four stem models are available locally.") + available;
        StartProcessingButton.IsEnabled = issue is null;
        return issue is null;
    }

    private static string FormatRecordingDetails(RecordingInput info)
    {
        string channels = info.Channels switch
        {
            1 => "Mono",
            2 => "Stereo",
            _ => $"{info.Channels} channels"
        };
        return $"{channels} · {info.SampleRate / 1000d:0.#} kHz · {RecordingPreview.FormatTime(info.Duration)}";
    }

    private string? LiveAuditionPath(string sample)
    {
        if (sample == "source")
            return _trackPath;
        if (sample == "moving bass")
            return _liveJob?.DerivedStemPath(RecordingBassSplit.MovingBassName);
        if (sample == "drone")
            return _liveJob?.DerivedStemPath(RecordingBassSplit.DroneName);
        return _liveJob is not null && Enum.TryParse(sample, true, out RecordingStem stem) && _readyStems.Contains(stem)
            ? _liveJob.ActiveStemPath(stem) : null;
    }

    private void ShowLiveReview()
    {
        if (_liveDraft is null)
            return;
        RecordingTimingMap timing = RecordingTimingMap.Create(_liveDraft);
        int start = 0;
        ActualRegions.ItemsSource = _liveDraft.Sections.Select(section =>
        {
            double from = timing.SourceSeconds(start);
            start += section.Maatras.Count;
            double to = timing.SourceSeconds(start);
            string pulse = section.RecordingTiming == RecordingTimingKind.Free ? "Free time"
                : section.RecordingBpm is double bpm ? $"{bpm:0.#} BPM" : "Uncertain pulse";
            string rhythm = section.RecordingTiming == RecordingTimingKind.Free ? "" : $" · {RhythmSummary(section)}";
            return $"{from:0.00}–{to:0.00} s · {section.Name} · {pulse}{rhythm}";
        }).ToArray();
        LiveParts.Visibility = _liveDraft.HasRecordingStems ? Visibility.Visible : Visibility.Collapsed;
        LiveMovingBass.IsEnabled = LiveDrone.IsEnabled = _liveDraft.HasDrone;
        LiveDroneSummary.Text = _liveDraft.HasDrone
            ? "Audition the sustained component and the remaining moving bass."
            : "No sustained drone is currently separated. The original bass stem is available.";
        string leadLabel = RecordingReview.Options(_liveDraft.HasRecordingStems, _liveDraft.HasRecordingStems)
            .First(option => option.Source == (_liveDraft.LeadEvidence?.Source ?? RecordingLead.Original)).Label;
        ActualReviewSummary.Text = $"Current draft lead · {leadLabel}. The Other stem may contain several instruments.";
        LiveSaSuggestion.Text = RecordingReview.Suggestion(_liveDraft.LeadEvidence);
        RecordingReview.DrawContour(LiveContour, LiveContourCaption, _liveDraft.LeadEvidence);
    }

    private static string RhythmSummary(ScoreSection section)
    {
        if (section.RecordingTiming == RecordingTimingKind.Free)
            return "Free time";
        if (section.Rhythm is { } rhythm)
            return rhythm.Label();

        string? taal = section.RhythmEvidence?.Taals.FirstOrDefault()?.Rhythm.Label();
        string? meter = section.RhythmEvidence?.Meters.FirstOrDefault()?.Rhythm.Label();
        string[] options = new[] { taal, meter }.OfType<string>().ToArray();
        return options.Length == 0 ? "No rhythm suggestion" : $"Review {string.Join(" / ", options)}";
    }

    private void ReviewLiveRhythm_Click(object sender, RoutedEventArgs e)
    {
        if (_liveDraft is null || _liveJob is null || _busy)
            return;

        try
        {
            StopAudition();
            RecordingTimingMap timing = RecordingTimingMap.Create(_liveDraft);
            RecordingRhythmWindow dialog = new(_liveDraft, timing, _liveJob.CachedSource,
                _liveDraft.HasRecordingStems ? _liveJob.ActiveStemPath(RecordingStem.Drums) : null,
                Math.Max(0, ActualRegions.SelectedIndex)) { Owner = this };
            if (dialog.ShowDialog() != true)
                return;
            _liveDraft = _liveDraft with
            {
                Sections = _liveDraft.Sections.Select((section, index) => section with { Rhythm = dialog.Choices[index] }).ToArray()
            };
            ShowLiveReview();
            StatusText.Text = "Section rhythm updated. Build the score to keep the review.";
        }
        catch (Exception error) when (IsLiveError(error))
        {
            StatusText.Text = $"Could not review section rhythm. {error.Message}";
        }
    }

    private void SetSuggestedReference(CompositionScore draft)
    {
        SaBox.SelectedIndex = (draft.RecordingSa ?? 60) - 48;
        LiveSaCents.Text = draft.RecordingSaCents.GetValueOrDefault().ToString("0.0");
    }

    private void AuditionLead_Click(object sender, RoutedEventArgs e)
    {
        if (LeadBox.SelectedItem is RecordingLeadOption lead)
            AuditionSample(lead.Source switch
            {
                RecordingLead.Vocals => "vocals",
                RecordingLead.Other => "other",
                _ => "source"
            });
    }

    private void HearReviewSa_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReviewReference(out int sa, out double cents))
            return;
        try
        {
            StopAudition();
            _reviewSaTone.Play(sa, cents);
            StatusText.Text = "Playing the local Sa reference tone.";
        }
        catch (Exception error) when (IsLiveError(error) || error is NAudio.MmException)
        {
            StatusText.Text = error.Message;
        }
    }

    private async void AnalyzeLead_Click(object sender, RoutedEventArgs e)
    {
        if (_liveJob is null || _liveDraft is null || LeadBox.SelectedItem is not RecordingLeadOption lead)
            return;

        await UpdateLiveReviewAsync(async () =>
        {
            _liveDraft = await _liveJob.SelectLeadAsync(_liveDraft, lead.Source, CancellationToken.None);
            _melodyReviewed = false;
            SetSuggestedReference(_liveDraft);
            StatusText.Text = "Lead and pitch evidence updated on the existing timing map.";
        });
    }

    private void ReviewLiveMelody_Click(object sender, RoutedEventArgs e)
    {
        if (_liveDraft is null || _liveJob is null || _liveCancellation is not null || _busy)
            return;

        try
        {
            StopAudition();
            StopWizardPreviews();
            MelodyPhraseWindow dialog = CreateLiveMelodyReview() ?? throw new InvalidOperationException("Analyze the melody first.");
            dialog.Owner = this;
            if (dialog.ShowDialog() == true && !ReferenceEquals(dialog.ReviewedScore, _liveDraft))
            {
                _liveDraft = dialog.ReviewedScore;
                _melodyReviewed = true;
                StatusText.Text = "Ornaments updated in the draft. They will be included when you build the score.";
            }
        }
        catch (Exception error) when (IsLiveError(error) || error is NAudio.MmException)
        {
            StatusText.Text = $"Could not review the melody. {error.Message}";
        }
    }

    internal MelodyPhraseWindow? CreateLiveMelodyReview() => _liveDraft is { } draft && _liveJob is { } job
        ? new MelodyPhraseWindow(draft, job.LeadPath(draft.LeadEvidence?.Source ?? RecordingLead.Original),
            createOutput: _createAuditionOutput)
        : null;

    private async void ReviewDrone_Click(object sender, RoutedEventArgs e)
    {
        if (_liveJob is null || _liveDraft is null || !TryReviewReference(out int sa, out double cents))
            return;
        await UpdateLiveReviewAsync(async () =>
        {
            CompositionScore withReference = RecordingPitchReference.ChangeSa(_liveDraft, sa) with { RecordingSaCents = cents };
            _liveDraft = await _liveJob.ReviewDroneAsync(withReference, SplitDroneBox.IsChecked == true, CancellationToken.None);
            StatusText.Text = _liveDraft.HasDrone ? "Moving bass and drone are ready to audition." : "The original bass stem is active.";
        });
    }

    private async Task UpdateLiveReviewAsync(Func<Task> review)
    {
        if (_busy)
            return;
        _busy = true;
        IsEnabled = false;
        try
        {
            StopAudition();
            await review();
            ShowLiveReview();
        }
        catch (Exception error) when (IsLiveError(error))
        {
            StatusText.Text = error.Message;
        }
        finally
        {
            _busy = false;
            IsEnabled = true;
        }
    }

    private bool TryReviewReference(out int sa, out double cents)
    {
        sa = SaBox.SelectedIndex + 48;
        if (RecordingReview.TryReadCents(LiveSaCents.Text, out cents) && SaBox.SelectedIndex >= 0)
            return true;
        StatusText.Text = "Choose a Sa and enter tuning from -50 to 50 cents.";
        return false;
    }

    private async Task SaveLiveRecordingAsync()
    {
        if (_liveJob is null || _liveDraft is null || LeadBox.SelectedItem is not RecordingLeadOption lead
            || !TryReviewReference(out int sa, out double cents))
            return;
        if (_melodyReviewed && _liveDraft.LeadEvidence?.Source != lead.Source)
        {
            StatusText.Text = "Choose the reviewed lead to keep its ornaments, or analyze the new lead before building.";
            return;
        }
        bool split = SplitDroneBox.IsChecked == true;
        await PrepareScoreAsync(async () =>
        {
            CompositionScore draft = _liveDraft.LeadEvidence?.Source == lead.Source
                ? _liveDraft : await _liveJob.SelectLeadAsync(_liveDraft, lead.Source, CancellationToken.None);
            draft = RecordingPitchReference.ChangeSa(draft, sa) with { RecordingSaCents = cents };
            _liveDraft = await _liveJob.ReviewDroneAsync(draft, split, CancellationToken.None);
            return await _liveJob.SaveAsync(_workFolder, _liveDraft, CancellationToken.None);
        }, _flow.Source);
    }

    private async void BrowseWorkspace_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderDialog dialog = new() { Title = "Choose a folder containing composition.json" };
        if (Directory.Exists(_workFolder))
            dialog.InitialDirectory = _workFolder;
        if (dialog.ShowDialog(this) == true)
            await OpenSavedWorkspaceAsync(dialog.FolderName);
    }

    private void ResumeWorkspace(CompositionWorkspace workspace)
    {
        if (!_demo)
        {
            StopAudition();
            ClearLiveSelection();
            ClearTemporaryFolder();
        }
        _workspace = workspace;
        StudioSource source = workspace.RecordingPath is not string recording ? StudioSource.Scan
            : File.Exists(Path.Combine(Path.GetDirectoryName(recording)!, "bass.wav")) ? StudioSource.Mixed : StudioSource.Solo;
        _flow.ResumeScore(source);
        ShowScreen();
    }

    private static bool IsLiveError(Exception error) => IsWorkspaceError(error)
        || error is COMException or OnnxRuntimeException or NotSupportedException or InvalidOperationException
            or System.ComponentModel.Win32Exception or DllNotFoundException;
}

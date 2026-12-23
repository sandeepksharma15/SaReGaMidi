using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NAudio.Wave;

namespace SaReGaMidi.UI;

public partial class StudioWindow
{
    private readonly Func<IWavePlayer>? _createAuditionOutput;
    private StemPlayback? _preparationPlayback;

    private RecordingCleanup CleanupOptions => new(RemoveDcBox.IsChecked == true, HumFilterBox.SelectedIndex switch
    {
        1 => 50,
        2 => 60,
        _ => 0
    });

    private bool CleanupMatchesOptions => _liveJob?.PreviewCleanupOptions == CleanupOptions;

    private void OpenPreparationComparison(RecordingAnalysisJob job)
    {
        RecordingQuality quality = job.Quality!;
        string Level(double amount) => amount > 0 ? $"{20 * Math.Log10(amount):0.0} dBFS" : "silent";
        string channels = quality.Peaks.Length == 1
            ? $"Mono peak {Level(quality.Peaks[0])}"
            : $"Left peak {Level(quality.Peaks[0])} · right peak {Level(quality.Peaks[1])}";
        const double imbalanceRatio = 2;
        string balance = quality.Rms.Length == 2 && quality.Rms.Max() > 0.0001
            && quality.Rms.Max() >= imbalanceRatio * quality.Rms.Min() ? " · Uneven channel levels" : string.Empty;
        string scale = quality.FullScaleSamples > 0 ? $"{quality.FullScaleSamples:N0} near full-scale samples"
            : "No near full-scale samples";
        string dc = quality.Dc.Any(value => Math.Abs(value) >= .002) ? " · DC offset detected" : string.Empty;
        string hum = (quality.PossibleHum50, quality.PossibleHum60) switch
        {
            (true, true) => "Possible 50 and 60 Hz hum",
            (true, false) => "Possible 50 Hz hum",
            (false, true) => "Possible 60 Hz hum",
            _ => "No persistent 50/60 Hz hum detected"
        };
        PreparationQualityText.Text = $"{channels}{balance}\n{scale}{dc} · {hum}";

        _preparationPlayback = new StemPlayback(_createAuditionOutput, RecordingPreparation.PreviewFormat(_trackInfo!.Channels));
        _preparationPlayback.Failed += error => StatusText.Text = $"Preparation playback failed. {error.Message}";
        PreparationComparison.SharePlayback(_preparationPlayback, StemChannels.Recording);
        ShowPreparationVersion(job.PreparationBefore);
    }

    private void UpdatePreparationControls(bool running)
    {
        bool ready = _preparationPlayback is not null;
        bool editable = ready && !running && _nextRecordingStep == RecordingStep.Preparation;
        WizardOriginal.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        PreparationOptions.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        RemoveDcBox.IsEnabled = HumFilterBox.IsEnabled = editable;
        PreviewCleanupButton.IsEnabled = editable && CleanupOptions.IsEnabled && !CleanupMatchesOptions;
        PreparationAfter.IsEnabled = !running && CleanupMatchesOptions;
        UseCleanupBox.IsEnabled = editable && CleanupMatchesOptions;
    }

    private void CleanupOptions_Changed(object sender, RoutedEventArgs e)
    {
        if (_preparationPlayback is null)
            return;

        if (!CleanupMatchesOptions)
        {
            UseCleanupBox.IsChecked = false;
            PreparationBefore.IsChecked = true;
        }
        UpdatePreparationControls(_liveCancellation is not null);
    }

    private async void PreviewCleanup_Click(object sender, RoutedEventArgs e) => await PreviewWizardCleanupAsync();

    internal async Task PreviewWizardCleanupAsync()
    {
        if (_liveJob is not { Quality: not null } job || _preparationPlayback is null
            || _liveCancellation is not null || _nextRecordingStep != RecordingStep.Preparation
            || StageList.SelectedIndex != (int)RecordingStep.Preparation || !CleanupOptions.IsEnabled || CleanupMatchesOptions)
            return;

        RecordingCleanup options = CleanupOptions;
        using CancellationTokenSource cancellation = new();
        _liveCancellation = cancellation;
        _liveProgress = new RecordingProgress(0, "Preparing the cleanup preview offline.");
        ShowScreen();
        try
        {
            await job.PreviewCleanupAsync(_trackInfo!.Channels, options, cancellation.Token);
            StatusText.Text = "Cleanup preview ready. Switch between Before and After while listening.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Cleanup preview cancelled. The original recording is ready to use.";
        }
        catch (Exception error) when (IsLiveError(error))
        {
            StatusText.Text = $"Could not prepare cleanup. The original recording is ready to use. {error.Message}";
        }
        finally
        {
            _liveCancellation = null;
            _liveProgress = null;
            ShowScreen();
        }
    }

    private void PreparationVersion_Changed(object sender, RoutedEventArgs e)
    {
        if (_preparationPlayback is null || _liveJob is not { } job)
            return;

        try
        {
            ShowPreparationVersion(PreparationAfter.IsChecked == true && CleanupMatchesOptions
                ? job.CleanupPreview! : job.PreparationBefore);
        }
        catch (Exception error) when (IsLiveError(error) || error is NAudio.MmException)
        {
            StatusText.Text = $"Could not switch the preparation preview. {error.Message}";
        }
    }

    private void ShowPreparationVersion(string path)
    {
        StemPlayback playback = _preparationPlayback!;
        playback.SetSources([(StemChannels.Recording, path)]);
        _ = PreparationComparison.SetSourceAsync(path, TimeSpan.FromSeconds(playback.Duration));
    }

    private void ResetPreparationComparison()
    {
        _preparationPlayback?.Clear();
        _preparationPlayback = null;
        PreparationComparison.ClearSource();
        RemoveDcBox.IsChecked = UseCleanupBox.IsChecked = false;
        HumFilterBox.SelectedIndex = 0;
        PreparationBefore.IsChecked = true;
        PreparationQualityText.Text = string.Empty;
    }
}

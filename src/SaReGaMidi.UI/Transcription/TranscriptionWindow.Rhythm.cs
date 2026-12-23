using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using SaReGaMidi.Music.Audio;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public partial class TranscriptionWindow
{
    private async void ReviewRecordingRhythm_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_canEdit || _workspace.RecordingPath is not string original || !CommitGrid())
            return;

        string drumPath = Path.Combine(Path.GetDirectoryName(original)!, "drums.wav");
        bool hasDrums = File.Exists(drumPath);
        _busy = true;
        UpdateActions();
        try
        {
            if (_recordingTimer.IsEnabled)
                SetRecordingPosition(RecordingClock());
            StopRecording();
            CompositionScore review = BuildScore();
            RecordingTimingMap timing = RecordingTimingMap.Create(review, _sourceDuration);
            if (review.Sections.Any(section => section.RhythmEvidence is null))
            {
                StatusText.Text = "Checking local percussion for taal and meter…";
                CompositionScore draft = review;
                double? duration = _sourceDuration;
                review = await Task.Run(() =>
                {
                    float[] samples = RecordingAudio.Decode(hasDrums ? drumPath : original, RecordingTranscription.SampleRate,
                        1, 30, CancellationToken.None);
                    return RecordingRhythmAnalysis.Analyze(draft, samples,
                        hasDrums ? RhythmEvidenceSource.Drums : RhythmEvidenceSource.Original, sourceDuration: duration);
                });
            }

            int row = Math.Max(0, MaatraGrid.SelectedIndex);
            int sectionIndex = 0;
            while (sectionIndex < review.Sections.Count - 1 && row >= review.Sections[sectionIndex].Maatras.Count)
                row -= review.Sections[sectionIndex++].Maatras.Count;

            RecordingRhythmWindow dialog = new(review, timing, original, hasDrums ? drumPath : null,
                sectionIndex, _recordingPosition) { Owner = this };
            if (dialog.ShowDialog() != true)
            {
                StatusText.Text = "Section rhythm review closed.";
                return;
            }

            int start = 0;
            for (int index = 0; index < review.Sections.Count; index++)
            {
                ScoreSection section = review.Sections[index];
                _rows[start].Rhythm = dialog.Choices[index];
                _rows[start].RhythmEvidence = section.RhythmEvidence;
                start += section.Maatras.Count;
            }

            _dirty = true;
            InvalidateRecordingTiming();
            UpdateBeats();
            StatusText.Text = "Section rhythm updated. Save the score to keep your choices.";
        }
        catch (Exception error) when (IsRecordingError(error))
        {
            StatusText.Text = $"Could not review section rhythm. {error.Message}";
        }
        finally
        {
            _busy = false;
            UpdateActions();
        }
    }

    private void ClearRhythmEvidence()
    {
        foreach (TranscriptionRow row in _rows)
            row.RhythmEvidence = null;
    }
}

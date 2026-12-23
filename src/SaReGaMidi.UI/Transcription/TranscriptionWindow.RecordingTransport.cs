using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NAudio.Midi;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public partial class TranscriptionWindow
{
    #region Fields

    private readonly DispatcherTimer _recordingTimer = new(DispatcherPriority.Input)
    {
        Interval = TimeSpan.FromMilliseconds(15)
    };
    private readonly Stopwatch _scoreClock = new();
    private RecordingAudioPlayback? _recordingAudio;
    private MidiOut? _recordingOutput;
    private MidiAudition? _recordingAudition;
    private RecordingTimingMap? _sourceTiming;
    private RecordingMidiPlayback? _recordingMidi;
    private ScoreMaatra[] _timedMaatras = [];
    private RecordingTimingKind[] _timingKinds = [];
    private ScorePass[] _timedPasses = [];
    private double? _sourceDuration;
    private double _recordingPosition;
    private double _playFrom;
    private double _playTo;
    private double _scoreOffset;
    private double _lastAudioPosition;
    private int _audioRun;
    private int _midiCutoff;
    private int _midiTranspose;
    private bool _updatingSeek;
    private bool _seeking;
    private bool _resumeAfterSeek;
    private int _highlightedMaatra = -1;

    #endregion

    #region Methods

    private void InitializeRecordingTransport()
    {
        _recordingTimer.Tick += RecordingTick;
        RecordingRange.ItemsSource = new[] { "Whole recording", "Notation selection" };
        RecordingRange.SelectedIndex = 0;
        RecordingSeek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) =>
        {
            _seeking = true;
            _resumeAfterSeek = _recordingTimer.IsEnabled;
            RunRecordingAction(StopRecording);
        }));
        RecordingSeek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            _seeking = false;
            RunRecordingAction(() =>
            {
                SetRecordingPosition(RecordingSeek.Value);
                if (_resumeAfterSeek)
                    StartRecording();
            });
        }));
    }

    private void LoadRecordingDuration()
    {
        if (_workspace.RecordingPath is not string path || _recordingSa is null)
            return;

        try
        {
            _sourceDuration = RecordingAnalysisJob.Inspect(path).Duration.TotalSeconds;
        }
        catch (Exception exception) when (IsRecordingError(exception))
        {
            StatusText.Text = $"Could not read the recording duration. {exception.Message}";
        }

        RunRecordingAction(() =>
        {
            EnsureRecordingTiming();
            SetRecordingPosition(0);
        });
    }

    private void EnsureRecordingTiming()
    {
        if (_sourceTiming is not null)
            return;

        CompositionScore score = BuildScore();
        _sourceTiming = RecordingTimingMap.Create(score, _studioDemo && !RecordingTimingMap.HasExplicitTiming(score)
            ? null : _sourceDuration);
        _timedMaatras = score.Sections.SelectMany(section => section.Maatras).ToArray();
        _timingKinds = score.Sections.SelectMany(section => Enumerable.Repeat(section.RecordingTiming
            ?? (section.RecordingBpm.HasValue ? RecordingTimingKind.Metered : RecordingTimingKind.Uncertain),
            section.Maatras.Count)).ToArray();
        _timedPasses = score.Passes.ToArray();
        int selected = RecordingRange.SelectedIndex;
        RecordingRange.ItemsSource = new[] { "Whole recording", "Notation selection" }.Concat(_timedPasses.Select(pass => pass.Name));
        RecordingRange.SelectedIndex = Math.Clamp(selected, 0, 1 + _timedPasses.Length);
    }

    private void InvalidateRecordingTiming()
    {
        if (_workspace.RecordingPath is null)
            return;

        RunRecordingAction(StopRecording);
        _sourceTiming = null;
        _recordingMidi = null;
    }

    private void ToggleRecordingPlayback()
    {
        if (_recordingTimer.IsEnabled)
        {
            RunRecordingAction(() =>
            {
                SetRecordingPosition(RecordingClock());
                StopRecording();
                StatusText.Text = "Playback paused.";
            });
        }
        else if (_canEdit && !_busy && CommitGrid())
        {
            RunRecordingAction(StartRecording);
        }
    }

    private (double From, double To) PlaybackBounds()
    {
        RecordingTimingMap timing = _sourceTiming!;
        int index = RecordingRange.SelectedIndex;
        ScorePass? phrase = index switch
        {
            1 => SelectedPhrase() ?? new ScorePass("Selected maatra", Math.Max(0, MaatraGrid.SelectedIndex), 1),
            >= 2 => _timedPasses[index - 2],
            _ => null
        };
        if (phrase is not null)
        {
            double stop = timing.SourceSeconds(phrase.StartMaatra + phrase.MaatraCount);
            if (RecordingMode.SelectedIndex != 0 && _sourceDuration is double duration)
                stop = Math.Min(stop, duration);
            return (timing.SourceSeconds(phrase.StartMaatra), stop);
        }

        return (0, RecordingMode.SelectedIndex == 0 ? timing.EndSeconds : _sourceDuration ?? timing.EndSeconds);
    }

    private void StartRecording()
    {
        EnsureRecordingTiming();
        RecordingTimingMap timing = _sourceTiming!;
        (double from, double to) = PlaybackBounds();
        if (to <= from)
            throw new InvalidDataException("Choose a passage within the recording.");

        bool useSource = RecordingMode.SelectedIndex != 0;
        bool useMidi = RecordingMode.SelectedIndex != 1;
        _editorSaTone.Dispose();
        _scoreOffset = 0;
        if (RecordingMode.SelectedIndex == 2)
        {
            if (!double.TryParse(RecordingOffset.Text, out double offset) || !double.IsFinite(offset) || Math.Abs(offset) > 1000)
                throw new InvalidDataException("Enter a score offset from -1000 to 1000 milliseconds.");
            _scoreOffset = offset / 1000;
        }

        _playFrom = _recordingPosition >= from && _recordingPosition < to ? _recordingPosition : from;
        _playTo = to;
        _lastAudioPosition = _playFrom;
        SetRecordingPosition(_playFrom);
        if (useMidi)
        {
            if (!int.TryParse(RecordingTranspose.Text, out int transpose) || transpose is < -12 or > 12)
                throw new InvalidDataException("Enter a score transposition from -12 to 12 semitones.");
            int cutoff = (int)RareCutoff.Value;
            if (_recordingMidi is null || cutoff != _midiCutoff || transpose != _midiTranspose)
            {
                CompositionScore score = BuildScore();
                ScorePass whole = new("Whole recording", 0, timing.MaatraCount);
                _recordingMidi = new RecordingMidiPlayback(MidiScoreExport.Render(score, whole,
                    score.RecordingSa!.Value + transpose, _tempo, rareCutoff: cutoff, sourceTiming: timing, auditionUnclearAsRests: true));
                _midiCutoff = cutoff;
                _midiTranspose = transpose;
            }

            if (MidiOut.NumberOfDevices == 0)
                throw new InvalidOperationException("Windows has no MIDI output device. Source-only playback is available.");

            _recordingOutput = new MidiOut(-1);
            _recordingAudition = new MidiAudition(_recordingOutput.Send);
            ApplyTrackVolumes();
        }
        if (useSource && RecordingSourceBox.SelectedItem is RecordingSource source)
        {
            int run = ++_audioRun;
            _recordingAudio = new RecordingAudioPlayback(source.Path, _playFrom, to, (float)RecordingVolume.Value,
                exception => Dispatcher.BeginInvoke(() =>
                {
                    if (run == _audioRun)
                        ReportRecordingError(exception);
                }));
        }

        ScoreTabs.SelectedIndex = 0;
        if (_recordingOutput is not null)
            _recordingMidi!.Seek(_playFrom + _scoreOffset - timing.StartSeconds, _recordingOutput.Send);
        _recordingAudio?.Play();
        _scoreClock.Restart();
        _recordingTimer.Start();
        PlayButton.Content = "⏸  _Pause";
        StatusText.Text = useSource && RecordingSourceBox.SelectedItem is RecordingSource recording
            ? $"Playing {recording.Label.ToLowerInvariant()}{(useMidi ? " with the score." : ".")}" : "Playing the score.";
    }

    private double RecordingClock()
    {
        if (_recordingAudio is null)
            return _playFrom + _scoreClock.Elapsed.TotalSeconds;

        // Some audio drivers reset their position counter when the last buffer drains.
        _lastAudioPosition = Math.Max(_lastAudioPosition, _recordingAudio.Position);
        return _lastAudioPosition;
    }

    private void RecordingTick(object? sender, EventArgs e)
    {
        RunRecordingAction(() =>
        {
            double position = Math.Min(RecordingClock(), _playTo);
            SetRecordingPosition(position);
            if (_recordingOutput is not null)
                _recordingMidi!.Advance(position + _scoreOffset - _sourceTiming!.StartSeconds, _recordingOutput.Send);

            if (position >= _playTo || _recordingAudio is { Playing: false })
            {
                StopRecording();
                if (RecordingLoop.IsChecked == true && position > _playFrom)
                {
                    SetRecordingPosition(PlaybackBounds().From);
                    StartRecording();
                }
                else
                    StatusText.Text = "Playback finished.";
            }
        });
    }

    private void StopRecording()
    {
        if (_workspace.RecordingPath is null)
            return;

        _recordingTimer.Stop();
        _scoreClock.Reset();
        _audioRun++;
        RecordingAudioPlayback? audio = _recordingAudio;
        _recordingAudio = null;

        MidiOut? output = _recordingOutput;
        _recordingOutput = null;
        _recordingAudition = null;
        try
        {
            audio?.Dispose();
            _editorSaTone.Dispose();
        }
        finally
        {
            PlayButton.Content = "▶  _Play";
            if (output is not null)
            {
                using (output)
                {
                    output.Reset();
                    output.Send(new PitchWheelChangeEvent(0, 1, 8192).GetAsShortMessage());
                }
            }
        }
    }

    private void RecordingMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!_recordingTimer.IsEnabled)
            return;

        RunRecordingAction(() =>
        {
            SetRecordingPosition(RecordingClock());
            StopRecording();
            StartRecording();
        });
    }

    private void RecordingVolume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        => RunRecordingAction(() => _recordingAudio?.SetVolume((float)e.NewValue));

    private void RecordingSeek_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingSeek || !_canEdit || _busy)
            return;

        RunRecordingAction(() =>
        {
            if (_seeking && _sourceTiming is not null)
                SetRecordingPosition(e.NewValue);
            else if (!_seeking)
                SeekRecording(e.NewValue);
        });
    }

    private void SeekSelection_Click(object sender, RoutedEventArgs e)
    {
        RunRecordingAction(() =>
        {
            EnsureRecordingTiming();
            int index = SelectedPhrase()?.StartMaatra ?? Math.Max(0, MaatraGrid.SelectedIndex);
            SeekRecording(_sourceTiming!.SourceSeconds(index));
        });
    }

    private void ResetRecording_Click(object sender, RoutedEventArgs e)
    {
        RunRecordingAction(() =>
        {
            EnsureRecordingTiming();
            SeekRecording(PlaybackBounds().From);
        });
    }

    private void SeekRecording(double seconds)
    {
        EnsureRecordingTiming();
        bool resume = _recordingTimer.IsEnabled;
        StopRecording();
        SetRecordingPosition(seconds);
        // Seeking to the end pauses there. Play restarts the range.
        if (resume && _recordingPosition < PlaybackBounds().To)
            StartRecording();
    }

    private void EditRecordingTiming_Click(object sender, RoutedEventArgs e)
    {
        if (!CommitGrid() || TaalBox.SelectedItem is not Taal taal)
            return;

        RunRecordingAction(() =>
        {
            if (_recordingTimer.IsEnabled)
                SetRecordingPosition(RecordingClock());
            StopRecording();
            EnsureRecordingTiming();
            RecordingTimingMap map = _sourceTiming!;
            int index = Math.Max(0, MaatraGrid.SelectedIndex);
            TranscriptionRow row = _rows[index];
            RecordingTimingWindow dialog = new(index, row.RecordingAnchors ?? [], _timingKinds[index], row.StartBeat,
                taal.MaatraCount, map.SourceSeconds(index), map.EndSeconds, _recordingPosition,
                edit => ApplyRecordingTiming(index, edit)) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                MarkEdited();
                UpdateBeats();
                EnsureRecordingTiming();
                SetRecordingPosition(_recordingPosition);
            }
        });
    }

    private string? ApplyRecordingTiming(int index, RecordingTimingEdit edit)
    {
        TranscriptionRow row = _rows[index];
        TranscriptionRow start = _rows.Take(index + 1).LastOrDefault(candidate => candidate.StartBeat.HasValue) ?? row;
        TranscriptionRow region = edit.Beat.HasValue ? row : start;
        (int? beat, double? end, RecordingTimingKind? kind, IReadOnlyList<RecordingAnchor>? anchors) =
            (row.StartBeat, _recordingEndSeconds, region.RecordingTiming, row.RecordingAnchors);

        if (_sourceDuration is double duration && edit.End > duration + 0.05)
            return "The source end is past the end of the original recording.";

        List<RecordingAnchor> updated = (anchors ?? []).Where(anchor => Math.Abs(anchor.Offset - edit.Offset) > 0.00000001).ToList();
        if (edit.Seconds is double seconds)
            updated.Add(new RecordingAnchor(edit.Offset, seconds));
        row.RecordingAnchors = updated.Count == 0 ? null : updated.OrderBy(anchor => anchor.Offset).ToArray();
        if (edit.Beat.HasValue)
            row.StartBeat = edit.Beat;
        region.RecordingTiming = edit.Kind;
        _recordingEndSeconds = edit.End;

        try
        {
            _ = RecordingTimingMap.Create(BuildScore());
            if (edit.Beat.HasValue && !ReferenceEquals(start, row))
                row.Rhythm = start.Rhythm?.WithSectionStart(index - _rows.IndexOf(start));
            ClearRhythmEvidence();
            return null;
        }
        catch (Exception exception) when (IsRecordingError(exception))
        {
            (row.StartBeat, _recordingEndSeconds, region.RecordingTiming, row.RecordingAnchors) = (beat, end, kind, anchors);
            return exception.Message;
        }
    }

    private void SetRecordingPosition(double seconds)
    {
        RecordingTimingMap timing = _sourceTiming!;
        double maximum = Math.Max(_sourceDuration ?? 0, timing.EndSeconds);
        _recordingPosition = Math.Clamp(seconds, 0, maximum);
        _updatingSeek = true;
        try
        {
            RecordingSeek.Maximum = maximum;
            RecordingSeek.Value = _recordingPosition;
        }
        finally
        {
            _updatingSeek = false;
        }
        RecordingTimeText.Text = $"{_recordingPosition:0.00} / {maximum:0.00} s";
        RefreshLeadContour();

        double cursor = _recordingPosition + (RecordingMode.SelectedIndex == 2 ? _scoreOffset : 0);
        if (cursor < timing.StartSeconds || cursor >= timing.EndSeconds)
        {
            SetRecordingHighlight(-1, null);
            RecordingRegionText.Text = "Outside the written score";
            return;
        }

        double maatra = timing.WrittenMaatra(cursor);
        int index = (int)maatra;
        double offset = maatra - index;
        int? active = null;
        IReadOnlyList<SwaraEvent> swaras = _timedMaatras[index].Swaras;
        for (int swara = 0; swara < swaras.Count; swara++)
        {
            MaatraFraction duration = swaras[swara].Duration;
            offset -= duration.Numerator / (double)duration.Denominator;
            if (offset < 0)
            {
                active = swara;
                break;
            }
        }
        SetRecordingHighlight(index, active);
        string rhythm = _rows[index].ActiveRhythm is { } chosen && _timingKinds[index] != RecordingTimingKind.Free
            ? $" · {chosen.Label()}" : string.Empty;
        RecordingRegionText.Text = $"Maatra {index + 1} · {_timingKinds[index]} timing{rhythm}";
    }

    private void SetRecordingHighlight(int index, int? swara)
    {
        if (index != _highlightedMaatra)
        {
            if (_highlightedMaatra >= 0 && _highlightedMaatra < _notationCells.Count)
                _notationCells[_highlightedMaatra].ClearValue(BorderBrushProperty);
            _highlightedMaatra = index;
            ShowRecordingMaatra();
        }

        (int, int)? position = swara is int active ? (index, active) : null;
        if (position != _playingPosition)
            HighlightPlayingSwara(position);
    }

    private void ShowRecordingMaatra()
    {
        if (_highlightedMaatra < 0 || _highlightedMaatra >= _notationCells.Count)
            return;
        Button cell = _notationCells[_highlightedMaatra];
        cell.SetResourceReference(BorderBrushProperty, "AccentBrush");
        if (cell.IsVisible)
            cell.BringIntoView();
    }

    private void RunRecordingAction(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (IsRecordingError(exception))
        {
            ReportRecordingError(exception);
        }
    }

    private void ReportRecordingError(Exception exception)
    {
        try
        {
            StopRecording();
        }
        catch (Exception cleanupError) when (IsRecordingError(cleanupError))
        {
            StatusText.Text = $"Could not finish closing the audio device. {cleanupError.Message}";
            return;
        }
        StatusText.Text = $"Recording playback: {exception.Message}";
    }

    private static bool IsRecordingError(Exception exception)
        => exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
            or FormatException or OverflowException or InvalidOperationException or COMException or NAudio.MmException;

    #endregion
}

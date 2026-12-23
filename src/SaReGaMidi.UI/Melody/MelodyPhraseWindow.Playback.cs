using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using NAudio.Midi;
using NAudio.Wave;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public partial class MelodyPhraseWindow
{
    private readonly string _audioPath;
    private readonly Func<IWavePlayer>? _createOutput;
    private readonly Action<int>? _sendMidiOverride;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _midiClock = new();
    private RecordingAudioPlayback? _audio;
    private MidiOut? _midiOutput;
    private Action<int>? _sendMidi;
    private RecordingMidiPlayback? _midi;
    private CompositionScore? _midiScore;
    private double _midiStart;
    private int _generation;

    private void Seek(double time)
    {
        bool resume = _clock.IsEnabled;
        StopAudio();
        SetCursor(time);
        if (resume && _cursor < _to - TimeTolerance)
            StartAudio(_cursor);
    }

    private double AuditionPosition() => _audio?.Position ?? (_midiStart + _midiClock.Elapsed.TotalSeconds);

    private void RestartAudition()
    {
        if (_clock.IsEnabled)
            Seek(AuditionPosition());
    }

    private void SetCursor(double time)
    {
        _cursor = Math.Clamp(time, _from, _to);
        _settingCursor = true;
        PhraseSeek.Value = _cursor;
        _settingCursor = false;
        CursorLabel.Text = $"{_cursor:0.00} s";
        _playhead.X1 = _playhead.X2 = X(_cursor);
    }

    private void PlayPhrase_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_clock.IsEnabled)
            {
                SetCursor(AuditionPosition());
                StopAudio();
            }
            else
                StartAudio(_cursor >= _to - TimeTolerance ? _from : _cursor);
        }
        catch (Exception error) when (IsPlaybackError(error))
        {
            PlaybackFailed(error);
        }
    }

    private void StartAudio(double time)
    {
        try
        {
            if (HearRecording.IsChecked == true)
            {
                int generation = ++_generation;
                _audio = new RecordingAudioPlayback(_audioPath, time, _to, .8f, error => Dispatcher.BeginInvoke(() =>
                {
                    if (generation == _generation)
                        PlaybackFailed(error);
                }), _createOutput);
                _audio.Play();
            }
            else
                StartMidi(time);

            SetCursor(time);
            _clock.Start();
            ReviewStatus.Text = "";
            PlayPhraseButton.Content = "Ⅱ  _Pause phrase";
        }
        catch (Exception error) when (IsPlaybackError(error))
        {
            PlaybackFailed(error);
        }
    }

    private void StartMidi(double time)
    {
        CompositionScore score = VisibleReview.Score;
        RecordingTimingMap timing = _review.Timing;
        if (!ReferenceEquals(_midiScore, score))
        {
            ScorePass whole = new("Recording", 0, timing.MaatraCount);
            _midi = new RecordingMidiPlayback(MidiScoreExport.Render(score with { HasRecordingStems = false, HasDrone = false },
                whole, score.RecordingSa!.Value, score.RecordingTempo ?? 90, sourceTiming: timing, auditionUnclearAsRests: true));
            _midiScore = score;
        }

        if (_sendMidiOverride is null)
        {
            if (MidiOut.NumberOfDevices == 0)
                throw new InvalidOperationException("Windows has no MIDI output device. Choose Recording to hear the source.");

            _midiOutput = new MidiOut(-1);
        }
        _sendMidi = _sendMidiOverride ?? _midiOutput!.Send;
        new MidiAudition(_sendMidi).SetAudible(1, true);
        double elapsed = time - timing.StartSeconds;
        _midi!.Seek(elapsed, _sendMidi);
        _midi.Advance(elapsed, _sendMidi);
        _midiStart = time;
        _midiClock.Restart();
    }

    internal void UpdateAudition()
    {
        if (!_clock.IsEnabled || PhraseSeek.IsMouseCaptureWithin)
            return;

        try
        {
            double time = AuditionPosition();
            if (_audio?.Playing != false && time < _to)
            {
                if (_sendMidi is { } send)
                    _midi!.Advance(time - _review.Timing.StartSeconds, send);
                SetCursor(time);
                return;
            }
            StopAudio();
            if (LoopPhraseBox.IsChecked == true)
                StartAudio(_from);
            else
                SetCursor(_to);
        }
        catch (Exception error) when (IsPlaybackError(error))
        {
            PlaybackFailed(error);
        }
    }

    private void StopAudio()
    {
        _clock.Stop();
        _generation++;
        RecordingAudioPlayback? audio = _audio;
        _audio = null;
        audio?.Dispose();
        _midiClock.Reset();
        Action<int>? send = _sendMidi;
        _sendMidi = null;
        MidiOut? output = _midiOutput;
        _midiOutput = null;
        try
        {
            send?.Invoke(0x78B0);   // All Sound Off on the melody channel.
            send?.Invoke(0x4000E0); // Reset pitch bend.
        }
        catch (NAudio.MmException)
        {
            // The MIDI output may have been disconnected during playback.
        }
        finally
        {
            output?.Dispose();
        }
        PlayPhraseButton.Content = "▶  P_lay phrase";
    }

    private void PlaybackFailed(Exception error)
    {
        StopAudio();
        ReviewStatus.Text = $"Could not play this phrase. {error.Message}";
    }

    private static bool IsPlaybackError(Exception error) => error is IOException or ArgumentException
        or InvalidOperationException or UnauthorizedAccessException or COMException or NAudio.MmException;

    protected override void OnClosed(EventArgs e)
    {
        StopAudio();
        base.OnClosed(e);
    }
}

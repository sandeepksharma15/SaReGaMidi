using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SaReGaMidi.UI;

public partial class RecordingPreview : UserControl
{
    public static readonly DependencyProperty PlotHeightProperty = DependencyProperty.Register(nameof(PlotHeight),
        typeof(double), typeof(RecordingPreview), new PropertyMetadata(142d));

    public double PlotHeight
    {
        get => (double)GetValue(PlotHeightProperty);
        set => SetValue(PlotHeightProperty, value);
    }

    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private CancellationTokenSource? _waveformLoad;
    private MediaPlayer? _player;
    private string? _path;
    private TimeSpan _duration;
    private bool _playing;
    private bool _opened;
    private bool _updatingPosition;
    private bool _precisePosition;
    private StemPlayback? _stemPlayback;
    private StemChannels _channel;

    public RecordingPreview()
    {
        InitializeComponent();
        _clock.Tick += (_, _) =>
        {
            if (_player is not null && !PositionSlider.IsMouseCaptureWithin)
                SetPosition(_player.Position.TotalSeconds);
        };
        ShowMessage("Choose a recording to see its waveform.");
    }

    internal void SharePlayback(StemPlayback playback, StemChannels channel)
    {
        if (_stemPlayback is not null)
            _stemPlayback.Changed -= SharedPlayback_Changed;
        _stemPlayback = playback;
        _channel = channel;
        playback.Changed += SharedPlayback_Changed;
        if (channel != StemChannels.Recording)
        {
            StopButton.Content = "_Stop all";
            AutomationProperties.SetName(StopButton, "Stop all stems");
        }
    }

    private void SharedPlayback_Changed(object? sender, EventArgs e) => UpdateSharedPosition();

    internal async Task SetSourceAsync(string path, TimeSpan duration)
    {
        ClearSource();
        _path = path;
        _duration = duration;
        TotalLabel.Text = FormatTime(duration);
        PositionSlider.Maximum = Math.Max(0, duration.TotalSeconds);
        PositionSlider.IsEnabled = PlayButton.IsEnabled = duration > TimeSpan.Zero;
        Plot.Cursor = PlayButton.IsEnabled ? Cursors.Hand : Cursors.Arrow;
        UpdateSharedPosition();
        ShowMessage("Reading the recording waveform…");

        using CancellationTokenSource cancellation = new();
        _waveformLoad = cancellation;
        try
        {
            float[] peaks = await Task.Run(() => RecordingWaveform.Read(path, cancellation.Token), cancellation.Token);
            if (_waveformLoad == cancellation)
            {
                Plot.Peaks = peaks;
                ShowMessage(string.Empty);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsAudioError(error))
        {
            if (_waveformLoad == cancellation)
                ShowMessage($"Could not read the waveform. {error.Message}");
        }
        finally
        {
            if (_waveformLoad == cancellation)
                _waveformLoad = null;
        }
    }

    internal void ClearSource()
    {
        _waveformLoad?.Cancel();
        _waveformLoad = null;
        Stop();
        _path = null;
        _duration = TimeSpan.Zero;
        Plot.Peaks = null;
        Plot.Cursor = Cursors.Arrow;
        TotalLabel.Text = "0:00";
        PositionSlider.IsEnabled = PlayButton.IsEnabled = false;
        ShowMessage("Choose a recording to see its waveform.");
    }

    internal void Stop()
    {
        ClosePlayer();
        SetPosition(0);
    }

    internal double CursorSeconds
    {
        get => PositionSlider.Value;
        set => PositionSlider.Value = value;
    }

    internal void EnablePreciseSeeking()
    {
        _precisePosition = true;
        PositionSlider.SmallChange = .01;
        UpdatePositionDisplay(PositionSlider.Value);
    }

    internal void PausePlayback()
    {
        if (!_playing)
            return;

        try
        {
            if (_opened && _player is not null)
            {
                _player.Pause();
                SetPosition(_player.Position.TotalSeconds);
            }
            _clock.Stop();
            SetPlaying(false);
        }
        catch (Exception error) when (IsAudioError(error))
        {
            PlaybackFailed(error);
        }
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (_path is null || _duration <= TimeSpan.Zero)
            return;

        try
        {
            if (_stemPlayback is { } playback)
            {
                playback.Toggle(_channel);
                return;
            }
            if (_playing)
            {
                PausePlayback();
                return;
            }

            if (PositionSlider.Value >= _duration.TotalSeconds)
                SetPosition(0);

            SetPlaying(true);
            if (_player is null)
            {
                MediaPlayer player = new();
                _player = player;
                player.MediaOpened += (_, _) => MediaOpened(player);
                player.MediaEnded += (_, _) =>
                {
                    if (_player != player)
                        return;
                    ClosePlayer();
                    SetPosition(_duration.TotalSeconds);
                };
                player.MediaFailed += (_, args) =>
                {
                    if (_player == player)
                        PlaybackFailed(args.ErrorException);
                };
                player.Open(new Uri(_path));
            }
            else if (_opened)
            {
                PlayFromCursor(_player);
            }
        }
        catch (Exception error) when (IsAudioError(error))
        {
            PlaybackFailed(error);
        }
    }

    private void MediaOpened(MediaPlayer player)
    {
        if (_player != player)
            return;

        _opened = true;
        try
        {
            if (_playing)
                PlayFromCursor(player);
        }
        catch (Exception error) when (IsAudioError(error))
        {
            PlaybackFailed(error);
        }
    }

    private void PlayFromCursor(MediaPlayer player)
    {
        player.Position = TimeSpan.FromSeconds(PositionSlider.Value);
        player.Play();
        _clock.Start();
        if (Plot.Peaks is not null)
            ShowMessage(string.Empty);
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_stemPlayback is { } playback)
            playback.Stop();
        else
            Stop();
    }

    private void SeekWaveform_Click(object sender, MouseButtonEventArgs e)
    {
        if (!PositionSlider.IsEnabled || Plot.ActualWidth <= 0)
            return;

        double fraction = Math.Clamp(e.GetPosition(Plot).X / Plot.ActualWidth, 0, 1);
        PositionSlider.Value = fraction * _duration.TotalSeconds;
        PositionSlider.Focus();
    }

    private void Position_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingPosition)
            return;

        UpdatePositionDisplay(e.NewValue);
        try
        {
            if (_stemPlayback is { } playback)
            {
                if (!PositionSlider.IsMouseCaptureWithin)
                    playback.Seek(e.NewValue);
            }
            else if (_opened && _player is not null)
                _player.Position = TimeSpan.FromSeconds(e.NewValue);
        }
        catch (Exception error) when (IsAudioError(error))
        {
            PlaybackFailed(error);
        }
    }

    private void PositionDrag_Completed(object sender, DragCompletedEventArgs e)
    {
        if (_stemPlayback is not { } playback || e.Canceled)
            return;

        try
        {
            playback.Seek(PositionSlider.Value);
        }
        catch (Exception error) when (IsAudioError(error))
        {
            PlaybackFailed(error);
        }
    }

    private void SetPosition(double seconds)
    {
        _updatingPosition = true;
        PositionSlider.Value = seconds;
        _updatingPosition = false;
        UpdatePositionDisplay(PositionSlider.Value);
    }

    private void UpdateSharedPosition()
    {
        if (_stemPlayback is not { } playback || _path is null)
            return;

        SetPlaying(playback.IsPlaying(_channel));
        if (!PositionSlider.IsMouseCaptureWithin)
            SetPosition(playback.Position);
    }

    private void UpdatePositionDisplay(double seconds)
    {
        Plot.Progress = _duration > TimeSpan.Zero ? seconds / _duration.TotalSeconds : 0;
        TimeSpan time = TimeSpan.FromSeconds(seconds);
        PositionLabel.Text = _precisePosition ? time.ToString(@"m\:ss\.ff") : FormatTime(time);
        StopButton.IsEnabled = _playing || seconds > 0;
    }

    private void ClosePlayer()
    {
        _clock.Stop();
        MediaPlayer? player = _player;
        _player = null;
        _opened = false;
        player?.Close();
        SetPlaying(false);
    }

    private void PlaybackFailed(Exception error)
    {
        ClosePlayer();
        ShowMessage($"Could not play this recording. {error.Message}");
    }

    private void SetPlaying(bool playing)
    {
        _playing = playing;
        PlayButton.Content = playing ? "Ⅱ  _Pause" : "▶  _Play";
        StopButton.IsEnabled = playing || PositionSlider.Value > 0;
    }

    private void ShowMessage(string message)
    {
        PreviewMessage.Text = message;
        PreviewMessage.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal static string FormatTime(TimeSpan time) => time.TotalHours >= 1
        ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    private static bool IsAudioError(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or COMException or InvalidOperationException or NotSupportedException
        or ArgumentException or FormatException or Win32Exception or NAudio.MmException;
}

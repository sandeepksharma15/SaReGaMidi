using System;
using System.Collections.Generic;
using System.Windows.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SaReGaMidi.UI;

internal sealed class StemPlayback
{
    private StemMix _mix;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private readonly Func<IWavePlayer> _createOutput;
    private IWavePlayer? _output;
    private StemChannels _active;
    private bool _accompaniment;
    private int _origin;

    internal StemPlayback(Func<IWavePlayer>? createOutput = null, WaveFormat? format = null)
    {
        _mix = new StemMix(format);
        _createOutput = createOutput ?? (() => new WaveOut { BufferMilliseconds = 40, NumberOfBuffers = 3 });
        _clock.Tick += (_, _) =>
        {
            try
            {
                RaiseChanged();
            }
            catch (NAudio.MmException error)
            {
                Stop();
                Failed?.Invoke(error);
            }
        };
    }

    internal event EventHandler? Changed;
    internal event Action<Exception>? Failed;

    internal double Duration => _mix.Frames / (double)_mix.WaveFormat.SampleRate;

    internal double Position { get; private set; }

    private int AudibleFrame => _output is { } output
        ? Math.Min(_mix.Frames, _origin + (int)(((IWavePosition)output).GetPosition() / output.OutputWaveFormat.BlockAlign))
        : _origin;

    internal bool IsPlaying(StemChannels channel) => channel == StemChannels.Accompaniment
        ? _accompaniment
        : (_active & channel) != 0 && (!_accompaniment || (channel & StemChannels.Accompaniment) == 0);

    internal void SetSources(IEnumerable<(StemChannels Channel, string Path)> sources)
    {
        _mix.SetSources(sources);
        RaiseChanged();
    }

    internal void Toggle(StemChannels channel)
    {
        bool wasPlaying = IsPlaying(channel);
        if (channel == StemChannels.Accompaniment)
        {
            _accompaniment = !wasPlaying;
            _active &= ~StemChannels.Accompaniment;
            if (_accompaniment)
                _active |= StemChannels.Accompaniment;
        }
        else
        {
            if (_accompaniment && (channel & StemChannels.Accompaniment) != 0)
            {
                _accompaniment = false;
                _active &= ~StemChannels.Accompaniment;
            }
            _active ^= channel;
        }

        UpdateOutput();
    }

    internal void Seek(double seconds)
    {
        if (_output is not null)
            CloseOutput();

        _origin = Math.Clamp((int)Math.Round(seconds * _mix.WaveFormat.SampleRate), 0, _mix.Frames);
        if (_origin == _mix.Frames)
        {
            _accompaniment = false;
            _active = StemChannels.None;
        }
        UpdateOutput();
    }

    internal void Stop()
    {
        CloseOutput();
        _active = StemChannels.None;
        _accompaniment = false;
        _origin = 0;
        RaiseChanged();
    }

    internal void Clear()
    {
        Stop();
        _mix.Dispose();
        _mix = new StemMix(_mix.WaveFormat);
    }

    private void UpdateOutput()
    {
        if (_active == StemChannels.None)
        {
            _origin = AudibleFrame;
            CloseOutput();
        }
        else
        {
            _mix.Select(_active);
            if (_output is null)
            {
                if (_origin >= _mix.Frames)
                    _origin = 0;
                StartOutput();
            }
        }
        RaiseChanged();
    }

    private void StartOutput()
    {
        _mix.Seek(_origin);
        IWavePlayer output = _createOutput();
        _output = output;
        try
        {
            output.PlaybackStopped += (_, args) => _clock.Dispatcher.InvokeAsync(() =>
            {
                if (_output != output)
                    return;
                bool ended = args.Exception is null;
                Stop();
                if (ended)
                {
                    _origin = _mix.Frames;
                    RaiseChanged();
                }
                else
                    Failed?.Invoke(args.Exception!);
            });
            output.Init(new SampleToWaveProvider16(_mix));
            output.Play();
            _clock.Start();
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private void CloseOutput()
    {
        _clock.Stop();
        IWavePlayer? output = _output;
        _output = null;
        output?.Dispose();
    }

    private void RaiseChanged()
    {
        Position = AudibleFrame / (double)_mix.WaveFormat.SampleRate;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

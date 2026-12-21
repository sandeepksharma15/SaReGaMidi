using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NAudio.MediaFoundation;
using NAudio.Wave;
using SaReGaMidi.Music.Audio;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

internal sealed record RecordingInput(TimeSpan Duration, int Channels, int SampleRate, long Bytes);
internal sealed record RecordingProgress(int Stage, string Detail, RecordingStem? CompletedStem = null);

internal delegate float[] RecordingDecoder(string path, int sampleRate, int channels, int limit, CancellationToken token);
internal delegate float[] RecordingSeparator(float[] input, string modelPath, RecordingStem stem, CancellationToken token,
    Action<int, int>? reportWindow, Action? beforeWindow);

internal sealed class RecordingAnalysisJob(string input, string cache, string? modelFolder,
    RecordingDecoder? decoder = null, RecordingSeparator? separator = null) : IDisposable
{
    private readonly ManualResetEventSlim _resume = new(true);
    private readonly RecordingDecoder _decode = decoder ?? RecordingAudio.Decode;
    private readonly RecordingSeparator _separate = separator ?? DemucsSeparation.Extract;
    private float[]? _pulse;
    private float[]? _stereo;
    private CompositionScore? _draft;

    internal string CachedSource => Path.Combine(cache, "original", Path.GetFileName(input));
    internal bool IsMixed => modelFolder is not null;
    internal string StemPath(RecordingStem stem) => Path.Combine(cache, $"{DemucsSeparation.StemName(stem)}.wav");
    internal void SetPaused(bool paused)
    {
        if (paused)
            _resume.Reset();
        else
            _resume.Set();
    }

    public void Dispose() => _resume.Dispose();

    internal static RecordingInput Inspect(string path)
    {
        MediaFoundationApi.Startup();
        using MediaFoundationReader reader = new(path);
        return new RecordingInput(reader.TotalTime, reader.WaveFormat.Channels, reader.WaveFormat.SampleRate, new FileInfo(path).Length);
    }

    internal async Task<CompositionScore> RunAsync(IProgress<RecordingProgress> progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CachedSource)!);
        progress.Report(new RecordingProgress(0, "Preparing a local copy of the recording."));
        if (!File.Exists(CachedSource))
            await CopyAtomicAsync(input, CachedSource, cancellationToken).ConfigureAwait(false);

        return await Task.Run(() => Analyze(progress, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private CompositionScore Analyze(IProgress<RecordingProgress> progress, CancellationToken token)
    {
        if (_draft is not null)
            return _draft;

        int limit = IsMixed ? 10 : 30;
        _pulse ??= _decode(CachedSource, RecordingTranscription.SampleRate, 1, limit, token);
        Dictionary<RecordingStem, float[]>? parts = null;
        float[] melody = _pulse;
        if (modelFolder is not null)
        {
            _stereo ??= _decode(CachedSource, DemucsSeparation.SampleRate, 2, limit, token);
            int number = 0;
            foreach (RecordingStem stem in Enum.GetValues<RecordingStem>())
            {
                _resume.Wait(token);
                string path = StemPath(stem);
                string name = DemucsSeparation.StemName(stem);
                number++;
                if (!File.Exists(path))
                {
                    int stemNumber = number;
                    progress.Report(new RecordingProgress(1, $"Stem {stemNumber} of 4 · {name}"));
                    float[] samples = _separate(_stereo, DemucsSeparation.ModelPath(modelFolder, stem), stem, token,
                        (done, total) => progress.Report(new RecordingProgress(1, $"Stem {stemNumber} of 4 · {name} · {done} of {total} windows")),
                        () => _resume.Wait(token));
                    WriteStem(path, samples, token);
                }

                progress.Report(new RecordingProgress(1, $"{number} of 4 stems saved locally.", stem));
            }

            _resume.Wait(token);
            progress.Report(new RecordingProgress(2, "Reading completed stems and building the musical draft."));
            parts = [];
            foreach (RecordingStem stem in Enum.GetValues<RecordingStem>())
            {
                float[] samples = _decode(StemPath(stem), RecordingTranscription.SampleRate, 1, limit, token);
                if (stem == RecordingStem.Vocals)
                    melody = samples;
                else
                    parts.Add(stem, samples);
            }
        }
        else
        {
            progress.Report(new RecordingProgress(2, "Estimating pulse and melody from the isolated recording."));
        }

        _draft = RecordingTranscription.Create(melody, Path.GetFileNameWithoutExtension(input), token,
            IsMixed ? _pulse : null, parts);
        _stereo = null;
        _pulse = null;
        return _draft;
    }

    internal Task<CompositionWorkspace> SaveAsync(string workFolder, CompositionScore reviewed, CancellationToken cancellationToken)
        => CompositionWorkspace.ImportRecordingAsync(workFolder, CachedSource, (destination, token) =>
        {
            if (IsMixed)
            {
                foreach (RecordingStem stem in Enum.GetValues<RecordingStem>())
                {
                    string source = StemPath(stem);
                    string target = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetFileName(source));
                    CopyAtomicAsync(source, target, token).GetAwaiter().GetResult();
                }
            }
            return reviewed;
        }, cancellationToken);

    private static void WriteStem(string path, float[] samples, CancellationToken token)
    {
        PublishFile(path, temporary =>
        {
            using WaveFileWriter writer = new(temporary, WaveFormat.CreateIeeeFloatWaveFormat(DemucsSeparation.SampleRate, 1));
            for (int offset = 0; offset < samples.Length; offset += 8192)
            {
                token.ThrowIfCancellationRequested();
                writer.WriteSamples(samples, offset, Math.Min(8192, samples.Length - offset));
            }
        }, token);
    }

    private static void PublishFile(string path, Action<string> write, CancellationToken token)
    {
        string temporary = path + ".part";
        try
        {
            write(temporary);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static async Task CopyAtomicAsync(string source, string target, CancellationToken token)
    {
        string temporary = target + ".part";
        try
        {
            await using (FileStream input = File.OpenRead(source))
            await using (FileStream output = File.Create(temporary))
                await input.CopyToAsync(output, token).ConfigureAwait(false);

            token.ThrowIfCancellationRequested();
            File.Move(temporary, target);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

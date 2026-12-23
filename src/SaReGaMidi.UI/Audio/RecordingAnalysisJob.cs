using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NAudio.MediaFoundation;
using NAudio.Wave;
using SaReGaMidi.Music.Audio;
using SaReGaMidi.Music.Rhythm;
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
    private float[]? _drums;
    private float[]? _stereo;
    private bool _separated;
    private RecordingLead? _analysisLead;
    private CompositionScore? _analysisTiming;
    private CompositionScore? _draft;
    private CompositionScore? _originalDraft;
    private (int Sa, double Cents)? _droneReference;
    private CompositionScore? _droneDraft;
    private string? _droneFolder;
    private string? _tablaFolder;
    private int _tablaAttacks;
    private bool _useTablaRecovery;
    private bool _usePreparedSource;

    internal string CachedSource => Path.Combine(cache, "original", Path.GetFileName(input));
    internal string PreparationBefore => Path.Combine(cache, "preparation-before.wav");
    internal RecordingQuality? Quality { get; private set; }
    internal string? CleanupPreview { get; private set; }
    internal RecordingCleanup? PreviewCleanupOptions { get; private set; }
    private string AnalysisSource => _usePreparedSource ? CleanupPreview! : CachedSource;
    internal bool IsMixed => modelFolder is not null;
    internal string StemPath(RecordingStem stem) => Path.Combine(cache, $"{DemucsSeparation.StemName(stem)}.wav");
    internal string ComparisonStemPath(RecordingStem stem, bool recovered) =>
        recovered && _tablaFolder is not null && stem != RecordingStem.Vocals
            ? Path.Combine(_tablaFolder, Path.GetFileName(StemPath(stem))) : StemPath(stem);
    internal string ActiveStemPath(RecordingStem stem) => ComparisonStemPath(stem, _useTablaRecovery);
    internal string? DerivedStemPath(string name) => _droneFolder is null ? null : Path.Combine(_droneFolder, name);

    internal void UseTablaRecovery(bool enabled)
    {
        if (enabled && _tablaFolder is null)
            throw new InvalidOperationException("Run selective tabla recovery before using the recovered stems.");
        if (_useTablaRecovery == enabled)
            return;

        _useTablaRecovery = enabled;
        _drums = null;
        _originalDraft = _draft = _droneDraft = null;
        _droneReference = null;
        RecordingBassSplit.Discard(_droneFolder);
        _droneFolder = null;
    }

    internal Task<int> RecoverTablaAsync(IProgress<RecordingProgress> progress, CancellationToken token)
        => Task.Run(() =>
        {
            if (!_separated)
                throw new InvalidOperationException("Complete Demucs separation before recovering tabla.");
            if (_tablaFolder is not null)
                return _tablaAttacks;

            string folder = Path.Combine(cache, $"tabla-{Guid.NewGuid():N}");
            Directory.CreateDirectory(folder);
            try
            {
                int attacks = TablaRecovery.Write(StemPath, folder, progress, token);
                token.ThrowIfCancellationRequested();
                _tablaFolder = folder;
                _tablaAttacks = attacks;
                return attacks;
            }
            finally
            {
                if (_tablaFolder != folder)
                    Directory.Delete(folder, recursive: true);
            }
        }, token);

    internal Task<CompositionScore> SelectLeadAsync(CompositionScore score, RecordingLead lead, CancellationToken token)
        => Task.Run(() =>
        {
            string path = lead switch
            {
                RecordingLead.Vocals when IsMixed => ActiveStemPath(RecordingStem.Vocals),
                RecordingLead.Other when IsMixed => ActiveStemPath(RecordingStem.Other),
                RecordingLead.Original => AnalysisSource,
                _ => throw new ArgumentException("That lead is unavailable for this recording.", nameof(lead))
            };
            float[] audio = _decode(path, RecordingTranscription.SampleRate, 1, IsMixed ? 10 : 30, token);
            return RecordingTranscription.ReplaceLead(score, audio, lead, useSuggestedSa: true, cancellationToken: token);
        }, token);

    internal static string ResolveLeadPath(string original, RecordingLead lead) => lead switch
    {
        RecordingLead.Vocals => Path.Combine(Path.GetDirectoryName(original)!, "vocals.wav"),
        RecordingLead.Other => Path.Combine(Path.GetDirectoryName(original)!, "other.wav"),
        _ => SavedPreparedPath(original) ?? original
    };

    internal static string? SavedPreparedPath(string original)
    {
        string path = Path.Combine(Path.GetDirectoryName(original)!, RecordingPreparation.PreparedFile);
        return File.Exists(path) ? path : null;
    }

    internal async Task CheckPreparationAsync(int channels, IProgress<RecordingProgress> progress, CancellationToken token)
    {
        if (Quality is not null)
            return;

        await PrepareAsync(progress, token).ConfigureAwait(false);
        progress.Report(new RecordingProgress(0, "Checking levels, channels and possible hum."));
        Quality = await Task.Run(() => RecordingPreparation.Check(CachedSource, PreparationBefore,
            RecordingPreparation.PreviewFormat(channels), IsMixed ? 10 : 30, token), token).ConfigureAwait(false);
    }

    internal Task PreviewCleanupAsync(int channels, RecordingCleanup options, CancellationToken token)
        => Task.Run(() =>
        {
            RecordingQuality quality = Quality ?? throw new InvalidOperationException("Check the recording before preparing cleanup.");
            if (PreviewCleanupOptions == options)
                return;

            string path = Path.Combine(cache, $"preparation-{Guid.NewGuid():N}.wav");
            RecordingPreparation.Clean(PreparationBefore, path, RecordingPreparation.PreviewFormat(channels), quality, options, token);
            string? previous = CleanupPreview;
            CleanupPreview = path;
            PreviewCleanupOptions = options;
            if (previous is not null)
            {
                try
                {
                    File.Delete(previous);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // A waveform reader may still be closing. The studio cache owns the file.
                }
            }
        }, token);

    internal void ChoosePreparedSource(bool useCleanup)
    {
        if (useCleanup && CleanupPreview is null)
            throw new InvalidOperationException("Preview the cleanup before using it for processing.");
        if (_separated || _analysisLead is not null)
            throw new InvalidOperationException("Choose the preparation before processing the recording.");

        _usePreparedSource = useCleanup;
    }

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
        await PrepareAsync(progress, cancellationToken).ConfigureAwait(false);
        await SeparateAsync(progress, cancellationToken).ConfigureAwait(false);
        return await AnalyzePreparedAsync(IsMixed ? RecordingLead.Vocals : RecordingLead.Original, progress, cancellationToken)
            .ConfigureAwait(false);
    }

    internal async Task PrepareAsync(IProgress<RecordingProgress> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(CachedSource)!);
        progress.Report(new RecordingProgress(0, "Preparing a local copy of the recording."));
        if (!File.Exists(CachedSource))
            await CopyAtomicAsync(input, CachedSource, cancellationToken).ConfigureAwait(false);
    }

    internal Task SeparateAsync(IProgress<RecordingProgress> progress, CancellationToken token)
        => Task.Run(() => Separate(progress, token), token);

    private void Separate(IProgress<RecordingProgress> progress, CancellationToken token)
    {
        RequirePrepared();
        if (modelFolder is null || _separated)
            return;

        _stereo ??= _decode(AnalysisSource, DemucsSeparation.SampleRate, 2, 10, token);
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
                RecordingAudio.WriteStem(path, samples, token);
            }

            progress.Report(new RecordingProgress(1, $"{number} of 4 stems saved locally.", stem));
        }

        _stereo = null;
        _separated = true;
    }

    internal Task<CompositionScore> AnalyzeTimingAsync(IProgress<RecordingProgress> progress, CancellationToken token)
        => Task.Run(() => AnalyzeTiming(progress, token), token);

    internal Task<CompositionScore> RefreshTimingRhythmAsync(CompositionScore timing, CancellationToken token)
        => Task.Run(() => AnalyzeRhythm(timing, token), token);

    private CompositionScore AnalyzeTiming(IProgress<RecordingProgress> progress, CancellationToken token)
    {
        RequireSeparation();
        progress.Report(new RecordingProgress(2, "Detecting local tempo regions."));
        CompositionScore timing = RecordingTempoAnalysis.Detect(ReadPulse(token), Path.GetFileNameWithoutExtension(input), token);
        progress.Report(new RecordingProgress(2, "Checking accents for taal and meter."));
        return AnalyzeRhythm(timing, token);
    }

    private CompositionScore AnalyzeRhythm(CompositionScore timing, CancellationToken token) =>
        RecordingRhythmAnalysis.Analyze(timing, IsMixed ? ReadDrums(token) : ReadPulse(token),
            IsMixed ? RhythmEvidenceSource.Drums : RhythmEvidenceSource.Original, token, onlyMissing: true);

    private float[] ReadPulse(CancellationToken token) =>
        _pulse ??= _decode(AnalysisSource, RecordingTranscription.SampleRate, 1, IsMixed ? 10 : 30, token);

    private float[] ReadDrums(CancellationToken token) =>
        _drums ??= _decode(ActiveStemPath(RecordingStem.Drums), RecordingTranscription.SampleRate, 1, 10, token);

    internal Task<CompositionScore> AnalyzePreparedAsync(RecordingLead lead, IProgress<RecordingProgress> progress,
        CancellationToken token, CompositionScore? timing = null)
        => Task.Run(() => Analyze(lead, progress, token, timing), token);

    private void RequireSeparation()
    {
        RequirePrepared();
        if (IsMixed && !_separated)
            throw new InvalidOperationException("Complete source separation before starting musical analysis.");
    }

    private CompositionScore Analyze(RecordingLead lead, IProgress<RecordingProgress> progress, CancellationToken token,
        CompositionScore? timing)
    {
        RequireSeparation();
        if (!Enum.IsDefined(lead) || !IsMixed && lead != RecordingLead.Original)
            throw new ArgumentException("That lead is unavailable for this recording.", nameof(lead));

        if (_analysisLead != lead || _analysisTiming != timing)
        {
            _analysisLead = lead;
            _analysisTiming = timing;
            _originalDraft = _draft = null;
            _droneReference = null;
        }
        if (_draft is not null)
            return _draft;

        int limit = IsMixed ? 10 : 30;
        timing ??= AnalyzeTiming(progress, token);
        Dictionary<RecordingStem, float[]>? parts = null;
        float[] melody = lead == RecordingLead.Original ? ReadPulse(token) : [];
        if (IsMixed)
        {
            progress.Report(new RecordingProgress(3, "Reading completed stems and transcribing them on the reviewed timing."));
            parts = [];
            foreach (RecordingStem stem in Enum.GetValues<RecordingStem>())
            {
                if (stem == RecordingStem.Vocals && lead != RecordingLead.Vocals)
                    continue;
                float[] samples = stem == RecordingStem.Drums ? ReadDrums(token)
                    : _decode(ActiveStemPath(stem), RecordingTranscription.SampleRate, 1, limit, token);
                if (lead == RecordingLead.Vocals && stem == RecordingStem.Vocals
                    || lead == RecordingLead.Other && stem == RecordingStem.Other)
                    melody = samples;
                if (stem != RecordingStem.Vocals)
                    parts.Add(stem, samples);
            }
        }
        else
        {
            progress.Report(new RecordingProgress(3, "Transcribing melody on the reviewed timing."));
        }

        _originalDraft ??= RecordingTranscription.CreateOnTiming(timing, melody, token, parts, lead);
        CompositionScore draft = _originalDraft;
        _draft = parts is not null && draft.LeadEvidence?.SuggestedSa is not null
            ? ReviewDrone(draft, split: true, token, parts[RecordingStem.Bass])
            : draft;
        _pulse = null;
        _drums = null;
        return _draft;
    }

    private void RequirePrepared()
    {
        if (!File.Exists(CachedSource))
            throw new InvalidOperationException("Prepare a local copy of the recording first.");
    }

    internal Task<CompositionScore> ReviewDroneAsync(CompositionScore score, bool split, CancellationToken token)
        => Task.Run(() => ReviewDrone(score, split, token), token);

    private CompositionScore ReviewDrone(CompositionScore score, bool split, CancellationToken token, float[]? decoded = null)
    {
        if (!IsMixed || _originalDraft is null || score.RecordingSa is not int sa)
            return score;

        double cents = score.RecordingSaCents ?? 0;
        if (split && _droneReference != (sa, cents))
        {
            string folder = Path.Combine(cache, $"drone-{Guid.NewGuid():N}");
            CompositionScore? candidate = RecordingBassSplit.Create(score, ActiveStemPath(RecordingStem.Bass), folder, _decode, token, decoded);
            RecordingBassSplit.Discard(_droneFolder);
            _droneFolder = candidate is null ? null : folder;
            _droneDraft = candidate;
            _droneReference = (sa, cents);
        }

        CompositionScore bassScore = split && _droneDraft is not null ? _droneDraft : _originalDraft;
        using IEnumerator<ScoreMaatra> bassCells = bassScore.Sections.SelectMany(section => section.Maatras).GetEnumerator();
        return score with
        {
            HasDrone = bassScore.HasDrone,
            Sections = score.Sections.Select(section => section with
            {
                Maatras = section.Maatras.Select(maatra =>
                {
                    if (!bassCells.MoveNext())
                        throw new InvalidDataException("The separated bass does not match this draft's timing.");
                    return maatra with
                    {
                        StemNotes = (maatra.StemNotes ?? []).Where(note => note.Stem != RecordingStem.Bass)
                            .Concat((bassCells.Current.StemNotes ?? []).Where(note => note.Stem == RecordingStem.Bass)).ToArray()
                    };
                }).ToArray()
            }).ToArray()
        };
    }

    internal Task<CompositionWorkspace> SaveAsync(string workFolder, CompositionScore reviewed, CancellationToken cancellationToken)
        => CompositionWorkspace.ImportRecordingAsync(workFolder, CachedSource, (destination, token) =>
        {
            if (_usePreparedSource)
                CopyAtomicAsync(AnalysisSource, Path.Combine(Path.GetDirectoryName(destination)!, RecordingPreparation.PreparedFile), token)
                    .GetAwaiter().GetResult();
            if (IsMixed)
            {
                foreach (RecordingStem stem in Enum.GetValues<RecordingStem>())
                {
                    string source = ActiveStemPath(stem);
                    string target = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetFileName(source));
                    CopyAtomicAsync(source, target, token).GetAwaiter().GetResult();
                }
            }
            if (reviewed.HasDrone)
            {
                foreach (string name in new[] { RecordingBassSplit.MovingBassName, RecordingBassSplit.DroneName })
                {
                    string source = DerivedStemPath(name) ?? throw new InvalidDataException("The separated drone preview is missing.");
                    CopyAtomicAsync(source, Path.Combine(Path.GetDirectoryName(destination)!, name), token).GetAwaiter().GetResult();
                }
            }
            return reviewed;
        }, cancellationToken);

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

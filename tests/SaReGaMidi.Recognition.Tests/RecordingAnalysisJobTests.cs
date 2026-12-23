using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using SaReGaMidi.Music;
using SaReGaMidi.Music.Score;
using SaReGaMidi.UI;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class RecordingAnalysisJobTests
{
    [Fact]
    public async Task RetryReusesCompletedStemAndCommitsOnlyReviewedWorkspace()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        DirectoryInfo root = Directory.CreateTempSubdirectory();
        string input = Path.Combine(root.FullName, "drums.wav");
        string cache = Path.Combine(root.FullName, "cache");
        string work = Path.Combine(root.FullName, "work");
        byte[] original = [1, 5, 9];
        await File.WriteAllBytesAsync(input, original, token);
        Dictionary<RecordingStem, int> calls = [];
        int decodes = 0;
        bool cancelled = false;
        using RecordingAnalysisJob job = new(input, cache, "models", Decode, Separate);

        try
        {
            Progress<RecordingProgress> progress = new();
            await job.PrepareAsync(progress, token);
            Assert.Equal(original, await File.ReadAllBytesAsync(job.CachedSource, token));
            Assert.Empty(calls);
            await Assert.ThrowsAsync<InvalidOperationException>(() => job.AnalyzePreparedAsync(RecordingLead.Other, progress, token));

            await Assert.ThrowsAsync<InvalidDataException>(() => job.SeparateAsync(progress, token));
            Assert.True(File.Exists(job.StemPath(RecordingStem.Drums)));
            Assert.False(File.Exists(job.StemPath(RecordingStem.Bass)));
            Assert.False(Directory.Exists(work));

            await job.SeparateAsync(progress, token);
            Assert.Equal(1, calls[RecordingStem.Drums]);
            Assert.Equal(2, calls[RecordingStem.Bass]);
            Assert.Equal(1, decodes);

            CompositionScore draft = await job.AnalyzePreparedAsync(RecordingLead.Other, progress, token);
            Assert.Equal(RecordingLead.Other, draft.LeadEvidence?.Source);
            Assert.Equal(2, decodes);
            Assert.NotEqual(job.CachedSource, job.StemPath(RecordingStem.Drums));

            int oldSa = draft.RecordingSa!.Value;
            CompositionScore reviewed = RecordingPitchReference.ChangeSa(draft, oldSa + 1);
            CompositionWorkspace workspace = await job.SaveAsync(work, reviewed, token);
            CompositionWorkspace reopened = CompositionWorkspace.Open(workspace.FolderPath);
            CompositionScore saved = Assert.IsType<CompositionScore>(await new ScoreFile(reopened.FolderPath, 0).LoadAsync());
            Assert.Equal(oldSa + 1, saved.RecordingSa);
            Assert.Equal(MelodyPitches(draft), MelodyPitches(saved));
            Assert.Equal(original, await File.ReadAllBytesAsync(input, token));
            Assert.Equal(original, await File.ReadAllBytesAsync(reopened.RecordingPath!, token));
            foreach (RecordingStem stem in Enum.GetValues<RecordingStem>())
                Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(reopened.RecordingPath!)!,
                    $"{DemucsSeparation.StemName(stem)}.wav")));
        }
        finally
        {
            root.Delete(recursive: true);
        }

        float[] Decode(string path, int rate, int channels, int limit, CancellationToken cancellationToken)
        {
            if (path == Path.Combine(cache, "original", Path.GetFileName(input)))
            {
                decodes++;
                return Tone(rate, channels);
            }
            using WaveFileReader reader = new(path);
            Assert.True(reader.Length > 0);
            return Tone(rate, 1);
        }

        float[] Separate(float[] samples, string model, RecordingStem stem, CancellationToken cancellationToken,
            Action<int, int>? report, Action? beforeWindow)
        {
            calls[stem] = calls.GetValueOrDefault(stem) + 1;
            if (stem == RecordingStem.Bass && !cancelled)
            {
                cancelled = true;
                throw new InvalidDataException("Synthetic stem failure.");
            }
            return Tone(44100, 1);
        }

        static float[] Tone(int rate, int channels)
            => Enumerable.Range(0, rate * channels).Select(index =>
                (float)(0.25 * Math.Sin(2 * Math.PI * (index / channels) * 220 / rate))).ToArray();

        static int[] MelodyPitches(CompositionScore score)
            => score.Sections.SelectMany(section => section.Maatras).SelectMany(beat => beat.Swaras)
                .Where(note => note.Pitch.HasValue)
                .Select(note => PitchConverter.GetMidiNote(note.Pitch!.Value, score.RecordingSa!.Value)).ToArray();
    }

    [Fact]
    public async Task CancelledStemIsNeverExposedAsComplete()
    {
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        DirectoryInfo root = Directory.CreateTempSubdirectory();
        string input = Path.Combine(root.FullName, "input.wav");
        await File.WriteAllTextAsync(input, "source", TestContext.Current.CancellationToken);
        using RecordingAnalysisJob job = new(input, Path.Combine(root.FullName, "cache"), "models",
            (_, _, _, _, _) => new float[512],
            (_, _, _, _, _, _) =>
            {
                cancellation.Cancel();
                return new float[512];
            });

        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                job.RunAsync(new Progress<RecordingProgress>(), cancellation.Token));
            Assert.True(File.Exists(job.CachedSource));
            Assert.False(File.Exists(job.StemPath(RecordingStem.Drums)));
            Assert.False(File.Exists(job.StemPath(RecordingStem.Drums) + ".part"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

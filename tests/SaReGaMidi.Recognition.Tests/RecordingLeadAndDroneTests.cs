using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Midi;
using NAudio.Wave;
using SaReGaMidi.Music;
using SaReGaMidi.Music.Audio;
using SaReGaMidi.Music.Score;
using SaReGaMidi.UI;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class RecordingLeadAndDroneTests
{
    [Fact]
    public async Task ReplaceLead_UsesExistingTimingAndStoresReferenceWithoutTransposing()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        CompositionScore vocal = RecordingTranscription.Create(Tone(220, 3), "Vocal", token, lead: RecordingLead.Vocals);
        RecordingTimingMap before = RecordingTimingMap.Create(vocal);
        CompositionScore instrumental = RecordingTranscription.ReplaceLead(vocal, Tone(261.6256 * Math.Pow(2, .18 / 12), 3),
            RecordingLead.Other, useSuggestedSa: true, cancellationToken: token);
        Assert.Equal(RecordingLead.Other, instrumental.LeadEvidence!.Source);
        Assert.Equal(60, instrumental.RecordingSa);
        Assert.InRange(instrumental.RecordingSaCents!.Value, 15, 21);
        Assert.Equal(before.Points, RecordingTimingMap.Create(instrumental).Points);
        Assert.Equal(60, FirstMidiPitch(instrumental));

        CompositionScore corrected = RecordingPitchReference.ChangeSa(instrumental, 62) with { RecordingSaCents = -8 };
        Assert.Equal(60, FirstMidiPitch(corrected));

        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            ScoreFile file = new(folder.FullName, 0);
            await file.SaveAsync(corrected);
            CompositionScore reopened = Assert.IsType<CompositionScore>(await file.LoadAsync());
            Assert.Equal(RecordingLead.Other, reopened.LeadEvidence!.Source);
            Assert.Equal(-8, reopened.RecordingSaCents);
            Assert.Equal(corrected.LeadEvidence!.Contour, reopened.LeadEvidence.Contour);
            Assert.Equal(before.Points, RecordingTimingMap.Create(reopened).Points);
            Assert.Equal(60, FirstMidiPitch(reopened));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Extract_SeparatesPersistentToneFromMovingBassAndAbstainsOnMovingBassAlone()
    {
        const int seconds = 6;
        CancellationToken token = TestContext.Current.CancellationToken;
        float[] moving = MovingBass(RecordingTranscription.SampleRate, seconds);
        float[] expected = Tone(55, seconds, .10);
        float[] mixture = moving.Zip(expected, (bass, drone) => bass + drone).ToArray();
        float[] separated = Assert.IsType<float[]>(RecordingDrone.Extract(mixture, 57, 0, token));
        Assert.Equal(mixture.Length, separated.Length);
        double error = separated.Zip(expected, (result, actual) => Math.Pow(result - actual, 2)).Average();
        Assert.InRange(Math.Sqrt(error), 0, .02);
        Assert.Null(RecordingDrone.Extract(moving, 57, 0, token));
    }

    [Fact]
    public async Task Save_DroneAndMovingBassShareOriginalTimeAndExportOnSeparateTracks()
    {
        const int seconds = 6;
        CancellationToken token = TestContext.Current.CancellationToken;
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        string input = Path.Combine(folder.FullName, "song.wav");
        await File.WriteAllTextAsync(input, "original recording", token);
        using RecordingAnalysisJob job = new(input, Path.Combine(folder.FullName, "cache"), "models", Decode, Separate);
        try
        {
            CompositionScore draft = await job.RunAsync(new Progress<RecordingProgress>(), token);
            Assert.True(draft.HasDrone);
            CompositionScore other = await job.SelectLeadAsync(draft, RecordingLead.Other, token);
            Assert.Equal(RecordingLead.Other, other.LeadEvidence!.Source);
            Assert.Equal(65, FirstMidiPitch(other));
            Assert.Equal(RecordingTimingMap.Create(draft).Points, RecordingTimingMap.Create(other).Points);

            CompositionWorkspace saved = await job.SaveAsync(folder.FullName, other, token);
            string source = Path.GetDirectoryName(saved.RecordingPath!)!;
            using WaveFileReader bass = new(Path.Combine(source, RecordingBassSplit.MovingBassName));
            using WaveFileReader drone = new(Path.Combine(source, RecordingBassSplit.DroneName));
            Assert.Equal(TimeSpan.FromSeconds(seconds), bass.TotalTime);
            Assert.Equal(bass.TotalTime, drone.TotalTime);
            Assert.True(File.Exists(Path.Combine(source, "bass.wav")));

            int length = other.Sections.Sum(section => section.Maatras.Count);
            using MemoryStream file = new(MidiScoreExport.Render(other, new ScorePass("All", 0, length), other.RecordingSa!.Value, 90));
            MidiFile midi = new(file, true);
            Assert.Equal(5, midi.Tracks);
            Assert.Empty(midi.Events[2].OfType<NoteOnEvent>());
            Assert.Contains(midi.Events[3].OfType<NoteOnEvent>(), note => note.Channel == 3 && note.NoteNumber != 33);
            Assert.Contains(midi.Events[4].OfType<NoteOnEvent>(), note => note.Channel == 4 && note.NoteNumber == 33);

            Guid revision = Guid.NewGuid();
            string revisedAudio = RecordingBassSplit.AudioFolder(source, revision);
            CompositionScore withReference = RecordingPitchReference.ChangeSa(other, 57) with { RecordingSaCents = 0 };
            CompositionScore resplit = Assert.IsType<CompositionScore>(RecordingBassSplit.Create(withReference,
                Path.Combine(source, "bass.wav"), revisedAudio, Decode, token)) with { DroneRevision = revision };
            ScoreFile scoreFile = new(saved.FolderPath, 0);
            await scoreFile.BackupAsync("drone", other);
            await scoreFile.SaveAsync(resplit);
            CompositionScore reopened = Assert.IsType<CompositionScore>(await scoreFile.LoadAsync());
            Assert.Equal(revision, reopened.DroneRevision);
            Assert.True(File.Exists(Path.Combine(revisedAudio, RecordingBassSplit.DroneName)));
            Assert.True(File.Exists(Path.Combine(source, RecordingBassSplit.DroneName)));

            CompositionScore intact = await job.ReviewDroneAsync(other, split: false, token);
            Assert.False(intact.HasDrone);
            Assert.DoesNotContain(intact.Sections.SelectMany(section => section.Maatras).SelectMany(cell => cell.StemNotes ?? []),
                note => note.IsDrone);
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        static float[] Decode(string path, int rate, int channels, int limit, CancellationToken token)
            => Path.GetFileName(path) switch
            {
                "bass.wav" => Tone(55, seconds, .10, rate).Zip(MovingBass(rate, seconds), (drone, bass) => drone + bass).ToArray(),
                "other.wav" => Tone(349.228, seconds, .22, rate),
                "drums.wav" => new float[rate * seconds],
                _ => Tone(220, seconds, .25, rate * channels)
            };

        static float[] Separate(float[] stereo, string model, RecordingStem stem, CancellationToken token,
            Action<int, int>? progress, Action? wait) => Tone(220, seconds, .25, 44100);
    }

    private static float[] MovingBass(int rate, int seconds)
    {
        double[] notes = [43, 65.4, 74, 95];
        return Enumerable.Range(0, rate * seconds).Select(index =>
        {
            double time = index / (double)rate;
            return (float)(.18 * Math.Sin(2 * Math.PI * notes[(int)(time * 2) % notes.Length] * time));
        }).ToArray();
    }

    private static float[] Tone(double hertz, int seconds, double amplitude = .25, int sampleRate = RecordingTranscription.SampleRate)
        => Enumerable.Range(0, seconds * sampleRate)
            .Select(sample => (float)(amplitude * Math.Sin(2 * Math.PI * hertz * sample / sampleRate))).ToArray();

    private static int FirstMidiPitch(CompositionScore score)
        => PitchConverter.GetMidiNote(score.Sections.SelectMany(section => section.Maatras)
            .SelectMany(maatra => maatra.Swaras).First(swara => swara.Pitch.HasValue).Pitch!.Value, score.RecordingSa!.Value);
}

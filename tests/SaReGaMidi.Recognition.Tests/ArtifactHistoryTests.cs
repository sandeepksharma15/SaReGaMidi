using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NAudio.Midi;
using SaReGaMidi.Music.Score;
using SaReGaMidi.UI;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class ArtifactHistoryTests
{
    [Fact]
    public async Task Publish_KeepsSavedAndWorkingRevisionsAndTracksChanges()
    {
        using Fixture fixture = new();
        ScoreFile file = new(fixture.Workspace.FolderPath, 0);
        await file.SaveAsync(fixture.Score);
        var settings = new ArtifactSettings(new ScorePass("Whole score", 0, 1), 60, 90, 5, false);
        ArtifactEntry midi = fixture.History.Publish(fixture.Score, ArtifactKind.Midi, settings, path =>
            File.WriteAllBytes(path, MidiScoreExport.Render(fixture.Score, settings.Passage!, 60, 90)));
        ArtifactEntry pdf = fixture.History.Publish(fixture.Score, ArtifactKind.Pdf, settings with { Theme = "Light" },
            path => File.WriteAllText(path, "%PDF-1.7"));
        Assert.Equal(midi.Metadata!.Revision, pdf.Metadata!.Revision);
        Assert.Equal(midi.Metadata.Revision, midi.Metadata.SavedRevisionAtExport);
        Assert.Equal("Current saved revision", midi.RevisionStatus);
        Assert.Equal(settings, midi.Metadata.Settings);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(midi.Path)!, "source-manifest.json")));
        MidiFile generated = new(midi.Path);
        Assert.Contains(generated.Events[0].OfType<NoteOnEvent>(), note => note.NoteNumber == 60 && note.Velocity > 0);

        CompositionScore draft = fixture.Score with { Title = "Working title" };
        ArtifactEntry working = fixture.History.Publish(draft, ArtifactKind.Pdf, settings,
            path => File.WriteAllText(path, "%PDF-1.7"));
        Assert.NotEqual(midi.Metadata.Revision, working.Metadata!.Revision);
        Assert.Equal(midi.Metadata.Revision, working.Metadata.SavedRevisionAtExport);
        CompositionScore snapshot = Assert.IsType<CompositionScore>(
            await new ScoreFile(Path.GetDirectoryName(working.SnapshotPath!)!, 0).LoadAsync());
        Assert.Equal(draft.Title, snapshot.Title);

        await file.SaveAsync(draft);
        var history = fixture.History.Read();
        Assert.Equal(3, history.Count);
        Assert.Equal("Current saved revision", history.Single(entry => entry.Path == working.Path).RevisionStatus);
        Assert.All(history.Where(entry => entry.Path != working.Path), entry =>
            Assert.Equal("Different from saved score", entry.RevisionStatus));
    }

    [Fact]
    public void Publish_WhenRendererFails_LeavesOnlyExistingExportsVisible()
    {
        using Fixture fixture = new();
        string folder = Path.Combine(fixture.Workspace.FolderPath, "artifacts");
        Directory.CreateDirectory(folder);
        string legacy = Path.Combine(folder, "old.mid");
        File.WriteAllText(legacy, "existing");
        string abandoned = Path.Combine(folder, ".export-crashed");
        Directory.CreateDirectory(abandoned);
        File.WriteAllText(Path.Combine(abandoned, "composition.pdf"), "partial");

        Assert.Throws<IOException>(() => fixture.History.Publish(fixture.Score, ArtifactKind.Pdf,
            new ArtifactSettings(null, 60, 90, 5, false), path =>
            {
                File.WriteAllText(path, "partial");
                throw new IOException("Synthetic write failure.");
            }));

        ArtifactEntry prior = Assert.Single(fixture.History.Read());
        Assert.Equal(legacy, prior.Path);
        Assert.Equal("Untracked revision", prior.RevisionStatus);
        Assert.Equal(abandoned, Assert.Single(Directory.GetDirectories(folder)));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

        internal Fixture()
        {
            File.WriteAllText(Path.Combine(_root.FullName, "composition.json"), "{}");
            Workspace = new CompositionWorkspace(_root.FullName, []) { RecordingName = "Fixture.wav" };
            History = new ArtifactHistory(Workspace);
        }

        internal CompositionWorkspace Workspace { get; }
        internal ArtifactHistory History { get; }
        internal CompositionScore Score { get; } = new("Fixture", "Recording grid",
            [new ScoreSection("Melody", 1, [new ScoreMaatra(0, MaatraNotation.Parse("Sa"), "", "")])]) { RecordingSa = 60 };
        public void Dispose() => _root.Delete(recursive: true);
    }
}

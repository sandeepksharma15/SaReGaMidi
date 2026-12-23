using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SaReGaMidi.UI;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class CompositionWorkspaceTests
{
    [Fact]
    public async Task Open_SelectedEarlierImport_RestoresItsPagesAndSavedScore()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("SaReGaMidi-workspaces-");
        try
        {
            SourcePage page = CreatePage(root.FullName);
            CompositionWorkspace earlier = await CompositionWorkspace.ImportAsync(root.FullName, [page, page, page], cancellationToken: TestContext.Current.CancellationToken);
            string legacy = Path.Combine(root.FullName, "Composition-20250101-114500-12345678");
            Directory.Move(earlier.FolderPath, legacy);
            var score = RanjishHiSahiDraft.Create();
            await new ScoreFile(legacy, 3).SaveAsync(score);
            await CompositionWorkspace.ImportAsync(root.FullName, [page], cancellationToken: TestContext.Current.CancellationToken);

            var entries = CompositionWorkspace.ListSaved(root.FullName);
            Assert.Equal(2, entries.Count);
            WorkspaceListing selected = entries.Single(entry => entry.Title == score.Title);
            CompositionWorkspace opened = CompositionWorkspace.Open(selected.Folder);
            Assert.Equal(legacy, opened.FolderPath);
            Assert.Equal(earlier.Pages.Select(source => Path.GetFileName(source.FilePath)),
                opened.Pages.Select(source => Path.GetFileName(source.FilePath)));
            Assert.Equal(score.Title, (await new ScoreFile(opened.FolderPath, opened.Pages.Count).LoadAsync())?.Title);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Import_FromBothSources_AssignsDistinctDailyFolderNames()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("SaReGaMidi-workspaces-");
        try
        {
            string original = Path.Combine(root.FullName, "original.wav");
            await File.WriteAllTextAsync(original, "fixture", TestContext.Current.CancellationToken);
            SourcePage page = CreatePage(root.FullName);
            string work = Path.Combine(root.FullName, "work");

            Task<CompositionWorkspace> recording = ImportRecordingFixtureAsync(work, original);
            Task<CompositionWorkspace> scan = CompositionWorkspace.ImportAsync(work, [page], cancellationToken: TestContext.Current.CancellationToken);
            CompositionWorkspace[] saved = await Task.WhenAll(recording, scan);

            string[] names = saved.Select(workspace => Path.GetFileName(workspace.FolderPath)).Order().ToArray();
            Assert.Equal(2, names.Distinct().Count());
            Assert.All(names, name => Assert.Matches("^Srgm-[0-9]{6}-00[12]$", name));
            if (names[0][..^3] == names[1][..^3])
                Assert.EndsWith("002", names[1]);
            Assert.EndsWith("001", names[0]);
            Assert.All(saved, workspace => Assert.True(File.Exists(Path.Combine(workspace.FolderPath, "composition.json"))));
            Assert.NotNull(CompositionWorkspace.Reopen(work, null));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DeleteSaved_RemovesSelectedWorkspaceAndKeepsOriginalAndOtherWorkspace()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("SaReGaMidi-workspaces-");
        try
        {
            string original = Path.Combine(root.FullName, "original.wav");
            await File.WriteAllTextAsync(original, "fixture", TestContext.Current.CancellationToken);
            string work = Path.Combine(root.FullName, "work");
            CompositionWorkspace first = await ImportRecordingFixtureAsync(work, original);
            CompositionWorkspace second = await ImportRecordingFixtureAsync(work, original);
            string artifact = Path.Combine(first.FolderPath, "artifacts", "generated.mid");
            await File.WriteAllTextAsync(artifact, "fixture", TestContext.Current.CancellationToken);

            Assert.Throws<InvalidDataException>(() => CompositionWorkspace.DeleteSaved(root.FullName, first.FolderPath));
            Assert.Throws<InvalidDataException>(() => CompositionWorkspace.DeleteSaved(work, work));
            Assert.True(File.Exists(artifact));

            CompositionWorkspace.DeleteSaved(work, first.FolderPath);

            Assert.False(Directory.Exists(first.FolderPath));
            Assert.True(File.Exists(original));
            Assert.True(File.Exists(second.RecordingPath));
            Assert.Equal(second.FolderPath, Assert.Single(CompositionWorkspace.ListSaved(work)).Folder);
            Assert.Equal(second.FolderPath, CompositionWorkspace.Reopen(work, first.FolderPath)?.FolderPath);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DeleteSaved_WithLockedFile_CanRetryAfterItCloses()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("SaReGaMidi-workspaces-");
        try
        {
            string original = Path.Combine(root.FullName, "original.wav");
            await File.WriteAllTextAsync(original, "fixture", TestContext.Current.CancellationToken);
            string work = Path.Combine(root.FullName, "work");
            CompositionWorkspace saved = await ImportRecordingFixtureAsync(work, original);
            string artifact = Path.Combine(saved.FolderPath, "artifacts", "generated.mid");

            using (FileStream locked = File.Create(artifact))
            {
                Assert.ThrowsAny<IOException>(() => CompositionWorkspace.DeleteSaved(work, saved.FolderPath));
                Assert.Equal(saved.FolderPath, Assert.Single(CompositionWorkspace.ListSaved(work)).Folder);
            }

            CompositionWorkspace.DeleteSaved(work, saved.FolderPath);

            Assert.False(Directory.Exists(saved.FolderPath));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static SourcePage CreatePage(string folder)
    {
        string image = Path.Combine(folder, "page.png");
        File.WriteAllBytes(image, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/5XkAAAAASUVORK5CYII="));
        return SourcePage.Load(image);
    }

    private static Task<CompositionWorkspace> ImportRecordingFixtureAsync(string work, string original)
        => CompositionWorkspace.ImportRecordingAsync(work, original, (_, _) => StudioFixtureScore.Recording(
            StudioSource.Solo, new StudioReview(60, 90, 100, "Recording grid", "Original", "Uncertain")),
            TestContext.Current.CancellationToken);
}

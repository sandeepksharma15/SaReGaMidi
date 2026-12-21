using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SaReGaMidi.Music.Score;
using SaReGaMidi.UI;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class StudioWorkspaceTransactionTests
{
    [Fact]
    public async Task FailedOcrLeavesNoFinishedWorkspaceAndSuccessfulDraftUsesStagedPages()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        DirectoryInfo root = Directory.CreateTempSubdirectory();
        string work = Path.Combine(root.FullName, "work");
        string original = Path.Combine(root.FullName, "page.png");
        await File.WriteAllTextAsync(original, "fixture page", token);
        SourcePage page = new(original, "page.png", null!);

        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                CompositionWorkspace.ImportAsync(work, [page, page], (_, _) =>
                    throw new InvalidDataException("Synthetic OCR failure."), token));
            Assert.Empty(Directory.GetDirectories(work));
            Assert.Empty(CompositionWorkspace.ListSaved(work));

            CompositionWorkspace workspace = await CompositionWorkspace.ImportAsync(work, [page, page], async (staged, ct) =>
            {
                Assert.All(staged, source => Assert.NotEqual(original, source.FilePath));
                Assert.Equal("fixture page", await File.ReadAllTextAsync(staged[0].FilePath, ct));
                return StudioFixtureScore.Scan([1, 2]);
            }, token);
            ScoreFile file = new(workspace.FolderPath, 2);
            CompositionScore saved = Assert.IsType<CompositionScore>(await file.LoadAsync());
            Assert.Equal(2, saved.Sections.Count);
            Assert.Equal("fixture page", await File.ReadAllTextAsync(original, token));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task OcrRegenerationBacksUpSavedScoreAndPendingCorrections()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory();
        ScoreFile file = new(root.FullName, 2);
        CompositionScore previous = StudioFixtureScore.Scan([1, 2]) with { Title = "Saved correction" };
        CompositionScore pending = previous with { Title = "Pending correction" };
        try
        {
            await file.SaveAsync(previous);
            await file.BackupBeforeRegenerationAsync(pending);
            await file.SaveAsync(previous with { Title = "New OCR draft" });

            string revision = Assert.Single(Directory.GetDirectories(Path.Combine(root.FullName, "revisions")));
            Assert.Equal(pending.Title, (await new ScoreFile(revision, 2).LoadAsync())?.Title);
            string savedCopy = await File.ReadAllTextAsync(Path.Combine(revision, "saved-score.json"),
                TestContext.Current.CancellationToken);
            Assert.Contains(previous.Title, savedCopy, StringComparison.Ordinal);
            Assert.Equal("New OCR draft", (await file.LoadAsync())?.Title);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

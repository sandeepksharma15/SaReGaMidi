using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

internal sealed record CompositionWorkspace(string FolderPath, IReadOnlyList<SourcePage> Pages)
{
    internal string? RecordingPath { get; init; }
    internal string? RecordingName { get; init; }

    internal static async Task<CompositionWorkspace> ImportRecordingAsync(string workFolder, string recording,
        Func<string, CancellationToken, CompositionScore> analyze, CancellationToken cancellationToken)
    {
        string id = Guid.NewGuid().ToString("N");
        string destination = Path.Combine(workFolder, $"Composition-{DateTime.Now:yyyyMMdd-HHmmss}-{id[..8]}");
        string staging = Path.Combine(workFolder, $".import-{id}");
        string name = Path.GetFileName(recording);
        string storedName = "recording" + Path.GetExtension(name);
        string relativePath = $"source/{storedName}";
        string source = Path.Combine(staging, "source", storedName);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            Directory.CreateDirectory(Path.Combine(staging, "artifacts"));
            await using (FileStream input = File.OpenRead(recording))
            await using (FileStream output = new(source, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);

            CompositionScore score = await Task.Run(() => analyze(source, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            await new ScoreFile(staging, 0).SaveAsync(score).ConfigureAwait(false);
            await using (FileStream manifest = File.Create(Path.Combine(staging, "composition.json")))
                await JsonSerializer.SerializeAsync(manifest, new Manifest(2, [], new Recording(relativePath, name)),
                    cancellationToken: cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            return new CompositionWorkspace(destination, [])
            {
                RecordingPath = Path.Combine(destination, "source", storedName),
                RecordingName = name
            };
        }
        finally
        {
            RemoveStagingDirectory(staging);
        }
    }

    internal static async Task<CompositionWorkspace> ImportAsync(string workFolder, IReadOnlyList<SourcePage> pages,
        Func<IReadOnlyList<SourcePage>, CancellationToken, Task<CompositionScore>>? generateDraft = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(workFolder);

        string importId = Guid.NewGuid().ToString("N");
        string workspacePath = Path.Combine(workFolder, $"Composition-{DateTime.Now:yyyyMMdd-HHmmss}-{importId[..8]}");
        string stagingPath = Path.Combine(workFolder, $".import-{importId}");

        try
        {
            string sourcePath = Path.Combine(stagingPath, "source");
            Directory.CreateDirectory(sourcePath);
            Directory.CreateDirectory(Path.Combine(stagingPath, "artifacts"));

            List<SourcePage> importedPages = new(pages.Count);
            List<ManifestPage> manifestPages = new(pages.Count);
            List<SourcePage> stagedPages = new(pages.Count);

            for (int index = 0; index < pages.Count; index++)
            {
                SourcePage page = pages[index];
                int number = index + 1;
                string originalName = page.OriginalName;
                string storedName = $"{number:D3}{Path.GetExtension(originalName)}";

                await using (FileStream input = new(page.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    bufferSize: 81920, useAsync: true))
                await using (FileStream output = new(Path.Combine(sourcePath, storedName), FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true))
                {
                    await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                }

                importedPages.Add(page with { FilePath = Path.Combine(workspacePath, "source", storedName) });
                manifestPages.Add(new ManifestPage(number, $"source/{storedName}", originalName));
                stagedPages.Add(page with { FilePath = Path.Combine(sourcePath, storedName) });
            }

            if (generateDraft is not null)
            {
                CompositionScore score = await generateDraft(stagedPages, cancellationToken).ConfigureAwait(false);
                await new ScoreFile(stagingPath, pages.Count).SaveAsync(score).ConfigureAwait(false);
            }

            await using (FileStream manifest = File.Create(Path.Combine(stagingPath, "composition.json")))
            {
                await JsonSerializer.SerializeAsync(manifest, new Manifest(1, manifestPages),
                    new JsonSerializerOptions { WriteIndented = true }, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(stagingPath, workspacePath);

            return new CompositionWorkspace(workspacePath, importedPages.AsReadOnly());
        }
        finally
        {
            RemoveStagingDirectory(stagingPath);
        }
    }

    private static void RemoveStagingDirectory(string stagingPath)
    {
        if (!Directory.Exists(stagingPath))
            return;

        try
        {
            Directory.Delete(stagingPath, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Preserve the import error if the incomplete staging folder cannot be removed.
        }
    }

    internal static CompositionWorkspace? Reopen(string workFolder, string? previousWorkspace)
    {
        string? folderPath = previousWorkspace ?? FindLatestImport(workFolder);
        if (folderPath is null)
            return null;

        return Open(folderPath);
    }

    internal static CompositionWorkspace Open(string folderPath)
    {
        if (!Path.IsPathFullyQualified(folderPath))
            throw new InvalidDataException("The previous workspace path is invalid.");

        using FileStream manifestFile = File.OpenRead(Path.Combine(folderPath, "composition.json"));
        Manifest? manifest = JsonSerializer.Deserialize<Manifest>(manifestFile);
        if (manifest is { Version: 2, Recording: { } recording })
        {
            if (string.IsNullOrWhiteSpace(recording.Name) || Path.GetFileName(recording.Name) != recording.Name
                || recording.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || recording.Path != $"source/recording{Path.GetExtension(recording.Name)}")
                throw new InvalidDataException("The workspace contains an invalid recording entry.");

            string audioPath = Path.Combine(folderPath, recording.Path);
            if (!File.Exists(audioPath))
                throw new FileNotFoundException("The source recording is missing from the workspace.", audioPath);

            return new CompositionWorkspace(folderPath, []) { RecordingPath = audioPath, RecordingName = recording.Name };
        }

        if (manifest is not { Version: 1, Pages.Count: > 0 })
            throw new InvalidDataException("The workspace manifest is empty or uses an unsupported version.");

        List<SourcePage> pages = new(manifest.Pages.Count);
        for (int index = 0; index < manifest.Pages.Count; index++)
        {
            ManifestPage entry = manifest.Pages[index];
            int number = index + 1;
            if (entry is null || entry.Number != number || string.IsNullOrWhiteSpace(entry.OriginalName)
                || entry.OriginalName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new InvalidDataException("The workspace manifest contains an invalid page entry.");
            }

            string fileName = $"{number:D3}{Path.GetExtension(entry.OriginalName)}";
            if (!string.Equals(entry.Path, $"source/{fileName}", StringComparison.Ordinal))
                throw new InvalidDataException("The workspace manifest contains an invalid source path.");

            SourcePage page = SourcePage.Load(Path.Combine(folderPath, "source", fileName));
            pages.Add(page with { OriginalName = entry.OriginalName });
        }

        return new CompositionWorkspace(folderPath, pages.AsReadOnly());
    }

    private static string? FindLatestImport(string workFolder)
    {
        if (!Directory.Exists(workFolder))
            return null;

        return Directory.EnumerateDirectories(workFolder, "Composition-*")
            .Where(folder => File.Exists(Path.Combine(folder, "composition.json")))
            .OrderByDescending(Directory.GetCreationTimeUtc)
            .ThenByDescending(Path.GetFileName, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    internal static IReadOnlyList<WorkspaceListing> ListSaved(string workFolder)
    {
        List<WorkspaceListing> entries = [];
        if (!Directory.Exists(workFolder))
            return entries;

        foreach (string folder in Directory.EnumerateDirectories(workFolder))
        {
            if (Path.GetFileName(folder).StartsWith(".import-", StringComparison.Ordinal))
                continue;
            try
            {
                using FileStream file = File.OpenRead(Path.Combine(folder, "composition.json"));
                Manifest? manifest = JsonSerializer.Deserialize<Manifest>(file);
                string title = ScoreFile.ReadTitle(folder) ?? "Untitled composition";
                if (manifest is { Version: 2, Recording: { } recording })
                {
                    entries.Add(new(folder, title, $"Recording · {recording.Name} · {Path.GetFileName(folder)}"));
                    continue;
                }
                if (manifest is not { Version: 1, Pages.Count: > 0 } || manifest.Pages[0] is not ManifestPage first)
                    continue;
                string pages = manifest.Pages.Count == 1 ? "1 page" : $"{manifest.Pages.Count} pages";
                entries.Add(new(folder, title, $"{pages} · {first.OriginalName} · {Path.GetFileName(folder)}"));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                // An incomplete or unavailable import cannot be selected.
            }
        }
        return entries.OrderByDescending(entry => Path.GetFileName(entry.Folder), StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private sealed record Manifest(int Version, IReadOnlyList<ManifestPage> Pages,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        Recording? Recording = null);

    private sealed record Recording(string Path, string Name);

    private sealed record ManifestPage(int Number, string Path, string OriginalName);
}

internal sealed record WorkspaceListing(string Folder, string Title, string Description);

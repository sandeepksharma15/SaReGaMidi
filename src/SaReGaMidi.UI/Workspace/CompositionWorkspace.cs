using System;
using System.Collections.Generic;
using System.Globalization;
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

            string destination = CommitImport(workFolder, staging, cancellationToken);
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
        string stagingPath = Path.Combine(workFolder, $".import-{importId}");

        try
        {
            string sourcePath = Path.Combine(stagingPath, "source");
            Directory.CreateDirectory(sourcePath);
            Directory.CreateDirectory(Path.Combine(stagingPath, "artifacts"));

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

            string workspacePath = CommitImport(workFolder, stagingPath, cancellationToken);
            SourcePage[] importedPages = stagedPages.Select(page =>
                page with { FilePath = Path.Combine(workspacePath, "source", Path.GetFileName(page.FilePath)) }).ToArray();
            return new CompositionWorkspace(workspacePath, Array.AsReadOnly(importedPages));
        }
        finally
        {
            RemoveStagingDirectory(stagingPath);
        }
    }

    private static string CommitImport(string workFolder, string stagingPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string prefix = "Srgm-" + DateTime.Now.ToString("yyMMdd", CultureInfo.InvariantCulture) + "-";
        int serial = 0;
        foreach (string entry in Directory.EnumerateFileSystemEntries(workFolder, prefix + "*"))
        {
            if (int.TryParse(Path.GetFileName(entry).AsSpan(prefix.Length), NumberStyles.None,
                CultureInfo.InvariantCulture, out int existing))
                serial = Math.Max(serial, existing);
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string destination = Path.Combine(workFolder, prefix + (++serial).ToString("D3", CultureInfo.InvariantCulture));
            try
            {
                Directory.Move(stagingPath, destination);
                return destination;
            }
            catch (IOException) when (Path.Exists(destination))
            {
                // Another import may have committed this number while this import was being prepared.
            }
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
        if (previousWorkspace is not null && Directory.Exists(previousWorkspace))
            return Open(previousWorkspace);

        string? latest = ListSaved(workFolder).FirstOrDefault()?.Folder;
        return latest is null ? null : Open(latest);
    }

    internal static bool IsSamePath(string? first, string second)
    {
        return first is not null && Path.IsPathFullyQualified(first) && string.Equals(NormalizePath(first), NormalizePath(second),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static string NormalizePath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    internal static void DeleteSaved(string workFolder, string folderPath)
    {
        if (!Path.IsPathFullyQualified(folderPath))
            throw new InvalidDataException("The workspace path is invalid.");

        string folder = NormalizePath(folderPath);
        if (!IsSamePath(Path.GetDirectoryName(folder), workFolder) || IsStagingFolder(folder))
            throw new InvalidDataException("Select a saved workspace in the configured work folder.");

        string manifestPath = Path.Combine(folder, "composition.json");
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0
            || (File.GetAttributes(manifestPath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("A linked workspace or manifest cannot be deleted here.");

        Manifest? manifest = ReadManifest(folder);
        if (manifest is not { Version: 1, Pages.Count: > 0 } and not { Version: 2, Recording: not null })
            throw new InvalidDataException("The folder does not contain a supported workspace manifest.");

        // Keep the manifest until the other files are gone so a blocked delete can be retried from the list.
        foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
        {
            if (IsSamePath(entry, manifestPath))
                continue;

            if ((File.GetAttributes(entry) & FileAttributes.Directory) != 0)
                Directory.Delete(entry, recursive: true);
            else
                File.Delete(entry);
        }
        File.Delete(manifestPath);
        Directory.Delete(folder);
    }

    internal static CompositionWorkspace Open(string folderPath)
    {
        if (!Path.IsPathFullyQualified(folderPath))
            throw new InvalidDataException("The previous workspace path is invalid.");

        Manifest? manifest = ReadManifest(folderPath);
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

    private static Manifest? ReadManifest(string folder)
    {
        using FileStream file = File.OpenRead(Path.Combine(folder, "composition.json"));
        return JsonSerializer.Deserialize<Manifest>(file);
    }

    private static bool IsStagingFolder(string folder) => Path.GetFileName(folder).StartsWith(".import-", StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<WorkspaceListing> ListSaved(string workFolder)
    {
        List<WorkspaceListing> entries = [];
        if (!Directory.Exists(workFolder))
            return entries;

        foreach (string folder in Directory.EnumerateDirectories(workFolder))
        {
            if (IsStagingFolder(folder))
                continue;
            try
            {
                Manifest? manifest = ReadManifest(folder);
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
        return entries.OrderByDescending(entry => File.GetLastWriteTimeUtc(Path.Combine(entry.Folder, "composition.json")))
            .ThenByDescending(entry => Path.GetFileName(entry.Folder), StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private sealed record Manifest(int Version, IReadOnlyList<ManifestPage> Pages,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        Recording? Recording = null);

    private sealed record Recording(string Path, string Name);

    private sealed record ManifestPage(int Number, string Path, string OriginalName);
}

internal sealed record WorkspaceListing(string Folder, string Title, string Description);

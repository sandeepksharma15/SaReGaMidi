using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

internal enum ArtifactKind { Midi, Pdf }

internal sealed record ArtifactSettings(ScorePass? Passage, int Sa, int Tempo, int RareCutoff, bool SmoothChords,
    bool? ShowChords = null, string? Theme = null);

internal sealed record ArtifactMetadata(int Version, ArtifactKind Kind, DateTimeOffset GeneratedAtUtc, string Revision,
    string? SavedRevisionAtExport, string Title, string Source, ArtifactSettings Settings);

internal sealed record ArtifactEntry(string Path, ArtifactKind Kind, DateTimeOffset GeneratedAtUtc, ArtifactMetadata? Metadata,
    string RevisionStatus)
{
    internal string? SnapshotPath => Metadata is null ? null : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, "score.json");
}

/// <summary>Publishes an export, its exact score, and its provenance in one directory rename.</summary>
internal sealed class ArtifactHistory(CompositionWorkspace workspace)
{
    private const string RecordName = "export.json";
    private readonly string _folder = Path.Combine(workspace.FolderPath, "artifacts");
    private static readonly JsonSerializerOptions _options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal ArtifactEntry Publish(CompositionScore score, ArtifactKind kind, ArtifactSettings settings, Action<string> render)
    {
        ScoreRevision revision = ScoreFile.CaptureRevision(score);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string? savedRevision = ScoreFile.ReadSavedRevision(workspace.FolderPath);
        string source = workspace.RecordingName ?? $"Scans · {string.Join(", ", workspace.Pages.Select(page => page.OriginalName))}";
        ArtifactMetadata metadata = new(1, kind, now, revision.Id, savedRevision, score.Title, source, settings);
        string id = $"{now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
        string staging = Path.Combine(_folder, $".export-{id}");
        string destination = Path.Combine(_folder, $"Export-{id}");
        string fileName = FileName(kind);

        try
        {
            Directory.CreateDirectory(staging);
            string output = Path.Combine(staging, fileName);
            render(output);
            if (!File.Exists(output) || new FileInfo(output).Length == 0)
                throw new InvalidDataException("The export produced an empty file.");

            File.WriteAllBytes(Path.Combine(staging, "score.json"), revision.Document);
            File.Copy(Path.Combine(workspace.FolderPath, "composition.json"), Path.Combine(staging, "source-manifest.json"));
            File.WriteAllBytes(Path.Combine(staging, RecordName), JsonSerializer.SerializeToUtf8Bytes(metadata, _options));
            Directory.Move(staging, destination);
            return Entry(Path.Combine(destination, fileName), kind, metadata, now, savedRevision);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                try
                {
                    Directory.Delete(staging, recursive: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Staging directories are skipped by the history even if cleanup fails.
                }
            }
        }
    }

    internal IReadOnlyList<ArtifactEntry> Read()
    {
        if (!Directory.Exists(_folder))
            return [];

        string? revision = ScoreFile.ReadSavedRevision(workspace.FolderPath);
        List<ArtifactEntry> entries = [];
        foreach (string directory in Directory.EnumerateDirectories(_folder, "Export-*"))
        {
            ArtifactMetadata? metadata = ReadMetadata(directory);
            if (metadata is not null)
            {
                entries.Add(Entry(Path.Combine(directory, FileName(metadata.Kind)), metadata.Kind, metadata,
                    metadata.GeneratedAtUtc, revision));
                continue;
            }
            entries.AddRange(ReadUntracked(directory));
        }

        entries.AddRange(ReadUntracked(_folder));
        return entries.OrderByDescending(entry => entry.GeneratedAtUtc).ThenBy(entry => entry.Path, StringComparer.Ordinal).ToArray();
    }

    private static ArtifactMetadata? ReadMetadata(string folder)
    {
        try
        {
            using FileStream input = File.OpenRead(Path.Combine(folder, RecordName));
            ArtifactMetadata? metadata = JsonSerializer.Deserialize<ArtifactMetadata>(input, _options);
            return metadata is { Version: 1, Revision.Length: 64, Settings: not null } && Enum.IsDefined(metadata.Kind)
                && metadata.Revision.All(Uri.IsHexDigit) ? metadata : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<ArtifactEntry> ReadUntracked(string folder)
    {
        foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles())
        {
            string extension = file.Extension.ToLowerInvariant();
            if (extension is not (".mid" or ".pdf"))
                continue;

            yield return Entry(file.FullName, extension == ".mid" ? ArtifactKind.Midi : ArtifactKind.Pdf,
                null, new DateTimeOffset(file.LastWriteTimeUtc), null);
        }
    }

    private static string FileName(ArtifactKind kind) => kind switch
    {
        ArtifactKind.Midi => "composition.mid",
        ArtifactKind.Pdf => "composition.pdf",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static ArtifactEntry Entry(string path, ArtifactKind kind, ArtifactMetadata? metadata,
        DateTimeOffset time, string? savedRevision)
    {
        string status = metadata is null ? "Untracked revision"
            : savedRevision is null ? "Saved revision unavailable"
            : metadata.Revision == savedRevision ? "Current saved revision"
            : "Different from saved score";
        return new ArtifactEntry(path, kind, time, metadata, status);
    }
}

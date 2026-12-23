using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

internal sealed class ScoreFile(string folderPath, int pageCount)
{
    private readonly string _path = Path.Combine(folderPath, "score.json");

    private static readonly JsonSerializerOptions _options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal async Task<CompositionScore?> LoadAsync()
    {
        try
        {
            await using FileStream input = File.OpenRead(_path);
            Document? document = await JsonSerializer.DeserializeAsync<Document>(input, _options).ConfigureAwait(false);
            if (document is not { Version: 1, Score: not null })
                throw new InvalidDataException("The score file uses an unsupported format.");

            Validate(document.Score);
            return document.Score;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    internal static string? ReadTitle(string folder)
    {
        try
        {
            using FileStream stream = File.OpenRead(Path.Combine(folder, "score.json"));
            using JsonDocument document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("Score", out JsonElement score) && score.ValueKind == JsonValueKind.Object
                && score.TryGetProperty("Title", out JsonElement title) && title.ValueKind == JsonValueKind.String)
                return title.GetString();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // Source pages can still be opened without a readable score.
        }
        return null;
    }

    internal static ScoreRevision CaptureRevision(CompositionScore score)
    {
        byte[] document = JsonSerializer.SerializeToUtf8Bytes(new Document(1, score), _options);
        return new ScoreRevision(Convert.ToHexStringLower(SHA256.HashData(document)), document);
    }

    internal static string? ReadSavedRevision(string folder)
    {
        try
        {
            using FileStream input = File.OpenRead(Path.Combine(folder, "score.json"));
            Document? document = JsonSerializer.Deserialize<Document>(input, _options);
            return document is { Version: 1, Score: not null } ? CaptureRevision(document.Score).Id : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal Task BackupBeforeRegenerationAsync(CompositionScore? pending) => BackupAsync("ocr", pending);

    internal async Task BackupAsync(string reason, CompositionScore? pending)
    {
        string id = $"before-{reason}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
        string folder = Path.Combine(folderPath, "revisions", id);
        if (File.Exists(_path))
        {
            Directory.CreateDirectory(folder);
            File.Copy(_path, Path.Combine(folder, "saved-score.json"));
        }

        if (pending is not null)
        {
            Directory.CreateDirectory(folder);
            await new ScoreFile(folder, pageCount).SaveAsync(pending).ConfigureAwait(false);
        }
    }

    internal async Task SaveAsync(CompositionScore score)
    {
        Validate(score);
        string temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";

        try
        {
            await using (FileStream output = new(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 81920, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(output, new Document(1, score), _options).ConfigureAwait(false);
            }

            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private void Validate(CompositionScore score)
    {
        if (string.IsNullOrWhiteSpace(score.Title) || string.IsNullOrWhiteSpace(score.TaalName)
            || TaalCatalog.FindByName(score.TaalName) is not Taal taal || score.Sections is not { Count: > 0 })
        {
            throw new InvalidDataException("Enter a title, choose a taal, and enter at least one maatra.");
        }

        if (score.RecordingSa is < 48 or > 83 || score.RecordingTempo is < 20 or > 400
            || (score.HasRecordingStems && (score.RecordingSa is null || pageCount != 0)))
            throw new InvalidDataException("The recording score has an invalid Sa or tempo.");
        bool hasRecordingRoles = score.LeadEvidence is not null || score.RecordingSaCents.HasValue || score.HasDrone;
        if ((hasRecordingRoles && (score.RecordingSa is null || pageCount != 0))
            || (score.HasDrone && !score.HasRecordingStems)
            || (score.DroneRevision.HasValue && (!score.HasDrone || score.DroneRevision == Guid.Empty))
            || (score.RecordingSaCents is double cents && (!double.IsFinite(cents) || Math.Abs(cents) > 50)))
            throw new InvalidDataException("The recording's lead, tuning or drone settings are invalid.");
        if (score.LeadEvidence is { } lead && (!Enum.IsDefined(lead.Source)
            || lead.SuggestedSa is < 48 or > 83 || lead.Cents is double tuning && (!double.IsFinite(tuning) || Math.Abs(tuning) > 50)
            || lead.Contour is null || lead.Contour.Any(pitch => !float.IsFinite(pitch) || pitch is < 0 or > 127)))
            throw new InvalidDataException("The saved lead pitch evidence is invalid.");

        foreach (ScoreSection section in score.Sections)
        {
            if (section is null || string.IsNullOrWhiteSpace(section.Name) || section.StartBeat < 1
                || section.StartBeat > taal.MaatraCount || section.Maatras is not { Count: > 0 })
            {
                throw new InvalidDataException($"Each section needs a name, a start beat from 1 to {taal.MaatraCount}, and at least one maatra.");
            }

            if (section.RecordingBpm is double bpm && (!double.IsFinite(bpm) || bpm is < 20 or > 400
                || score.RecordingSa is null))
                throw new InvalidDataException("A recording tempo must be between 20 and 400 maatras per minute.");
            if ((section.Rhythm is not null || section.RhythmEvidence is not null) && (pageCount != 0 || score.RecordingSa is null)
                || section.Rhythm is { } rhythm && !rhythm.IsValid()
                || section.RhythmEvidence is { } evidence && (!Enum.IsDefined(evidence.Source) || evidence.Attacks < 0
                    || !ValidCandidates(evidence.Taals, indian: true) || !ValidCandidates(evidence.Meters, indian: false)))
                throw new InvalidDataException("A recording section has invalid taal or meter information.");

            foreach (ScoreMaatra maatra in section.Maatras)
            {
                if (maatra is null || maatra.SourcePage < (pageCount == 0 ? 0 : 1) || maatra.SourcePage > pageCount
                    || maatra.Swaras is null || maatra.Lyrics is null || maatra.Annotation is null)
                {
                    throw new InvalidDataException($"Each maatra needs a valid reference to source pages 1 to {pageCount}.");
                }

                if (maatra.StemNotes is { Count: > 0 } stemNotes && (!score.HasRecordingStems || stemNotes.Any(note =>
                    note.Stem is not (RecordingStem.Bass or RecordingStem.Drums or RecordingStem.Other)
                    || note.IsDrone && (!score.HasDrone || note.Stem != RecordingStem.Bass)
                    || note.Note is < 0 or > 127 || note.Velocity is < 1 or > 127
                    || note.Offset is < 0 or >= RecordingStemNote.UnitsPerMaatra || note.Length <= 0)))
                    throw new InvalidDataException("The score contains an invalid recording stem note.");

                if (maatra.Swaras.Count > 0)
                    MaatraNotation.Validate(maatra.Swaras);
                if (maatra.Chord is { } chord && (!Enum.IsDefined(chord.Root) || chord.Offsets is not { Count: >= 1 and <= 3 }
                    || chord.Offsets.Any(offset => offset is < -12 or > 23)
                    || !chord.Offsets.Any(offset => (offset + 12) % 12 == (int)chord.Root)))
                    throw new InvalidDataException("The saved chord has an invalid root or voicing.");
            }
        }

        ScoreMaatra[] written = score.Sections.SelectMany(section => section.Maatras).ToArray();
        int maatraCount = written.Length;
        Dictionary<Guid, int> anchors = [];
        List<(Guid Target, int Position)> meends = [];
        int position = 0;

        for (int index = 0; index < maatraCount; index++)
        {
            ScoreMaatra maatra = written[index];
            if (maatra.BorrowedFrom is int source && (maatra.Swaras.Count != 0
                || source < 0 || source >= index || written[source].Swaras.Count == 0))
            {
                throw new InvalidDataException($"Maatra {index + 1} must borrow from an earlier written maatra with swaras.");
            }

            foreach (SwaraEvent swara in maatra.Swaras)
            {
                if (swara.AnchorId is Guid anchor && !anchors.TryAdd(anchor, position))
                    throw new InvalidDataException($"Maatra {index + 1} has a duplicate meend anchor.");

                if (swara.MeendTargetId is Guid target)
                    meends.Add((target, position));

                position++;
            }
        }

        if (meends.Any(link => !anchors.TryGetValue(link.Target, out int end) || end <= link.Position))
            throw new InvalidDataException("A meend must end on a later written swara. Repair or clear the link before saving.");
        if (score.Passes is null || score.Passes.Any(pass => pass is null
            || string.IsNullOrWhiteSpace(pass.Name) || pass.StartMaatra < 0
            || pass.MaatraCount <= 0 || pass.StartMaatra > maatraCount - pass.MaatraCount))
        {
            throw new InvalidDataException("A repeat pass points outside the written score.");
        }
        bool sourceTiming = RecordingTimingMap.HasExplicitTiming(score);
        if ((sourceTiming || score.Sections.Any(section => section.RecordingTiming.HasValue))
            && (pageCount != 0 || score.RecordingSa is null))
            throw new InvalidDataException("Source timing is only available for a recording score.");
        if (sourceTiming)
            _ = RecordingTimingMap.Create(score);
    }

    private static bool ValidCandidates(IReadOnlyList<RhythmCandidate>? candidates, bool indian)
        => candidates is { Count: <= 3 } && candidates.All(candidate => candidate is not null
            && candidate.Rhythm is { } rhythm && rhythm.IsValid() && !rhythm.IsUnknown()
            && (rhythm.TaalName is not null) == indian && double.IsFinite(candidate.Fit) && candidate.Fit is >= 0 and <= 1);

    private sealed record Document(int Version, CompositionScore Score);
}

internal sealed record ScoreRevision(string Id, byte[] Document);

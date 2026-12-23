using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NAudio.Midi;
using PdfSharp.Pdf.IO;
using SaReGaMidi.Music;
using SaReGaMidi.Music.Audio;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

internal static partial class OfflinePackageVerification
{
    private static async Task VerifySuppliedFixturesAsync(string data, string folder, List<Check> checks)
    {
        string models = Path.Combine(AppContext.BaseDirectory, "Models");
        List<string> failures = [];
        await CheckFixtureAsync("Apni Dhun Mein", () => VerifyScanFixtureAsync(folder, "Apni Dhun Mein", "Keharwa",
            Path.Combine(data, "Notation_1_2.jpg"), Path.Combine(data, "Notation_1_1.jpg")));
        await CheckFixtureAsync("Ranjish Hi Sahi", () => VerifyScanFixtureAsync(folder, "Ranjish Hi Sahi", "Dadra",
            Path.Combine(data, "Notation_2_3.jpg"), Path.Combine(data, "Notation_2_2.jpg"), Path.Combine(data, "Notation_2_1.jpg")));
        await CheckFixtureAsync("Laagi Re Toh Se Laagi", () => VerifyRecordingFixtureAsync(folder, models,
            Path.Combine(data, "Laagi Re Toh Se Laagi.mp3"), RecordingLead.Vocals));
        await CheckFixtureAsync("Raag Malkauns [Raag Jazz Style]", () => VerifyRecordingFixtureAsync(folder, models,
            Path.Combine(data, "Raag Malkauns [Raag Jazz Style].mp3"), RecordingLead.Original));
        if (failures.Count > 0)
            throw new InvalidDataException(string.Join(Environment.NewLine, failures));
        return;

        async Task CheckFixtureAsync(string name, Func<Task<string>> verify)
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            try
            {
                string detail = await verify();
                checks.Add(new Check(name, Math.Round(elapsed.Elapsed.TotalSeconds, 2), detail));
            }
            catch (Exception error)
            {
                failures.Add($"{name}: {error}");
                checks.Add(new Check(name, Math.Round(elapsed.Elapsed.TotalSeconds, 2), $"Failed. {error.Message}"));
            }
        }
    }

    private static async Task<string> VerifyScanFixtureAsync(string folder, string title, string taalName, params string[] paths)
    {
        Taal taal = TaalCatalog.FindByName(taalName) ?? throw new InvalidDataException($"Unknown taal {taalName}.");
        SourcePage[] pages = paths.Select(SourcePage.Load).ToArray();
        RecognitionDraft? recognized = null;
        CompositionWorkspace saved = await CompositionWorkspace.ImportAsync(folder, pages, async (staged, token) =>
        {
            recognized = await Task.Run(() => ScanRecognition.GenerateAsync(staged, taal, title, token), token);
            return recognized.Score;
        });
        CompositionWorkspace reopened = CompositionWorkspace.Open(saved.FolderPath);
        CompositionScore score = await LoadScoreAsync(reopened);
        Require(reopened.Pages.Select(page => page.OriginalName).SequenceEqual(paths.Select(Path.GetFileName)),
            "The saved scan order does not match printed page order.");
        Require(reopened.Pages.Zip(paths).All(pair => File.ReadAllBytes(pair.First.FilePath).SequenceEqual(File.ReadAllBytes(pair.Second))),
            "One of the saved scans differs from the source page.");
        Require(recognized is { MissingPages.Count: 0 }, "OCR did not generate notation for every page.");
        ScoreMaatra[] cells = score.Sections.SelectMany(section => section.Maatras).ToArray();
        for (int page = 1; page <= pages.Length; page++)
            Require(cells.Any(cell => cell.SourcePage == page && cell.Swaras.Any(note => note.Pitch.HasValue)),
                $"OCR found no pitched swara on page {page}.");
        Require(score.TaalName == taal.Name && cells.Any(cell => cell.Lyrics.Any(char.IsLetter)),
            "The reopened draft lost its taal or contained no lyrics.");

        int unclear = cells.Sum(cell => cell.Swaras.Count(note => note.Kind == SwaraEventKind.Unclear));
        if (unclear > 0)
        {
            // The editor requires a decision for each unclear swara before exporting MIDI.
            // Mark it as a rest in the test copy so no unverified pitch is introduced.
            CompositionScore reviewed = score with
            {
                Sections = score.Sections.Select(section => section with
                {
                    Maatras = section.Maatras.Select(cell => cell.Swaras.Any(note => note.Kind == SwaraEventKind.Unclear)
                        ? cell with
                        {
                            Swaras = cell.Swaras.Select(note => note.Kind == SwaraEventKind.Unclear
                                ? new SwaraEvent(SwaraEventKind.Silence, null, note.Duration) : note).ToArray()
                        }
                        : cell).ToArray()
                }).ToArray()
            };
            await new ScoreFile(reopened.FolderPath, reopened.Pages.Count).SaveAsync(reviewed);
            score = await LoadScoreAsync(CompositionWorkspace.Open(reopened.FolderPath));
            Require(ScoreFile.CaptureRevision(score).Id == ScoreFile.CaptureRevision(reviewed).Id,
                "The reviewed scan did not reopen at its saved revision.");
        }
        (MidiFile midi, int pdfPages) = await VerifyFixtureExportsAsync(reopened, score);
        CheckMidiParts(midi, ("Melody", 1, true), ($"Theka - {taal.Name}", 10, true),
            ("Chords", 2, true), ("Bass", 3, true));
        return $"{pages.Length} ordered source pages; {cells.Length} maatras; {recognized!.ReviewCount} OCR review flags; " +
            $"{unclear} unclear swaras marked as rests for export; {pdfPages} PDF pages; four active MIDI parts";
    }

    private static async Task<string> VerifyRecordingFixtureAsync(string folder, string models, string path, RecordingLead lead)
    {
        CancellationToken token = CancellationToken.None;
        Progress<RecordingProgress> progress = new();
        using RecordingAnalysisJob job = new(path, Path.Combine(folder, $"fixture-{Guid.NewGuid():N}"), models);
        RecordingInput input = RecordingAnalysisJob.Inspect(path);
        await job.CheckPreparationAsync(input.Channels, progress, token);
        await job.SeparateAsync(progress, token);
        CompositionScore detected = await job.AnalyzeTimingAsync(progress, token);
        CompositionScore timing = await job.RefreshTimingRhythmAsync(ReviewFixtureTiming(detected), token);
        CompositionScore score = await job.AnalyzePreparedAsync(lead, progress, token, timing);
        RecordingMelodyReview melody = new(score);
        RecordingMelodyNote? first = melody.Notes.FirstOrDefault(note => note.IsEditable && melody.MeendTargets(note.Index).Any());
        Require(first is not null, "The full recording did not produce a continuous melody phrase for ornament review.");
        RecordingMelodyNote target = melody.MeendTargets(first!.Index).First();
        melody.SetMeend(first.Index, target.Index);
        melody.SetKan(first.Index, new SwaraPitch(Swara.Ni, Saptak.Mandra));
        CompositionWorkspace saved = await job.SaveAsync(folder, melody.Score, token);

        CompositionWorkspace reopened = CompositionWorkspace.Open(saved.FolderPath);
        CompositionScore reviewed = await LoadScoreAsync(reopened);
        Require(reopened.RecordingPath is string original && File.ReadAllBytes(original).SequenceEqual(File.ReadAllBytes(path)),
            "The saved recording differs from the source.");
        Require(reviewed.LeadEvidence is { Contour.Count: > 0 } evidence && evidence.Source == lead,
            "The reviewed lead and pitch contour did not survive reopening.");
        RecordingMelodyReview reopenedMelody = new(reviewed);
        RecordingTimingMap map = reopenedMelody.Timing;
        Require(map.Points.SequenceEqual(RecordingTimingMap.Create(timing).Points)
            && reopenedMelody.CurrentMeendTarget(first.Index)?.Index == target.Index
            && reopenedMelody.CurrentNote(first.Index).KanSwara is not null,
            "The reviewed timing or ornaments changed on reopening.");
        Require(Math.Abs(map.EndSeconds - input.Duration.TotalSeconds) < .15,
            "The written score does not cover the full recording.");
        foreach (RecordingStem stem in Enum.GetValues<RecordingStem>())
            VerifyFixtureStem(Path.GetDirectoryName(reopened.RecordingPath!)!, stem, map.EndSeconds);

        (MidiFile midi, int pdfPages) = await VerifyFixtureExportsAsync(reopened, reviewed);
        RecordingStemNote[] parts = reviewed.Sections.SelectMany(section => section.Maatras)
            .SelectMany(cell => cell.StemNotes ?? []).ToArray();
        List<(string Name, int Channel, bool Audible)> expected =
        [
            ("Melody", 1, true),
            ("Drums", 10, true),
            ("Other instruments", 2, parts.Any(part => part.Stem == RecordingStem.Other)),
            ("Bass", 3, parts.Any(part => part.Stem == RecordingStem.Bass && !part.IsDrone))
        ];
        if (reviewed.HasDrone)
            expected.Add(("Drone", 4, true));
        CheckMidiParts(midi, expected.ToArray());

        IList<MidiEvent> leadTrack = midi.Events.Single(track => TrackName(track) == "Melody");
        Require(leadTrack.OfType<PitchWheelChangeEvent>().Any(item => item.Pitch != 8192)
            && leadTrack.OfType<TextEvent>().Any(item => item.MetaEventType == MetaEventType.Marker && item.Text == "Downbeat"),
            "MIDI is missing the reviewed meend bend or section downbeat.");
        double timingError = CheckMidiTiming(midi, leadTrack, reviewed, map);
        return $"{input.Duration.TotalSeconds:0.0} s, four saved stems; {map.MaatraCount} maatras; {pdfPages} PDF pages; " +
            $"{expected.Count} MIDI tracks; maximum MIDI anchor error {timingError * 1000:0.00} ms";
    }

    private static CompositionScore ReviewFixtureTiming(CompositionScore timing)
    {
        RecordingTimingMap map = RecordingTimingMap.Create(timing);
        int first = 0;
        for (int index = 0; index < timing.Sections.Count; index++)
        {
            int end = first + timing.Sections[index].Maatras.Count;
            double startSeconds = map.SourceSeconds(first);
            double span = map.SourceSeconds(end) - startSeconds;
            first = end;
            if (span < 12)
                continue;

            CompositionScore split = RecordingTempoAnalysis.SplitRegion(timing, index, startSeconds + span / 3);
            CompositionScore opening = RecordingTempoAnalysis.ReviseRegion(split, index, RecordingTimingKind.Free, null);
            CompositionScore metered = RecordingTempoAnalysis.ReviseRegion(opening, index + 1, RecordingTimingKind.Metered, 110);
            ScoreSection[] sections = metered.Sections.ToArray();
            sections[index + 1] = sections[index + 1] with { Rhythm = new SectionRhythm(null, new WesternMeter(6, 8), 1, .5) };
            return metered with { Sections = sections };
        }

        throw new InvalidDataException("The fixture has no long enough source section to verify timing edits.");
    }

    private static void VerifyFixtureStem(string folder, RecordingStem stem, double seconds)
    {
        using DemucsStemWave wave = new(Path.Combine(folder, $"{DemucsSeparation.StemName(stem)}.wav"));
        Require(Math.Abs(wave.Frames / (double)DemucsSeparation.SampleRate - seconds) < .15,
            $"The {stem} stem does not cover the full source timeline.");
        float[] probe = new float[DemucsSeparation.SampleRate];
        bool audible = false;
        foreach (int portion in new[] { 2, 5, 8 })
        {
            int count = wave.ReadAt((int)((long)wave.Frames * portion / 10), probe);
            audible |= probe.Take(count).Any(sample => Math.Abs(sample) > .0001f);
        }
        Require(audible, $"The {stem} WAV was silent at all three probe positions.");
    }

    private static async Task<(MidiFile Midi, int PdfPages)> VerifyFixtureExportsAsync(CompositionWorkspace workspace, CompositionScore score)
    {
        ArtifactHistory history = new(workspace);
        string expectedRevision = ScoreFile.CaptureRevision(score).Id;
        ScorePass passage = new("Whole written score", 0, score.Sections.Sum(section => section.Maatras.Count));
        int sa = score.RecordingSa ?? 60;
        int tempo = score.RecordingTempo ?? 90;
        ArtifactEntry midi = history.Publish(score, ArtifactKind.Midi, new ArtifactSettings(passage, sa, tempo, 5, false),
            path => File.WriteAllBytes(path, MidiScoreExport.Render(score, passage, sa, tempo)));
        ArtifactEntry pdf = PublishNotationPdf(workspace, score);

        IReadOnlyList<ArtifactEntry> artifacts = history.Read();
        Require(artifacts.Count == 2 && artifacts.All(item => item.Metadata?.Revision == expectedRevision
            && item.RevisionStatus == "Current saved revision" && File.Exists(item.SnapshotPath)),
            "PDF and MIDI do not identify the same saved score revision.");
        foreach (ArtifactEntry artifact in artifacts)
        {
            string snapshotFolder = Path.GetDirectoryName(artifact.SnapshotPath)!;
            Require(ScoreFile.ReadSavedRevision(snapshotFolder) == expectedRevision
                && File.Exists(Path.Combine(snapshotFolder, "source-manifest.json")),
                "An exported score snapshot or its source manifest is missing.");
        }

        using var document = PdfReader.Open(pdf.Path, PdfDocumentOpenMode.Import);
        int images = 0;
        foreach (var page in document.Pages)
            images += page.Elements.GetDictionary("/Resources")?.Elements.GetDictionary("/XObject")?.Elements.Count ?? 0;
        Require(document.PageCount > 0 && document.Info.Title == score.Title && images > 1,
            "The PDF did not reopen with rendered notation rows.");
        await new ScoreFile(workspace.FolderPath, workspace.Pages.Count).SaveAsync(score with { Title = score.Title + " (reviewed)" });
        Require(history.Read().All(item => item.RevisionStatus == "Different from saved score"),
            "The export history did not recognize the later saved revision.");

        return (new MidiFile(midi.Path), document.PageCount);
    }

    private static ArtifactEntry PublishNotationPdf(CompositionWorkspace workspace, CompositionScore score)
    {
        TranscriptionWindow editor = new(workspace, 0, studioWorkspace: true);
        try
        {
            editor.DisplayScore(score);
            FrameworkElement layout = (FrameworkElement)editor.Content;
            Size area = new(1440, 900);
            layout.Measure(area);
            layout.Arrange(new Rect(area));
            layout.UpdateLayout();
            (ArtifactSettings settings, Action<string> render) = editor.PrepareNotationPdf(score);
            return new ArtifactHistory(workspace).Publish(score, ArtifactKind.Pdf, settings, render);
        }
        finally
        {
            editor.Close();
        }
    }

    private static void CheckMidiParts(MidiFile midi, params (string Name, int Channel, bool Audible)[] expected)
    {
        Require(midi.FileFormat == 1 && midi.Tracks == expected.Length, "The saved MIDI does not have the expected separate tracks.");
        foreach ((string name, int channel, bool audible) in expected)
        {
            IList<MidiEvent>? track = midi.Events.SingleOrDefault(items => TrackName(items) == name);
            Require(track is not null, $"MIDI track '{name}' is missing.");
            NoteOnEvent[] notes = track!.OfType<NoteOnEvent>().Where(note => note.Velocity > 0).ToArray();
            Require((!audible || notes.Length > 0) && notes.All(note => note.Channel == channel),
                $"MIDI track '{name}' has missing or incorrectly routed notes.");
        }
    }

    private static string? TrackName(IEnumerable<MidiEvent> track) =>
        track.OfType<TextEvent>().FirstOrDefault(item => item.MetaEventType == MetaEventType.SequenceTrackName)?.Text;

    private static double CheckMidiTiming(MidiFile midi, IList<MidiEvent> lead, CompositionScore score, RecordingTimingMap map)
    {
        const double tolerance = .005;
        ScorePass whole = new("Whole written score", 0, map.MaatraCount);
        RecordingMidiGrid grid = new(score, whole, midi.DeltaTicksPerQuarterNote);
        long expectedEnd = grid.MidiTick((long)map.MaatraCount * midi.DeltaTicksPerQuarterNote);
        Require(midi.Events.All(track => track.LastOrDefault() is MetaEvent
            { MetaEventType: MetaEventType.EndTrack } end && end.AbsoluteTime == expectedEnd),
            "The separate MIDI parts do not end at the reviewed score boundary.");
        TempoEvent[] tempo = lead.OfType<TempoEvent>().ToArray();
        Require(tempo.Length >= 2, "The reviewed changing tempo did not reach the MIDI file.");

        int index = 0;
        long previous = 0;
        double elapsed = 0;
        double secondsPerTick = .5 / midi.DeltaTicksPerQuarterNote;
        double maxError = 0;
        foreach (RecordingTimingMap.TimingPoint point in map.Points)
        {
            long writtenTick = (long)Math.Round(point.Maatra * midi.DeltaTicksPerQuarterNote);
            long tick = grid.MidiTick(writtenTick);
            while (index < tempo.Length && tempo[index].AbsoluteTime <= tick)
            {
                elapsed += (tempo[index].AbsoluteTime - previous) * secondsPerTick;
                previous = tempo[index].AbsoluteTime;
                secondsPerTick = tempo[index++].MicrosecondsPerQuarterNote / (1_000_000d * midi.DeltaTicksPerQuarterNote);
            }
            double seconds = elapsed + (tick - previous) * secondsPerTick;
            maxError = Math.Max(maxError, Math.Abs(seconds - (point.Seconds - map.StartSeconds)));
        }

        Require(maxError < tolerance, $"Exported MIDI timing drifted by {maxError * 1000:0.00} ms.");
        return maxError;
    }
}

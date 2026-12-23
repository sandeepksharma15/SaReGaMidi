using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public partial class TranscriptionWindow : Window
{
    #region Fields

    private readonly CompositionWorkspace _workspace;
    private readonly ScoreFile _scoreFile;
    private readonly bool _studioDemo;
    private readonly bool _studioWorkspace;
    private readonly ObservableCollection<TranscriptionRow> _rows = [];
    private readonly List<PassSelection> _passes = [];
    private bool _busy;
    private bool _canEdit;
    private bool _dirty;
    private int? _recordingSa;
    private bool _hasRecordingStems;
    private double? _recordingEndSeconds;
    private RecordingLeadEvidence? _leadEvidence;
    private double? _recordingSaCents;
    private bool _hasDrone;
    private Guid? _droneRevision;

    #endregion

    #region Constructors

    internal TranscriptionWindow(CompositionWorkspace workspace, int selectedPage, bool studioDemo = false, bool studioWorkspace = false)
    {
        _workspace = workspace;
        _studioDemo = studioDemo;
        _studioWorkspace = studioWorkspace || studioDemo;
        _scoreFile = new ScoreFile(workspace.FolderPath, workspace.Pages.Count);
        InitializeComponent();
        if (_studioWorkspace)
        {
            EditorHeading.Text = _studioDemo ? "Score · Demo" : "Composition score";
            ExportButton.Content = "Generate _MIDI…";
            BackToStudioButton.Visibility = Visibility.Visible;
            Grid.SetColumn(SourcePanel, 2);
            Grid.SetColumn(EditorPanel, 0);
            FirstPane.MinWidth = 500;
            FirstPane.Width = new GridLength(3, GridUnitType.Star);
            SecondPane.MinWidth = 220;
            SecondPane.Width = new GridLength(2, GridUnitType.Star);
        }

        SourcePages.ItemsSource = workspace.Pages.Select((page, index) => $"{index + 1:D2}   {page.OriginalName}").ToArray();
        SourcePages.SelectedIndex = Math.Max(0, selectedPage);
        TaalBox.ItemsSource = workspace.RecordingPath is null ? TaalCatalog.All
            : TaalCatalog.All.Prepend(TaalCatalog.RecordingGrid);
        if (workspace.RecordingPath is string recording)
        {
            TaalLabel.Content = "Default notation grid";
            SourcePages.Visibility = Visibility.Collapsed;
            ScanScroll.Visibility = Visibility.Collapsed;
            RecordingScroll.Visibility = Visibility.Visible;
            RecordingTitle.Text = workspace.RecordingName;
            RefreshRecordingSources(recording);
            ((Panel)PlayButton.Parent).Children.Remove(PlayButton);
            RecordingPlaySlot.Content = PlayButton;
            InitializeRecordingTransport();
            ThekaBox.IsChecked = false;
            ChordsBox.IsChecked = false;
            BassBox.IsChecked = false;
            ThekaBox.IsEnabled = false;
            ChordsBox.IsEnabled = false;
            BassBox.IsEnabled = false;
            ShowChords.Visibility = Visibility.Collapsed;
            ApplyRecordingSaButton.Visibility = RecordingAnalysisPanel.Visibility = Visibility.Visible;
            string folder = Path.GetDirectoryName(recording)!;
            EditorLeadBox.ItemsSource = RecordingReview.Options(File.Exists(Path.Combine(folder, "vocals.wav")),
                File.Exists(Path.Combine(folder, "other.wav")));
            AnalyzeSavedBass.Visibility = File.Exists(Path.Combine(folder, "bass.wav"))
                ? Visibility.Visible : Visibility.Collapsed;
        }
        MaatraGrid.ItemsSource = _rows;
        AnalysisSa.ItemsSource = Enumerable.Range(48, 36).Select(note => Music.WesternNoteNames.Format(note)).ToArray();
        AnalysisSa.SelectedIndex = 61 - 48;
        UpdateBeats();
    }

    #endregion

    #region Properties

    internal bool Saved { get; private set; }

    internal bool GeneratedStudioArtifact { get; private set; }

    #endregion

    #region Methods

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_busy)
        {
            e.Cancel = true;
            return;
        }

        if (!_dirty && !CommitGrid())
            _dirty = true;

        if (_dirty && !e.Cancel)
        {
            e.Cancel = MessageBox.Show(this, "Close and discard the unsaved score changes?", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes;
        }
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= Window_Loaded;
        _busy = true;
        StatusText.Text = "Opening the score...";

        try
        {
            CompositionScore? score = await _scoreFile.LoadAsync();
            if (score is not null)
                DisplayScore(score);
            if (_workspace.RecordingPath is not null)
                LoadRecordingDuration();

            _canEdit = true;
            GenerateDraftButton.Visibility = _workspace.RecordingPath is null && !_studioDemo ? Visibility.Visible : Visibility.Collapsed;
            ReferenceButton.Visibility = score is null && RanjishHiSahiDraft.Matches(_workspace.Pages)
                ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = score is null
                ? "Choose a taal, then generate a draft or enter the first maatra."
                : _workspace.RecordingPath is null ? "Score loaded. Select a maatra to find its source page."
                    : "Review the estimated Sa, timing and ornaments against the recording.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidDataException or JsonException or FormatException)
        {
            StatusText.Text = $"Could not open score.json. {exception.Message}";
        }
        finally
        {
            _busy = false;
            UpdateActions();
        }
    }

    private sealed record RecordingSource(string Label, string Path);

    private void RefreshRecordingSources(string recording)
    {
        string folder = Path.GetDirectoryName(recording)!;
        List<RecordingSource> sources = [new("Original recording", recording)];
        if (RecordingAnalysisJob.SavedPreparedPath(recording) is string prepared)
            sources.Add(new RecordingSource("Prepared recording", prepared));
        foreach (RecordingStem stem in Enum.GetValues<RecordingStem>())
        {
            string path = Path.Combine(folder, $"{DemucsSeparation.StemName(stem)}.wav");
            if (File.Exists(path))
                sources.Add(new RecordingSource(stem == RecordingStem.Other ? "Other instruments" : stem.ToString(), path));
        }
        if (_hasDrone)
        {
            string derivativeFolder = RecordingBassSplit.AudioFolder(folder, _droneRevision);
            foreach ((string label, string name) in new[] { ("Moving bass", RecordingBassSplit.MovingBassName), ("Drone", RecordingBassSplit.DroneName) })
            {
                string path = Path.Combine(derivativeFolder, name);
                if (File.Exists(path))
                    sources.Add(new RecordingSource(label, path));
            }
        }

        string? picked = (RecordingSourceBox.SelectedItem as RecordingSource)?.Label;
        RecordingSourceBox.ItemsSource = sources;
        RecordingSourceBox.SelectedItem = sources.FirstOrDefault(source => source.Label == picked) ?? sources[0];
    }

    private void Reference_Click(object sender, RoutedEventArgs e)
    {
        if (!CommitGrid() || (_dirty && MessageBox.Show(this, "Replace the current unsaved draft?", Title,
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes))
        {
            return;
        }

        DisplayScore(RanjishHiSahiDraft.Create());
        ReferenceButton.Visibility = Visibility.Collapsed;
        _dirty = true;
        UpdateActions();
        StatusText.Text = "Draft loaded for all three pages. Review uncertain swaras, ornaments, and return cues before saving.";
    }

    private void BackToStudio_Click(object sender, RoutedEventArgs e) => Close();

    private void ExportMidi_Click(object sender, RoutedEventArgs e)
    {
        if (!_canEdit || _busy || !CommitGrid())
            return;
        try
        {
            CompositionScore score = BuildScore();
            MidiExportWindow? options = ChooseMidiSettings(score, playback: false);
            if (options is null)
                return;

            score = BuildScore();
            ArtifactSettings settings = new(options.Passage, options.Sa, options.Tempo, (int)RareCutoff.Value, options.SmoothChords);
            byte[] midi = MidiScoreExport.Render(score, options.Passage, options.Sa, options.Tempo,
                rareCutoff: settings.RareCutoff, smoothChords: settings.SmoothChords);
            WriteExport(score, ArtifactKind.Midi, settings, path => File.WriteAllBytes(path, midi));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidDataException or FormatException or ArgumentException or OverflowException)
        {
            StatusText.Text = $"Could not export MIDI. {exception.Message}";
        }
    }

    private void WriteExport(CompositionScore score, ArtifactKind kind, ArtifactSettings settings, Action<string> write)
    {
        string format = kind == ArtifactKind.Midi ? "MIDI" : "PDF";
        if (_studioWorkspace)
        {
            ArtifactEntry artifact = new ArtifactHistory(_workspace).Publish(score, kind, settings, write);
            GeneratedStudioArtifact = true;
            StatusText.Text = $"Exported {format} for revision {artifact.Metadata!.Revision[..12]}. Open it in Artifacts.";
            return;
        }

        string folder = Path.Combine(_workspace.FolderPath, "artifacts");
        Directory.CreateDirectory(folder);
        string title = string.Join("_", score.Title.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
        Microsoft.Win32.SaveFileDialog dialog = new()
        {
            Title = $"Export {format}",
            InitialDirectory = folder,
            FileName = string.IsNullOrEmpty(title) ? "Composition" : title,
            Filter = kind == ArtifactKind.Midi ? "MIDI file (*.mid)|*.mid" : "PDF document (*.pdf)|*.pdf",
            DefaultExt = kind == ArtifactKind.Midi ? ".mid" : ".pdf"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        string temporary = Path.Combine(Path.GetDirectoryName(dialog.FileName)!, $"{Guid.NewGuid():N}.tmp");
        try
        {
            write(temporary);
            File.Move(temporary, dialog.FileName, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        StatusText.Text = $"Exported {format} to {dialog.FileName}";
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!_canEdit || _busy || !CommitGrid())
            return;

        _busy = true;
        UpdateActions();

        try
        {
            await _scoreFile.SaveAsync(BuildScore());
            _dirty = false;
            Saved = true;
            ReferenceButton.Visibility = Visibility.Collapsed;
            StatusText.Text = $"Saved {_rows.Count} maatras to score.json.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidDataException or FormatException)
        {
            StatusText.Text = exception.Message;
        }
        finally
        {
            _busy = false;
            UpdateActions();
        }
    }

    internal void DisplayScore(CompositionScore score, bool restoreReferenceLayout = true)
    {
        if (restoreReferenceLayout && RanjishHiSahiDraft.Matches(_workspace.Pages))
            score = RanjishHiSahiDraft.RestoreBorrowedPickup(
                RanjishHiSahiDraft.RestorePrintedLines(RanjishHiSahiDraft.RestorePasses(score)));

        if (score.RecordingSa is int sa)
        {
            _sa = sa;
            _recordingSa = sa;
            AnalysisSa.SelectedIndex = sa - 48;
        }
        _recordingEndSeconds = score.RecordingEndSeconds;
        _leadEvidence = score.LeadEvidence;
        _recordingSaCents = score.RecordingSaCents;
        _hasDrone = score.HasDrone;
        _droneRevision = score.DroneRevision;
        DroneBox.Visibility = _hasDrone ? Visibility.Visible : Visibility.Collapsed;
        if (_workspace.RecordingPath is string recording)
        {
            RefreshRecordingSources(recording);
            AnalysisSaCents.Text = _recordingSaCents.GetValueOrDefault().ToString("0.0");
            var options = (IReadOnlyList<RecordingLeadOption>)EditorLeadBox.ItemsSource;
            EditorLeadBox.SelectedItem = options.FirstOrDefault(option => option.Source == (_leadEvidence?.Source
                ?? (score.HasRecordingStems ? RecordingLead.Vocals : RecordingLead.Original))) ?? options[^1];
        }
        _hasRecordingStems = score.HasRecordingStems;
        if (_hasRecordingStems)
        {
            ThekaBox.Content = "Drums";
            ChordsBox.Content = "Other";
            ThekaBox.IsChecked = ChordsBox.IsChecked = BassBox.IsChecked = true;
            ThekaBox.IsEnabled = BassBox.IsEnabled = true;
            ChordsBox.IsEnabled = _leadEvidence?.Source != RecordingLead.Other;
        }
        if (score.RecordingTempo is int tempo)
            _tempo = tempo;

        _passes.Clear();
        TitleBox.Text = score.Title;
        TaalBox.SelectedItem = TaalCatalog.FindByName(score.TaalName);
        _rows.Clear();

        foreach (ScoreSection section in score.Sections)
        {
            int? startBeat = section.StartBeat;
            foreach (ScoreMaatra maatra in section.Maatras)
            {
                _rows.Add(new TranscriptionRow
                {
                    SourcePage = maatra.SourcePage,
                    Section = RanjishHiSahiDraft.DisplaySectionName(section.Name),
                    StartBeat = startBeat,
                    RecordingBpm = section.RecordingBpm,
                    RecordingTiming = section.RecordingTiming,
                    Rhythm = startBeat.HasValue ? section.Rhythm : null,
                    RhythmEvidence = startBeat.HasValue ? section.RhythmEvidence : null,
                    RecordingAnchors = maatra.RecordingAnchors,
                    StemNotes = maatra.StemNotes,
                    Swaras = maatra.Swaras.Count == 0 ? string.Empty : MaatraNotation.Format(maatra.Swaras),
                    IsBlank = maatra.Swaras.Count == 0,
                    BorrowedFrom = maatra.BorrowedFrom is int source ? _rows[source] : null,
                    Lyrics = maatra.Lyrics,
                    ShowGrouping = maatra.ShowGrouping,
                    Chord = maatra.Chord,
                    StartsPrintedLine = maatra.StartsPrintedLine,
                    Annotation = maatra.Annotation
                });

                startBeat = null;
            }
        }

        foreach (ScorePass pass in score.Passes)
            _passes.Add(new PassSelection(pass.Name, _rows[pass.StartMaatra], _rows[pass.StartMaatra + pass.MaatraCount - 1]));

        MaatraGrid.SelectedIndex = 0;
        UpdateBeats();
    }

    private CompositionScore BuildScore(int chordIndex = -1, ChordChoice? chord = null)
    {
        if (TaalBox.SelectedItem is not Taal taal)
            throw new InvalidDataException("Choose a taal before saving the score.");

        List<ScoreSection> sections = [];
        string? currentName = null;
        List<ScoreMaatra> maatras = [];

        for (int index = 0; index < _rows.Count; index++)
        {
            TranscriptionRow row = _rows[index];
            string sectionName = row.Section.Trim();
            if (string.IsNullOrWhiteSpace(sectionName))
                throw new InvalidDataException($"Row {index + 1} needs a section name.");

            if (!string.Equals(sectionName, currentName, StringComparison.OrdinalIgnoreCase) || row.StartBeat.HasValue)
            {
                if (row.StartBeat is not int startBeat || startBeat < 1 || startBeat > taal.MaatraCount)
                    throw new InvalidDataException($"Enter a start beat from 1 to {taal.MaatraCount} in row {index + 1}.");

                currentName = sectionName;
                maatras = [];
                sections.Add(new ScoreSection(sectionName, startBeat, maatras.AsReadOnly())
                {
                    RecordingBpm = row.RecordingBpm,
                    RecordingTiming = row.RecordingTiming,
                    Rhythm = row.Rhythm,
                    RhythmEvidence = row.RhythmEvidence
                });
            }

            try
            {
                IReadOnlyList<SwaraEvent> events = row.IsBlank && string.IsNullOrWhiteSpace(row.Swaras)
                    ? [] : MaatraNotation.Parse(row.Swaras);
                maatras.Add(new ScoreMaatra(row.SourcePage, events, row.Lyrics, row.Annotation)
                {
                    ShowGrouping = row.ShowGrouping,
                    StemNotes = row.StemNotes,
                    RecordingAnchors = row.RecordingAnchors,
                    Chord = index == chordIndex ? chord : row.Chord,
                    StartsPrintedLine = row.StartsPrintedLine,
                    BorrowedFrom = events.Count == 0 && row.BorrowedFrom is TranscriptionRow source
                        ? _rows.IndexOf(source) : null
                });
            }
            catch (FormatException exception)
            {
                throw new FormatException($"Row {index + 1}: {exception.Message}", exception);
            }
        }

        return new CompositionScore(TitleBox.Text.Trim(), taal.Name, sections.AsReadOnly())
        {
            RecordingSa = _recordingSa,
            HasRecordingStems = _hasRecordingStems,
            RecordingTempo = _workspace.RecordingPath is null ? null : _tempo,
            RecordingEndSeconds = _recordingEndSeconds,
            LeadEvidence = _leadEvidence,
            RecordingSaCents = _recordingSaCents,
            HasDrone = _hasDrone,
            DroneRevision = _droneRevision,
            Passes = _passes.Select(pass =>
            {
                int start = _rows.IndexOf(pass.First);
                int end = _rows.IndexOf(pass.Last);
                return new ScorePass(pass.Name, start, end - start + 1);
            }).ToArray()
        };
    }

    private void Add_Click(object sender, RoutedEventArgs e)
        => InsertRow(_rows.Count);

    private void Insert_Click(object sender, RoutedEventArgs e)
        => InsertRow(MaatraGrid.SelectedIndex >= 0 ? MaatraGrid.SelectedIndex : _rows.Count);

    private void InsertRow(int index)
    {
        if (!CommitGrid())
            return;

        TranscriptionRow? neighbor = index < _rows.Count ? _rows[index] : _rows.LastOrDefault();
        TranscriptionRow row = new()
        {
            SourcePage = SourcePages.SelectedIndex + 1,
            Section = neighbor?.Section ?? string.Empty,
            RecordingBpm = neighbor?.RecordingBpm,
            RecordingTiming = neighbor?.RecordingTiming,
            StartsPrintedLine = index < _rows.Count ? neighbor?.StartsPrintedLine : null,
            StartBeat = neighbor is null ? 1 : index < _rows.Count ? neighbor.StartBeat : null
        };

        if (index < _rows.Count && neighbor is not null)
        {
            if (neighbor.StartBeat.HasValue)
            {
                row.Rhythm = neighbor.Rhythm?.WithSectionStart(-1);
                neighbor.Rhythm = null;
            }
            neighbor.StartBeat = null;
            if (neighbor.StartsPrintedLine == true)
                neighbor.StartsPrintedLine = false;
        }

        _rows.Insert(index, row);
        ClearRhythmEvidence();
        MaatraGrid.Items.Refresh();
        MaatraGrid.SelectedItem = row;
        MaatraGrid.ScrollIntoView(row);
        MarkEdited();
        UpdateBeats();

        if (ScoreTabs.SelectedIndex == 0)
            EditMaatra(index);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (!CommitGrid() || MaatraGrid.SelectedIndex < 0)
            return;

        int index = MaatraGrid.SelectedIndex;
        TranscriptionRow removed = _rows[index];
        if (_rows.Any(row => row.BorrowedFrom == removed))
        {
            StatusText.Text = "Another maatra borrows the swaras from this row. Clear that link before removing it.";
            return;
        }

        if (_passes.Any(pass => pass.First == removed || pass.Last == removed))
        {
            StatusText.Text = "This maatra marks the start or end of a repeat pass. Its notes can still be edited.";
            return;
        }
        if (removed.RecordingAnchors is { Count: > 0 })
        {
            StatusText.Text = "Clear this maatra’s timing anchors before removing it.";
            return;
        }
        _rows.RemoveAt(index);

        if (removed.StartsPrintedLine == true && index < _rows.Count
            && string.Equals(removed.Section, _rows[index].Section, StringComparison.OrdinalIgnoreCase))
        {
            _rows[index].StartsPrintedLine = true;
        }

        if (removed.StartBeat.HasValue && index < _rows.Count && _rows[index].StartBeat is null
            && string.Equals(removed.Section, _rows[index].Section, StringComparison.OrdinalIgnoreCase))
        {
            _rows[index].StartBeat = removed.StartBeat;
            _rows[index].RecordingTiming = removed.RecordingTiming;
            _rows[index].RecordingBpm = removed.RecordingBpm;
            _rows[index].Rhythm = removed.Rhythm?.WithSectionStart(1);
        }

        MaatraGrid.Items.Refresh();
        MaatraGrid.SelectedIndex = Math.Min(index, _rows.Count - 1);
        ClearRhythmEvidence();
        MarkEdited();
        UpdateBeats();
    }

    private bool CommitGrid()
    {
        bool committed = MaatraGrid.CommitEdit(DataGridEditingUnit.Cell, exitEditingMode: true)
            && MaatraGrid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);

        if (!committed)
            StatusText.Text = "Correct the highlighted cell before continuing.";

        return committed;
    }

    private void SourcePages_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int index = SourcePages.SelectedIndex;
        if (index >= 0)
            ScanImage.Source = _workspace.Pages[index].Preview;

        ScanScroll.ScrollToTop();
    }

    private void MaatraGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MaatraGrid.SelectedItem is TranscriptionRow row && row.SourcePage >= 1 && row.SourcePage <= _workspace.Pages.Count)
            SourcePages.SelectedIndex = row.SourcePage - 1;
    }

    private void TitleBox_TextChanged(object sender, TextChangedEventArgs e)
        => MarkEdited();

    private void TaalBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        MarkEdited();
        UpdateBeats();
    }

    private void MaatraGrid_RowEditEnding(object sender, DataGridRowEditEndingEventArgs e)
    {
        if (e.EditAction == DataGridEditAction.Commit)
        {
            MarkEdited();
            Dispatcher.BeginInvoke(UpdateBeats);
        }
    }

    private void UpdateBeats()
    {
        int cycleLength = (TaalBox.SelectedItem as Taal)?.MaatraCount ?? 0;
        int beat = 0;
        string? section = null;
        RecordingTimingKind? kind = null;
        SectionRhythm? rhythm = null;
        bool hasRhythmEvidence = false;
        int offset = 0;

        foreach (TranscriptionRow row in _rows)
        {
            string name = row.Section.Trim();
            if (row.StartBeat.HasValue || !string.Equals(name, section, StringComparison.OrdinalIgnoreCase))
            {
                beat = row.StartBeat.GetValueOrDefault();
                kind = row.RecordingTiming;
                rhythm = row.Rhythm;
                hasRhythmEvidence = row.RhythmEvidence is not null;
                offset = 0;
            }

            row.RecordingTiming = kind;
            row.ActiveRhythm = rhythm;
            row.HasRhythmEvidence = hasRhythmEvidence;
            row.SectionOffset = offset++;
            row.Beat = beat >= 1 && beat <= cycleLength ? beat.ToString() : string.Empty;
            beat = beat >= 1 && beat <= cycleLength ? (beat % cycleLength) + 1 : 0;
            section = name;
        }

        RenderNotation();
        RefreshAnalysis();
    }

    private void MarkEdited()
    {
        if (_canEdit && !_busy)
        {
            _playbackCancellation?.Cancel();
            InvalidateRecordingTiming();
            _dirty = true;
            UpdateActions();
        }
    }

    private void UpdateActions()
    {
        PlayButton.IsEnabled = _playbackCancellation is not null || (_canEdit && !_busy && _rows.Count > 0);
        EditorPanel.IsEnabled = _canEdit && !_busy;
        RecordingPanel.IsEnabled = PlayButton.IsEnabled;
        GenerateDraftButton.IsEnabled = _recognitionCancellation is not null || (_canEdit && !_busy && _playbackCancellation is null);
        GenerateDraftButton.Content = _recognitionCancellation is not null ? "_Cancel draft"
            : _rows.Count > 0 ? "_Regenerate draft" : "_Generate draft";
        ReferenceButton.IsEnabled = _canEdit && !_busy;
        ExportButton.IsEnabled = _canEdit && !_busy && _rows.Count > 0;
        PdfButton.IsEnabled = ExportButton.IsEnabled;
        SaveButton.IsEnabled = _canEdit && !_busy;
    }

    #endregion
}

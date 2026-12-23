using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using SaReGaMidi.Music;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public partial class TranscriptionWindow
{
    private readonly Dictionary<(int Maatra, int Swara), Panel> _notationGlyphs = [];
    private (int Maatra, int Swara)? _playingPosition;
    private TranscriptionRow? _phraseAnchor;
    private TranscriptionRow? _phraseEnd;
    private readonly List<Button> _notationCells = [];

    private ScorePass? SelectedPhrase()
    {
        int anchor = _phraseAnchor is null ? -1 : _rows.IndexOf(_phraseAnchor);
        int end = _phraseEnd is null ? -1 : _rows.IndexOf(_phraseEnd);
        if (anchor < 0 || end < 0)
            return null;
        int first = Math.Min(anchor, end);
        int last = Math.Max(anchor, end);
        return new ScorePass($"Selection · maatras {first + 1}–{last + 1}", first, last - first + 1);
    }

    private void ShowPhraseSelection()
    {
        ScorePass? phrase = SelectedPhrase();
        for (int index = 0; index < _notationCells.Count; index++)
        {
            bool selected = phrase is null ? index == MaatraGrid.SelectedIndex
                : index >= phrase.StartMaatra && index < phrase.StartMaatra + phrase.MaatraCount;
            if (selected)
                _notationCells[index].SetResourceReference(BackgroundProperty, "SelectionBrush");
            else
                _notationCells[index].ClearValue(BackgroundProperty);
        }
    }

    private void HighlightPlayingSwara((int Maatra, int Swara)? position)
    {
        if (_playingPosition is { } previous && _notationGlyphs.TryGetValue(previous, out Panel? old))
        {
            old.ClearValue(Panel.BackgroundProperty);
            old.ClearValue(TextElement.ForegroundProperty);
            old.Resources.Remove("InkBrush");
        }

        _playingPosition = position;
        if (position is { } current && _notationGlyphs.TryGetValue(current, out Panel? glyph))
        {
            glyph.SetResourceReference(Panel.BackgroundProperty, "AccentBrush");
            glyph.SetResourceReference(TextElement.ForegroundProperty, "OnAccentBrush");
            glyph.Resources["InkBrush"] = FindResource("OnAccentBrush");
            if (glyph.IsVisible)
                glyph.BringIntoView();
        }
    }

    private void ScoreTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != ScoreTabs || MaatraGrid is null)
            return;

        if (ScoreTabs.SelectedIndex == 1)
            return;

        if (!CommitGrid())
        {
            ScoreTabs.SelectedIndex = 1;
            return;
        }

        if (ScoreTabs.SelectedIndex == 2)
            RefreshAnalysis();
        else
            UpdateBeats();
    }

    private void ShowChords_Click(object sender, RoutedEventArgs e) => RenderNotation();

    private Button CreateChordButton(MidiScoreExport.HarmonyDivision division)
    {
        string name = division.Name(_sa);
        Button button = new()
        {
            Content = name, ToolTip = $"View {name} chord tones and bass",
            Padding = new Thickness(4, 1, 4, 1), HorizontalAlignment = HorizontalAlignment.Center
        };
        button.SetResourceReference(StyleProperty, "NotationCell");
        button.SetResourceReference(ForegroundProperty, "AccentBrush");
        button.Click += (_, _) =>
        {
            if (_playbackCancellation is not null)
            {
                StatusText.Text = "Stop playback to audition or change a chord.";
                return;
            }
            int index = division.WrittenIndex;
            ScorePass passage = new("Vibhaag", index, division.End - division.Start);
            ChordWindow dialog = new(division, _sa, _rows[index].Chord is not null,
                choice => MidiScoreExport.Render(BuildScore(index, choice), passage, _sa, _tempo,
                    rareCutoff: (int)RareCutoff.Value, immediateStart: true, smoothChords: _smoothChords),
                async choice =>
                {
                    await _scoreFile.SaveAsync(BuildScore(index, choice));
                    _rows[index].Chord = choice;
                    _dirty = false;
                    Saved = true;
                    ReferenceButton.Visibility = Visibility.Collapsed;
                }) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                RenderNotation();
                StatusText.Text = "Saved the vibhaag harmony to the score.";
            }
        };
        return button;
    }

    private void RenderNotation()
    {
        if (NotationSheet is null)
            return;

        NotationSheet.Children.Clear();
        HarmonyScope.Text = string.Empty;
        _notationGlyphs.Clear();
        _notationCells.Clear();
        if (_rows.Count == 0)
        {
            TextBlock empty = new() { Text = "Choose a taal, then add the first maatra." };
            empty.SetResourceReference(StyleProperty, "MutedText");
            NotationSheet.Children.Add(empty);
            return;
        }

        Taal? taal = TaalBox.SelectedItem as Taal;
        Dictionary<int, MidiScoreExport.HarmonyDivision> harmony = [];
        if (ShowChords.IsChecked == true && taal is not null)
        {
            try
            {
                CompositionScore score = BuildScore();
                ScorePass passage = _lastPassage ?? new ScorePass("Whole written score", 0, _rows.Count);
                if (passage.Name == "Whole written score" || passage.StartMaatra < 0 ||
                    passage.StartMaatra > _rows.Count - passage.MaatraCount)
                    passage = new ScorePass("Whole written score", 0, _rows.Count);
                var timeline = ScorePerformance.BuildTimeline(score, [passage]);
                harmony = MidiScoreExport.PlanHarmony(taal, timeline, MidiScoreExport.FrequentOffsets(score, (int)RareCutoff.Value),
                    _sa, _smoothChords).ToDictionary(division => division.WrittenIndex);
                HarmonyScope.Text = $"{passage.Name} · Sa {WesternNoteNames.Format(_sa)}";
            }
            catch (Exception error) when (error is InvalidDataException or FormatException or ArgumentException)
            {
                HarmonyScope.Text = error.Message;
            }
        }
        Dictionary<int, string> marks = [];
        int lineLength = taal is null ? 12 : taal.MaatraCount * (taal.MaatraCount <= 8 ? 2 : 1);
        int firstBeat = 1;

        if (taal is not null)
        {
            foreach (Vibhaag division in taal.Vibhaags)
            {
                marks.Add(firstBeat, division.Mark);
                firstBeat += division.Theka.Count;
            }
        }

        List<(Grid Grid, List<MeendAnchor> Anchors, bool StartsSection)> lines = [];
        Grid line = new();
        List<MeendAnchor> anchors = [];
        int columns = 0;
        string? section = null;

        for (int index = 0; index < _rows.Count; index++)
        {
            TranscriptionRow row = _rows[index];
            bool newSection = index == 0 || row.StartBeat.HasValue
                || !string.Equals(section, row.Section, StringComparison.OrdinalIgnoreCase);
            bool reviewedRhythm = row.ActiveRhythm is not null || row.HasRhythmEvidence;
            int beat = !reviewedRhythm && row.RecordingTiming != RecordingTimingKind.Free
                && int.TryParse(row.Beat, out int cycleBeat) ? cycleBeat : 0;
            int maxColumns = lineLength;
            if (row.ActiveRhythm is { } rhythm && !rhythm.IsUnknown() && row.RecordingTiming != RecordingTimingKind.Free)
            {
                int cycle = (int)Math.Ceiling(rhythm.CyclePulses() / rhythm.PulsesPerMaatra);
                maxColumns = cycle <= 8 ? cycle * 2 : Math.Min(16, cycle);
            }

            if (newSection || row.StartsPrintedLine == true || (row.StartsPrintedLine is null && columns >= maxColumns))
            {
                if (newSection && !string.IsNullOrWhiteSpace(row.Section))
                {
                    TextBlock heading = new()
                    {
                        Text = RanjishHiSahiDraft.DisplaySectionName(row.Section) + RhythmHeading(row),
                        FontFamily = new FontFamily("Nirmala UI"),
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, 8, 0, 4)
                    };
                    NotationSheet.Children.Add(heading);
                }

                line = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
                if (harmony.Count > 0)
                {
                    line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    line.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }
                NotationSheet.Children.Add(line);
                anchors = [];
                lines.Add((line, anchors, newSection));
                columns = 0;

                if ((newSection || row.StartsPrintedLine == true) && beat > 1)
                {
                    for (; columns < beat - 1; columns++)
                        AddNotationColumn(line, columns);
                }
            }

            marks.TryGetValue(beat, out string? mark);
            bool divider = mark is not null;
            if (row.ActiveRhythm is { } assigned && row.RecordingTiming != RecordingTimingKind.Free)
            {
                var sectionMarks = assigned.Marks(row.SectionOffset).ToArray();
                mark = sectionMarks.Length == 0 ? null : string.Join("  ", sectionMarks.Select(item =>
                    item.Offset < .000001 ? item.Mark : $"{item.Mark} +{item.Offset:0.##}"));
                divider = sectionMarks.Any(item => item.Offset < .000001);
            }
            AddNotationColumn(line, columns);
            FrameworkElement cell = CreateNotationCell(row, mark, index, anchors,
                showDivider: line.Children.Count > 0 && divider);
            Grid.SetColumn(cell, columns);
            if (harmony.Count > 0)
                Grid.SetRow(cell, 1);
            line.Children.Add(cell);
            if (harmony.TryGetValue(index, out var divisionChord))
            {
                Button chord = CreateChordButton(divisionChord);
                Grid.SetColumn(chord, columns);
                line.Children.Add(chord);
            }
            columns++;
            section = row.Section;
        }

        Dictionary<Guid, (MeendAnchor Anchor, int Line)> endpoints = [];
        List<MeendSegment>[] spans = new List<MeendSegment>[lines.Count];
        for (int index = 0; index < lines.Count; index++)
        {
            spans[index] = [];
            foreach (MeendAnchor anchor in lines[index].Anchors)
            {
                if (anchor.Note.AnchorId is Guid id)
                    endpoints.TryAdd(id, (anchor, index));
            }
        }

        for (int index = 0; index < lines.Count; index++)
        {
            foreach (MeendAnchor anchor in lines[index].Anchors)
            {
                if (anchor.Note.MeendTargetId is not Guid target
                    || !endpoints.TryGetValue(target, out var end) || end.Line < index)
                {
                    continue;
                }

                for (int lineIndex = index; lineIndex <= end.Line; lineIndex++)
                {
                    spans[lineIndex].Add(new MeendSegment(
                        lineIndex == index ? anchor : null, lineIndex == end.Line ? end.Anchor : null));
                }
            }
        }

        bool incoming = false;
        for (int index = 0; index < lines.Count; index++)
        {
            (Grid grid, List<MeendAnchor> lineAnchors, bool startsSection) = lines[index];
            bool outgoing = index + 1 < lines.Count && !lines[index + 1].StartsSection
                && lineAnchors.LastOrDefault(anchor => anchor.Note.Kind != SwaraEventKind.Sustain)?.Note.MeendToNext == true
                && lines[index + 1].Anchors.FirstOrDefault(anchor => anchor.Note.Kind != SwaraEventKind.Sustain)?.Note.Kind == SwaraEventKind.Note;
            if (incoming || outgoing || spans[index].Count > 0 || lineAnchors.Any(anchor => anchor.Note.MeendToNext))
            {
                MeendLayer layer = new(lineAnchors, outgoing, incoming && !startsSection, spans[index]);
                Grid.SetColumnSpan(layer, grid.ColumnDefinitions.Count);
                if (harmony.Count > 0)
                    Grid.SetRow(layer, 1);
                grid.Children.Add(layer);
            }

            incoming = outgoing;
        }
        HighlightPlayingSwara(_playingPosition);
        ShowRecordingMaatra();
        ShowPhraseSelection();
    }

    private static string RhythmHeading(TranscriptionRow row)
        => row.RecordingTiming == RecordingTimingKind.Free ? " · Free time"
            : row.ActiveRhythm is { } rhythm ? $" · {rhythm.Label()}"
            : row.HasRhythmEvidence ? " · Rhythm unconfirmed"
            : row.RecordingTiming == RecordingTimingKind.Uncertain ? " · Timing uncertain"
            : string.Empty;

    private static void AddNotationColumn(Grid line, int index)
        => line.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = GridLength.Auto,
            MinWidth = 52,
            SharedSizeGroup = $"Maatra{index}"
        });

    private FrameworkElement CreateNotationCell(TranscriptionRow row, string? mark, int index,
        List<MeendAnchor> anchors, bool showDivider)
    {
        StackPanel content = new();
        TextBlock beatMark = new()
        {
            Text = mark ?? " ",
            HorizontalAlignment = HorizontalAlignment.Center,
            FontSize = 12
        };
        bool needsReview = row.Annotation.StartsWith("Review: ", StringComparison.Ordinal);
        if (row.Swaras.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("?"))
        {
            Grid marks = new();
            marks.Children.Add(beatMark);
            TextBlock flag = new()
            {
                Text = "!",
                HorizontalAlignment = HorizontalAlignment.Right,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12
            };
            flag.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            marks.Children.Add(flag);
            content.Children.Add(marks);
        }
        else
        {
            content.Children.Add(beatMark);
        }

        bool blank = row.IsBlank && string.IsNullOrWhiteSpace(row.Swaras);
        IReadOnlyList<SwaraEvent> events;
        try
        {
            events = blank ? [] : MaatraNotation.Parse(row.Swaras);
        }
        catch (FormatException)
        {
            events = string.IsNullOrWhiteSpace(row.Swaras) ? [] : MaatraNotation.Parse("?");
        }

        MaatraDisplay display = new(events, row.Lyrics, row.ShowGrouping, blank: blank)
        {
            Margin = new Thickness(0, 6, 0, 0)
        };
        content.Children.Add(display);
        anchors.AddRange(display.Anchors);
        for (int swara = 0; swara < display.Anchors.Count; swara++)
        {
            if (display.Anchors[swara].Glyph is Panel glyph)
                _notationGlyphs.Add((index, swara), glyph);
        }

        Button cell = new()
        {
            Content = content,
            MinWidth = 52,
            Padding = new Thickness(3, 2, 3, 3),
            Tag = index,
            ToolTip = row.BorrowedFrom is TranscriptionRow source && blank
                ? $"Blank in print. Uses the swaras from maatra {_rows.IndexOf(source) + 1} during the pass."
                : string.IsNullOrWhiteSpace(row.Annotation) ? "Click to select, Shift-click to extend, double-click to edit." : row.Annotation
        };
        cell.SetResourceReference(StyleProperty, "NotationCell");
        _notationCells.Add(cell);

        string beatLabel = row.ActiveRhythm is not null || row.HasRhythmEvidence
            ? string.IsNullOrEmpty(mark) ? string.Empty : $", cycle mark {mark}"
            : string.IsNullOrEmpty(row.Beat) || row.RecordingTiming == RecordingTimingKind.Free
                ? string.Empty : $", beat {row.Beat}";
        string reviewLabel = needsReview ? $", {row.Annotation}" : string.Empty;
        AutomationProperties.SetName(cell, $"Maatra {index + 1}{beatLabel}, {row.Swaras}, {row.Lyrics}{reviewLabel}");
        cell.Click += NotationCell_Click;
        cell.MouseDoubleClick += (_, e) => { e.Handled = true; EditMaatra(index); };
        cell.KeyDown += (_, e) =>
        {
            if (e.Key == Key.F2)
            {
                e.Handled = true;
                EditMaatra(index);
            }
        };

        Border boundary = new()
        {
            Child = cell,
            BorderThickness = new Thickness(showDivider ? 1 : 0, 0, 0, 0)
        };
        boundary.SetResourceReference(Border.BorderBrushProperty, "MutedBrush");
        return boundary;
    }

    private void NotationCell_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int index })
            return;
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || SelectedPhrase() is null)
            _phraseAnchor = _rows[index];
        _phraseEnd = _rows[index];
        MaatraGrid.SelectedIndex = index;
        ShowPhraseSelection();
        StatusText.Text = $"{SelectedPhrase()?.Name}. Shift-click to extend, Play to listen, or double-click to edit.";
    }

    private void EditMaatra(int index)
    {
        if (TaalBox.SelectedItem is not Taal taal)
        {
            StatusText.Text = "Choose a taal before editing a maatra.";
            return;
        }

        MaatraGrid.SelectedIndex = index;
        TranscriptionRow row = _rows[index];
        TranscriptionRow? earlierBeat = _rows.Take(index).LastOrDefault(earlier => earlier.Beat == row.Beat
            && string.Equals(earlier.Section, row.Section, StringComparison.OrdinalIgnoreCase)
            && !earlier.IsBlank && !string.IsNullOrWhiteSpace(earlier.Swaras));
        int? previousStart = row.StartBeat;
        string previousSection = row.Section;
        MaatraEditor editor = new(row, _workspace.Pages.Count, taal.MaatraCount,
            row.BorrowedFrom ?? earlierBeat, GetMeendDestinations(index)) { Owner = this };
        if (editor.ShowDialog() == true)
        {
            if (previousStart != row.StartBeat || previousSection != row.Section)
                ClearRhythmEvidence();
            MaatraGrid.Items.Refresh();
            SourcePages.SelectedIndex = _rows[index].SourcePage - 1;
            MarkEdited();
        }

        UpdateBeats();
    }

    private IReadOnlyList<MeendDestination> GetMeendDestinations(int index)
    {
        List<MeendDestination> destinations = [];
        for (int later = index + 1; later < _rows.Count; later++)
        {
            TranscriptionRow row = _rows[later];
            IReadOnlyList<SwaraEvent> swaras;
            try
            {
                swaras = row.IsBlank ? [] : MaatraNotation.Parse(row.Swaras);
            }
            catch (FormatException)
            {
                continue;
            }

            for (int noteIndex = 0; noteIndex < swaras.Count; noteIndex++)
            {
                if (swaras[noteIndex].Pitch is not { } pitch)
                    continue;

                Guid id = swaras[noteIndex].AnchorId ?? Guid.NewGuid();
                destinations.Add(new MeendDestination(row, noteIndex, id, later - index,
                    $"Maatra {later + 1} · {pitch.Swara} ({noteIndex + 1})"));
            }
        }

        return destinations;
    }

    private sealed record PassSelection(string Name, TranscriptionRow First, TranscriptionRow Last);
}

internal sealed record MeendDestination(TranscriptionRow Row, int NoteIndex, Guid Id, int Distance, string Label);

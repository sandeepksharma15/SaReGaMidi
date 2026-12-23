using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using NAudio.Wave;
using SaReGaMidi.Music;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public partial class MelodyPhraseWindow : Window
{
    private const double DefaultPhraseSeconds = 8;
    private const double TimeTolerance = .000001;
    private static readonly KanChoice[] _kanChoices = [new("No kan swar", null), .. Enum.GetValues<Saptak>()
        .SelectMany(octave => Enum.GetValues<Swara>().Select(note => new KanChoice($"{note} · {octave}", new SwaraPitch(note, octave))))];
    private static readonly LimitChoice[] _limits = [.. Enumerable.Range(1, 12).Select(limit => new LimitChoice(limit.ToString(), limit)),
        new("No limit", null)];

    private RecordingMelodyReview _review;
    private readonly double? _legacyDuration;
    private RecordingMelodyReview? _beforeCleanup;
    private RecordingMelodyReview? _preview;
    private string _cleanupResult = "";
    private readonly Line _playhead = new() { StrokeThickness = 1.5, IsHitTestVisible = false };
    private double _from;
    private double _to;
    private double _cursor;
    private bool _updating = true;
    private bool _settingCursor;

    internal MelodyPhraseWindow(CompositionScore score, string audioPath, ScorePass? selection = null,
        double? focus = null, double? legacyDuration = null, Func<IWavePlayer>? createOutput = null, Action<int>? sendMidi = null)
    {
        _review = new RecordingMelodyReview(score, legacyDuration);
        _legacyDuration = legacyDuration;
        _audioPath = audioPath;
        _createOutput = createOutput;
        _sendMidiOverride = sendMidi;
        InitializeComponent();
        PhraseLimit.ItemsSource = _limits;
        _playhead.SetResourceReference(Shape.StrokeProperty, "InkBrush");
        string lead = RecordingReview.Options(score.HasRecordingStems, score.HasRecordingStems)
            .FirstOrDefault(option => option.Source == score.LeadEvidence?.Source)?.Label ?? "Original recording";
        LeadSummary.Text = $"{lead} · Sa {WesternNoteNames.Format(score.RecordingSa!.Value)} " +
            $"{score.RecordingSaCents.GetValueOrDefault():+0.0;-0.0;0} cents";
        _clock.Tick += (_, _) => UpdateAudition();

        RecordingTimingMap timing = _review.Timing;
        RecordingMelodyNote? first = _review.Notes.FirstOrDefault(note =>
            note.Original.MeendToNext || note.Original.MeendTargetId.HasValue || note.Original.KanSwara.HasValue)
            ?? _review.Notes.FirstOrDefault();
        double start = Math.Min(Math.Max(timing.StartSeconds, focus ?? ((first?.Start ?? 0) - .3)),
            Math.Max(timing.StartSeconds, timing.EndSeconds - .25));
        if (selection is { } phrase)
            SetRange(timing.SourceSeconds(phrase.StartMaatra), timing.SourceSeconds(phrase.StartMaatra + phrase.MaatraCount));
        else
            SetRange(start, Math.Min(start + DefaultPhraseSeconds, timing.EndSeconds));
    }

    internal CompositionScore ReviewedScore => _review.Score;

    private RecordingMelodyReview VisibleReview => HearBefore.IsChecked == true ? _beforeCleanup ?? _review
        : HearAfter.IsChecked == true ? _preview ?? _review : _review;

    private void SetRange(double from, double to)
    {
        StopAudio();
        _from = from;
        _to = to;
        _updating = true;
        _beforeCleanup = null;
        PhraseLimit.SelectedIndex = RecordingPhraseCleanup.DefaultLimit - 1;
        FromBox.Text = from.ToString("0.000");
        ToBox.Text = to.ToString("0.000");
        PhraseSeek.Minimum = from;
        PhraseSeek.Maximum = to;
        PreviousButton.IsEnabled = from > _review.Timing.StartSeconds + TimeTolerance;
        NextButton.IsEnabled = to < _review.Timing.EndSeconds - TimeTolerance;
        _updating = false;
        SetCursor(from);
        UpdateCleanup();
        RefreshNotes(preferredIndex: null);
        ReviewStatus.Text = "";
    }

    private void SetRange_Click(object sender, RoutedEventArgs e)
    {
        RecordingTimingMap timing = _review.Timing;
        if (!double.TryParse(FromBox.Text, out double from) || !double.TryParse(ToBox.Text, out double to)
            || !double.IsFinite(from) || !double.IsFinite(to) || from < timing.StartSeconds - .001
            || to > timing.EndSeconds + .001 || to - from < Math.Min(.08, timing.EndSeconds - timing.StartSeconds))
        {
            ReviewStatus.Text = $"Enter an increasing range inside {timing.StartSeconds:0.000}–{timing.EndSeconds:0.000} s.";
            return;
        }
        SetRange(Math.Max(timing.StartSeconds, from), Math.Min(timing.EndSeconds, to));
    }

    private void Previous_Click(object sender, RoutedEventArgs e) =>
        SetRange(Math.Max(_review.Timing.StartSeconds, _from - (_to - _from)), _from);

    private void Next_Click(object sender, RoutedEventArgs e) =>
        SetRange(_to, Math.Min(_review.Timing.EndSeconds, _to + (_to - _from)));

    private void UpdateCleanup()
    {
        if (_beforeCleanup is not null)
        {
            _preview = null;
            CleanupSummary.Text = $"{_cleanupResult} Cleanup kept. Restore the phrase to try another limit.";
        }
        else
        {
            int? limit = ((LimitChoice)PhraseLimit.SelectedItem).Limit;
            RecordingPhraseSuggestion suggestion = RecordingPhraseCleanup.Suggest(_review, _from, _to, limit);
            _preview = suggestion.ReducedAttacks > 0 ? new RecordingMelodyReview(suggestion.Score, _legacyDuration) : null;
            string reduced = suggestion.ReducedAttacks == 1 ? "1 principal attack reduced." : $"{suggestion.ReducedAttacks} principal attacks reduced.";
            string crowded = suggestion.CrowdedMaatras.Count > 0
                ? $" Review maatras {string.Join(", ", suggestion.CrowdedMaatras.Take(8).Select(index => index + 1))}" +
                    (suggestion.CrowdedMaatras.Count > 8 ? $" and {suggestion.CrowdedMaatras.Count - 8} more." : ".")
                : "";
            _cleanupResult = limit is null ? "All principal swaras kept." : reduced + crowded;
            CleanupSummary.Text = _cleanupResult;
        }
        PhraseLimit.IsEnabled = _beforeCleanup is null;
        KeepCleanupButton.IsEnabled = _preview is not null;
        UndoCleanupButton.IsEnabled = _beforeCleanup is not null;
    }

    private void PhraseLimit_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating)
            RefreshComparison();
    }

    private void KeepCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (_preview is not { } preview)
            return;

        _beforeCleanup = new RecordingMelodyReview(_review.Score, _legacyDuration);
        _review = preview;
        RefreshComparison();
    }

    private void UndoCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (_beforeCleanup is not { } before)
            return;

        _review = before;
        _beforeCleanup = null;
        RefreshComparison();
    }

    private void RefreshComparison()
    {
        UpdateCleanup();
        RefreshNotes(preferredIndex: null);
        RestartAudition();
    }

    private void AuditionSource_Changed(object sender, RoutedEventArgs e)
    {
        if (_updating)
            return;

        double? resume = _clock.IsEnabled ? AuditionPosition() : null;
        RefreshNotes(preferredIndex: null);
        if (resume is double time)
            Seek(time >= _to && LoopPhraseBox.IsChecked == true ? _from : time);
    }

    private void RefreshNotes(int? preferredIndex)
    {
        RecordingMelodyReview visible = VisibleReview;
        NoteChoice[] rows = visible.Notes.Where(note => note.Start < _to && note.End > _from).Select(note =>
        {
            SwaraEvent swara = visible.CurrentNote(note.Index);
            string meend = swara.MeendToNext || swara.MeendTargetId.HasValue ? " · Meend" : "";
            string kan = swara.KanSwara is { } grace ? $" · Kan {grace.Swara}" : "";
            return new NoteChoice(note, $"{note.Start:0.00} s · Maatra {note.Maatra + 1} · {PitchLabel(swara.Pitch!.Value)}{meend}{kan}");
        }).ToArray();

        _updating = true;
        PhraseNotes.ItemsSource = rows;
        PhraseNotes.SelectedItem = rows.FirstOrDefault(row => row.Note.Index == preferredIndex)
            ?? rows.FirstOrDefault(row => row.Note.Start >= _from && (row.Note.Original.MeendToNext
                || row.Note.Original.MeendTargetId.HasValue || row.Note.Original.KanSwara.HasValue))
            ?? rows.FirstOrDefault();
        _updating = false;
        if (PhraseNotes.SelectedItem is { } selected)
            PhraseNotes.ScrollIntoView(selected);
        ShowOrnaments();
        DrawPlot(rows.Select(row => row.Note).ToArray());
    }

    private void PhraseNote_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating)
            return;

        if (PhraseNotes.SelectedItem is NoteChoice choice)
            Seek(Math.Clamp(choice.Note.Start, _from, _to));
        ShowOrnaments();
        DrawPlot(PhraseNotes.Items.OfType<NoteChoice>().Select(row => row.Note).ToArray());
    }

    private void ShowOrnaments()
    {
        _updating = true;
        RecordingMelodyNote? selected = (PhraseNotes.SelectedItem as NoteChoice)?.Note;
        RecordingMelodyReview visible = VisibleReview;
        OrnamentControls.IsEnabled = selected?.IsEditable == true && ReferenceEquals(visible, _review);
        if (selected is null)
        {
            SelectedSwaraGlyph.Content = null;
            MeendChoiceBox.ItemsSource = null;
            KanChoiceBox.ItemsSource = null;
        }
        else
        {
            SwaraEvent note = visible.CurrentNote(selected.Index);
            SelectedSwaraGlyph.Content = SwaraGlyph.Create(note, 34);
            RecordingMelodyNote? target = visible.CurrentMeendTarget(selected.Index);
            List<MeendChoice> destinations = [new("No meend", null)];
            foreach (RecordingMelodyNote end in visible.MeendTargets(selected.Index))
                destinations.Add(new MeendChoice($"{PitchLabel(end.Original.Pitch!.Value)} · {end.Start:0.00} s", end.Index));
            MeendChoice? current = destinations.FirstOrDefault(choice => choice.Index == target?.Index);
            if (current is null || (target is null && (note.MeendToNext || note.MeendTargetId.HasValue)))
            {
                current = new MeendChoice("Existing meend · check destination", target?.Index);
                destinations.Add(current);
            }
            MeendChoiceBox.ItemsSource = destinations;
            MeendChoiceBox.SelectedItem = current;
            KanChoiceBox.ItemsSource = _kanChoices;
            KanChoiceBox.SelectedItem = _kanChoices.FirstOrDefault(option => option.Pitch == note.KanSwara);
        }
        _updating = false;
    }

    private void MeendChoice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && ReferenceEquals(VisibleReview, _review) && PhraseNotes.SelectedItem is NoteChoice { Note.IsEditable: true } row
            && MeendChoiceBox.SelectedItem is MeendChoice choice)
        {
            _review.SetMeend(row.Note.Index, choice.Index);
            UpdateCleanup();
            RefreshNotes(row.Note.Index);
            RestartAudition();
        }
    }

    private void KanChoice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && ReferenceEquals(VisibleReview, _review) && PhraseNotes.SelectedItem is NoteChoice { Note.IsEditable: true } row
            && KanChoiceBox.SelectedItem is KanChoice choice)
        {
            _review.SetKan(row.Note.Index, choice.Pitch);
            UpdateCleanup();
            RefreshNotes(row.Note.Index);
            RestartAudition();
        }
    }

    private void DrawPlot(RecordingMelodyNote[] notes)
    {
        PitchPlot.Children.Clear();
        int rate = RecordingLeadEvidence.FramesPerSecond;
        IReadOnlyList<float> samples = _review.Score.LeadEvidence?.Contour ?? [];
        int first = Math.Clamp((int)Math.Ceiling(_from * rate), 0, samples.Count);
        int end = Math.Clamp((int)Math.Floor(_to * rate) + 1, first, samples.Count);
        int sa = _review.Score.RecordingSa!.Value;
        double tuning = _review.Score.RecordingSaCents.GetValueOrDefault() / 100;
        int? selected = (PhraseNotes.SelectedItem as NoteChoice)?.Note.Index;
        float[] observed = samples.Skip(first).Take(end - first).Where(pitch => pitch > 0).ToArray();
        double[] levels = notes.Select(item => PitchConverter.GetMidiNote(item.Original.Pitch!.Value, sa) + tuning)
            .Concat(observed.Select(pitch => (double)pitch)).ToArray();
        double low = (levels.Length > 0 ? levels.Min() : sa) - 1;
        double high = (levels.Length > 0 ? levels.Max() : sa) + 1;
        double Y(double pitch) => 8 + (PitchPlot.Height - 16) * (high - pitch) / (high - low);

        // Draw the reference pitch in each octave visible within the current phrase.
        for (int octave = -3; octave <= 3; octave++)
        {
            double reference = sa + tuning + 12 * octave;
            if (reference >= low && reference <= high)
                AddLine(0, PitchPlot.Width, Y(reference), "LineBrush", 1);
        }
        foreach (RecordingMelodyNote note in notes)
        {
            double pitch = PitchConverter.GetMidiNote(note.Original.Pitch!.Value, sa) + tuning;
            AddLine(X(Math.Max(note.Start, _from)), X(Math.Min(note.End, _to)), Y(pitch),
                note.Index == selected ? "InkBrush" : "MutedBrush", note.Index == selected ? 5 : 3);
        }
        RecordingReview.DrawPitchTrace(PitchPlot, samples, first, end, frame => X(frame / (double)rate), pitch => Y(pitch));
        _playhead.Y2 = PitchPlot.Height;
        PitchPlot.Children.Add(_playhead);
        _playhead.X1 = _playhead.X2 = X(_cursor);
        PlotCaption.Text = observed.Length > 0 ? "Pitch trace · recorded lead   |   Horizontal bars · written swaras"
            : "No voiced pitch in this range. Horizontal bars show any written swaras.";
    }

    private void AddLine(double from, double to, double height, string brush, double thickness)
    {
        Line line = new() { X1 = from, X2 = to, Y1 = height, Y2 = height, StrokeThickness = thickness };
        line.SetResourceReference(Shape.StrokeProperty, brush);
        PitchPlot.Children.Add(line);
    }

    private double X(double time) => PitchPlot.Width * Math.Clamp((time - _from) / (_to - _from), 0, 1);

    private void PlotSeek_Click(object sender, MouseButtonEventArgs e) =>
        Seek(_from + (_to - _from) * Math.Clamp(e.GetPosition(PitchPlot).X / PitchPlot.Width, 0, 1));

    private void PhraseSeek_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_settingCursor && !_updating)
        {
            if (PhraseSeek.IsMouseCaptureWithin)
                SetCursor(e.NewValue);
            else
                Seek(e.NewValue);
        }
    }

    private void PhraseDrag_Completed(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (!e.Canceled)
            Seek(PhraseSeek.Value);
    }

    private static string PitchLabel(SwaraPitch pitch) => $"{pitch.Swara} · {pitch.Saptak}";

    private void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private sealed record NoteChoice(RecordingMelodyNote Note, string Label);
    private sealed record MeendChoice(string Label, int? Index);
    private sealed record KanChoice(string Label, SwaraPitch? Pitch);
    private sealed record LimitChoice(string Label, int? Limit);
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;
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

    private readonly RecordingMelodyReview _review;
    private readonly string _audioPath;
    private readonly Func<IWavePlayer>? _createOutput;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Line _playhead = new() { StrokeThickness = 1.5, IsHitTestVisible = false };
    private RecordingAudioPlayback? _audio;
    private double _from;
    private double _to;
    private double _cursor;
    private int _generation;
    private bool _updating = true;
    private bool _settingCursor;

    internal MelodyPhraseWindow(CompositionScore score, string audioPath, ScorePass? selection = null,
        double? focus = null, double? legacyDuration = null, Func<IWavePlayer>? createOutput = null)
    {
        _review = new RecordingMelodyReview(score, legacyDuration);
        _audioPath = audioPath;
        _createOutput = createOutput;
        InitializeComponent();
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

    private void SetRange(double from, double to)
    {
        StopAudio();
        _from = from;
        _to = to;
        _updating = true;
        FromBox.Text = from.ToString("0.000");
        ToBox.Text = to.ToString("0.000");
        PhraseSeek.Minimum = from;
        PhraseSeek.Maximum = to;
        PreviousButton.IsEnabled = from > _review.Timing.StartSeconds + TimeTolerance;
        NextButton.IsEnabled = to < _review.Timing.EndSeconds - TimeTolerance;
        _updating = false;
        SetCursor(from);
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

    private void RefreshNotes(int? preferredIndex)
    {
        NoteChoice[] rows = _review.Notes.Where(note => note.Start < _to && note.End > _from).Select(note =>
        {
            SwaraEvent swara = _review.CurrentNote(note.Index);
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
        OrnamentControls.IsEnabled = selected?.IsEditable == true;
        if (selected is null)
        {
            SelectedSwaraGlyph.Content = null;
            MeendChoiceBox.ItemsSource = null;
            KanChoiceBox.ItemsSource = null;
        }
        else
        {
            SwaraEvent note = _review.CurrentNote(selected.Index);
            SelectedSwaraGlyph.Content = SwaraGlyph.Create(note, 34);
            RecordingMelodyNote? target = _review.CurrentMeendTarget(selected.Index);
            List<MeendChoice> destinations = [new("No meend", null)];
            foreach (RecordingMelodyNote end in _review.MeendTargets(selected.Index))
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
        if (!_updating && PhraseNotes.SelectedItem is NoteChoice { Note.IsEditable: true } row
            && MeendChoiceBox.SelectedItem is MeendChoice choice)
        {
            _review.SetMeend(row.Note.Index, choice.Index);
            RefreshNotes(row.Note.Index);
        }
    }

    private void KanChoice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && PhraseNotes.SelectedItem is NoteChoice { Note.IsEditable: true } row
            && KanChoiceBox.SelectedItem is KanChoice choice)
        {
            _review.SetKan(row.Note.Index, choice.Pitch);
            RefreshNotes(row.Note.Index);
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

    private void Seek(double time)
    {
        bool resume = _audio is not null;
        StopAudio();
        SetCursor(time);
        if (resume && _cursor < _to - TimeTolerance)
            StartAudio(_cursor);
    }

    private void SetCursor(double time)
    {
        _cursor = Math.Clamp(time, _from, _to);
        _settingCursor = true;
        PhraseSeek.Value = _cursor;
        _settingCursor = false;
        CursorLabel.Text = $"{_cursor:0.00} s";
        _playhead.X1 = _playhead.X2 = X(_cursor);
    }

    private void PlayPhrase_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_audio is not null)
            {
                SetCursor(_audio.Position);
                StopAudio();
            }
            else
                StartAudio(_cursor >= _to - TimeTolerance ? _from : _cursor);
        }
        catch (Exception error) when (IsPlaybackError(error))
        {
            PlaybackFailed(error);
        }
    }

    private void StartAudio(double time)
    {
        try
        {
            int generation = ++_generation;
            _audio = new RecordingAudioPlayback(_audioPath, time, _to, .8f, error => Dispatcher.BeginInvoke(() =>
            {
                if (generation == _generation)
                    PlaybackFailed(error);
            }), _createOutput);
            _audio.Play();
            SetCursor(time);
            _clock.Start();
            PlayPhraseButton.Content = "Ⅱ  _Pause phrase";
        }
        catch (Exception error) when (IsPlaybackError(error))
        {
            PlaybackFailed(error);
        }
    }

    internal void UpdateAudition()
    {
        if (_audio is not { } audio || PhraseSeek.IsMouseCaptureWithin)
            return;

        try
        {
            if (audio.Playing && audio.Position < _to)
            {
                SetCursor(audio.Position);
                return;
            }
            StopAudio();
            if (LoopPhraseBox.IsChecked == true)
                StartAudio(_from);
            else
                SetCursor(_to);
        }
        catch (Exception error) when (IsPlaybackError(error))
        {
            PlaybackFailed(error);
        }
    }

    private void StopAudio()
    {
        _clock.Stop();
        _generation++;
        RecordingAudioPlayback? audio = _audio;
        _audio = null;
        audio?.Dispose();
        PlayPhraseButton.Content = "▶  P_lay phrase";
    }

    private void PlaybackFailed(Exception error)
    {
        StopAudio();
        ReviewStatus.Text = $"Could not play this phrase. {error.Message}";
    }

    private static bool IsPlaybackError(Exception error) => error is IOException or ArgumentException
        or InvalidOperationException or UnauthorizedAccessException or COMException or NAudio.MmException;

    private static string PitchLabel(SwaraPitch pitch) => $"{pitch.Swara} · {pitch.Saptak}";

    private void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    protected override void OnClosed(EventArgs e)
    {
        StopAudio();
        base.OnClosed(e);
    }

    private sealed record NoteChoice(RecordingMelodyNote Note, string Label);
    private sealed record MeendChoice(string Label, int? Index);
    private sealed record KanChoice(string Label, SwaraPitch? Pitch);
}

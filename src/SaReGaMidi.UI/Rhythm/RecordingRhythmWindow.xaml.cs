using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public partial class RecordingRhythmWindow : Window
{
    private readonly CompositionScore _score;
    private readonly RecordingTimingMap _timing;
    private readonly Region[] _regions;
    private readonly SectionRhythm?[] _choices;
    private readonly double? _playhead;
    private readonly DispatcherTimer _auditionTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private RecordingAudioPlayback? _audio;
    private double? _sectionPlayhead;
    private int _selected = -1;
    private bool _updating = true;
    private bool _dirty;
    private int _auditionId;

    internal RecordingRhythmWindow(CompositionScore score, RecordingTimingMap timing, string original, string? drums,
        int selection = 0, double? playhead = null)
    {
        _score = score;
        _timing = timing;
        _playhead = playhead;
        _choices = score.Sections.Select(section => section.Rhythm).ToArray();
        List<Region> regions = [];
        int start = 0;
        foreach (ScoreSection section in score.Sections)
        {
            int end = start + section.Maatras.Count;
            string label = $"{section.Name} · {timing.SourceSeconds(start):0.00}–{timing.SourceSeconds(end):0.00} s";
            regions.Add(new Region(label, start, end));
            start = end;
        }
        _regions = regions.ToArray();

        InitializeComponent();
        TaalBox.ItemsSource = TaalCatalog.All;
        DenominatorBox.ItemsSource = new[] { 2, 4, 8, 16 };
        RateBox.ItemsSource = SectionRhythm.PulseRates;
        List<AudioChoice> sources = [];
        if (drums is not null && File.Exists(drums))
            sources.Add(new AudioChoice("Drums", drums));
        sources.Add(new AudioChoice("Original", original));
        AudioBox.ItemsSource = sources;
        AudioBox.SelectedIndex = 0;
        SectionBox.ItemsSource = _regions;
        _updating = false;
        SectionBox.SelectedIndex = Math.Clamp(selection, 0, _regions.Length - 1);
        _auditionTimer.Tick += AuditionTick;
    }

    internal IReadOnlyList<SectionRhythm?> Choices => _choices;

    private void Section_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || SectionBox.SelectedIndex < 0)
            return;
        if (!CommitChoice())
        {
            _updating = true;
            SectionBox.SelectedIndex = _selected;
            _updating = false;
            return;
        }

        StopAudio();
        _selected = SectionBox.SelectedIndex;
        ScoreSection section = _score.Sections[_selected];
        Region region = _regions[_selected];
        _sectionPlayhead = _playhead is double time && time >= _timing.SourceSeconds(region.Start)
            && time < _timing.SourceSeconds(region.End) ? time : null;
        ShowAuditionTime();
        SectionRhythmEvidence? evidence = section.RhythmEvidence;
        SectionHeading.Text = _regions[_selected].Label;
        EvidenceText.Text = section.RecordingTiming == RecordingTimingKind.Free
            ? "Free-time section. Change its timing in the editor before assigning a cycle."
            : evidence is null ? "No rhythm analysis was saved for this section."
                : evidence.Taals.Count == 0 && evidence.Meters.Count == 0
                    ? $"{evidence.Attacks} attacks · {evidence.Source} · No repeatable pattern strong enough to suggest."
                    : $"{evidence.Attacks} attacks · {evidence.Source} · Fit compares recurring accents and low-band strokes.";
        _updating = true;
        TaalCandidates.ItemsSource = (evidence?.Taals ?? []).Select(candidate => new CandidateChoice(candidate)).ToArray();
        MeterCandidates.ItemsSource = (evidence?.Meters ?? []).Select(candidate => new CandidateChoice(candidate)).ToArray();
        TaalCandidates.IsEnabled = TaalCandidates.Items.Count > 0 && section.RecordingTiming != RecordingTimingKind.Free;
        MeterCandidates.IsEnabled = MeterCandidates.Items.Count > 0 && section.RecordingTiming != RecordingTimingKind.Free;
        _updating = false;
        ShowChoice(_choices[_selected]);
        _dirty = false;
        StatusText.Text = "";
    }

    private void ShowChoice(SectionRhythm? rhythm)
    {
        _updating = true;
        ChoiceBox.SelectedIndex = rhythm is null ? 0 : rhythm.IsUnknown() ? 1 : rhythm.TaalName is not null ? 2 : 3;
        TaalBox.SelectedItem = rhythm?.Taal() ?? TaalCatalog.FindByName("Dadra");
        NumeratorBox.Text = (rhythm?.Meter?.Numerator ?? 4).ToString();
        DenominatorBox.SelectedItem = rhythm?.Meter?.Denominator ?? 4;
        RateBox.SelectedItem = rhythm?.PulsesPerMaatra ?? 1d;
        DownbeatBox.Text = (rhythm?.Downbeat ?? 0).ToString("0.########");
        _updating = false;
        ShowChoiceFields();
    }

    private void Candidate_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || sender is not ComboBox { SelectedItem: CandidateChoice option })
            return;

        ShowChoice(option.Candidate.Rhythm);
        _updating = true;
        TaalCandidates.SelectedIndex = MeterCandidates.SelectedIndex = -1;
        _updating = false;
        _dirty = true;
    }

    private void Choice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating)
            return;
        ShowChoiceFields();
        _dirty = true;
    }

    private void ShowChoiceFields()
    {
        TaalPanel.Visibility = ChoiceBox.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        MeterPanel.Visibility = ChoiceBox.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        PhasePanel.Visibility = ChoiceBox.SelectedIndex >= 2 ? Visibility.Visible : Visibility.Collapsed;
        UsePlayheadButton.IsEnabled = _sectionPlayhead.HasValue;
    }

    private void Input_Changed(object sender, RoutedEventArgs e)
    {
        if (!_updating)
            _dirty = true;
    }

    private void UsePlayhead_Click(object sender, RoutedEventArgs e)
    {
        if (_sectionPlayhead is not double playhead || RateBox.SelectedItem is not double rate)
            return;

        double from = _timing.WrittenMaatra(playhead) - _regions[_selected].Start;
        int pulses = ChoiceBox.SelectedIndex == 2 && TaalBox.SelectedItem is Taal taal
            ? taal.MaatraCount : int.TryParse(NumeratorBox.Text, out int numerator) ? numerator : 0;
        double cycle = pulses / rate;
        DownbeatBox.Text = (cycle <= 0 ? from : (from % cycle + cycle) % cycle).ToString("0.########");
    }

    private bool CommitChoice()
    {
        if (_selected < 0 || !_dirty)
            return true;

        SectionRhythm? choice = null;
        switch (ChoiceBox.SelectedIndex)
        {
            case 1:
                choice = SectionRhythm.Unknown;
                break;
            case 2 or 3:
                if (_score.Sections[_selected].RecordingTiming == RecordingTimingKind.Free)
                    return Invalid("Change the section’s free-time setting before assigning a cycle.");
                if (RateBox.SelectedItem is not double rate || !double.TryParse(DownbeatBox.Text, out double phase))
                    return Invalid("Choose a pulse ratio and enter a downbeat in maatras.");
                if (ChoiceBox.SelectedIndex == 2 && TaalBox.SelectedItem is Taal taal)
                    choice = new SectionRhythm(taal.Name, null, rate, phase);
                else if (ChoiceBox.SelectedIndex == 3 && int.TryParse(NumeratorBox.Text, out int numerator)
                    && DenominatorBox.SelectedItem is int denominator && new WesternMeter(numerator, denominator).IsValid())
                    choice = new SectionRhythm(null, new WesternMeter(numerator, denominator), rate, phase);
                else
                    return Invalid("Choose a taal or enter a meter with 1 to 32 pulses per bar.");

                if (!choice.IsValid())
                    return Invalid($"The first sam or downbeat must be within one cycle (0 to less than {choice.CyclePulses() / rate:0.###} maatras).");
                break;
        }

        _choices[_selected] = choice;
        _dirty = false;
        return true;
    }

    private bool Invalid(string error)
    {
        StatusText.Text = error;
        return false;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (CommitChoice())
            DialogResult = true;
    }

    private void Listen_Click(object sender, RoutedEventArgs e)
    {
        if (_audio is not null)
            StopAudio();
        else
            StartAudio();
    }

    private void Audio_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_audio is null)
            return;
        StopAudio();
        StartAudio();
    }

    private void StartAudio()
    {
        if (_selected < 0 || AudioBox.SelectedItem is not AudioChoice source)
            return;
        Region region = _regions[_selected];
        try
        {
            int id = ++_auditionId;
            _audio = new RecordingAudioPlayback(source.Path, _timing.SourceSeconds(region.Start), _timing.SourceSeconds(region.End),
                .8f, error => Dispatcher.BeginInvoke(() =>
                {
                    if (id != _auditionId)
                        return;
                    StopAudio();
                    StatusText.Text = error.Message;
                }));
            _audio.Play();
            ListenButton.Content = "Stop";
            _sectionPlayhead = _timing.SourceSeconds(region.Start);
            ShowAuditionTime();
            _auditionTimer.Start();
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException
            or NAudio.MmException or System.Runtime.InteropServices.COMException)
        {
            StopAudio();
            StatusText.Text = error.Message;
        }
    }

    private void AuditionTick(object? sender, EventArgs e)
    {
        if (_audio is not { } audio)
            return;
        try
        {
            if (audio.Playing)
            {
                double end = _timing.SourceSeconds(_regions[_selected].End);
                _sectionPlayhead = Math.Max(_sectionPlayhead.GetValueOrDefault(), Math.Min(audio.Position, end));
                ShowAuditionTime();
                return;
            }
            bool repeat = LoopBox.IsChecked == true
                && _sectionPlayhead > _timing.SourceSeconds(_regions[_selected].Start) + .02;
            StopAudio();
            if (repeat)
                StartAudio();
        }
        catch (NAudio.MmException error)
        {
            StopAudio();
            StatusText.Text = error.Message;
        }
    }

    private void ShowAuditionTime()
    {
        AuditionTime.Text = _sectionPlayhead is double time ? $"Source position · {time:0.00} s" : string.Empty;
        UsePlayheadButton.IsEnabled = _sectionPlayhead.HasValue;
    }

    private void StopAudio()
    {
        _auditionTimer.Stop();
        _auditionId++;
        RecordingAudioPlayback? audio = _audio;
        _audio = null;
        audio?.Dispose();
        ListenButton.Content = "Listen to section";
    }

    protected override void OnClosed(EventArgs e)
    {
        StopAudio();
        base.OnClosed(e);
    }

    private sealed record AudioChoice(string Label, string Path);
    private sealed record Region(string Label, int Start, int End);

    private sealed record CandidateChoice(RhythmCandidate Candidate)
    {
        public string Label => $"{Candidate.Rhythm.Label()} · {Candidate.Fit:P0} fit · {Candidate.Rhythm.PulsesPerMaatra:0.##} pulses/maatra"
            + $" · downbeat +{Candidate.Rhythm.Downbeat:0.##}";
    }
}

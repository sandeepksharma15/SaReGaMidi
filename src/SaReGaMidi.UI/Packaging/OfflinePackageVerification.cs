using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using NAudio.Midi;
using NAudio.Wave;
using PdfSharp.Pdf.IO;
using SaReGaMidi.Music;
using SaReGaMidi.Music.Rhythm;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

internal static partial class OfflinePackageVerification
{
    internal static async Task<int> RunAsync(string reportPath, string? fixtureDirectory = null)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        List<Check> checks = [];
        string? failure = null;

        try
        {
            using ProbeFiles files = new();
            Stopwatch step = Stopwatch.StartNew();
            VerifyStudioHome(files.Folder);
            checks.Add(new Check("Workspace layout, shared buttons and in-window About in dark mode", step.Elapsed.TotalSeconds));

            step.Restart();
            StudioPage page = StudioFixtures.CreatePage(files.Folder, 1);
            OcrReading[] recognized = TesseractOcr.ReadInProcess(page.Preview, [new Int32Rect(32, 27, 550, 78)],
                CancellationToken.None);
            Require(recognized.Any(item => item.Text.Any(letter => letter is >= '\u0900' and <= '\u097F')),
                "The bundled Hindi OCR engine returned no Devanagari.");
            checks.Add(new Check("Bundled Hindi OCR", step.Elapsed.TotalSeconds));

            step.Restart();
            CompositionWorkspace scan = await StudioFixtures.CreateScanAsync(files.Folder, [page]);
            CompositionScore scanScore = await LoadScoreAsync(scan);
            Require(ExportMidi(scan, scanScore).Tracks == 4, "The scan MIDI needs melody, theka, chords and bass.");
            ExportPdf(scan, scanScore);
            checks.Add(new Check("Scan workspace, revision history, MIDI and WPF PDF", step.Elapsed.TotalSeconds));

            string full = Path.Combine(files.Folder, "fixture.wav");
            StudioFixtures.WriteAudition(full, "mix");
            step.Restart();
            await VerifyRecordingPreviewAsync(full);
            checks.Add(new Check("Decoded recording waveform and seek controls", step.Elapsed.TotalSeconds));

            step.Restart();
            float[] audio = RecordingAudio.Decode(full, DemucsSeparation.SampleRate, 1, 1, CancellationToken.None);
            const int length = DemucsSeparation.SampleRate * 2;
            Require(audio.Length >= length && audio.Take(length).Any(sample => Math.Abs(sample) > .01f),
                "Media Foundation did not decode the generated fixture.");
            string source = Path.Combine(files.Folder, "offline-probe.wav");
            RecordingAudio.WriteStem(source, audio[..length], CancellationToken.None);

            VerifyMelodyPhrase(source);
            VerifyPhraseCleanup(source);
            checks.Add(new Check("Melody contour, phrase loops, ornament corrections and A/B cleanup playback", step.Elapsed.TotalSeconds));
            step.Restart();

            using (RecordingAnalysisJob solo = new(source, Path.Combine(files.Folder, "solo-cache"), null))
            {
                Progress<RecordingProgress> progress = new();
                await solo.CheckPreparationAsync(1, progress, CancellationToken.None);
                await solo.PreviewCleanupAsync(1, new RecordingCleanup(true, 50), CancellationToken.None);
                solo.ChoosePreparedSource(true);
                CompositionScore score = await solo.RunAsync(progress, CancellationToken.None);
                CompositionWorkspace saved = await solo.SaveAsync(files.Folder, score, CancellationToken.None);
                Require(ExportMidi(saved, await LoadScoreAsync(saved)).Tracks == 1, "Solo recording needs one MIDI track.");
                string original = saved.RecordingPath!;
                string prepared = RecordingAnalysisJob.ResolveLeadPath(original, RecordingLead.Original);
                Require(File.ReadAllBytes(original).SequenceEqual(File.ReadAllBytes(source))
                    && prepared != original && File.Exists(prepared), "Saving the cleaned version changed or lost the original.");
                using WaveFileReader originalWave = new(original);
                using WaveFileReader preparedWave = new(prepared);
                Require(originalWave.TotalTime == preparedWave.TotalTime, "Preparation moved the source timeline.");
            }
            checks.Add(new Check("Media Foundation, solo cleanup and preserved original", step.Elapsed.TotalSeconds));

            step.Restart();
            string models = Path.Combine(AppContext.BaseDirectory, "Models");
            Require(DemucsSeparation.HasAllModels(models), "The packaged Demucs models are missing.");
            using (RecordingAnalysisJob mixed = new(source, Path.Combine(files.Folder, "mixed-cache"), models))
            {
                CompositionScore score = await mixed.RunAsync(new Progress<RecordingProgress>(), CancellationToken.None);
                CompositionWorkspace saved = await mixed.SaveAsync(files.Folder, score, CancellationToken.None);
                Require(RecordingAnalysisJob.SavedPreparedPath(saved.RecordingPath!) is null,
                    "A mixed workspace saved cleanup without user approval.");
                foreach (RecordingStem stem in Enum.GetValues<RecordingStem>())
                {
                    string path = Path.Combine(Path.GetDirectoryName(saved.RecordingPath)!, $"{DemucsSeparation.StemName(stem)}.wav");
                    using WaveFileReader reader = new(path);
                    Require(Math.Abs(reader.TotalTime.TotalSeconds - 2) < .02, $"The {stem} stem has the wrong duration.");
                }
                Require(ExportMidi(saved, await LoadScoreAsync(saved)).Tracks == (score.HasDrone ? 5 : 4),
                    "The mixed MIDI has the wrong number of stem tracks.");
            }
            checks.Add(new Check("All four local ONNX model inferences and mixed MIDI", step.Elapsed.TotalSeconds));

            step.Restart();
            await VerifyRecordingWizardAsync(files.Folder, source);
            checks.Add(new Check("Preparation A/B, synchronized stems and tabla A/B, reviewed tempo before melody",
                step.Elapsed.TotalSeconds));

            step.Restart();
            if (WaveOut.DeviceCount > 0)
            {
                await VerifyWaveOutAsync(source);
                checks.Add(new Check("WinMM output position, synchronized stem join and seek", step.Elapsed.TotalSeconds));
            }
            else
                checks.Add(new Check("WinMM output unavailable on this runner. Playback verified with PCM capture.", 0));

            if (fixtureDirectory is not null)
                await VerifySuppliedFixturesAsync(fixtureDirectory, files.Folder, checks);
        }
        catch (Exception error)
        {
            failure = error.ToString();
        }

        using Process process = Process.GetCurrentProcess();
        var report = new
        {
            Passed = failure is null,
            ApplicationVersion = typeof(App).Assembly.GetName().Version?.ToString(),
            Windows = Environment.OSVersion.VersionString,
            ElapsedSeconds = Math.Round(elapsed.Elapsed.TotalSeconds, 2),
            PeakWorkingSetMiB = Math.Round(process.PeakWorkingSet64 / 1048576d, 1),
            Checks = checks,
            Failure = failure
        };
        File.WriteAllText(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return failure is null ? 0 : 1;
    }

    private static void VerifyStudioHome(string workFolder)
    {
        StudioWindow studio = new(workFolder);
        try
        {
            FrameworkElement layout = (FrameworkElement)studio.Content;
            studio.RecentList.ItemsSource = Enumerable.Range(1, 20)
                .Select(index => new WorkspaceListing(Path.Combine(workFolder, $"project-{index}"), $"Composition {index}", "Recording · Fixture.wav")).ToArray();
            double smallerListHeight = 0;
            foreach (Size workArea in new[] { new Size(1360, 740), new Size(1680, 900) })
            {
                layout.Measure(workArea);
                layout.Arrange(new Rect(workArea));
                layout.UpdateLayout();
                Require(studio.RecentList.ActualHeight > smallerListHeight + 100,
                    "The recent-workspaces list did not expand with the available space.");
                smallerListHeight = studio.RecentList.ActualHeight;

                List<Button> buttons = FindButtons(studio.RecentList).ToList();
                foreach (string title in new[] { "Composition 1", "Composition 2" })
                {
                    Button? resume = buttons.Find(button => AutomationProperties.GetName(button) == $"Resume {title}");
                    Button? delete = buttons.Find(button => AutomationProperties.GetName(button) == $"Delete {title}");
                    Require(resume?.DataContext is WorkspaceListing item && item.Title == title && ReferenceEquals(item, delete?.DataContext),
                        $"The Resume and Delete actions do not target {title}.");
                }
            }
            Require(studio.StatusText.Foreground is SolidColorBrush { Color.R: >= 224 }
                && studio.AppVersion.Text == App.VersionLabel && studio.ModeLabel.Visibility == Visibility.Collapsed,
                "The dark-mode status, version, or workspace header is incorrect.");

            studio.AboutNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(studio.AboutPanel.Visibility == Visibility.Visible && studio.HomePanel.Visibility == Visibility.Collapsed
                && studio.Breadcrumb.Text == "Studio / About", "About did not open within the studio window.");
        }
        finally
        {
            studio.Close();
        }
    }

    private static IEnumerable<Button> FindButtons(DependencyObject element)
    {
        if (element is Button button)
            yield return button;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            foreach (Button child in FindButtons(VisualTreeHelper.GetChild(element, index)))
                yield return child;
        }
    }

    private static async Task VerifyRecordingPreviewAsync(string recording)
    {
        RecordingInput input = RecordingAnalysisJob.Inspect(recording);
        RecordingPreview preview = new();
        await preview.SetSourceAsync(recording, input.Duration);
        try
        {
            Require(preview.Plot.Peaks is { Length: > 100 } peaks && peaks.Max() > 0.9f
                && peaks.Min() < 0.2f && preview.PlayButton.IsEnabled, "The recording waveform is missing or flat.");

            preview.PositionSlider.Value = input.Duration.TotalSeconds / 2;
            Require(Math.Abs(preview.Plot.Progress - 0.5) < 0.01 && preview.StopButton.IsEnabled,
                "Seeking did not move the recording playhead.");
            preview.StopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(preview.PositionSlider.Value == 0 && preview.Plot.Progress == 0 && !preview.StopButton.IsEnabled,
                "Stopping did not reset the recording playhead.");
        }
        finally
        {
            preview.ClearSource();
        }
    }

    private static async Task<CompositionScore> LoadScoreAsync(CompositionWorkspace workspace)
        => await new ScoreFile(workspace.FolderPath, workspace.Pages.Count).LoadAsync()
            ?? throw new InvalidDataException("The saved fixture score could not be reopened.");

    private static async Task VerifyRecordingWizardAsync(string workFolder, string source)
    {
        VerificationOutput? output = null;
        StudioWindow studio = new(Path.Combine(workFolder, "wizard"), createStemOutput: () => output = new());
        try
        {
            await studio.LoadRecordingAsync(source);
            Require(studio.StartProcessingButton.IsEnabled, "The recording did not pass wizard preflight.");
            studio.StartProcessingButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(studio.StageTitle.Text == "Import & preparation" && studio.StageProgress.Value == 0,
                "The wizard did not wait at preparation.");

            await studio.ContinueRecordingWizardAsync();
            Require(studio.StageTitle.Text == "Import & preparation" && studio.StageProgress.Value == 0
                && studio.PreparationOptions.Visibility == Visibility.Visible && studio.UseCleanupBox.IsChecked == false,
                "Checking the recording must keep the wizard at the preparation checkpoint.");
            studio.RemoveDcBox.IsChecked = true;
            studio.HumFilterBox.SelectedIndex = 1;
            await studio.PreviewWizardCleanupAsync();
            Require(studio.PreparationAfter.IsEnabled && studio.UseCleanupBox.IsEnabled && studio.UseCleanupBox.IsChecked == false,
                "Preparation cleanup could not be previewed separately from applying it.");
            VerifyPreparationControls(studio, () => output ?? throw new InvalidDataException("Preparation playback did not start."));
            studio.UseCleanupBox.IsChecked = true;

            await studio.ContinueRecordingWizardAsync();
            await studio.ContinueRecordingWizardAsync();
            Require(studio.StageTitle.Text == "Source separation" && studio.StageProgress.Value == 1
                && studio.WizardVocals.Visibility == Visibility.Collapsed, "Separation started before the second checkpoint was approved.");

            await studio.ContinueRecordingWizardAsync();
            RecordingPreview[] stems = [studio.WizardVocalPreview, studio.WizardDrumPreview, studio.WizardBassPreview, studio.WizardOtherPreview];
            Stopwatch loading = Stopwatch.StartNew();
            while (stems.Any(player => player.Plot.Peaks is null) && loading.Elapsed < TimeSpan.FromSeconds(15))
                await Task.Delay(50);
            Require(stems.All(player => player.PlayButton.IsEnabled && player.Plot.Peaks is { Length: 600 })
                && studio.StageProgress.Value == 2 && studio.WizardLeadControls.Visibility == Visibility.Visible,
                "The stem waveforms or the pre-analysis lead choice are missing.");

            await studio.RecoverWizardTablaAsync();
            Require(studio.TablaVersionControls.Visibility == Visibility.Visible && studio.TablaVersionA.IsChecked == true
                && studio.UseRecoveredTablaBox.IsChecked == false && studio.PlayAccompanimentButton.IsEnabled,
                "The recovery comparison is missing or was applied without confirmation.");
            VerifyStemControls(studio, () => output ?? throw new InvalidDataException("Stem playback did not start."));
            Require(studio.WizardDrumPreview.PlayButton.IsEnabled && studio.PlayPercussionButton.IsEnabled,
                "The recovered percussion preview is unavailable.");
            studio.UseRecoveredTablaBox.IsChecked = true;
            studio.WizardLeadBox.SelectedIndex = 1;
            await studio.ContinueRecordingWizardAsync();
            Require(studio.StageTitle.Text == "Tempo & rhythm" && studio.StageProgress.Value == 2
                && studio.WizardTiming.Visibility == Visibility.Collapsed, "Timing started before the user approved it.");
            await studio.ContinueRecordingWizardAsync();
            Require(studio.WizardTiming.Visibility == Visibility.Visible && studio.TimingRegions.Items.Count == 1
                && studio.StageProgress.Value == 2 && studio.ReviewTimingRhythmButton.IsEnabled,
                "Timing was not available before melody analysis.");
            studio.WizardTimingPreview.CursorSeconds = .7;
            await studio.SplitWizardTimingAsync();
            Require(studio.TimingRegions.Items.Count == 2 && studio.TimingRegions.SelectedIndex == 1,
                "Splitting at the waveform playhead did not create two timing regions.");
            studio.TimingRegions.SelectedIndex = 0;
            studio.TimingKindBox.SelectedIndex = 2;
            await studio.ApplyWizardTimingAsync();
            studio.TimingRegions.SelectedIndex = 1;
            studio.TimingKindBox.SelectedIndex = 1;
            studio.TimingBpmBox.Text = "120";
            await studio.ContinueRecordingWizardAsync();
            Require(studio.StageProgress.Value == 2, "Timing advanced with unapplied section edits.");
            await studio.ApplyWizardTimingAsync();
            await studio.ContinueRecordingWizardAsync();
            await studio.ContinueRecordingWizardAsync();
            Require(studio.StageTitle.Text == "Sa & melody" && studio.StageProgress.Value == 3
                && studio.ReviewPanel.Visibility == Visibility.Collapsed, "The melody ran before the timing was confirmed.");
            await studio.ContinueRecordingWizardAsync();
            Require(studio.WizardMelodyReview.Visibility == Visibility.Visible && studio.ReviewWizardMelodyButton.IsEnabled,
                "The Sa & melody stage did not offer phrase review before continuing.");
            MelodyPhraseWindow? phrase = studio.CreateLiveMelodyReview();
            Require(phrase is not null, "The draft and its selected lead were unavailable for phrase review.");
            phrase?.Close();
            await studio.ContinueRecordingWizardAsync();
            await studio.ContinueRecordingWizardAsync();
            Require(studio.ReviewPanel.Visibility == Visibility.Visible
                && studio.LeadBox.SelectedItem is RecordingLeadOption { Source: RecordingLead.Other },
                "Musical review did not use the lead chosen in the wizard.");
            string[] regions = studio.ActualRegions.Items.OfType<string>().ToArray();
            Require(regions.Length == 2 && regions[0].Contains("Free time") && regions[1].Contains("120 BPM"),
                "Melody analysis replaced the reviewed tempo or free-time choices.");

        }
        finally
        {
            studio.Close();
        }
    }

    private static void VerifyMelodyPhrase(string source)
    {
        CompositionScore score = new("Review phrase", TaalCatalog.RecordingGrid.Name,
        [
            new ScoreSection("Melody", 1,
            [
                new ScoreMaatra(0, [new SwaraEvent(SwaraEventKind.Note, new SwaraPitch(Swara.Sa), new MaatraFraction(1, 1))], "", ""),
                new ScoreMaatra(0, [new SwaraEvent(SwaraEventKind.Note, new SwaraPitch(Swara.Re), new MaatraFraction(1, 1))], "", "")
            ])
        ])
        {
            RecordingSa = 60,
            RecordingTempo = 60,
            RecordingEndSeconds = 2,
            LeadEvidence = new RecordingLeadEvidence(RecordingLead.Original, 60, 0,
                Enumerable.Range(0, 50).Select(frame => 60f + frame * .04f).ToArray())
        };
        VerificationOutput? output = null;
        MelodyPhraseWindow window = new(score, source, createOutput: () => output = new());
        try
        {
            window.FromBox.Text = .25.ToString();
            window.ToBox.Text = 1.5.ToString();
            Click(window.SetPhraseRangeButton);
            Require(window.PhraseNotes.Items.Count == 2 && window.PitchPlot.Children
                .OfType<System.Windows.Shapes.Path>().Any(shape => shape.Data.Bounds.Width > 0),
                "The phrase reviewer did not draw the contour and list the written notes.");
            window.PhraseNotes.SelectedIndex = 0;
            window.MeendChoiceBox.SelectedIndex = 1;
            window.KanChoiceBox.SelectedIndex = 1;
            IReadOnlyList<ScoreMaatra> cells = window.ReviewedScore.Sections[0].Maatras;
            Require(cells[0].Swaras[0].KanSwara.HasValue && cells[0].Swaras[0].MeendTargetId is Guid target
                && cells[1].Swaras[0].AnchorId == target, "The phrase reviewer did not apply both edits to the score.");

            Click(window.PlayPhraseButton);
            VerificationOutput first = output ?? throw new InvalidDataException("The phrase output did not start.");
            first.Read(DemucsSeparation.SampleRate / 10);
            window.UpdateAudition();
            Require(Math.Abs(window.PhraseSeek.Value - .35) < .015, "The contour playhead did not follow the audio device.");
            first.Stop();
            window.UpdateAudition();
            Require(output != first && Math.Abs(window.PhraseSeek.Value - .25) < .015,
                "Looping did not restart the reviewed phrase at its start.");
            window.LoopPhraseBox.IsChecked = false;
            output!.Stop();
            window.UpdateAudition();
            Require(Math.Abs(window.PhraseSeek.Value - 1.5) < .015, "Disabling looping did not stop at the phrase end.");
        }
        finally
        {
            window.Close();
        }
    }

    private static void VerifyPhraseCleanup(string source)
    {
        ScoreMaatra dense = new(0, MaatraNotation.Parse("Sa:1/20 Re:1/5 Ma:1/4 Pa:1/4 Dha:1/4"), "", "");
        CompositionScore score = new("Phrase cleanup", TaalCatalog.RecordingGrid.Name, [new ScoreSection("Melody", 1, [dense])])
        {
            RecordingSa = 60,
            RecordingTempo = 60,
            RecordingEndSeconds = 1
        };
        List<int> midi = [];
        MelodyPhraseWindow window = new(score, source, selection: new ScorePass("Test phrase", 0, 1), sendMidi: midi.Add);
        try
        {
            window.HearBefore.IsChecked = true;
            Require(window.PhraseNotes.Items.Count == 5 && window.KeepCleanupButton.IsEnabled, "A did not show all five original swaras.");
            window.PhraseSeek.Value = .04;
            Click(window.PlayPhraseButton);
            Require(Attacks(midi).LastOrDefault() == 60, "A did not play the detected principal swara.");

            midi.Clear();
            window.HearAfter.IsChecked = true;
            Require(window.PhraseNotes.Items.Count == 4 && Attacks(midi).LastOrDefault() == 62
                && Math.Abs(window.PhraseSeek.Value - .04) < .15 && ReferenceEquals(window.ReviewedScore, score),
                "B did not play the cleaned phrase from the same position as A without changing the score.");
            Click(window.PlayPhraseButton);

            window.PhraseLimit.SelectedIndex = 4;
            Require(window.PhraseNotes.Items.Count == 5 && !window.KeepCleanupButton.IsEnabled,
                "The five-swara phrase override still applied the default limit.");
            window.PhraseLimit.SelectedIndex = 3;
            Click(window.KeepCleanupButton);
            Require(window.ReviewedScore.Sections[0].Maatras[0].Swaras[0].KanSwara == new SwaraPitch(Swara.Sa)
                && window.UndoCleanupButton.IsEnabled, "Keeping the preview did not save its kan swar in the draft.");
            window.HearBefore.IsChecked = true;
            Require(window.PhraseNotes.Items.Count == 5, "Keeping cleanup discarded the A comparison.");
            Click(window.UndoCleanupButton);
            Require(ReferenceEquals(window.ReviewedScore, score), "Restoring the phrase did not recover the original score.");
        }
        finally
        {
            window.Close();
        }

        static IEnumerable<int> Attacks(IEnumerable<int> messages) => messages
            .Where(message => (message & 0xF0) == 0x90 && (message >> 16) > 0).Select(message => (message >> 8) & 127);
    }

    private static void VerifyPreparationControls(StudioWindow studio, Func<VerificationOutput> output)
    {
        RecordingPreview preview = studio.PreparationComparison;
        preview.PositionSlider.Value = .25;
        Click(preview.PlayButton);
        VerificationOutput active = output();
        active.Read(DemucsSeparation.SampleRate / 4);
        studio.PreparationAfter.IsChecked = true;
        Require(ReferenceEquals(active, output()) && Math.Abs(preview.PositionSlider.Value - .5) < 1e-6,
            "Switching to the cleaned preview moved the playhead.");
        short[] continuous = active.Read(1024);
        Click(preview.StopButton);
        preview.PositionSlider.Value = .5;
        Click(preview.PlayButton);
        Require(continuous.SequenceEqual(output().Read(1024)), "The cleaned preview rendered different frames after a seek.");
        Click(preview.StopButton);
    }

    private static void VerifyStemControls(StudioWindow studio, Func<VerificationOutput> output)
    {
        RecordingPreview drum = studio.WizardDrumPreview;
        RecordingPreview bass = studio.WizardBassPreview;
        const double start = .25;
        const double joinedAt = .5;
        const int count = 1024;
        Click(drum.PlayButton);
        drum.PositionSlider.Value = start;
        VerificationOutput playing = output();
        playing.Read(DemucsSeparation.SampleRate / 4);
        Click(bass.PlayButton);
        Require(ReferenceEquals(playing, output()) && Math.Abs(bass.PositionSlider.Value - joinedAt) < 1e-6,
            "Adding Bass restarted the player or moved the shared playhead.");
        short[] joined = playing.Read(count);

        Click(drum.StopButton);
        drum.PositionSlider.Value = joinedAt;
        Click(drum.PlayButton);
        short[] drumsOnly = output().Read(count);
        Click(drum.StopButton);
        bass.PositionSlider.Value = joinedAt;
        Click(bass.PlayButton);
        short[] bassOnly = output().Read(count);
        Require(joined.Zip(drumsOnly, bassOnly).All(samples =>
            Math.Abs(samples.First - Math.Clamp(samples.Second + samples.Third, short.MinValue, short.MaxValue)) <= 2),
            "The joined stem did not render at the current source frame.");
        Click(bass.StopButton);

        CheckComparison(studio.PlayPercussionButton);
        CheckComparison(studio.PlayAccompanimentButton);
        studio.TablaVersionB.IsChecked = true;
        return;

        void CheckComparison(Button button)
        {
            studio.TablaVersionA.IsChecked = true;
            drum.PositionSlider.Value = start;
            Click(button);
            VerificationOutput active = output();
            active.Read(DemucsSeparation.SampleRate / 4);
            studio.TablaVersionB.IsChecked = true;
            Require(ReferenceEquals(active, output()) && Math.Abs(drum.PositionSlider.Value - joinedAt) < 1e-6,
                "Switching to tabla B restarted playback or moved the playhead.");
            short[] continuous = active.Read(count);
            Click(drum.StopButton);
            drum.PositionSlider.Value = joinedAt;
            Click(button);
            Require(continuous.SequenceEqual(output().Read(count)), "Tabla B rendered different frames after a seek.");
            Click(drum.StopButton);
        }
    }

    private static async Task VerifyWaveOutAsync(string source)
    {
        StemPlayback playback = new();
        try
        {
            playback.SetSources([(StemChannels.Drums, source), (StemChannels.Bass, source)]);
            playback.Toggle(StemChannels.Drums);
            await WaitForPosition(.1);
            double beforeJoin = playback.Position;
            playback.Toggle(StemChannels.Bass);
            Require(playback.IsPlaying(StemChannels.Bass) && playback.IsPlaying(StemChannels.Drums)
                && playback.Position >= beforeJoin, "WinMM playback restarted when Bass joined Drums.");
            playback.Seek(.75);
            await WaitForPosition(.8);
        }
        finally
        {
            playback.Clear();
        }
        return;

        async Task WaitForPosition(double position)
        {
            Stopwatch wait = Stopwatch.StartNew();
            while (playback.Position < position && wait.Elapsed < TimeSpan.FromSeconds(3))
                await Task.Delay(30);
            Require(playback.Position >= position, "The Windows audio device did not advance playback.");
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed class VerificationOutput : IWavePlayer, IWavePosition
    {
        private IWaveProvider? _source;
        private long _position;

        public event EventHandler<StoppedEventArgs>? PlaybackStopped;
        public float Volume { get; set; } = 1;
        public PlaybackState PlaybackState { get; private set; }
        public WaveFormat OutputWaveFormat => _source!.WaveFormat;
        public long GetPosition() => _position;
        public void Init(IWaveProvider waveProvider) => _source = waveProvider;
        public void Play() => PlaybackState = PlaybackState.Playing;
        public void Pause() => PlaybackState = PlaybackState.Paused;
        public void Stop()
        {
            PlaybackState = PlaybackState.Stopped;
            PlaybackStopped?.Invoke(this, new StoppedEventArgs());
        }
        public void Dispose() => Stop();

        internal short[] Read(int frames)
        {
            Require(PlaybackState == PlaybackState.Playing, "The capture output was not playing.");
            short[] samples = new short[frames * OutputWaveFormat.Channels];
            Span<byte> bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan());
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = _source!.Read(bytes[offset..]);
                Require(read > 0, "The PCM capture ended before the requested frame.");
                offset += read;
            }
            _position += offset;
            return samples;
        }
    }

    private static MidiFile ExportMidi(CompositionWorkspace workspace, CompositionScore score)
    {
        ScorePass pass = new("Whole score", 0, score.Sections.Sum(section => section.Maatras.Count));
        int sa = score.RecordingSa ?? 60;
        int tempo = score.RecordingTempo ?? 90;
        ArtifactEntry entry = new ArtifactHistory(workspace).Publish(score, ArtifactKind.Midi,
            new ArtifactSettings(pass, sa, tempo, 5, false),
            path => File.WriteAllBytes(path, MidiScoreExport.Render(score, pass, sa, tempo)));
        Require(entry.RevisionStatus == "Current saved revision" && File.Exists(entry.SnapshotPath),
            "The generated MIDI could not be linked to its saved revision.");
        return new MidiFile(entry.Path);
    }

    private static void ExportPdf(CompositionWorkspace workspace, CompositionScore score)
    {
        ArtifactEntry entry = PublishNotationPdf(workspace, score);
        using var document = PdfReader.Open(entry.Path, PdfDocumentOpenMode.Import);
        Require(document.PageCount > 0 && document.Info.Title == score.Title
            && document.Pages[0].Elements.GetDictionary("/Resources")?.Elements.GetDictionary("/XObject")?.Elements.Count > 1
            && new ArtifactHistory(workspace).Read().Count == 2,
            "The PDF could not be reopened alongside its MIDI revision.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidDataException(message);
    }

    private sealed record Check(string Name, double Seconds, string? Detail = null);

    private sealed class ProbeFiles : IDisposable
    {
        internal string Folder { get; } = Directory.CreateTempSubdirectory("SaReGaMidi-package-").FullName;
        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}

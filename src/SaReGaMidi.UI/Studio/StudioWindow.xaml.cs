using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SaReGaMidi.Music;
using SaReGaMidi.Music.Rhythm;

namespace SaReGaMidi.UI;

public partial class StudioWindow : Window
{
    #region Fields

    private static readonly string[] _stageDetails =
    [
        "Preview source duration and the offline processing choice.",
        "Listen to the four synthesized stems once separation is complete. Solo recordings bypass this stage.",
        "Inspect the example signal at a shared source position.",
        "Compare pulse and accents in the fixture.",
        "Review the opening and the two example tempo regions.",
        "Select a Sa reference before assembling the score.",
        "Review the fixture swaras and cues beside the source.",
        "Choose named taal, meter only, or unknown.",
        "Leave raag unassigned in this example.",
        "Assemble the fixture for review in the shared editor."
    ];

    private readonly StudioFlow _flow = new();
    private readonly ObservableCollection<StudioPage> _pages = [];
    private readonly ObservableCollection<string> _stageLabels = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.35) };
    private readonly MediaPlayer _audition = new();
    private string _workFolder;
    private readonly bool _demo;
    private string? _temporaryFolder;
    private CompositionWorkspace? _workspace;
    private string? _auditionPath;
    private bool _busy;

    #endregion

    #region Constructors

    internal StudioWindow(string workFolder, bool demo = false, Func<NAudio.Wave.IWavePlayer>? createStemOutput = null)
    {
        _demo = demo;
        _createAuditionOutput = createStemOutput;
        _stemPlayback = new StemPlayback(createStemOutput);
        InitializeComponent();
        AppVersion.Text = App.VersionLabel;
        _workFolder = demo ? StudioFixtures.WorkFolder(workFolder) : workFolder;
        PagesList.ItemsSource = _pages;
        StageList.ItemsSource = _stageLabels;
        foreach (string stage in demo ? StudioFlow.Stages : _liveStages)
            _stageLabels.Add(stage);
        StageProgress.Maximum = _stageLabels.Count;
        SaBox.ItemsSource = Enumerable.Range(48, demo ? 25 : 36).Select(note => WesternNoteNames.Format(note)).ToArray();
        SaBox.SelectedIndex = 12;
        HomeWave.Peaks = CreateCoverPeaks();
        StageWave.Points = CreateWave(1);
        ReviewWave.Points = CreateWave(2);
        _timer.Tick += (_, _) =>
        {
            _flow.Advance();
            UpdateProcessing();
            if (_flow.Job != StudioJobState.Running)
                _timer.Stop();
        };
        _audition.MediaFailed += (_, args) =>
        {
            _auditionPath = null;
            StatusText.Text = $"Could not play the source audio. {args.ErrorException.Message}";
        };
        _audition.MediaEnded += (_, _) => _auditionPath = null;
        if (!_demo)
            ConfigureLiveStudio();
        Loaded += StudioWindow_Loaded;
    }

    #endregion

    #region Properties

    private string TemporaryFolder => _temporaryFolder ??= Path.Combine(_workFolder, $".import-fixtures-{Guid.NewGuid():N}");

    public bool IsDemo => _demo;

    #endregion

    #region Methods

    private async void StudioWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= StudioWindow_Loaded;
        ShowScreen();
        if (!_demo)
            await RestorePreviousWorkspaceAsync();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_busy || _liveCancellation is not null)
        {
            _liveCancellation?.Cancel();
            e.Cancel = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        StopAudition();
        SourcePreview.ClearSource();
        if (!_demo)
            ResetRecordingWizard();
        ClearTemporaryFolder();
        base.OnClosed(e);
    }

    private void ClearTemporaryFolder()
    {
        string? folder = _temporaryFolder;
        _temporaryFolder = null;
        try
        {
            if (folder is not null && Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Committed workspaces have their own source files.
        }
    }

    private void StartScan_Click(object sender, RoutedEventArgs e)
    {
        if (!_demo)
        {
            _pages.Clear();
            ScanTitleBox.Clear();
            Start(StudioSource.Scan);
            AddLivePages_Click(sender, e);
            return;
        }

        try
        {
            Directory.CreateDirectory(TemporaryFolder);
            StudioPage first = StudioFixtures.CreatePage(TemporaryFolder, 1);
            StudioPage second = StudioFixtures.CreatePage(TemporaryFolder, 2);
            _pages.Clear();
            _pages.Add(first);
            _pages.Add(second);
            PagesList.SelectedIndex = 0;
            Start(StudioSource.Scan);
        }
        catch (Exception error) when (IsWorkspaceError(error))
        {
            StatusText.Text = $"Could not prepare demo pages. {error.Message}";
        }
    }

    private void StartTrack_Click(object sender, RoutedEventArgs e)
    {
        MixedChoice.IsChecked = true;
        Start(StudioSource.Mixed);
        if (_demo)
            LoadDemoPreview();
        else
            ChooseTrack_Click(sender, e);
    }

    private void Start(StudioSource source)
    {
        _timer.Stop();
        StopAudition();
        _workspace = null;
        if (!_demo)
        {
            ClearLiveSelection();
            ClearTemporaryFolder();
        }
        else
        {
            SourcePreview.ClearSource();
        }
        _flow.Start(source);
        StatusText.Text = string.Empty;
        ShowScreen();
    }

    private void Process_Click(object sender, RoutedEventArgs e)
    {
        SourcePreview.Stop();
        if (!_demo)
        {
            OpenRecordingWizard();
            return;
        }

        StudioSource requested = SoloChoice.IsChecked == true ? StudioSource.Solo : StudioSource.Mixed;
        if (requested != _flow.Source)
            _workspace = null;
        _flow.ChangeTrackSource(requested);
        _flow.Process();
        StageList.SelectedIndex = Math.Min(_flow.CompletedStages, StudioFlow.Stages.Count - 1);
        ShowScreen();
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (!_demo)
        {
            PauseOrResumeLiveSeparation();
            return;
        }

        _flow.PauseOrResume();
        UpdateProcessing();
        UpdateTimer();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (!_demo)
        {
            _liveCancellation?.Cancel();
            return;
        }

        _flow.Cancel();
        UpdateProcessing();
        UpdateTimer();
    }

    private void Stage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_demo && !_refreshingWizardLabels && StageList.SelectedIndex >= 0)
            StopWizardPreviews();
        UpdateStageDetails();
    }

    private void Page_Changed(object sender, SelectionChangedEventArgs e) => UpdatePagePreview();

    private void UpdatePagePreview()
    {
        PagePreview.Source = (PagesList.SelectedItem as StudioPage)?.Preview;
        PageHeading.Text = PagesList.SelectedItem is StudioPage page ? $"Preview · {page.Label}" : "Page preview";
        MoveUpButton.IsEnabled = PagesList.SelectedIndex > 0;
        BuildScanButton.IsEnabled = _pages.Count > 0 || _liveCancellation is not null;
        MoveDownButton.IsEnabled = PagesList.SelectedIndex >= 0 && PagesList.SelectedIndex + 1 < _pages.Count;
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MovePage(-1);

    private void MoveDown_Click(object sender, RoutedEventArgs e) => MovePage(1);

    private void MovePage(int offset)
    {
        int index = PagesList.SelectedIndex;
        if (_liveCancellation is null && index >= 0 && index + offset >= 0 && index + offset < _pages.Count)
        {
            _pages.Move(index, index + offset);
            PagesList.SelectedIndex = index + offset;
        }
    }

    private void RotatePage_Click(object sender, RoutedEventArgs e)
    {
        if (_liveCancellation is not null || PagesList.SelectedItem is not StudioPage page)
            return;
        int index = PagesList.SelectedIndex;
        try
        {
            _pages[index] = StudioFixtures.RotatePage(page);
            PagesList.SelectedIndex = index;
            UpdatePagePreview();
        }
        catch (Exception error) when (IsWorkspaceError(error))
        {
            StatusText.Text = $"Could not rotate the demo page. {error.Message}";
        }
    }

    private async void BuildScan_Click(object sender, RoutedEventArgs e)
    {
        if (_demo)
            await PrepareScoreAsync(() => StudioFixtures.CreateScanAsync(_workFolder, _pages.ToArray()), StudioSource.Scan);
        else
            await ImportLiveScansAsync();
    }

    private async void BuildScore_Click(object sender, RoutedEventArgs e)
    {
        if (!_demo)
        {
            await SaveLiveRecordingAsync();
            return;
        }

        if (!int.TryParse(FirstTempoBox.Text, out int first) || !int.TryParse(SecondTempoBox.Text, out int second)
            || first is < 20 or > 400 || second is < 20 or > 400)
        {
            StatusText.Text = "Enter a BPM from 20 to 400 for each metered region.";
            return;
        }

        string taal = RhythmBox.SelectedIndex == 0 ? "Keharwa" : TaalCatalog.RecordingGrid.Name;
        string opening = OpeningBox.SelectedIndex == 0 ? "Free time" : "Uncertain";
        StudioReview review = new(SaBox.SelectedIndex + 48, first, second, taal,
            LeadBox.SelectedItem as string ?? "Original", opening);
        await PrepareScoreAsync(() => StudioFixtures.CreateRecordingAsync(_workFolder,
            GetAudioPath(_flow.Source == StudioSource.Solo ? "solo" : "mix"), _flow.Source, review), _flow.Source);
    }

    private async Task PrepareScoreAsync(Func<Task<CompositionWorkspace>> prepare, StudioSource source)
    {
        if (_busy)
            return;
        _busy = true;
        IsEnabled = false;
        StatusText.Text = _demo ? "Saving the local fixture workspace…" : "Saving the reviewed composition…";
        try
        {
            StopAudition();
            _workspace = await prepare();
            _flow.OpenScore(source);
            StatusText.Text = "Score ready.";
            RememberWorkspace(_workspace);
        }
        catch (Exception error) when (IsLiveError(error))
        {
            StatusText.Text = $"Could not save the score. {error.Message}";
            return;
        }
        finally
        {
            IsEnabled = true;
            _busy = false;
        }
        ShowScreen();
        OpenEditor();
    }

    private void RefreshRecents()
    {
        try
        {
            RecentList.ItemsSource = CompositionWorkspace.ListSaved(_workFolder);
            NoRecentWorkspaces.Visibility = RecentList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception error) when (IsWorkspaceError(error))
        {
            RecentList.ItemsSource = null;
            NoRecentWorkspaces.Visibility = Visibility.Collapsed;
            StatusText.Text = $"Could not list saved scores. {error.Message}";
        }
    }

    private async void Resume_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: WorkspaceListing item })
            await OpenSavedWorkspaceAsync(item.Folder);
    }

    private async Task OpenSavedWorkspaceAsync(string folder)
    {
        if (_busy || _liveCancellation is not null)
            return;

        _busy = true;
        IsEnabled = false;
        try
        {
            CompositionWorkspace workspace = await Task.Run(() => CompositionWorkspace.Open(folder));
            ResumeWorkspace(workspace);
            StatusText.Text = "Saved score reopened.";
            RememberWorkspace(workspace);
        }
        catch (Exception error) when (IsLiveError(error))
        {
            StatusText.Text = $"Could not reopen the score. {error.Message}";
            return;
        }
        finally
        {
            IsEnabled = true;
            _busy = false;
        }
        OpenEditor();
    }

    private void OpenScore_Click(object sender, RoutedEventArgs e) => OpenEditor();

    private void OpenEditor()
    {
        if (_workspace is null)
            return;

        StopAudition();
        _flow.Visit(StudioScreen.Score);
        ShowScreen();
        TranscriptionWindow editor = new(_workspace, 0, studioDemo: _demo, studioWorkspace: true) { Owner = this };
        editor.ShowDialog();
        if (editor.GeneratedStudioArtifact)
            Navigate(StudioScreen.Artifacts);
    }

    private string GetAudioPath(string sample)
    {
        Directory.CreateDirectory(TemporaryFolder);
        string path = Path.Combine(TemporaryFolder, $"{sample}.wav");
        if (!File.Exists(path))
        {
            string temporary = path + ".tmp";
            try
            {
                StudioFixtures.WriteAudition(temporary, sample);
                File.Move(temporary, path);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        return path;
    }

    private void LoadDemoPreview()
    {
        try
        {
            string path = GetAudioPath(SoloChoice.IsChecked == true ? "solo" : "mix");
            RecordingInput input = RecordingAnalysisJob.Inspect(path);
            TrackDetails.Text = FormatRecordingDetails(input);
            _ = SourcePreview.SetSourceAsync(path, input.Duration);
        }
        catch (Exception error) when (IsLiveError(error))
        {
            StatusText.Text = $"Could not open the demo audio. {error.Message}";
        }
    }

    private void Audition_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string sample })
            return;
        AuditionSample(sample);
    }

    private void AuditionSample(string sample)
    {
        if (_demo && sample == "source")
            sample = SoloChoice.IsChecked == true ? "solo" : "mix";

        try
        {
            string? path = _demo ? GetAudioPath(sample) : LiveAuditionPath(sample);
            if (path is null || !File.Exists(path))
                return;
            if (_auditionPath == path)
            {
                StopAudition();
                StatusText.Text = "Audition stopped.";
                return;
            }

            StopAudition();
            _auditionPath = path;
            _audition.Open(new Uri(path));
            _audition.Play();
            StatusText.Text = $"Playing {sample} audio. Select it again to stop.";
        }
        catch (Exception error) when (IsWorkspaceError(error))
        {
            StatusText.Text = $"Could not audition source audio. {error.Message}";
        }
    }

    private void StopAudition()
    {
        _audition.Close();
        _auditionPath = null;
        _reviewSaTone.Dispose();
    }

    private void Workspace_Click(object sender, RoutedEventArgs e) => Navigate(StudioScreen.Workspace);
    private void Score_Click(object sender, RoutedEventArgs e) => Navigate(StudioScreen.Score);
    private void Artifacts_Click(object sender, RoutedEventArgs e) => Navigate(StudioScreen.Artifacts);
    private void Review_Click(object sender, RoutedEventArgs e) => Navigate(StudioScreen.MusicalReview);

    private void Source_Click(object sender, RoutedEventArgs e)
        => Navigate(_flow.Source == StudioSource.Scan ? StudioScreen.ScanIntake : StudioScreen.TrackIntake);

    private void Analysis_Click(object sender, RoutedEventArgs e)
        => Navigate(_demo && _flow.CanVisit(StudioScreen.MusicalReview) ? StudioScreen.MusicalReview : StudioScreen.Processing);

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void Navigate(StudioScreen screen)
    {
        if (_liveCancellation is not null && _flow.Screen == StudioScreen.ScanIntake)
            return;
        StopAudition();
        if (screen != StudioScreen.TrackIntake)
            SourcePreview.Stop();
        if (screen != StudioScreen.Processing)
            StopWizardPreviews();
        _flow.Visit(screen);
        ShowScreen();
    }

    private void ShowScreen()
    {
        HomePanel.Visibility = Visible(StudioScreen.Workspace);
        StudioScroll.Visibility = _flow.Screen == StudioScreen.Workspace ? Visibility.Collapsed : Visibility.Visible;
        ScanPanel.Visibility = Visible(StudioScreen.ScanIntake);
        TrackPanel.Visibility = Visible(StudioScreen.TrackIntake);
        ProcessingPanel.Visibility = Visible(StudioScreen.Processing);
        ReviewPanel.Visibility = Visible(StudioScreen.MusicalReview);
        ScorePanel.Visibility = Visible(StudioScreen.Score);
        ArtifactsPanel.Visibility = Visible(StudioScreen.Artifacts);
        AboutPanel.Visibility = Visible(StudioScreen.About);

        SourceNav.IsEnabled = (_demo || _liveCancellation is null) && (_flow.CanVisit(StudioScreen.ScanIntake) || _flow.CanVisit(StudioScreen.TrackIntake));
        WorkspaceNav.IsEnabled = _demo || _liveCancellation is null;
        LiveAppActions.IsEnabled = _liveCancellation is null;
        AnalysisNav.IsEnabled = _flow.CanVisit(StudioScreen.Processing);
        ScoreNav.IsEnabled = ArtifactsNav.IsEnabled = _flow.ScoreReady;
        Breadcrumb.Text = "Studio / " + (_flow.Screen switch
        {
            StudioScreen.ScanIntake => "Scans",
            StudioScreen.TrackIntake => "Recording",
            StudioScreen.Processing => "Processing",
            StudioScreen.MusicalReview => "Musical review",
            StudioScreen.Score => "Score",
            StudioScreen.Artifacts => "Artifacts",
            StudioScreen.About => "About",
            _ => "Workspace"
        });

        foreach ((Button button, bool current) in new[]
        {
            (WorkspaceNav, _flow.Screen == StudioScreen.Workspace),
            (SourceNav, _flow.Screen is StudioScreen.ScanIntake or StudioScreen.TrackIntake),
            (AnalysisNav, _flow.Screen is StudioScreen.Processing or StudioScreen.MusicalReview),
            (ScoreNav, _flow.Screen == StudioScreen.Score),
            (ArtifactsNav, _flow.Screen == StudioScreen.Artifacts),
            (AboutNav, _flow.Screen == StudioScreen.About)
        })
        {
            if (current)
            {
                button.SetResourceReference(BackgroundProperty, "SelectionBrush");
                button.SetResourceReference(BorderBrushProperty, "AccentBrush");
            }
            else
            {
                button.ClearValue(BackgroundProperty);
                button.ClearValue(BorderBrushProperty);
            }
        }

        switch (_flow.Screen)
        {
            case StudioScreen.Workspace: RefreshRecents(); StartScanButton.Focus(); break;
            case StudioScreen.ScanIntake: PagesList.Focus(); break;
            case StudioScreen.TrackIntake: MixedChoice.Focus(); break;
            case StudioScreen.Processing: UpdateProcessing(); StageList.Focus(); break;
            case StudioScreen.MusicalReview:
                if (!_demo)
                {
                    ShowLiveReview();
                    SaBox.Focus();
                    break;
                }
                string? lead = LeadBox.SelectedItem as string;
                LeadBox.ItemsSource = _flow.Source == StudioSource.Mixed
                    ? new[] { "Vocals", "Other instruments" } : new[] { "Original" };
                LeadBox.SelectedItem = lead;
                if (LeadBox.SelectedIndex < 0)
                    LeadBox.SelectedIndex = 0;
                OpeningBox.Focus();
                break;
            case StudioScreen.Score:
                ScoreTitle.Text = ScoreTitleText();
                ScoreSource.Text = _workspace?.RecordingName ?? (_workspace?.Pages.Count is int pages
                    ? $"{pages} scanned {(pages == 1 ? "page" : "pages")}" : string.Empty);
                OpenScoreButton.Focus();
                break;
            case StudioScreen.Artifacts: RefreshArtifacts(); BackToScoreButton.Focus(); break;
            case StudioScreen.About: AboutHeading.Focus(); break;
        }
        (_flow.Screen == StudioScreen.Workspace ? HomePanel : StudioScroll).ScrollToHome();
        UpdateTimer();

        Visibility Visible(StudioScreen screen) => _flow.Screen == screen ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTimer()
    {
        if (_demo && _flow.Screen == StudioScreen.Processing && _flow.Job == StudioJobState.Running)
            _timer.Start();
        else
            _timer.Stop();
    }

    private void UpdateProcessing()
    {
        if (!_demo)
        {
            UpdateLiveProcessing();
            return;
        }

        int selected = StageList.SelectedIndex;
        for (int index = 0; index < StudioFlow.Stages.Count; index++)
        {
            string state = _flow.Source == StudioSource.Solo && index == 1 ? "Skipped"
                : index < _flow.CompletedStages ? "Complete"
                : index != _flow.CompletedStages ? "Queued" : _flow.Job.ToString();
            string label = $"{StudioFlow.Stages[index]} · {state}";
            if (_stageLabels[index] != label)
                _stageLabels[index] = label;
        }
        if (StageList.SelectedIndex < 0 && selected >= 0)
            StageList.SelectedIndex = selected;
        StageProgress.Value = _flow.CompletedStages;
        ProgressText.Text = $"{_flow.CompletedStages} of {StudioFlow.Stages.Count} stages processed";
        StemButtons.Visibility = _flow.StemsReady ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.Content = _flow.Job switch
        {
            StudioJobState.Cancelled => "_Retry",
            StudioJobState.Paused => "_Resume",
            _ => "_Pause"
        };
        PauseButton.IsEnabled = _flow.Job is StudioJobState.Running or StudioJobState.Paused or StudioJobState.Cancelled;
        CancelButton.IsEnabled = _flow.Job is StudioJobState.Running or StudioJobState.Paused;
        ReviewButton.IsEnabled = _flow.Job == StudioJobState.Complete;
        UpdateStageDetails();
    }

    private void UpdateStageDetails()
    {
        if (!_demo)
        {
            ShowLiveStageDetails();
            return;
        }

        int index = StageList.SelectedIndex;
        if (index < 0 || index >= _stageDetails.Length)
            return;
        StageTitle.Text = StudioFlow.Stages[index];
        StageDetail.Text = _stageDetails[index];
    }

    private string ScoreTitleText()
        => _workspace is null ? "Composition score" : ScoreFile.ReadTitle(_workspace.FolderPath) ?? "Composition score";

    private void OpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Could not open the file or folder. {error.Message}";
        }
    }

    private static float[] CreateCoverPeaks()
    {
        float[] peaks = new float[256];
        for (int index = 0; index < peaks.Length; index++)
        {
            double envelope = 0.18 + 0.7 * Math.Pow(Math.Abs(Math.Sin(index * 0.057)), 4);
            peaks[index] = (float)(envelope * (0.48 + 0.52 * Math.Abs(Math.Sin(index * 1.17))));
        }
        return peaks;
    }

    private static PointCollection CreateWave(int shape)
    {
        PointCollection wave = [];
        for (int x = 0; x <= 280; x++)
        {
            double envelope = 12 + 8 * Math.Sin(x * 0.078 + shape);
            double ordinate = 22 + envelope * Math.Sin(x * (0.71 + shape * 0.11)) * Math.Cos(x * 0.14);
            wave.Add(new Point(x, ordinate));
        }
        return wave;
    }

    private static bool IsWorkspaceError(Exception error)
        => error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException or FormatException;

    #endregion
}

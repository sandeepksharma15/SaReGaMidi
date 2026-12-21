using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace SaReGaMidi.UI;

public partial class MainWindow : Window
{
    private CompositionWorkspace? _workspace;
    private CancellationTokenSource? _recordingImport;

    public MainWindow()
    {
        InitializeComponent();
        StatusText.Text = (Application.Current as App)?.StartupMessage ?? "Ready to import a composition.";
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= MainWindow_Loaded;

        if (Application.Current is not App application || !application.Settings.StartWithPreviousWorkspace)
            return;

        WorkspaceSettings settings = application.Settings;
        StartImportButton.IsEnabled = false;
        StartRecordingButton.IsEnabled = false;
        OpenWorkspaceButton.IsEnabled = false;
        StatusText.Text = "Checking for the previous workspace...";

        try
        {
            CompositionWorkspace? workspace = await Task.Run(() =>
                CompositionWorkspace.Reopen(settings.WorkFolder, settings.PreviousWorkspace));

            if (workspace is null)
            {
                StatusText.Text = application.StartupMessage ?? "Ready to import a composition.";
                return;
            }

            ShowWorkspace(workspace);
            StatusText.Text = $"Reopened the previous workspace with {PageCountText.Text}.";

            if (settings.PreviousWorkspace is null)
                RememberWorkspace(application, workspace);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or NotSupportedException or FormatException or InvalidDataException)
        {
            StatusText.Text = "Could not reopen the previous workspace. Started with a blank workspace.";
        }
        finally
        {
            StartImportButton.IsEnabled = true;
            StartRecordingButton.IsEnabled = true;
            OpenWorkspaceButton.IsEnabled = true;
        }
    }

    private void StudioDemo_Click(object sender, RoutedEventArgs e)
    {
        App application = (App)Application.Current;
        StudioWindow studio = new(application.Settings.WorkFolder) { Owner = this };
        studio.ShowDialog();
    }

    private void ImportComposition_Click(object sender, RoutedEventArgs e)
    {
        App application = (App)Application.Current;
        ImportWindow importer = new(application.Settings.WorkFolder) { Owner = this };

        if (importer.ShowDialog() != true || importer.Workspace is not CompositionWorkspace workspace)
            return;

        ShowWorkspace(workspace);
        StatusText.Text = $"Imported {PageCountText.Text}. The scans are saved and ready for transcription.";
        RememberWorkspace(application, workspace);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_recordingImport is not null)
        {
            e.Cancel = true;
            CancelRecording_Click(this, new RoutedEventArgs());
        }
    }

    private void CancelRecording_Click(object sender, RoutedEventArgs e)
    {
        _recordingImport?.Cancel();
        CancelRecordingButton.IsEnabled = false;
        StatusText.Text = "Canceling recording import…";
    }

    private async void ImportRecording_Click(object sender, RoutedEventArgs e)
    {
        Microsoft.Win32.OpenFileDialog picker = new()
        {
            Title = "Import a recording",
            Filter = "Audio recordings|*.wav;*.mp3;*.m4a;*.aac;*.flac;*.wma|All files|*.*"
        };
        if (picker.ShowDialog(this) != true)
            return;

        MessageBoxResult inputType = MessageBox.Show(this,
            "Separate vocals, drums, bass and other instruments from this mixed recording? Choose No for a solo recording or an already isolated vocal.",
            "Recording source", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (inputType == MessageBoxResult.Cancel)
            return;

        string? modelFolder = null;
        if (inputType == MessageBoxResult.Yes)
        {
            modelFolder = Path.Combine(AppContext.BaseDirectory, "Models");
            if (!DemucsSeparation.HasAllModels(modelFolder))
            {
                Microsoft.Win32.OpenFolderDialog modelPicker = new()
                {
                    Title = "Select the local folder containing all four HT-Demucs models"
                };
                if (modelPicker.ShowDialog(this) != true)
                    return;
                modelFolder = modelPicker.FolderName;
                if (!DemucsSeparation.HasAllModels(modelFolder))
                {
                    StatusText.Text = "That folder needs the vocals, drums, bass and other HT-Demucs ONNX files.";
                    return;
                }
            }
        }

        App application = (App)Application.Current;
        string title = Path.GetFileNameWithoutExtension(picker.FileName);
        using CancellationTokenSource cancellation = new();
        _recordingImport = cancellation;
        MainToolbar.IsEnabled = false;
        WorkspacePanel.IsEnabled = false;
        CancelRecordingButton.IsEnabled = true;
        RecordingProgressItem.Visibility = Visibility.Visible;
        StatusText.Text = modelFolder is null ? "Analyzing melody…" : "Separating and transcribing four stems locally…";
        CompositionWorkspace? imported = null;
        try
        {
            imported = await CompositionWorkspace.ImportRecordingAsync(application.Settings.WorkFolder,
                picker.FileName, (path, token) => RecordingAudio.Analyze(path, title, modelFolder, token), cancellation.Token);
            ShowWorkspace(imported);
            StatusText.Text = "Recording draft saved. Review the melody against the source audio.";
            RememberWorkspace(application, imported);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Recording import canceled.";
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or COMException or NotSupportedException or DllNotFoundException
            or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            StatusText.Text = $"Could not import the recording. {exception.Message}";
        }
        finally
        {
            _recordingImport = null;
            RecordingProgressItem.Visibility = Visibility.Collapsed;
            MainToolbar.IsEnabled = true;
            WorkspacePanel.IsEnabled = true;
        }

        if (imported is not null)
            Transcribe_Click(sender, e);
    }

    private async void OpenWorkspace_Click(object sender, RoutedEventArgs e)
    {
        App application = (App)Application.Current;
        WorkspacePicker picker = new(application.Settings.WorkFolder) { Owner = this };
        if (picker.ShowDialog() != true || picker.SelectedFolder is not string folder)
            return;

        IsEnabled = false;
        StatusText.Text = "Opening workspace...";
        try
        {
            CompositionWorkspace workspace = await Task.Run(() => CompositionWorkspace.Open(folder));
            ShowWorkspace(workspace);
            StatusText.Text = $"Opened {Path.GetFileName(folder)} with {PageCountText.Text}.";
            RememberWorkspace(application, workspace);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or NotSupportedException or FormatException or InvalidDataException)
        {
            StatusText.Text = $"Could not open the workspace. {exception.Message}";
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private void RememberWorkspace(App application, CompositionWorkspace workspace)
    {
        try
        {
            application.RememberWorkspace(workspace.FolderPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusText.Text += " The previous workspace preference could not be saved.";
        }
    }

    private void ShowWorkspace(CompositionWorkspace workspace)
    {
        _workspace = workspace;
        WelcomeCard.Visibility = Visibility.Collapsed;
        ReviewPanel.Visibility = Visibility.Visible;
        bool recording = workspace.RecordingPath is not null;
        ReviewHeading.Text = recording ? "Review recording" : "Review source pages";
        ReviewDescription.Text = recording ? "Open the editable melody draft and listen to the source."
            : "Select a scan to check the reading order before transcription.";
        PageCountText.Text = recording ? workspace.RecordingName : workspace.Pages.Count == 1 ? "1 source page" : $"{workspace.Pages.Count} source pages";
        ReviewPages.ItemsSource = workspace.Pages.Select((page, index) =>
            new ReviewPage(page, $"{index + 1:D2}   {page.OriginalName}")).ToArray();
        ReviewPages.SelectedIndex = recording ? -1 : 0;
    }

    private void ReviewPages_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => ReviewPreview.Source = (ReviewPages.SelectedItem as ReviewPage)?.Page.Preview;

    private void Transcribe_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is null)
            return;

        TranscriptionWindow editor = new(_workspace, ReviewPages.SelectedIndex) { Owner = this };
        editor.ShowDialog();

        if (editor.Saved)
            StatusText.Text = "Transcription saved to the workspace.";
    }
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        SettingsWindow settings = new((App)Application.Current) { Owner = this };

        if (settings.ShowDialog() == true)
            StatusText.Text = "Settings saved.";
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        AboutWindow about = new() { Owner = this };
        about.ShowDialog();
    }

    private void OpenWorkFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is null)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(_workspace.FolderPath) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception)
        {
            StatusText.Text = $"Could not open {_workspace.FolderPath}";
        }
    }

    private sealed record ReviewPage(SourcePage Page, string Label);
}

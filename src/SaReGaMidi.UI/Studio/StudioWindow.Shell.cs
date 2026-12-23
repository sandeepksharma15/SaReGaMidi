using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;

namespace SaReGaMidi.UI;

public partial class StudioWindow
{
    private async Task RestorePreviousWorkspaceAsync()
    {
        if (Application.Current is not App application)
            return;

        StatusText.Text = application.StartupMessage ?? "Ready to import a composition.";
        WorkspaceSettings settings = application.Settings;
        if (!settings.StartWithPreviousWorkspace)
            return;

        _busy = true;
        IsEnabled = false;
        try
        {
            CompositionWorkspace? workspace = await Task.Run(() =>
                CompositionWorkspace.Reopen(settings.WorkFolder, settings.PreviousWorkspace));
            if (workspace is null)
                return;

            ResumeWorkspace(workspace);
            StatusText.Text = application.StartupMessage ?? "Previous workspace reopened.";
            RememberWorkspace(workspace);
        }
        catch (Exception error) when (IsLiveError(error))
        {
            StatusText.Text = $"Could not reopen the previous workspace. {error.Message}";
        }
        finally
        {
            IsEnabled = true;
            _busy = false;
            if (_flow.Screen == StudioScreen.Score)
                OpenScoreButton.Focus();
            else
                StartScanButton.Focus();
        }
    }

    private void RememberWorkspace(CompositionWorkspace workspace)
    {
        if (_demo || Application.Current is not App application)
            return;

        try
        {
            application.RememberWorkspace(workspace.FolderPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusText.Text += " The previous workspace preference could not be saved.";
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        StopAudition();
        App application = (App)Application.Current;
        SettingsWindow dialog = new(application) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            _workFolder = application.Settings.WorkFolder;
            if (_flow.Screen == StudioScreen.Workspace)
                RefreshRecents();
            StatusText.Text = "Settings saved.";
        }
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        StopAudition();
        AboutWindow dialog = new() { Owner = this };
        dialog.ShowDialog();
    }

    private void StudioDemo_Click(object sender, RoutedEventArgs e)
    {
        StopAudition();
        StudioWindow demo = new(_workFolder, demo: true) { Owner = this, ShowInTaskbar = false };
        demo.ShowDialog();
    }

    private void OpenWorkFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not null)
            OpenPath(_workspace.FolderPath);
    }
}

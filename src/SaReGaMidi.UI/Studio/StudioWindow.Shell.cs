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
        if (dialog.ShowDialog() != true)
            return;

        StudioWindow demo = new(_workFolder, demo: true) { Owner = this, ShowInTaskbar = false };
        demo.ShowDialog();
    }

    private async void DeleteWorkspace_Click(object sender, RoutedEventArgs e)
    {
        if (_demo || _busy || _liveCancellation is not null || RecentList.SelectedItem is not WorkspaceListing selected)
            return;

        MessageBoxResult confirmation = MessageBox.Show(this,
            $"Permanently delete “{selected.Title}”?\n\n{selected.Folder}\n\n" +
            "This removes the folder and everything in it, including saved notation, imported copies, stems, and exports.",
            "Delete workspace", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirmation != MessageBoxResult.Yes)
            return;

        string workFolder = _workFolder;
        _busy = true;
        IsEnabled = false;
        StatusText.Text = "Deleting the selected workspace…";
        try
        {
            StopAudition();
            await Task.Run(() => CompositionWorkspace.DeleteSaved(workFolder, selected.Folder));
            if (CompositionWorkspace.IsSameFolder(_workspace?.FolderPath, selected.Folder))
            {
                _workspace = null;
                _pages.Clear();
                ScanTitleBox.Clear();
                ClearLiveSelection();
                ClearTemporaryFolder();
                _flow.Reset();
                ShowScreen();
            }
            else
            {
                RefreshRecents();
            }

            StatusText.Text = $"Deleted workspace “{selected.Title}”.";
            if (Application.Current is App application
                && CompositionWorkspace.IsSameFolder(application.Settings.PreviousWorkspace, selected.Folder))
            {
                try
                {
                    application.RememberWorkspace(null);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    StatusText.Text += " The previous workspace preference could not be cleared.";
                }
            }
        }
        catch (Exception error) when (IsWorkspaceError(error))
        {
            StatusText.Text = $"Could not finish deleting the workspace. {error.Message}";
        }
        finally
        {
            IsEnabled = true;
            _busy = false;
            BrowseWorkspaceButton.Focus();
        }
    }

    private void OpenWorkFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not null)
            OpenPath(_workspace.FolderPath);
    }
}

using System.IO;
using System.Text.Json;
using SaReGaMidi.UI;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class WorkspaceSettingsTests
{
    [Fact]
    public void Load_LegacyStartupFlag_OpensWorkspaceAndRetainsPreferences()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("SaReGaMidi-settings-");
        try
        {
            string path = Path.Combine(root.FullName, "settings.json");
            string previous = Path.Combine(root.FullName, "last-composition");
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                WorkFolder = root.FullName,
                Theme = "Dark",
                StartWithPreviousWorkspace = true,
                PreviousWorkspace = previous
            }));

            WorkspaceSettings loaded = WorkspaceSettings.Load(path);

            Assert.Equal(StartupPage.Workspace, loaded.StartupPage);
            Assert.Equal(AppTheme.Dark, loaded.Theme);
            Assert.Equal(previous, loaded.PreviousWorkspace);
            Assert.Equal(root.FullName, loaded.WorkFolder);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Save_ExplicitResumePreference_PersistsAcrossLaunches()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("SaReGaMidi-settings-");
        try
        {
            string path = Path.Combine(root.FullName, "settings.json");
            Assert.Equal(StartupPage.Workspace, WorkspaceSettings.Load(path).StartupPage);
            WorkspaceSettings settings = new(root.FullName, AppTheme.Light) { StartupPage = StartupPage.PreviousWorkspace };

            settings.Save(path);

            Assert.Equal(settings, WorkspaceSettings.Load(path));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

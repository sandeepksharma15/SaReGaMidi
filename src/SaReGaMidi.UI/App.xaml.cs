using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace SaReGaMidi.UI;

public partial class App : Application
{
    internal static string VersionLabel { get; } = "Version " +
        (typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? typeof(App).Assembly.GetName().Version?.ToString(3) ?? "unknown");

    internal WorkspaceSettings Settings { get; private set; } = WorkspaceSettings.Default;

    internal string? StartupMessage { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args is ["--verify-offline", string report, ..] && Path.IsPathFullyQualified(report))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ApplyTheme(AppTheme.Dark);
            base.OnStartup(e);
            try
            {
                if (e.Args is [_, _, "--fixtures", string fixtures] && Path.IsPathFullyQualified(fixtures))
                    Shutdown(await OfflinePackageVerification.RunAsync(report, fixtures));
                else if (e.Args.Length == 2)
                    Shutdown(await OfflinePackageVerification.RunAsync(report));
                else
                    Shutdown(1);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Shutdown(1);
            }
            return;
        }

        try
        {
            Settings = WorkspaceSettings.Load(WorkspaceSettings.SettingsPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            StartupMessage = "Settings could not be loaded. Using the default work folder and light theme.";
        }

        ApplyTheme(Settings.Theme);
        base.OnStartup(e);
        MainWindow = new StudioWindow(Settings.WorkFolder, demo: e.Args is ["--studio-demo"])
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        MainWindow.Show();
    }

    internal void UpdateSettings(WorkspaceSettings settings)
    {
        settings.Save(WorkspaceSettings.SettingsPath);
        Settings = settings;
        ApplyTheme(settings.Theme);
    }

    internal void RememberWorkspace(string? folderPath)
    {
        if (string.Equals(Settings.PreviousWorkspace, folderPath, StringComparison.OrdinalIgnoreCase))
            return;

        WorkspaceSettings settings = Settings with { PreviousWorkspace = folderPath };
        settings.Save(WorkspaceSettings.SettingsPath);
        Settings = settings;
    }

    private void ApplyTheme(AppTheme theme)
    {
        bool dark = theme == AppTheme.Dark;

#pragma warning disable WPF0001
        ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001

        Resources["CanvasBrush"] = CreateBrush(dark ? "#171B20" : "#F3F5F8");
        Resources["CardBrush"] = CreateBrush(dark ? "#222830" : "#FFFFFF");
        Resources["LineBrush"] = CreateBrush(dark ? "#39424E" : "#DDE3EB");
        Resources["EditorOutlineBrush"] = CreateBrush(dark ? "#637083" : "#A5B2BF");
        Resources["InkBrush"] = CreateBrush(dark ? "#F1F4F7" : "#172333");
        Resources["MutedBrush"] = CreateBrush(dark ? "#B5C0CC" : "#506076");
        Resources["SelectionBrush"] = CreateBrush(dark ? "#343047" : "#EEE8F9");
        Resources["AccentBrush"] = CreateBrush(dark ? "#C9B8FF" : "#624395");
        Resources["OnAccentBrush"] = CreateBrush(dark ? "#20172F" : "#FFFFFF");
        Resources["DangerBrush"] = CreateBrush(dark ? "#FFB4AB" : "#9E292B");
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        SolidColorBrush brush = new((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}

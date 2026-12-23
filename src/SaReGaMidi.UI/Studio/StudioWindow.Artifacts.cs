using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SaReGaMidi.UI;

public partial class StudioWindow
{
    private void RefreshArtifacts()
    {
        if (_workspace is null)
            return;

        try
        {
            StudioArtifact[] entries = new ArtifactHistory(_workspace).Read().Select(entry => new StudioArtifact(entry)).ToArray();
            ArtifactList.ItemsSource = entries;
            ArtifactSummary.Text = entries.Length == 0
                ? "Export MIDI or PDF from the score to start its history."
                : ScoreTitleText();
            ArtifactList.SelectedIndex = entries.Length == 0 ? -1 : 0;
        }
        catch (Exception error) when (IsWorkspaceError(error))
        {
            ArtifactList.ItemsSource = null;
            ArtifactSummary.Text = "Export history unavailable.";
            StatusText.Text = $"Could not list generated files. {error.Message}";
        }
    }

    private void Artifact_Changed(object sender, SelectionChangedEventArgs e)
    {
        ArtifactEntry? entry = (ArtifactList.SelectedItem as StudioArtifact)?.Entry;
        OpenArtifactButton.IsEnabled = RevealArtifactButton.IsEnabled = entry is not null && File.Exists(entry.Path);
        OpenSnapshotButton.IsEnabled = entry?.SnapshotPath is string snapshot && File.Exists(snapshot);
        ArtifactDetails.Text = entry is null ? string.Empty : Describe(entry);
    }

    private static string Describe(ArtifactEntry entry)
    {
        string name = Path.GetFileName(entry.Path);
        if (entry.Metadata is not { } record)
            return $"{name} · This file has no recorded score revision.";

        string atExport = record.Revision == record.SavedRevisionAtExport ? "Saved score at export" : "Working score at export";
        ArtifactSettings settings = record.Settings;
        string range = settings.Passage is { } passage
            ? $"{passage.Name} · maatras {passage.StartMaatra + 1}–{passage.StartMaatra + passage.MaatraCount}"
            : "Whole score";
        string format = entry.Kind == ArtifactKind.Midi
            ? $"{range} · Sa MIDI {settings.Sa} · reference tempo {settings.Tempo} BPM"
            : $"Whole score · {settings.Theme ?? "Default theme"} · chords {(settings.ShowChords == true ? "shown" : "hidden")}";
        string missing = File.Exists(entry.Path) ? string.Empty : $"\n{name} is missing.";
        return $"Revision {record.Revision[..12]} · {entry.RevisionStatus} · {atExport}\n{record.Source}\n{format}{missing}";
    }

    private void OpenArtifact_Click(object sender, RoutedEventArgs e)
    {
        if (ArtifactList.SelectedItem is StudioArtifact item && File.Exists(item.Entry.Path))
            OpenPath(item.Entry.Path);
    }

    private void OpenSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (ArtifactList.SelectedItem is StudioArtifact { Entry.SnapshotPath: string path } && File.Exists(path))
            OpenPath(path);
    }

    private void RevealArtifact_Click(object sender, RoutedEventArgs e)
    {
        if (ArtifactList.SelectedItem is not StudioArtifact item || !File.Exists(item.Entry.Path))
            return;

        try
        {
            ProcessStartInfo start = new("explorer.exe") { UseShellExecute = true };
            start.ArgumentList.Add($"/select,{item.Entry.Path}");
            Process.Start(start)?.Dispose();
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Could not reveal the exported file. {error.Message}";
        }
    }

    private void ShowArtifacts_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not null)
            OpenPath(Path.Combine(_workspace.FolderPath, "artifacts"));
    }

    private sealed record StudioArtifact(ArtifactEntry Entry)
    {
        public string Label => $"{(Entry.Kind == ArtifactKind.Midi ? "MIDI" : "PDF")} · {Entry.Metadata?.Title ?? Path.GetFileName(Entry.Path)}"
            + $" · {Entry.GeneratedAtUtc.LocalDateTime:g} · {Entry.RevisionStatus}";
    }
}

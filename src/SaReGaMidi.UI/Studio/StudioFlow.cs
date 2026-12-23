using System;
using System.Collections.Generic;

namespace SaReGaMidi.UI;

internal enum StudioScreen { Workspace, ScanIntake, TrackIntake, Processing, MusicalReview, Score, Artifacts, About }
internal enum StudioSource { Scan, Mixed, Solo }
internal enum StudioJobState { Idle, Running, Paused, Cancelled, Complete }

internal sealed class StudioFlow
{
    internal static IReadOnlyList<string> Stages { get; } = Array.AsReadOnly(new[]
    {
        "Import & preparation", "Source separation", "Signal overview", "Rhythmic features", "Tempo & meter",
        "Tonic detection", "Pitch tracking", "Taal analysis", "Raag candidates", "Post-processing"
    });

    internal StudioScreen Screen { get; private set; }
    internal StudioSource Source { get; private set; }
    internal StudioJobState Job { get; private set; }
    internal int CompletedStages { get; private set; }
    internal bool StemsReady => Source == StudioSource.Mixed && CompletedStages >= 2;
    internal bool HasSource { get; private set; }
    internal bool ScoreReady { get; private set; }

    internal void Reset()
    {
        Screen = StudioScreen.Workspace;
        Source = StudioSource.Scan;
        Job = StudioJobState.Idle;
        CompletedStages = 0;
        HasSource = false;
        ScoreReady = false;
    }

    internal void Start(StudioSource source)
    {
        Reset();
        Source = source;
        HasSource = true;
        Screen = source == StudioSource.Scan ? StudioScreen.ScanIntake : StudioScreen.TrackIntake;
    }

    internal void ChangeTrackSource(StudioSource source)
    {
        if (Screen == StudioScreen.TrackIntake && source is StudioSource.Mixed or StudioSource.Solo && source != Source)
            Start(source);
    }

    internal bool CanVisit(StudioScreen screen) => screen switch
    {
        StudioScreen.Workspace or StudioScreen.About => true,
        StudioScreen.ScanIntake => HasSource && Source == StudioSource.Scan,
        StudioScreen.TrackIntake => HasSource && Source != StudioSource.Scan,
        StudioScreen.Processing => Source != StudioSource.Scan && Job != StudioJobState.Idle,
        StudioScreen.MusicalReview => Job == StudioJobState.Complete,
        StudioScreen.Score or StudioScreen.Artifacts => ScoreReady,
        _ => false
    };

    internal void Visit(StudioScreen screen)
    {
        if (CanVisit(screen))
            Screen = screen;
    }

    internal void Process()
    {
        if (Screen != StudioScreen.TrackIntake || Source == StudioSource.Scan)
            return;

        if (Job == StudioJobState.Idle)
            Job = StudioJobState.Running;
        Screen = StudioScreen.Processing;
    }

    internal void Advance()
    {
        if (Job != StudioJobState.Running)
            return;

        CompletedStages++;
        if (Source == StudioSource.Solo && CompletedStages == 1)
            CompletedStages++;
        if (CompletedStages == Stages.Count)
            Job = StudioJobState.Complete;
    }

    internal void PauseOrResume()
    {
        if (Job == StudioJobState.Running)
            Job = StudioJobState.Paused;
        else if (Job is StudioJobState.Paused or StudioJobState.Cancelled)
            Job = StudioJobState.Running;
    }

    internal void Cancel()
    {
        if (Job is StudioJobState.Running or StudioJobState.Paused)
            Job = StudioJobState.Cancelled;
    }

    internal void FinishRecording()
    {
        Job = StudioJobState.Complete;
        CompletedStages = Stages.Count;
    }

    internal void ResumeScore(StudioSource source)
    {
        Reset();
        OpenScore(source);
    }

    internal void OpenScore(StudioSource source)
    {
        Source = source;
        ScoreReady = true;
        Screen = StudioScreen.Score;
    }
}

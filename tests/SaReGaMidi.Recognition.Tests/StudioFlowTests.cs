using SaReGaMidi.UI;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class StudioFlowTests
{
    [Fact]
    public void ScanOpensSharedScoreWithoutAnalysis()
    {
        StudioFlow flow = new();
        flow.Start(StudioSource.Scan);

        Assert.Equal(StudioScreen.ScanIntake, flow.Screen);
        Assert.False(flow.CanVisit(StudioScreen.Processing));
        flow.OpenScore(StudioSource.Scan);
        Assert.Equal(StudioScreen.Score, flow.Screen);
        Assert.True(flow.CanVisit(StudioScreen.Artifacts));
    }

    [Fact]
    public void MixedJobRetainsCompletedStemsOnPauseAndRetry()
    {
        StudioFlow flow = new();
        flow.Start(StudioSource.Mixed);
        flow.Process();
        flow.Advance();
        flow.Advance();

        flow.PauseOrResume();
        flow.Advance();
        Assert.Equal(2, flow.CompletedStages);
        Assert.True(flow.StemsReady);

        flow.Cancel();
        flow.Advance();
        Assert.Equal(2, flow.CompletedStages);
        Assert.Equal(StudioJobState.Cancelled, flow.Job);

        flow.PauseOrResume();
        while (flow.Job == StudioJobState.Running)
            flow.Advance();

        Assert.True(flow.CanVisit(StudioScreen.MusicalReview));
        Assert.False(flow.CanVisit(StudioScreen.Artifacts));
    }

    [Fact]
    public void SoloBypassesSeparation()
    {
        StudioFlow flow = new();
        flow.Start(StudioSource.Mixed);
        flow.ChangeTrackSource(StudioSource.Solo);
        flow.Process();
        flow.Advance();

        Assert.Equal(2, flow.CompletedStages);
        Assert.False(flow.StemsReady);
        Assert.Equal(StudioJobState.Running, flow.Job);
    }
}

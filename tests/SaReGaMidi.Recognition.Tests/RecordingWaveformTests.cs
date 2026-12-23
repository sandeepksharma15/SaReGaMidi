using System;
using System.IO;
using System.Linq;
using SaReGaMidi.UI;
using Xunit;

namespace SaReGaMidi.Recognition.Tests;

public sealed class RecordingWaveformTests
{
    [Fact]
    public void Read_ReferenceRecordings_ProducesDistinctWaveformsAcrossTheRecording()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "SaReGaMidi.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        string data = Path.Combine(root.FullName, "data");

        float[] mixed = RecordingWaveform.Read(Path.Combine(data, "Laagi Re Toh Se Laagi.mp3"), TestContext.Current.CancellationToken);
        float[] lead = RecordingWaveform.Read(Path.Combine(data, "Raag Malkauns [Raag Jazz Style].mp3"), TestContext.Current.CancellationToken);

        Assert.Equal(mixed.Length, lead.Length);
        Assert.False(mixed.SequenceEqual(lead));
        Assert.Contains(mixed[..(mixed.Length / 4)], peak => peak > 0.05f);
        Assert.Contains(mixed[(mixed.Length * 3 / 4)..], peak => peak > 0.05f);
        Assert.Contains(lead[..(lead.Length / 4)], peak => peak > 0.05f);
        Assert.Contains(lead[(lead.Length * 3 / 4)..], peak => peak > 0.05f);
    }
}

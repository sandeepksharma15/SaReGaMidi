using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.Wave;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

internal sealed record StudioPage(int Number, string Path, BitmapSource Preview, string? OriginalName = null)
{
    public string Label => OriginalName ?? $"Page {Number}";
}

internal static class StudioFixtures
{
    internal static string WorkFolder(string workFolder) => Path.Combine(workFolder, ".studio-demo");

    internal static StudioPage CreatePage(string folder, int number)
    {
        DrawingVisual visual = new();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(240, 234, 218)), null, new Rect(0, 0, 640, 380));
            Draw("अपनी धुन में", 42, 46, 38);
            Draw(number == 1 ? "स्थायी     कहरवा ताल" : "अन्तरा     कहरवा ताल", 46, 116, 26);
            Draw(number == 1 ? "म    म    ग म    सा   │   –    ग    रे ग    सा" : "म    ग म    सा    –   │   ग    रे ग    सा    म",
                46, 191, 30);
            Draw("अ     प     नी     S     │   धु    न     में     S", 46, 249, 27);
            Draw(number.ToString(CultureInfo.InvariantCulture), 589, 333, 19);

            void Draw(string text, double x, double y, double size)
            {
                FormattedText line = new(text, CultureInfo.GetCultureInfo("hi-IN"), FlowDirection.LeftToRight,
                    new Typeface("Nirmala UI"), size, new SolidColorBrush(Color.FromRgb(40, 36, 30)), 1);
                context.DrawText(line, new Point(x, y));
            }
        }

        RenderTargetBitmap bitmap = new(640, 380, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        string path = Path.Combine(folder, $"Page-{number}.png");
        SavePage(path, bitmap);
        return new StudioPage(number, path, bitmap);
    }

    internal static StudioPage RotatePage(StudioPage page)
    {
        TransformedBitmap preview = new(page.Preview, new RotateTransform(90));
        preview.Freeze();
        string path = page.OriginalName is null ? page.Path
            : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(page.Path)!, System.IO.Path.GetFileNameWithoutExtension(page.OriginalName) + "-rotated.png");
        SavePage(path, preview);
        return page with { Path = path, Preview = preview };
    }

    private static void SavePage(string path, BitmapSource preview)
    {
        string temporary = path + ".tmp";
        try
        {
            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(BitmapFrame.Create(preview));
            using (FileStream file = File.Create(temporary))
                encoder.Save(file);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static async Task<CompositionWorkspace> CreateScanAsync(string folder, IReadOnlyList<StudioPage> pages)
    {
        CompositionWorkspace workspace = await CompositionWorkspace.ImportAsync(folder,
            pages.Select(page => new SourcePage(page.Path, Path.GetFileName(page.Path), page.Preview)).ToArray());
        CompositionScore score = StudioFixtureScore.Scan(pages.Select(page => page.Number).ToArray());
        await new ScoreFile(workspace.FolderPath, pages.Count).SaveAsync(score);
        return workspace;
    }

    internal static Task<CompositionWorkspace> CreateRecordingAsync(string folder, string path,
        StudioSource source, StudioReview review)
    {
        return CompositionWorkspace.ImportRecordingAsync(folder, path, (recording, token) =>
        {
            bool mixed = source == StudioSource.Mixed;
            WriteAudition(recording, mixed ? "mix" : "solo", token, review.FirstTempo, review.SecondTempo);
            if (mixed)
            {
                foreach (string stem in new[] { "vocals", "drums", "bass", "other" })
                    WriteAudition(Path.Combine(Path.GetDirectoryName(recording)!, $"{stem}.wav"), stem, token,
                        review.FirstTempo, review.SecondTempo);
            }

            return StudioFixtureScore.Recording(source, review);
        }, CancellationToken.None);
    }

    internal static void WriteAudition(string path, string source, CancellationToken cancellationToken = default,
        int firstTempo = 90, int secondTempo = 90)
    {
        const int SampleRate = StudioFixtureScore.SampleRate;
        using WaveFileWriter writer = new(path, WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 1));
        float[] firstRegion = new float[StudioFixtureScore.SamplesPerMaatra(firstTempo)];
        float[] secondRegion = new float[StudioFixtureScore.SamplesPerMaatra(secondTempo)];
        int[] melody = [65, 65, 64, 60, 60, 64, 62, 60, 65, 64, 60, 60, 64, 62, 60, 65];
        for (int beat = 0; beat < melody.Length; beat++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            float[] samples = beat < melody.Length / 2 ? firstRegion : secondRegion;
            for (int frame = 0; frame < samples.Length; frame++)
            {
                double seconds = frame / (double)SampleRate;
                double fade = Math.Min(1, Math.Min(frame, samples.Length - 1 - frame) / 160d);
                double vocal = Tone(melody[beat], seconds) * 0.23;
                double bass = Tone(40 + beat % 4, seconds) * 0.17;
                double other = Tone(60 + beat % 5, seconds) * 0.12;
                double drums = Math.Sin(2 * Math.PI * (beat % 2 == 0 ? 75 : 160) * seconds) * Math.Exp(-35 * seconds) * 0.24;
                samples[frame] = (float)(fade * (source switch
                {
                    "vocals" or "solo" => vocal,
                    "bass" => bass,
                    "other" => other,
                    "drums" => drums,
                    _ => vocal + bass + other + drums
                }));
            }
            writer.WriteSamples(samples, 0, samples.Length);
        }
    }

    private static double Tone(int midi, double seconds)
        => Math.Sin(2 * Math.PI * 440 * Math.Pow(2, (midi - 69) / 12d) * seconds);

}

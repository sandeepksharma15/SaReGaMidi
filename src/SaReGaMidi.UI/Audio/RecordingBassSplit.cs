using System;
using System.IO;
using System.Threading;
using SaReGaMidi.Music.Audio;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

internal static class RecordingBassSplit
{
    internal const string MovingBassName = "moving-bass.wav";
    internal const string DroneName = "drone.wav";

    internal static string AudioFolder(string sourceFolder, Guid? revision)
        => revision is Guid id ? Path.Combine(sourceFolder, $"drone-{id:N}") : sourceFolder;

    internal static CompositionScore? Create(CompositionScore score, string bassPath, string folder, RecordingDecoder decode,
        CancellationToken token, float[]? decodedBass = null)
    {
        if (score.RecordingSa is not int sa)
            return null;
        float[] bass = decodedBass ?? decode(bassPath, RecordingTranscription.SampleRate, 1, 10, token);
        float[]? drone = RecordingDrone.Extract(bass, sa, score.RecordingSaCents ?? 0, token);
        if (drone is null)
            return null;

        float[] moving = new float[bass.Length];
        for (int index = 0; index < bass.Length; index++)
            moving[index] = bass[index] - drone[index];
        CompositionScore candidate = RecordingTranscription.ReplaceBassParts(score, moving, drone, token);

        // Keep the full-band bass for audition. The detector works on the local 8 kHz analysis copy.
        float[] fullBass = decode(bassPath, DemucsSeparation.SampleRate, 1, 10, token);
        float[] fullDrone = new float[fullBass.Length];
        for (int index = 0; index < fullBass.Length; index++)
        {
            if (index % 8192 == 0)
                token.ThrowIfCancellationRequested();
            double phase = index * (double)RecordingTranscription.SampleRate / DemucsSeparation.SampleRate;
            int left = (int)phase;
            if (left + 1 < drone.Length)
                fullDrone[index] = (float)(drone[left] + (drone[left + 1] - drone[left]) * (phase - left));
            fullBass[index] -= fullDrone[index];
        }

        Directory.CreateDirectory(folder);
        try
        {
            RecordingAudio.WriteStem(Path.Combine(folder, MovingBassName), fullBass, token);
            RecordingAudio.WriteStem(Path.Combine(folder, DroneName), fullDrone, token);
        }
        catch
        {
            Discard(folder);
            throw;
        }
        return candidate;
    }

    internal static void Discard(string? folder)
    {
        if (folder is null || !Directory.Exists(folder))
            return;
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Do not mask the original import or save error.
        }
    }
}

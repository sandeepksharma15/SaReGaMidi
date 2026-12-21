using System;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

/// <summary>Runs the local SaNiDhaPa HT-Demucs stem specialists with overlapping input windows.</summary>
internal static class DemucsSeparation
{
    internal const int SampleRate = 44100;
    private const int SegmentFrames = 343980;
    private const int Stride = SegmentFrames * 3 / 4;

    internal static string StemName(RecordingStem stem) => stem.ToString().ToLowerInvariant();

    internal static string ModelPath(string folder, RecordingStem stem)
        => Path.Combine(folder, $"htdemucs_ft_{StemName(stem)}.onnx");

    internal static bool HasAllModels(string folder)
        => Enum.GetValues<RecordingStem>().All(stem => File.Exists(ModelPath(folder, stem)));

    internal static float[] Extract(float[] stereo, string modelPath, RecordingStem stem, CancellationToken cancellationToken,
        Action<int, int>? reportWindow = null, Action? waitBeforeWindow = null)
    {
        if (stereo.Length == 0 || stereo.Length % 2 != 0)
            throw new InvalidDataException("The separator needs a non-empty stereo recording.");

        double sum = 0;
        double squares = 0;
        foreach (float sample in stereo)
        {
            sum += sample;
            squares += sample * (double)sample;
        }

        double mean = sum / stereo.Length;
        double deviation = Math.Sqrt(Math.Max(1e-16, squares / stereo.Length - (mean * mean)));
        using SessionOptions options = new() { IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount, 1, 6) };
        using InferenceSession session = new(modelPath, options);

        int frames = stereo.Length / 2;
        float[] output = new float[frames];
        int outputIndex = stem switch
        {
            RecordingStem.Drums => 0,
            RecordingStem.Bass => 1,
            RecordingStem.Other => 2,
            RecordingStem.Vocals => 3,
            _ => throw new ArgumentOutOfRangeException(nameof(stem))
        };
        float[] weights = new float[frames];
        DenseTensor<float> input = new([1, 2, SegmentFrames]);
        NamedOnnxValue named = NamedOnnxValue.CreateFromTensor("mix", input);
        int windows = 1 + (Math.Max(0, frames - SegmentFrames) + Stride - 1) / Stride;
        for (int offset = 0; offset < frames; offset += Stride)
        {
            cancellationToken.ThrowIfCancellationRequested();
            waitBeforeWindow?.Invoke();
            input.Buffer.Span.Clear();
            int count = Math.Min(SegmentFrames, frames - offset);
            for (int frame = 0; frame < count; frame++)
            {
                int index = (offset + frame) * 2;
                input[0, 0, frame] = (float)((stereo[index] - mean) / deviation);
                input[0, 1, frame] = (float)((stereo[index + 1] - mean) / deviation);
            }

            using RunOptions runOptions = new();
            using CancellationTokenRegistration registration = cancellationToken.Register(() => runOptions.Terminate = true);
            try
            {
                using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> outputs = session.Run([named], ["stems"], runOptions);
                Tensor<float> stems = outputs[0].AsTensor<float>();
                if (!stems.Dimensions.SequenceEqual([1, 4, 2, SegmentFrames]))
                    throw new InvalidDataException("The ONNX output does not match the HT-Demucs stem specialist.");

                for (int frame = 0; frame < count; frame++)
                {
                    float weight = Math.Max(0.001f, 1 - Math.Abs(2f * frame / SegmentFrames - 1));
                    float sample = (stems[0, outputIndex, 0, frame] + stems[0, outputIndex, 1, frame]) * 0.5f;
                    output[offset + frame] += float.IsFinite(sample) ? sample * weight : 0;
                    weights[offset + frame] += weight;
                }
            }
            catch (OnnxRuntimeException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            reportWindow?.Invoke(offset / Stride + 1, windows);
            if (offset + count == frames)
                break;
        }

        for (int frame = 0; frame < frames; frame++)
            output[frame] = (float)(output[frame] / weights[frame] * deviation + mean);

        return output;
    }
}

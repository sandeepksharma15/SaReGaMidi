using System;
using System.IO;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace SaReGaMidi.UI;

/// <summary>Runs the local SaNiDhaPa HT-Demucs vocal specialist with overlapping input windows.</summary>
internal static class VocalSeparation
{
    internal const int SampleRate = 44100;
    internal const string ModelFileName = "htdemucs_ft_vocals.onnx";

    private const int SegmentFrames = 343980;
    private const int Stride = SegmentFrames * 3 / 4;
    private const int VocalIndex = 3;

    internal static float[] Extract(float[] stereo, string modelPath, CancellationToken cancellationToken)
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
        float[] vocal = new float[frames];
        float[] weights = new float[frames];
        DenseTensor<float> input = new([1, 2, SegmentFrames]);
        NamedOnnxValue named = NamedOnnxValue.CreateFromTensor("mix", input);
        for (int offset = 0; offset < frames; offset += Stride)
        {
            cancellationToken.ThrowIfCancellationRequested();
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
                    throw new InvalidDataException("The ONNX output does not match the HT-Demucs vocal specialist.");

                for (int frame = 0; frame < count; frame++)
                {
                    float weight = Math.Max(0.001f, 1 - Math.Abs(2f * frame / SegmentFrames - 1));
                    float sample = (stems[0, VocalIndex, 0, frame] + stems[0, VocalIndex, 1, frame]) * 0.5f;
                    vocal[offset + frame] += float.IsFinite(sample) ? sample * weight : 0;
                    weights[offset + frame] += weight;
                }
            }
            catch (OnnxRuntimeException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            if (offset + count == frames)
                break;
        }

        for (int frame = 0; frame < frames; frame++)
            vocal[frame] = (float)(vocal[frame] / weights[frame] * deviation + mean);

        return vocal;
    }
}

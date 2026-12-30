using OpenCvSharp;

namespace LingoLayer.Desktop;

// One sequential detector owns these arrays. Each call overwrites the entire
// active prefix, including background pixels when reusing a larger mask.
internal sealed class DetectorBuffers
{
    float[] input = [];
    byte[] mask = [];

    internal Memory<float> Pack(Mat image)
    {
        if (image.Empty() || image.Type() != MatType.CV_8UC3)
            throw new ArgumentException("Expected a BGR detector image.", nameof(image));
        int plane = checked(image.Rows * image.Cols);
        int count = checked(plane * 3);
        if (input.Length < count) input = new float[count];
        if (image.IsContinuous() && NativePixels.Detector?.Invoke(image.Data, (nuint)count, input, (nuint)count) == 0)
        {
            GC.KeepAlive(image);
            return input.AsMemory(0, count);
        }

        ReadOnlySpan<Vec3b> pixels;
        if (image.IsContinuous()) pixels = image.AsSpan<Vec3b>();
        else
        {
            image.GetArray(out Vec3b[] copy);
            pixels = copy;
        }
        for (int i = 0; i < plane; i++)
        {
            var px = pixels[i];
            input[i] = (px.Item0 / 255f - .485f) / .229f;
            input[i + plane] = (px.Item1 / 255f - .456f) / .224f;
            input[i + plane * 2] = (px.Item2 / 255f - .406f) / .225f;
        }
        GC.KeepAlive(image);
        return input.AsMemory(0, count);
    }

    internal byte[] MakeMask(ReadOnlySpan<float> scores)
    {
        int plane = scores.Length;
        if (plane == 0) throw new ArgumentException("Empty detector output.", nameof(scores));
        if (mask.Length < plane) mask = new byte[plane];
        if (NativePixels.Mask?.Invoke(in scores[0], (nuint)plane, mask, (nuint)plane) != 0)
            for (int i = 0; i < plane; i++) mask[i] = scores[i] > .20f ? (byte)255 : (byte)0;
        return mask;
    }
}

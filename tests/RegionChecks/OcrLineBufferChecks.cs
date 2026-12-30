using LingoLayer.Desktop;
using OpenCvSharp;
using System.Runtime.InteropServices;

static class OcrLineBufferChecks
{
    internal static void Run(bool expectNative)
    {
        var buffer = new OcrLineBuffer();
        var random = new Random(412);
        foreach (int width in new[] {1152, 18, 2048, 1153, 3200, 2049, 1151, 19, 768})
        {
            int pitch = width <= 1152 ? 1152 : width <= 2048 ? 2048 : 3200;
            byte[] source = new byte[width * 144];
            random.NextBytes(source);
            using var line = new Mat(48, width, MatType.CV_8UC3);
            Marshal.Copy(source, 0, line.Data, source.Length);
            using var wider = new Mat(48, width + 5, MatType.CV_8UC3);
            using var roi = new Mat(wider, new Rect(2, 0, width, 48));
            line.CopyTo(roi);
            var expected = new float[pitch * 144];
            for (int i = 0; i < source.Length; i++)
            {
                int pixel = i / 3;
                int row = (i % 3) * 48 + pixel / width;
                expected[row * pitch + pixel % width] = source[i] / 127.5f - 1;
            }
            foreach (Mat input in new[] {line, roi})
            {
                var actual = buffer.Pack(input, pitch);
                if (buffer.UsedNative != (expectNative && input == line))
                    throw new Exception($"Unexpected packing backend at width {width}");
                if (!MemoryMarshal.AsBytes(actual.Span).SequenceEqual(MemoryMarshal.AsBytes<float>(expected)))
                    throw new Exception($"Tensor mismatch at width {width}, stride {input.Step()}");
                actual.Span.Fill(float.NaN);
            }
        }
        using var sample = new Mat(48, 768, MatType.CV_8UC3, Scalar.White);
        for (int i = 0; i < 20; i++) buffer.Pack(sample, 1152);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) buffer.Pack(sample, 1152);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"18 tensors exact, Rust={buffer.UsedNative}, 200 warmed packs: {bytes} managed bytes");
        if (bytes >= 200 * 1024) throw new Exception("Unexpected per-line allocation");
    }
}

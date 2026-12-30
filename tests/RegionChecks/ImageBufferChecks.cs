using System.Runtime.InteropServices;
using LingoLayer.Desktop;
using OpenCvSharp;

static class ImageBufferChecks
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    internal static void Run(bool rust)
    {
        Check((NativePixels.Crop != null) == rust && (NativePixels.Mask != null) == rust &&
            (NativePixels.Detector != null) == rust, "Unexpected native exports");
        CheckCrops();
        CheckDetector();
        Measure();
        Console.WriteLine($"Crop, detector tensor and mask parity PASS (Rust={rust})");
    }

    static void CheckCrops()
    {
        var source = new Pixels(new byte[137 * 89 * 4 + 16], 137, 89);
        var random = new Random(931);
        foreach (var (x, y, w, h) in new[] { (0,0,137,89), (135,87,2,2), (3,5,111,57), (1,1,1,1) })
        {
            Pixels? crop = null;
            for (int i = 0; i < 4; i++)
            {
                random.NextBytes(source.Bgra);
                var expected = new byte[w * h * 4];
                for (int j = 0; j < h; j++)
                    Buffer.BlockCopy(source.Bgra, ((j + y) * source.Width + x) * 4, expected, j * w * 4, w * 4);
                if (NativePixels.Crop is { } nativeCrop)
                {
                    var output = new byte[expected.Length];
                    int status = nativeCrop(source.Bgra, (nuint)source.Bgra.Length, (nuint)source.Width,
                        (nuint)source.Height, (nuint)x, (nuint)y, (nuint)w, (nuint)h, output, (nuint)output.Length);
                    Check(status == 0 && expected.AsSpan().SequenceEqual(output), "Rust crop failed");
                }
                var actual = RegionScanner.Crop(source, x, y, w, h, crop);
                Check(crop == null || ReferenceEquals(actual, crop), "Zone buffer was not reused");
                Check(expected.AsSpan().SequenceEqual(actual.Bgra), "BGRA or stride changed");
                crop = actual;
            }
        }
        var copy = RegionScanner.Crop(source, 0, 0, 137, 89);
        var independent = RegionScanner.Crop(copy, 0, 0, 137, 89, copy);
        Check(independent.Bgra != copy.Bgra, "Aliased crop");

        var frame = new Pixels(new byte[128 * 48 * 4], 128, 48);
        OcrZone[] zones = [new(1, new(0, 0, .5, 1), "英语"), new(2, new(.5, 0, 1, 1), "英语")];
        var seen = new List<byte[]>();
        var scanner = new RegionScanner((p, _) => { seen.Add(p.Bgra); return []; });
        scanner.Next(frame, zones, 0, force:true);
        scanner.Next(frame, zones, 2000);
        Check(seen.Count == 2 && seen[0] != seen[1], "Static zone or ownership changed");
        frame.Bgra[0] = 100;
        scanner.Next(frame, zones, 4000);
        Check(seen.Count == 3 && seen[0] == seen[2] && seen[1][0] == 0 && seen[2][0] == 100,
            "Previous pixels overwritten before comparison or shared between zones");
    }

    static void CheckDetector()
    {
        var buffers = new DetectorBuffers();
        float[] edges = [float.NaN, float.NegativeInfinity, -0f, MathF.BitDecrement(.20f), .20f,
            MathF.BitIncrement(.20f), 1f, float.PositiveInfinity];
        foreach (var (w, h) in new[] { (32,32), (1280,480), (256,128), (32,32) })
        {
            int plane = w * h;
            var bytes = new byte[plane * 3];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)(i % 256);
            using var image = Mat.FromPixelData(h, w, MatType.CV_8UC3, bytes);
            using var padded = new Mat(h, w + 2, MatType.CV_8UC3);
            using var roi = new Mat(padded, new Rect(1, 0, w, h));
            image.CopyTo(roi);
            var expected = new float[plane * 3];
            for (int i = 0; i < plane; i++)
            {
                expected[i] = (bytes[3*i] / 255f - .485f) / .229f;
                expected[i+plane] = (bytes[3*i+1] / 255f - .456f) / .224f;
                expected[i+2*plane] = (bytes[3*i+2] / 255f - .406f) / .225f;
            }
            if (NativePixels.Detector is { } nativePack)
            {
                var output = new float[expected.Length];
                int status = nativePack(image.Data, (nuint)bytes.Length, output, (nuint)output.Length);
                Check(status == 0 && MemoryMarshal.AsBytes<float>(output).SequenceEqual(MemoryMarshal.AsBytes<float>(expected)),
                    "Rust detector normalization failed");
            }
            foreach (var mat in new[] {image, roi})
            {
                var input = buffers.Pack(mat).Span;
                Check(MemoryMarshal.AsBytes(input).SequenceEqual(MemoryMarshal.AsBytes<float>(expected)), "Float bits differ");
                input.Fill(float.NaN);
            }
            var scores = new float[plane + 2];
            for (int i = 0; i < scores.Length; i++) scores[i] = edges[i % edges.Length];
            for (int offset = 0; offset < 2; offset++)
            {
                if (NativePixels.Mask is { } nativeMask)
                {
                    var output = new byte[plane];
                    Array.Fill(output, (byte)127);
                    Check(nativeMask(in scores[offset], (nuint)plane, output, (nuint)plane) == 0, "Rust mask failed");
                    for (int i = 0; i < plane; i++)
                        Check(output[i] == (scores[i+offset] > .20f ? 255 : 0), "Rust mask differs");
                }
                var map = buffers.MakeMask(scores.AsSpan(offset, plane));
                for (int i = 0; i < plane; i++)
                    Check(map[i] == (scores[i+offset] > .20f ? 255 : 0), "Stale or incorrect mask");
                Array.Fill(map, (byte)127);
            }
        }
    }

    static void Measure()
    {
        var source = new Pixels(new byte[1920 * 1080 * 4], 1920, 1080);
        var crop = RegionScanner.Crop(source, 160, 100, 1200, 200);
        var buffers = new DetectorBuffers();
        using var image = new Mat(480, 960, MatType.CV_8UC3, Scalar.White);
        var scores = new float[480 * 960];
        void Iterate()
        {
            RegionScanner.Crop(source, 160, 100, 1200, 200, crop);
            buffers.Pack(image);
            buffers.MakeMask(scores);
        }
        for (int i = 0; i < 5; i++) Iterate();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) Iterate();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Console.WriteLine($"100 warmed crop + pack + mask cycles: {allocated} managed bytes");
        Check(allocated < 100 * 1024, "Large temporary allocation");
    }
}

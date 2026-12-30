using System.Runtime.InteropServices;
using OpenCvSharp;

namespace LingoLayer.Desktop;

// One owner per sequential recognition session. The returned memory is borrowed
// until the next Pack call, after Run and its input OrtValue have been disposed.
internal sealed class OcrLineBuffer
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int PackLine(nint source, nuint bytes, [Out] float[] destination,
        nuint floats, nuint width, nuint pitch);

    static readonly PackLine? native = NativePixels.Export<PackLine>("pack_v1");
    float[] storage = [];

    internal bool UsedNative { get; private set; }

    internal Memory<float> Pack(Mat image, int pitch)
    {
        UsedNative = false;
        int w = image.Cols;
        if (image.Rows != 48 || image.Type() != MatType.CV_8UC3 || w < 18 || w > pitch
            || pitch is not (1152 or 2048 or 3200))
            throw new ArgumentException("Expected a resized BGR recognition line.", nameof(image));

        int count = 144 * pitch;
        if (storage.Length < count) storage = new float[count];
        if (native != null && image.IsContinuous())
        {
            int result = native(image.Data, (nuint)(144 * w), storage, (nuint)count, (nuint)w, (nuint)pitch);
            GC.KeepAlive(image);
            if (result == 0)
            {
                UsedNative = true;
                return storage.AsMemory(0, count);
            }
        }

        // Missing DLL, rejected arguments or strided Mat. Explicitly clear stale padding.
        Array.Clear(storage, 0, count);
        ReadOnlySpan<Vec3b> pixels;
        if (image.IsContinuous()) pixels = image.AsSpan<Vec3b>();
        else
        {
            image.GetArray(out Vec3b[] copy);
            pixels = copy;
        }
        for (int y = 0; y < 48; y++)
        {
            var row = pixels.Slice(y * w, w);
            for (int x = 0; x < w; x++)
            {
                int i = y * pitch + x;
                var pixel = row[x];
                storage[i] = pixel.Item0 / 127.5f - 1;
                storage[i + 48 * pitch] = pixel.Item1 / 127.5f - 1;
                storage[i + 96 * pitch] = pixel.Item2 / 127.5f - 1;
            }
        }
        GC.KeepAlive(image);
        return storage.AsMemory(0, count);
    }
}

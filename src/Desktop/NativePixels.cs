using System.IO;
using System.Runtime.InteropServices;

namespace LingoLayer.Desktop;

// Process lifetime. Resolve each versioned export independently so an older
// line-only DLL can still serve pack_v1 while the new operations use C#.
internal static class NativePixels
{
    static readonly nint library = Load();

    static nint Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "lingolayer_pack.dll");
        return NativeLibrary.TryLoad(path, out var handle) ? handle : 0;
    }

    internal static T? Export<T>(string name) where T : Delegate =>
        library != 0 && NativeLibrary.TryGetExport(library, name, out var entry)
            ? Marshal.GetDelegateForFunctionPointer<T>(entry) : null;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int CropBgra([In] byte[] src, nuint bytes, nuint sourceWidth, nuint sourceHeight,
        nuint x, nuint y, nuint width, nuint height, [Out] byte[] dst, nuint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int PackDetector(nint src, nuint bytes, [Out] float[] dst, nuint floats);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MakeMask(in float firstScore, nuint plane, [Out] byte[] dst, nuint bytes);

    internal static readonly CropBgra? Crop = Export<CropBgra>("crop_bgra_v1");
    internal static readonly PackDetector? Detector = Export<PackDetector>("detector_input_v1");
    internal static readonly MakeMask? Mask = Export<MakeMask>("detector_mask_v1");
}

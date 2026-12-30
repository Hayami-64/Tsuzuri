using System.Runtime.InteropServices;
using System.Windows;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace LingoLayer.Desktop;

// One reader per capture. The caller serializes access to the immediate context.
internal sealed unsafe class DxRegionReader : IDisposable
{
    const int UsageStaging = 3, CpuAccessRead = 0x20000, MapRead = 1;
    const DirectXPixelFormat Format = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    static readonly Guid DxgiAccessId = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    static readonly Guid Texture2DId = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    [StructLayout(LayoutKind.Sequential)]
    struct TextureDesc
    {
        public int Width, Height, MipLevels, ArraySize;
        public DirectXPixelFormat Format;
        public int SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Box
    {
        public int Left, Top, Front, Right, Bottom, Back;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MappedResource
    {
        public byte* Data;
        public uint RowPitch, DepthPitch;
    }

    nint device, context, staging;
    int stagingWidth, stagingHeight;
    bool disposed;

    internal void Copy(IDirect3DSurface surface, int sourceWidth, int sourceHeight,
        Int32Rect[] regions, Pixels destination, int offsetX, int offsetY)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(regions);
        ArgumentNullException.ThrowIfNull(destination);
        if (sourceWidth <= 0 || sourceHeight <= 0 || destination.Width <= 0 || destination.Height <= 0 ||
            destination.Bgra.Length != checked(destination.Width * destination.Height * 4))
            throw new ArgumentException("Invalid readback dimensions or BGRA buffer size.");
        if (regions.Length == 0) return;

        int width = 0, height = 0;
        foreach (var region in regions)
        {
            long x = (long)region.X + offsetX, y = (long)region.Y + offsetY;
            if (region.Width <= 0 || region.Height <= 0 || region.X < 0 || region.Y < 0 ||
                region.X > sourceWidth - region.Width || region.Y > sourceHeight - region.Height ||
                x < 0 || y < 0 || x > destination.Width - region.Width || y > destination.Height - region.Height)
                throw new ArgumentOutOfRangeException(nameof(regions));
            width = Math.Max(width, region.Width);
            height = Math.Max(height, region.Height);
        }

        nint source = GetTexture(surface);
        try
        {
            var getDesc = (delegate* unmanaged[Stdcall]<nint, TextureDesc*, void>)VTable(source)[10];
            TextureDesc desc = default;
            getDesc(source, &desc);
            if (desc.Width != sourceWidth || desc.Height != sourceHeight || desc.Format != Format ||
                desc.SampleCount != 1 || desc.ArraySize != 1 || desc.MipLevels != 1)
                throw new NotSupportedException("Unexpected capture texture layout.");

            EnsureStaging(source, width, height);
            foreach (var region in regions)
                CopyRegion(source, region, destination, offsetX, offsetY);
        }
        finally
        {
            Marshal.Release(source);
            GC.KeepAlive(surface);
            GC.KeepAlive(this);
        }
    }

    static void** VTable(nint instance) => *(void***)instance;

    static nint GetTexture(IDirect3DSurface surface)
    {
        nint abi = MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        nint access = 0;
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(abi, in DxgiAccessId, out access));
            // IDirect3DDxgiInterfaceAccess::GetInterface returns an owned texture reference.
            var getInterface = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)VTable(access)[3];
            Guid iid = Texture2DId;
            nint texture = 0;
            Marshal.ThrowExceptionForHR(getInterface(access, &iid, &texture));
            if (texture == 0) throw new InvalidOperationException("Missing capture texture.");
            return texture;
        }
        finally
        {
            if (access != 0) Marshal.Release(access);
            Marshal.Release(abi);
        }
    }

    void EnsureStaging(nint source, int width, int height)
    {
        var getDevice = (delegate* unmanaged[Stdcall]<nint, nint*, void>)VTable(source)[3];
        nint current = 0;
        getDevice(source, &current);
        if (current == 0) throw new InvalidOperationException("Missing D3D11 device.");
        if (current == device)
        {
            Marshal.Release(current);
        }
        else
        {
            ReleaseResources();
            device = current;
            var getImmediateContext = (delegate* unmanaged[Stdcall]<nint, nint*, void>)VTable(device)[40];
            nint immediate = 0;
            getImmediateContext(device, &immediate);
            if (immediate == 0)
            {
                ReleaseResources();
                throw new InvalidOperationException("Missing D3D11 immediate context.");
            }
            context = immediate;
        }

        // Size to the largest dimensions in this batch, independent of the gaps between boxes.
        if (staging != 0 && stagingWidth == width && stagingHeight == height) return;
        Release(ref staging);
        var desc = new TextureDesc
        {
            Width = width, Height = height, Format = Format,
            MipLevels = 1, ArraySize = 1, SampleCount = 1,
            Usage = UsageStaging, CpuAccessFlags = CpuAccessRead
        };
        var createTexture2D = (delegate* unmanaged[Stdcall]<nint, TextureDesc*, void*, nint*, int>)VTable(device)[5];
        nint texture = 0;
        Marshal.ThrowExceptionForHR(createTexture2D(device, &desc, null, &texture));
        if (texture == 0) throw new InvalidOperationException("Missing D3D11 staging texture.");
        staging = texture;
        stagingWidth = width;
        stagingHeight = height;
    }

    void CopyRegion(nint source, Int32Rect region, Pixels destination, int offsetX, int offsetY)
    {
        var box = new Box
        {
            Left = region.X, Top = region.Y, Right = region.X + region.Width,
            Bottom = region.Y + region.Height, Back = 1
        };
        var copySubresourceRegion = (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, Box*, void>)VTable(context)[46];
        var map = (delegate* unmanaged[Stdcall]<nint, nint, uint, int, uint, MappedResource*, int>)VTable(context)[14];
        var unmap = (delegate* unmanaged[Stdcall]<nint, nint, uint, void>)VTable(context)[15];
        copySubresourceRegion(context, staging, 0, 0, 0, 0, source, 0, &box);
        MappedResource mapped = default;
        Marshal.ThrowExceptionForHR(map(context, staging, 0, MapRead, 0, &mapped));
        try
        {
            if (mapped.Data == null || mapped.RowPitch < stagingWidth * 4)
                throw new InvalidOperationException("Invalid D3D11 mapped row pitch or address.");
            int rowBytes = region.Width * 4;
            int stride = destination.Width * 4;
            int start = (region.Y + offsetY) * stride + (region.X + offsetX) * 4;
            for (int row = 0; row < region.Height; row++)
            {
                var pixels = new ReadOnlySpan<byte>(mapped.Data + (long)row * mapped.RowPitch, rowBytes);
                pixels.CopyTo(destination.Bgra.AsSpan(start + row * stride, rowBytes));
            }
        }
        finally { unmap(context, staging, 0); }
    }

    static void Release(ref nint pointer)
    {
        if (pointer == 0) return;
        Marshal.Release(pointer);
        pointer = 0;
    }

    void ReleaseResources()
    {
        Release(ref staging);
        Release(ref context);
        Release(ref device);
    }

    ~DxRegionReader() => ReleaseResources();

    public void Dispose()
    {
        disposed = true;
        ReleaseResources();
        GC.SuppressFinalize(this);
    }
}

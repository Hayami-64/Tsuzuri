using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LingoLayer.Desktop;

// Construct, copy and dispose on the UI STA. Clipboard requests are serviced by
// a separate hidden owner, not by the application window or WPF's OLE clipboard.
internal sealed class ScreenshotClipboard : IDisposable
{
    const uint BitmapFormat = 2, DibFormat = 8; // CF_BITMAP, CF_DIB
    const int RenderFormat = 0x0305, RenderAllFormats = 0x0306, DestroyClipboard = 0x0307;
    const uint Movable = 0x0002, ZeroInit = 0x0040;
    const int RetryMs = 50, MaxRetryMs = 1000, DisposeRetryCount = 20;

    readonly HwndSource owner;
    readonly HwndSourceHook hook;
    readonly DispatcherTimer timer;
    readonly uint historyFormat, cloudFormat, pngFormat;
    (Pixels Frame, byte[] Header)? pending;
    long clearAt;
    int retryDelay, disposeRetries;
    bool published, disposed;

    internal ScreenshotClipboard()
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("ScreenshotClipboard requires a UI STA.");

        historyFormat = RegisterClipboardFormatW("CanIncludeInClipboardHistory");
        cloudFormat = RegisterClipboardFormatW("CanUploadToCloudClipboard");
        pngFormat = RegisterClipboardFormatW("PNG");
        owner = new HwndSource(new HwndSourceParameters("LingoLayer Screenshot Clipboard", 0, 0)
        {
            WindowStyle = unchecked((int)0x80000000) // WS_POPUP, without WS_VISIBLE
        });
        timer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher);
        timer.Tick += OnTimer;
        owner.Disposed += OnOwnerDisposed;
        hook = WindowProc;
        owner.AddHook(hook);
    }

    internal bool Copy(Pixels pixels, TimeSpan lifetime)
    {
        owner.Dispatcher.VerifyAccess();
        if (disposed || lifetime <= TimeSpan.Zero || historyFormat == 0 || cloudFormat == 0 ||
            CreateDibHeader(pixels) is not { } header)
            return false;

        // The caller hands off the newly cropped buffer; native image handles
        // are allocated only when a reader asks for a supported format.
        nint history = 0, cloud = 0;
        try
        {
            // Both documented formats take a DWORD; zero opts out. Do not ever
            // publish the image if either exclusion could not be installed.
            history = GlobalAlloc(Movable | ZeroInit, sizeof(uint));
            cloud = GlobalAlloc(Movable | ZeroInit, sizeof(uint));
            if (history == 0 || cloud == 0 || !OpenClipboard(owner.Handle)) return false;
            try
            {
                if (!EmptyClipboard()) return false;
                ForgetPublication();
                if (!Transfer(historyFormat, ref history) || !Transfer(cloudFormat, ref cloud))
                {
                    EmptyClipboard();
                    return false;
                }

                // NULL is normal for a successful delayed registration. Check
                // availability (which does not render) before releasing the lock.
                SetClipboardData(DibFormat, 0);
                SetClipboardData(BitmapFormat, 0); // OLE/WPF clients typically ask for this format.
                if (pngFormat != 0) SetClipboardData(pngFormat, 0); // Also serve PNG-only clients.
                if (!IsClipboardFormatAvailable(DibFormat) || !IsClipboardFormatAvailable(BitmapFormat))
                {
                    EmptyClipboard();
                    return false;
                }

                pending = (pixels, header);
                published = true;
                retryDelay = RetryMs;
                long lifetimeMs = (long)Math.Ceiling(lifetime.TotalMilliseconds);
                clearAt = Environment.TickCount64 + lifetimeMs;
                Arm(lifetimeMs);
                return true;
            }
            finally { CloseClipboard(); }
        }
        finally
        {
            Free(ref history);
            Free(ref cloud);
        }
    }

    // Packed top-down BITMAPINFOHEADER + BGRX pixels (BI_RGB ignores byte 4).
    internal static byte[]? CreateDibHeader(Pixels pixels)
    {
        if (pixels.Width <= 0 || pixels.Height <= 0 || (long)pixels.Width * pixels.Height != pixels.Bgra.Length / 4 ||
            pixels.Bgra.Length % 4 != 0)
            return null;
        var header = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(header, header.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), pixels.Width);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), -pixels.Height);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 1); // planes
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), 32);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), pixels.Bgra.Length);
        return header;
    }

    bool Render(uint format, Pixels frame, byte[] header)
    {
        byte[] pixels = frame.Bgra;
        if (format == pngFormat)
        {
            try
            {
                using var encoded = new MemoryStream();
                var source = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null, pixels, frame.Width * 4);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(source));
                encoder.Save(encoded);
                return RenderMemory(format, encoded.GetBuffer(), checked((int)encoded.Length));
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or NotSupportedException or COMException)
            { return false; }
        }
        if (format == BitmapFormat)
        {
            nint bitmap = CreateDIBSection(0, header, 0, out var address, 0, 0);
            if (bitmap == 0) return false;
            try
            {
                Marshal.Copy(pixels, 0, address, pixels.Length);
                return Transfer(format, ref bitmap);
            }
            finally { if (bitmap != 0) DeleteObject(bitmap); }
        }
        return RenderMemory(format, pixels, pixels.Length, header);
    }

    static bool RenderMemory(uint format, byte[] pixels, int length, byte[]? header = null)
    {
        int offset = header?.Length ?? 0;
        nint handle = GlobalAlloc(Movable, (nuint)offset + (nuint)length);
        if (handle == 0) return false;
        try
        {
            var address = GlobalLock(handle);
            if (address == 0) return false;
            try
            {
                if (header != null) Marshal.Copy(header, 0, address, offset);
                Marshal.Copy(pixels, 0, address + offset, length);
            }
            finally { GlobalUnlock(handle); }
            return Transfer(format, ref handle);
        }
        finally { Free(ref handle); }
    }

    nint WindowProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        uint format = (uint)wParam;
        if (message == RenderFormat && (format is DibFormat or BitmapFormat || format == pngFormat && pngFormat != 0))
        {
            handled = true;
            long now = Environment.TickCount64;
            if (disposed || pending is not { } data) return 0;
            if (now >= clearAt)
            {
                pending = null;
                return 0;
            }

            // Windows does not distinguish a background reader from a paste.
            // Keep the original expiry so the user can still paste after a probe.
            Render(format, data.Frame, data.Header);
        }
        else if (message == RenderAllFormats)
        {
            // On owner destruction do not turn an unrequested screenshot into
            // persistent clipboard data. Windows drops the unrendered format.
            handled = true;
            pending = null;
        }
        else if (message == DestroyClipboard)
        {
            handled = true;
            ForgetPublication();
        }
        return 0;
    }

    void Arm(long milliseconds)
    {
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(milliseconds, 1, int.MaxValue));
        timer.Start();
    }

    void OnTimer(object? sender, EventArgs e)
    {
        timer.Stop();
        long remaining = clearAt - Environment.TickCount64;
        if (!disposed && published && remaining > 0)
            Arm(remaining);
        else
            ClearOrRetry();
    }

    void ForgetPublication()
    {
        pending = null;
        published = false;
        if (!disposed) timer.Stop(); // A disposal retry still has to destroy the HWND.
    }

    bool TryClear()
    {
        nint hwnd = owner.Handle;
        if (GetClipboardOwner() != hwnd) return true;
        if (!OpenClipboard(hwnd)) return false;
        try
        {
            // The other app may have copied after our first check. This check
            // and EmptyClipboard run under the same open clipboard lock.
            return GetClipboardOwner() != hwnd || EmptyClipboard();
        }
        finally { CloseClipboard(); }
    }

    void ClearOrRetry()
    {
        pending = null; // Expired bytes must not render, even while locked.
        if (published)
        {
            if (TryClear()) published = false;
            else if (!owner.Dispatcher.HasShutdownStarted)
            {
                if (!disposed)
                {
                    // One open attempt per tick; never abandon a rendered image
                    // while this instance can still clean it up after contention.
                    Arm(retryDelay);
                    retryDelay = Math.Min(retryDelay * 2, MaxRetryMs);
                    return;
                }
                if (disposeRetries-- > 0)
                {
                    Arm(RetryMs);
                    return;
                }
            }
            // Rendered data is system-owned and cannot be revoked while locked.
        }
        if (disposed) owner.Dispose();
    }

    public void Dispose()
    {
        owner.Dispatcher.VerifyAccess();
        if (disposed) return;
        disposed = true;
        timer.Stop();
        disposeRetries = DisposeRetryCount;
        ClearOrRetry();
    }

    void OnOwnerDisposed(object? sender, EventArgs e)
    {
        disposed = true;
        timer.Stop();
        timer.Tick -= OnTimer;
        pending = null;
        published = false;
    }

    static bool Transfer(uint format, ref nint memory)
    {
        if (SetClipboardData(format, memory) == 0) return false;
        memory = 0; // Only Windows may free it now.
        return true;
    }

    static void Free(ref nint memory)
    {
        if (memory != 0) GlobalFree(memory);
        memory = 0;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint RegisterClipboardFormatW(string format);
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint hwnd);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, byte[] info, uint usage, out nint pixels, nint section, uint offset);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint bitmap);
    [DllImport("kernel32.dll")] static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] static extern nint GlobalFree(nint memory);
}

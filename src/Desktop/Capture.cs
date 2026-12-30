using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using WinRT;

namespace LingoLayer.Desktop;

internal sealed record Target(nint Handle,uint Pid,string Title)
{
    public static readonly Target Desktop=new(0,0,"屏幕选区");
    public bool IsScreen=>this==Desktop;
    public bool Exists=>IsScreen || Native.Process(Handle)==Pid;
    public bool Available=>IsScreen || (Exists && !Native.IsIconic(Handle));
    public override string ToString()
    {
        if (!Title.Contains('�') && Title.Count(c=>c=='?')<3) return Title;
        try { using var process=System.Diagnostics.Process.GetProcessById((int)Pid); return $"{process.ProcessName}.exe   ·   PID {Pid}"; }
        catch(ArgumentException) { return $"游戏窗口   ·   PID {Pid}"; }
    }
    public bool Active => IsScreen || Native.GetForegroundWindow()==Handle && !Native.IsIconic(Handle) && Native.Process(Handle)==Pid;
    public static List<Target> List()
    {
        var result = new List<Target>();
        Native.EnumWindows((h,_)=>{
            if (!Native.IsWindowVisible(h) || Native.Process(h)==Environment.ProcessId) return true;
            var title = new StringBuilder(512);
            if (Native.GetWindowText(h,title,512)>0 && Native.GetWindow(h,4)==0)
                result.Add(new(h,Native.Process(h),title.ToString()));
            return true;
        },0);
        return result;
    }
}

internal static class Native
{
    [DllImport("user32")] public static extern bool SetWindowDisplayAffinity(nint hwnd,uint affinity);
    public delegate bool EnumProc(nint h,nint arg);
    [DllImport("user32")] public static extern bool EnumWindows(EnumProc cb,nint arg);
    [DllImport("user32")] public static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] public static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32")] public static extern nint GetWindow(nint hwnd,uint cmd);
    [DllImport("user32",CharSet=CharSet.Unicode)] public static extern int GetWindowText(nint h,StringBuilder name,int size);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    public static uint Process(nint h){GetWindowThreadProcessId(h,out uint pid); return pid;}
    [StructLayout(LayoutKind.Sequential)] public struct Bounds { public int Left,Top,Right,Bottom; }
    [DllImport("dwmapi")] public static extern int DwmGetWindowAttribute(nint h,int attr,out Bounds value,int size);
    [DllImport("user32")] public static extern int GetWindowLongW(nint h,int index);
    [DllImport("user32")] public static extern int SetWindowLongW(nint h,int index,int value);
    [DllImport("user32")] public static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
}

internal sealed record Pixels(byte[] Bgra,int Width,int Height);

// Window and monitor capture both use one long-lived Windows frame pool per source.
internal sealed class Capture : IDisposable
{
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IItemInterop
    {
        nint CreateForWindow(nint hwnd,ref Guid iid);
        nint CreateForMonitor(nint monitor,ref Guid iid);
    }
    // IGraphicsCaptureSession3 was added after our Windows 10 SDK baseline.
    [ComImport, Guid("F2CDD966-22AE-5EA1-9596-3A289344C3BE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISession3
    {
        void GetIids(out uint count,out nint ids);
        void GetRuntimeClassName(out nint name);
        void GetTrustLevel(out int level);
        void GetIsBorderRequired(out byte required);
        void SetIsBorderRequired(byte required);
    }
    internal bool Borderless { get; }
    [DllImport("d3d11")] static extern int D3D11CreateDevice(nint adapter,int driver,nint software,uint flags,nint levels,uint count,uint sdk,out nint device,out int level,out nint context);
    [DllImport("d3d11")] static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi,out nint device);
    static IDirect3DDevice Device()
    {
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0,1,0,32,0,0,7,out var d,out _,out var ctx));
        nint dxgi=0, obj=0;
        try
        {
            Guid iid = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d,in iid,out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out obj));
            return MarshalInterface<IDirect3DDevice>.FromAbi(obj);
        }
        finally { if(obj!=0)Marshal.Release(obj); if(dxgi!=0)Marshal.Release(dxgi); Marshal.Release(ctx); Marshal.Release(d); }
    }
    readonly IDirect3DDevice device;
    readonly Direct3D11CaptureFramePool pool;
    readonly GraphicsCaptureSession session;
    Windows.Graphics.SizeInt32 size;
    const DirectXPixelFormat Format = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    public Capture(nint hwnd,bool monitor=false)
    {
        if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException();
        var factory = GraphicsCaptureItem.As<IItemInterop>();
        Guid iid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        nint p = monitor?factory.CreateForMonitor(hwnd,ref iid):factory.CreateForWindow(hwnd,ref iid);
        GraphicsCaptureItem item;
        try { item=GraphicsCaptureItem.FromAbi(p); } finally { Marshal.Release(p); }
        size = item.Size;
        device = Device();
        pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,Format,Slots,size);
        session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled=false;
        if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))
        {
            try
            {
                var options=session.As<ISession3>();
                options.SetIsBorderRequired(0);
                options.GetIsBorderRequired(out var required);
                Borderless=required==0;
            }
            catch(Exception e) when(e is UnauthorizedAccessException or COMException or InvalidCastException or NotSupportedException) { }
        }
        session.StartCapture();
    }
    internal static Pixels ReadbackBuffer(int width,int height,Pixels? reuse)
    {
        int length=checked(width*height*4);
        return reuse?.Width==width && reuse.Height==height && reuse.Bgra.Length==length
            ? reuse : new(new byte[length],width,height);
    }
    // Space for the auto readback, pending lock, newest sample and producer.
    const int Slots=4;
    // Each capture has a separate device. Only the owning loop copies a lease,
    // while the dispatcher can continue to pump and retain the next frame.
    readonly DxRegionReader reader=new();
    internal bool RegionFallback {get;private set;}
    Pixels? fallbackBuffer;
    internal static Int32Rect[] WindowRegions(OcrZone[] zones,int width,int height)=>
        zones.Where(z=>!z.Paused).Select(z=>z.Bounds(width,height)).Where(r=>r.Width>0 && r.Height>0).ToArray();

    sealed class Sample(Direct3D11CaptureFrame frame)
    {
        public readonly TimeSpan At=frame.SystemRelativeTime;
        int references=1;
        public void Release(){if(--references==0)frame.Dispose();}
        public FrameLease Retain(Capture owner,Pixels? reuse,OcrZone[]? zones,MonitorCopy? monitor)
        {
            references++;
            return new([At],()=>owner.Copy(frame,reuse,zones,monitor),Release);
        }
    }

    internal sealed record MonitorCopy(Int32Rect Desktop,Int32Rect Bounds,Int32Rect[] Parts,Lazy<Pixels> Output);

    async Task<Pixels> Copy(Direct3D11CaptureFrame frame,Pixels? reuse,OcrZone[]? zones,MonitorCopy? monitor)
    {
        var actual=frame.ContentSize;
        int w=actual.Width,h=actual.Height;
        if(monitor!=null && (w!=monitor.Bounds.Width || h!=monitor.Bounds.Height))
            throw new InvalidOperationException("显示器分辨率已变化");
        var output=monitor?.Output.Value??ReadbackBuffer(w,h,reuse);
        var regions=monitor?.Parts ?? (zones==null ? null : WindowRegions(zones,w,h));
        if(regions==null)
        {
            using var bitmap=await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
            bitmap.CopyToBuffer(output.Bgra.AsBuffer());
            return output;
        }
        if(regions.Length==0)return output;
        int dx=monitor==null?0:monitor.Bounds.X-monitor.Desktop.X;
        int dy=monitor==null?0:monitor.Bounds.Y-monitor.Desktop.Y;
        if(!RegionFallback)
        {
            try
            {
                await Task.Run(()=>reader.Copy(frame.Surface,w,h,regions,output,dx,dy));
                return output;
            }
            catch(Exception)
            {
                // Retry the same retained frame via the system readback path.
                RegionFallback=true;
                reader.Dispose();
            }
        }
        using var full=await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
        if(monitor==null && regions is [{X:0,Y:0} region] && region.Width==w && region.Height==h)
        {
            full.CopyToBuffer(output.Bgra.AsBuffer());
            return output;
        }
        var raw=fallbackBuffer=ReadbackBuffer(w,h,fallbackBuffer);
        try
        {
            full.CopyToBuffer(raw.Bgra.AsBuffer());
            CopyRegions(raw,output,regions,dx,dy);
        }
        finally {Array.Clear(raw.Bgra);}
        return output;
    }

    internal static void CopyRegions(Pixels input,Pixels output,Int32Rect[] regions,int dx,int dy)
    {
        foreach(var r in regions)
            for(int j=0;j<r.Height;j++)
                Buffer.BlockCopy(input.Bgra,((r.Y+j)*input.Width+r.X)*4,output.Bgra,
                    ((r.Y+dy+j)*output.Width+r.X+dx)*4,r.Width*4);
    }
    Sample? latest;
    Direct3D11CaptureFrame? deferred;
    TimeSpan read;
    public void Pump(TimeSpan? cutoff=null)
    {
        // Drain even during cold OCR. Do not let a frame that arrived after
        // the input event displace its predecessor during a multi-source lock.
        for(int i=0;i<Slots;i++)
        {
            var frame=deferred??pool.TryGetNextFrame();
            deferred=null;
            if(frame==null)return;
            if(cutoff is {} at && frame.SystemRelativeTime>at){deferred=frame;return;}
            var actual=frame.ContentSize;
            if(actual.Width!=size.Width || actual.Height!=size.Height)
            {
                latest?.Release();latest=null;frame.Dispose();
                if(actual.Width>0 && actual.Height>0)pool.Recreate(device,Format,Slots,size=actual);
                return;
            }
            latest?.Release();latest=new(frame);
        }
    }
    public FrameLease? Lock(TimeSpan at,OcrZone[]? zones=null,MonitorCopy? monitor=null,Pixels? reuse=null)
    {
        Pump(at);
        return latest?.Retain(this,reuse,zones?.ToArray(),monitor);
    }
    int? readRevision;
    public async Task<Pixels?> Read(Pixels? reuse=null,OcrZone[]? zones=null,int? revision=null,MonitorCopy? monitor=null)
    {
        Pump();
        if(latest==null || (latest.At==read && revision==readRevision))return null;
        read=latest.At;
        readRevision=revision;
        using var lease=latest.Retain(this,reuse,zones,monitor);
        return await lease.Copy();
    }
    public void Dispose()
    {
        deferred?.Dispose();latest?.Release();latest=null;
        session.Dispose();pool.Dispose();reader.Dispose();device.Dispose();
    }
}

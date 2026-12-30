using System.Runtime.InteropServices;
using System.Windows;

namespace LingoLayer.Desktop;

// Keep a frame pool open for each monitor touched by an active zone. Repeated
// CAPTUREBLT calls can force a fullscreen game through the desktop compositor.
internal sealed class ScreenCapture(Int32Rect desktop) : IDisposable
{
    delegate bool MonitorCallback(nint monitor,nint dc,ref Native.Bounds bounds,nint data);
    [DllImport("user32")] static extern bool EnumDisplayMonitors(nint dc,nint clip,MonitorCallback callback,nint data);
    sealed class Source(nint monitor,Int32Rect bounds) : IDisposable
    {
        public readonly Int32Rect Bounds=bounds;
        public readonly Capture Capture=new(monitor,monitor:true);
        public Int32Rect[] Regions=[];
        public Capture.MonitorCopy Plan(Int32Rect desktop,Lazy<Pixels> output)=>new(desktop,Bounds,Regions,output);
        public bool Ready;
        public void Dispose()=>Capture.Dispose();
    }
    readonly Dictionary<nint,Source> sources=[];
    internal bool Borderless=>sources.Count>0 && sources.Values.All(s=>s.Capture.Borderless);
    Lazy<Pixels>? output;
    int? version;
    internal static Dictionary<nint,Int32Rect> Monitors()
    {
        var monitors=new Dictionary<nint,Int32Rect>();
        bool Collect(nint monitor,nint dc,ref Native.Bounds r,nint data)
        {
            monitors[monitor]=new(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top);return true;
        }
        if(!EnumDisplayMonitors(0,0,Collect,0) || monitors.Count==0)throw new InvalidOperationException("无法枚举显示器");
        return monitors;
    }
    void Configure(OcrZone[] zones,int revision)
    {
        var active=zones.Where(z=>!z.Paused && z.Id>0).Select(z=>{
            var area=z.Bounds(desktop.Width,desktop.Height);
            return new Int32Rect(desktop.X+area.X,desktop.Y+area.Y,area.Width,area.Height);
        }).ToArray();
        var monitors=Monitors();
        foreach(var (handle,source) in sources.ToArray())
        {
            if(monitors.TryGetValue(handle,out var bounds) && source.Bounds==bounds)continue;
            sources.Remove(handle);
            source.Dispose();
        }
        var parts=new List<(Source Monitor,Int32Rect Part)>();
        foreach(var (monitor,b) in monitors)
        foreach(var area in active)
        {
            int x=Math.Max(b.X,area.X),y=Math.Max(b.Y,area.Y);
            int w=Math.Min(b.X+b.Width,area.X+area.Width)-x,h=Math.Min(b.Y+b.Height,area.Y+area.Height)-y;
            if(w<=0 || h<=0)continue;
            if(!sources.TryGetValue(monitor,out var source))sources[monitor]=source=new(monitor,b);
            parts.Add((source,new(x-b.X,y-b.Y,w,h)));
        }
        foreach(var (key,source) in sources.ToArray())
        {
            source.Regions=parts.Where(p=>p.Monitor==source).Select(p=>p.Part).ToArray();
            if(source.Regions.Length>0)continue;
            sources.Remove(key);source.Dispose();
        }
        output??=new(()=>Blank(desktop));
        if(output.IsValueCreated)Array.Clear(output.Value.Bgra);
        foreach(var source in sources.Values)source.Ready=false;
        version=revision;
    }
    // Configure only on the owning loop, never from a trigger in the middle of Read.
    public void Prepare(OcrZone[] zones,int revision)
    {
        if(ScreenPick.DesktopBounds!=desktop)throw new InvalidOperationException("显示器布局已变化");
        if(version!=revision)Configure(zones,revision);
    }
    public void Pump(){foreach(var source in sources.Values)source.Capture.Pump();}
    public FrameLease? Lock(int revision,TimeSpan at)
    {
        if(version!=revision || ScreenPick.DesktopBounds!=desktop || sources.Count==0)return null;
        var locked=new List<FrameLease>();
        var pixels=new Lazy<Pixels>(()=>Blank(desktop));
        void Release(){foreach(var item in locked)item.Dispose();}
        try
        {
            foreach(var source in sources.Values)
            {
                var lease=source.Capture.Lock(at,monitor:source.Plan(desktop,pixels));
                if(lease==null){Release();return null;}
                locked.Add(lease);
            }
            async Task<Pixels> Copy()
            {
                foreach(var item in locked)await item.Copy();
                return pixels.Value;
            }
            return new(locked.SelectMany(p=>p.Times).ToArray(),Copy,Release);
        }
        catch {Release();throw;}
    }
    internal static Pixels Blank(Int32Rect bounds)=>new(new byte[checked(bounds.Width*bounds.Height*4)],bounds.Width,bounds.Height);
    public async Task<Pixels?> Read(OcrZone[] zones,int revision)
    {
        Prepare(zones,revision);
        foreach(var source in sources.Values)
        {
            var next=await source.Capture.Read(revision:revision,monitor:source.Plan(desktop,output!));
            if(next!=null)source.Ready=true;
        }
        if(sources.Values.Any(source=>!source.Ready))return null;
        return output!.Value;
    }
    public void Dispose(){foreach(var source in sources.Values)source.Dispose();sources.Clear();}
}

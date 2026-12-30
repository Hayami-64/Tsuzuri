using System.Diagnostics;

namespace LingoLayer.Desktop;

// The dispatcher owns the leases. Taking one never waits for a GPU readback,
// OCR or the request budget. Only the selected surfaces may be read later.
internal sealed class FrameLease(TimeSpan[] times,Func<Task<Pixels>> copy,Action release) : IDisposable
{
    // WGC SystemRelativeTime and Stopwatch on Windows both use QPC.
    internal static TimeSpan Now=>Stopwatch.GetElapsedTime(0,Stopwatch.GetTimestamp());
    internal TimeSpan[] Times {get;}=times;
    internal bool ValidAt(TimeSpan at)=>Times.Length!=0 && Times.All(t=>t>TimeSpan.Zero && t<=at && at-t<=TimeSpan.FromMilliseconds(2500));
    internal Task<Pixels> Copy()=>copy();
    Action? dispose=release;
    public void Dispose()=>Interlocked.Exchange(ref dispose,null)?.Invoke();
}

internal sealed record LockedFrame(Target Source,int Version,OcrZone[] Zones,TimeSpan At,FrameLease Lease);

// Dispatcher-only state. A mode change invalidates automatic work in progress,
// not an explicit capture or an already dispatched translation.
internal sealed class CaptureTiming(bool manual)
{
    LockedFrame? pending;
    public bool Manual {get;private set;}=manual;
    public int AutomaticVersion {get;private set;}
    public int Ticket {get;private set;}
    public bool ScanningLock {get;private set;}
    public int Waiting {get;private set;}
    public bool HasLock=>ScanningLock || Waiting>0;
    public bool CanScan=>!Manual && !HasLock;
    public bool CanSend=>!ScanningLock && (!Manual || Waiting>0);
    public bool NeedsValidation {get;private set;}=true;
    public void Change(bool value)
    {
        if(Manual==value)return;
        Manual=value;
        InvalidateAutomatic();
    }
    public void InvalidateAutomatic(){AutomaticVersion++;NeedsValidation=true;}
    public void Validated()=>NeedsValidation=false;
    public bool Trigger(Target source,int version,OcrZone[] zones,TimeSpan at,Func<TimeSpan,FrameLease?> acquire)
    {
        if(!zones.Any(z=>!z.Paused && (!source.IsScreen || z.Id>0)))return false;
        var lease=acquire(at);
        if(lease==null)return false;
        if(!lease.ValidAt(at)){lease.Dispose();return false;}
        Cancel();
        pending=new(source,version,[..zones],at,lease);
        ScanningLock=true;
        return true;
    }
    public LockedFrame? Take(){var result=pending;pending=null;return result;}
    public void Scanned(int waiting){ScanningLock=false;Waiting=waiting;}
    public void Sent(){if(Waiting>0)Waiting--;}
    public void Cancel()
    {
        pending?.Lease.Dispose();pending=null;
        ScanningLock=false;Waiting=0;Ticket++;
        InvalidateAutomatic();
    }
}

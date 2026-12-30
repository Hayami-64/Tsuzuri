using System.Diagnostics;

namespace LingoLayer.Desktop;

// Per live session. Times start at the acquisition of the first observed sample,
// not the (unknowable) moment when the game first composed the source text.
internal sealed class LiveLatency(DiagnosticLog? log,string run)
{
    internal static long Tick=>Stopwatch.GetTimestamp();
    static double Ms(long start,long end)=>start==0 || end<start ? -1 : Math.Round(Stopwatch.GetElapsedTime(start,end).TotalMilliseconds,2);
    sealed class Ticket(long capture,long acquired,long ocr,long queued)
    {
        public readonly long Capture=capture,Acquired=acquired,Ocr=ocr,Queued=queued;
        public long Sent,Chunk,Restore,Ready,FirstPaint,Final;
    }
    readonly Dictionary<long,Ticket> tickets=[];
    readonly Dictionary<string,long> visible=[];
    readonly Dictionary<int,(long Start,long Acquired,long Ocr)> samples=[];
    public long Start,Acquired;
    public void Observed(int zone,bool pending)
    {
        if(!pending || !samples.ContainsKey(zone))samples[zone]=(Start,Acquired,Tick);
    }
    public void Queue(Request r)
    {
        int zone=int.Parse(r.SafeLine.Id.Split(':')[0]);
        var origin=samples.GetValueOrDefault(zone,(Start,Acquired,Tick));
        var id=r.SafeLine.Id;
        if(visible.TryGetValue(id,out long old))tickets.Remove(old);
        visible[id]=r.Epoch;
        tickets[r.Epoch]=new(origin.Item1,origin.Item2,origin.Item3,Tick);
        log?.Write("queue.enter",new{run,zone,r.Epoch,r.SafeLine.Revision});
    }
    public void Sent(Request r)
    {
        if(tickets.TryGetValue(r.Epoch,out var t))t.Sent=Tick;
    }
    public void Chunk(Request r)
    {
        if(tickets.TryGetValue(r.Epoch,out var t) && t.Chunk==0)t.Chunk=Tick;
    }
    public void Ready(Request r,long before,bool final)
    {
        if(!tickets.TryGetValue(r.Epoch,out var t))return;
        if(t.Ready==0){t.Restore=before;t.Ready=Tick;}
        if(final)t.Final=Tick;
    }
    public void Painted(string id)
    {
        if(!visible.TryGetValue(id,out long epoch) || !tickets.TryGetValue(epoch,out var t) || t.Ready==0)return;
        bool final=t.Final!=0;
        if(t.FirstPaint!=0 && !final)return;
        long now=Tick;
        if(t.FirstPaint==0)t.FirstPaint=now;
        log?.Write("subtitle.paint",new{run,epoch,final,captureMs=Ms(t.Capture,t.Acquired),ocrMs=Ms(t.Acquired,t.Ocr),
            confirmMs=Ms(t.Ocr,t.Queued),queueMs=Ms(t.Queued,t.Sent),chunkMs=Ms(t.Sent,t.Chunk),restoreMs=Ms(t.Restore,t.Ready),
            renderMs=Ms(t.Ready,t.FirstPaint),firstMs=Ms(t.Capture,t.FirstPaint),finalMs=final?Ms(t.Capture,now):-1});
        if(final){visible.Remove(id);tickets.Remove(epoch);}
    }
    public void Drop(Request r)
    {
        tickets.Remove(r.Epoch);
        if(visible.GetValueOrDefault(r.SafeLine.Id)==r.Epoch)visible.Remove(r.SafeLine.Id);
    }
    public void Prune(IEnumerable<string> ids)
    {
        foreach(var id in visible.Keys.Except(ids).ToArray())
            if(visible.Remove(id,out long epoch))tickets.Remove(epoch);
    }
    public void Clear(){tickets.Clear();visible.Clear();samples.Clear();}
}

public partial class MainWindow
{
    LiveLatency? liveLatency;
}

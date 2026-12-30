using System.IO;
using System.Net.Http;
using System.Windows;
using LingoLayer;
using LingoLayer.Desktop;

static class CaptureTimingChecks
{
    static void Check(bool ok,string reason)
    {
        if(!ok)throw new Exception("P0-B2: "+reason);
    }
    static readonly TimeSpan At=TimeSpan.FromSeconds(10);
    static readonly Target Window=new(1,1,"mock");
    static OcrZone[] Zones()=>[new(1,new(0,0,.5,1),"英语"),new(2,new(.5,0,.75,1),"英语"),new(3,new(.75,0,1,1),"英语",Paused:true)];
    static Pixels Surface(byte value,int width=64)=>new(Enumerable.Repeat(value,width*16*4).ToArray(),width,16);
    static Detection[] Detect(Pixels crop,string language)=>[new(crop.Bgra[0]==1?"Good morning":"Good evening",0,0,16,12,.99)];
    sealed class MockTransport : HttpMessageHandler
    {
        public int Calls {get;private set;}
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage{Content=new StringContent("""{"choices":[{"message":{"content":"译文"}}]}""")});
        }
    }
    static void BurstLimit()
    {
        long now=900;
        var gate=new TranslationBurst(()=>now);
        var a=new MockTransport();var b=new MockTransport();
        using var live=new Translator("","local","http://localhost",TranslationTarget.Default,a){Burst=gate};
        using var quick=new Translator("","local","http://localhost",TranslationTarget.Default,b){Burst=gate};
        var request=new Request(1,new("1",1,"team","subtitle","","Good morning","en"),[],[],[],["en"]);
        void SendLive()=>live.Translate(request,default).GetAwaiter().GetResult();
        void SendQuick()=>MainWindow.TranslateOnce("Good morning","en",quick,default).GetAwaiter().GetResult();
        try {gate.Start(new CancellationToken(true));throw new Exception("cancelled request started");}
        catch(OperationCanceledException) { }
        for(int i=0;i<4;i++)SendLive();
        now=1100;
        for(int i=0;i<4;i++)SendQuick();
        now=1899;
        Check(!gate.Available,"rolling second across wall-clock boundary");
        try {SendQuick();throw new Exception("ninth call reached network");}
        catch(TranslationBurstException) { }
        Check(a.Calls==4 && b.Calls==4,"no burst retries");
        now=1900;
        for(int i=0;i<4;i++)SendLive();
        Check(!gate.Available && a.Calls==8,"only expired slots reusable");
        now=2100;SendQuick();
        Check(b.Calls==5,"automatic recovery");
        Console.WriteLine("Rolling 8 requests per second across live and quick, no retry, automatic recovery PASS");
    }
    static void WindowReadback()
    {
        var frames=new WindowFrames();
        Pixels Read(byte value)
        {
            var frame=Capture.ReadbackBuffer(1920,1080,frames.Spare);
            frame.Bgra[0]=value;
            return frame;
        }
        var first=Read(1);
        frames.Accept(first);
        var second=Read(2);
        frames.Accept(second);
        Check(first.Bgra!=second.Bgra && first.Bgra[0]==1,"readback overwrote current frame");
        var obsolete=Read(3); // A lock or edit arrived before the read completed.
        Check(ReferenceEquals(obsolete,first) && ReferenceEquals(frames.Current,second) && second.Bgra[0]==2,
            "discarded readback changed the fallback frame");
        var allocated=GC.GetAllocatedBytesForCurrentThread();
        for(byte i=4;i<36;i++)
        {
            var next=Read(i);
            Check(ReferenceEquals(next,i%2==0?first:second),"1080p buffer rotation");
            frames.Accept(next);
        }
        long bytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
        Check(bytes<1024*1024,"1080p readback allocated another frame");

        var other=new WindowFrames();
        var locked=Capture.ReadbackBuffer(1920,1080,null);
        other.Accept(Capture.ReadbackBuffer(1920,1080,other.Spare));
        Check(locked.Bgra!=first.Bgra && locked.Bgra!=second.Bgra && other.Current!.Bgra!=locked.Bgra &&
            other.Current.Bgra!=first.Bgra && other.Current.Bgra!=second.Bgra,"cross-task or lock alias");
        var rotated=Capture.ReadbackBuffer(1080,1920,frames.Spare);
        Check(rotated.Bgra!=first.Bgra && rotated.Width==1080 && rotated.Height==1920,"same-length resize");
        frames.Accept(rotated);
        Check(frames.Spare==null && ReferenceEquals(frames.Current,rotated),"old dimensions retained");
        frames.Prepare(2);
        Check(frames.Current==null && frames.Spare==null,"old regions survived revision change");
        frames.Accept(rotated);
        frames.Prepare(2);
        Check(frames.Current==rotated,"unchanged selection lost frame");
        frames.Clear();
        Check(frames.Current==null && frames.Spare==null,"automatic frame survived manual capture");
        Console.WriteLine($"Window readback 32 simulated 1080p buffer swaps: {bytes} allocated bytes PASS");
    }
    public static void Run()
    {
        WindowReadback();
        BurstLimit();
        var temp=Directory.CreateTempSubdirectory("lingo-capture-sim-");
        try
        {
            using var db=new TermStore(temp.FullName,"capture-sim");
            Idle(new(db));
            foreach(var source in new[]{Window,Target.Desktop})
                foreach(bool manual in new[]{true,false})Lock(new(db),source,manual);
            Switch(new(db));
        }
        finally {temp.Delete(true);}
        Console.WriteLine("A12–A14 capture timing, source cutoffs, pacing and cancellation PASS");
    }
    static void Idle(Session session)
    {
        var timing=new CaptureTiming(true);
        var queue=new TranslationQueue();var pace=new TranslationPace(60);
        var scanner=new RegionScanner((_,_)=>throw new Exception("A12 idle OCR"));
        var zones=Zones();
        for(int i=0;i<50;i++)
        {
            zones[1]=zones[1] with {Paused=i%2==0};
            if(i%3==0)timing.InvalidateAutomatic(); // editing / refocus
            if(timing.CanScan)scanner.Next(Surface((byte)i),zones,1000*i);
            Check(!timing.CanScan && !timing.CanSend && !timing.HasLock && timing.Take()==null,"idle work");
        }
        Check(!timing.Trigger(Target.Desktop,1,[zones[2]],At,_=>throw new Exception("paused acquisition")),"paused");
        Check(!timing.Trigger(Target.Desktop,2,[],At,_=>throw new Exception("screen fallback")),"empty screen");
        Check(!timing.Trigger(Window,1,zones,At,_=>null),"missing frame");
        int released=0;
        foreach(var invalid in new[]{At+TimeSpan.FromTicks(1),At-TimeSpan.FromSeconds(3)})
            Check(!timing.Trigger(Target.Desktop,1,zones,At,_=>new([At,invalid],()=>throw new Exception("invalid read"),()=>released++)),"source cutoff");
        Check(released==2 && timing.Take()==null && pace.Take(queue,0,At)==null && pace.Sent==0 && session.HistoryCount==0,"deferred capture");
    }
    static void Lock(Session session,Target source,bool manual)
    {
        var timing=new CaptureTiming(manual);
        var zones=Zones();
        byte live=1;
        int copies=0,disposed=0;
        FrameLease Acquire(TimeSpan at)
        {
            // Simulate independent WGC surfaces; a later pump replaces the source,
            // while GPU readback of these particular surfaces remains stalled.
            var first=Surface(live,source.IsScreen?32:64);var second=Surface(live,32);
            Task<Pixels> Copy()
            {
                copies++;
                if(!source.IsScreen)return Task.FromResult(first);
                var desktop=new Int32Rect(-32,0,64,16);
                var output=ScreenCapture.Blank(desktop);
                Capture.CopyRegions(first,output,[new(0,0,32,16)],0,0);
                Capture.CopyRegions(second,output,[new(0,0,16,16)],-desktop.X,0);
                Array.Clear(first.Bgra);Array.Clear(second.Bgra);
                Check(output.Bgra[^1]==0 && output.Bgra[32*4]!=0,"monitor mask");
                return Task.FromResult(output);
            }
            TimeSpan[] times=source.IsScreen ? [at,at-TimeSpan.FromMilliseconds(7)] : [at];
            return new(times,Copy,()=>disposed++);
        }
        Check(timing.Trigger(source,7,zones,At,Acquire),"lock A");
        zones[0]=zones[0] with {Paused=true};live=2;
        Check(copies==0 && !timing.CanScan && !timing.CanSend,"blocked OCR");
        var frame=timing.Take()!;
        Check(frame.Source==source && frame.Version==7 && frame.At==At && frame.Lease.Times.Length==(source.IsScreen?2:1),"source snapshot");
        var scanner=new RegionScanner(Detect,true);
        ScanResult scan;
        using(frame.Lease)scan=scanner.Next(frame.Lease.Copy().GetAwaiter().GetResult(),frame.Zones,15000,force:true);
        Check(scan.Inferences==2 && scan.Rows.Length==2 && disposed==1 && copies==1,"one scan per active zone");
        var requests=session.Begin(scan.Rows.Select(x=>x.Line).ToArray(),true);
        Check(requests.Length==2,"two regions");
        var queue=new TranslationQueue();var pace=new TranslationPace(1);
        queue.Update(requests,requests.Select(r=>r.SafeLine.Id));timing.Scanned(requests.Length);
        Check(pace.Take(queue,TranslationQueue.MaxConcurrent,At)==null && session.HistoryCount==0,"concurrency");
        foreach(int minute in new[]{0,1})
        {
            if(minute==1)Check(pace.Take(queue,0,At+TimeSpan.FromSeconds(59))==null,"RPM");
            Check(timing.CanSend && !timing.CanScan,"locked work must precede next automatic scan");
            var request=session.Dispatch(pace.Take(queue,0,At+TimeSpan.FromMinutes(minute))!)!;
            timing.Sent();Check(request.SafeLine.Text=="Good morning","sent B instead of A");
        }
        Check(timing.CanScan==!manual && pace.Sent==2 && timing.Take()==null,"standby after A");
        Check(timing.Trigger(source,8,Zones(),At,Acquire),"lock B");
        var next=timing.Take()!;
        using(next.Lease)
        {
            var b=scanner.Next(next.Lease.Copy().GetAwaiter().GetResult(),next.Zones,80000,force:true);
            Check(b.Rows.Length==2 && b.Rows.All(r=>r.Line.Text=="Good evening"),"explicit B");
        }
    }
    static void Switch(Session session)
    {
        var timing=new CaptureTiming(false);
        var scanner=new RegionScanner(Detect,true);
        var pixels=Surface(1);OcrZone[] zones=[Zones()[0]];
        scanner.Next(pixels,zones,0);
        var rows=scanner.Next(pixels,zones,800).Rows;
        var request=session.Dispatch(session.Begin(rows.Select(r=>r.Line).ToArray()).Single())!;
        int ticket=timing.Ticket,automatic=timing.AutomaticVersion;
        timing.Validated();timing.Change(true);
        Check(!timing.CanScan && !timing.CanSend && timing.Ticket==ticket && automatic!=timing.AutomaticVersion && session.Preview(request,"早")!=null,"finish existing stream");
        timing.Change(false);
        Check(timing.CanScan && timing.NeedsValidation && timing.Ticket==ticket,"switch back");
        var same=scanner.Next(pixels,zones,900,revalidate:timing.NeedsValidation);
        timing.Validated();
        Check(same.Inferences==0 && session.Begin(same.Rows.Select(r=>r.Line).ToArray()).Length==0 && session.HistoryCount==1,"switch resent");
        int released=0;
        FrameLease Acquire(TimeSpan at)=>new([at],()=>Task.FromResult(pixels),()=>released++);
        timing.Trigger(Window,1,zones,At,Acquire);
        timing.Change(true);timing.Change(false);
        Check(timing.Ticket!=ticket && timing.HasLock,"supersede immediately");
        timing.Trigger(Window,1,zones,At,Acquire);
        Check(released==1,"latest wins");
        var locked=timing.Take()!;
        using(locked.Lease)
        {
            var refresh=session.Begin(same.Rows.Select(r=>r.Line).ToArray(),true).Single();
            Check(session.Preview(request,"迟到")==null && session.Accept(request.Epoch,request.SafeLine.Id,request.SafeLine.Revision,"旧")==null,"stale response");
            session.Dispatch(refresh);timing.Scanned(0);
            timing.Cancel();session.ClearHistory();
            Check(session.HistoryCount==0 && session.Preview(refresh,"旧")==null && session.Accept(refresh.Epoch,refresh.SafeLine.Id,refresh.SafeLine.Revision,"旧")==null,"clear race");
        }
        timing.Trigger(Window,1,zones,At,Acquire);timing.Cancel();
        Check(released==3 && timing.Take()==null && !timing.HasLock,"stop released pending lock");
    }
}

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using LingoLayer;
using LingoLayer.Desktop;
using OpenCvSharp;

// Wall-clock, offline only. No windows, captured pixels, saved settings or real providers.
static class SoakChecks
{
    const int Width=512, Band=72;
    static readonly OcrZone[] Zones=Enumerable.Range(0,3)
        .Select(i=>new OcrZone(i+1,new(0,i/3d,1,(i+1)/3d),"英语")).ToArray();
    static readonly OcrZone[] Single=[Zones[0]];

    static Pixels Frame(int phrase,int motion)
    {
        string[] lines=["Good morning", "Open the gate", "Follow the river", "Wait for me"];
        var pixels=new Pixels(new byte[Width*Band*3*4],Width,Band*3);
        using var image=Mat.FromPixelData(pixels.Height,Width,MatType.CV_8UC4,pixels.Bgra);
        image.SetTo(new Scalar(20,24,28,255));
        Cv2.Rectangle(image,new Rect(motion*15,0,88,pixels.Height),new Scalar(42,46,50,255),-1);
        for(int i=0;i<3;i++)
            Cv2.PutText(image,lines[(phrase+i)%lines.Length],new Point(28,i*Band+48),
                HersheyFonts.HersheySimplex,1.1,new Scalar(255,255,255,255),2,LineTypes.AntiAlias);
        return pixels;
    }

    public static void Run(int seconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        using var process=Process.GetCurrentProcess();
        using var gpu=new GpuCounters();
        var stats=new Stats(process,gpu);
        Console.WriteLine($"soak seconds={seconds} offline synthetic rpm=60 cpu=process/all-logical-cores gpu=process-busiest-engine memory=MiB");
        stats.Sample("cold");
        var temp=Directory.CreateTempSubdirectory("lingolayer-soak-");
        try
        {
            using var db=new TermStore(temp.FullName,"soak");
            Exercise(seconds,db,stats);
        }
        finally {temp.Delete(true);}
        stats.Sample("stopped");
        Thread.Sleep(2000);
        stats.Sample("settled"); // No forced GC during the workload or cooldown.
        stats.Report();
    }

    static void Exercise(int seconds,TermStore db,Stats stats)
    {
        var moving=Enumerable.Range(0,8).Select(i=>Frame(0,i*4)).ToArray();
        var dialogue=Enumerable.Range(0,4).Select(i=>Frame(i,0)).ToArray();
        // Preserve pacing across simulated stop/start cycles.
        var pace=new TranslationPace(60);
        long duration=seconds*1000L,cycle=Math.Clamp(duration/5,1000L,120000L);
        var clock=Stopwatch.StartNew();
        long nextSample=10000;
        int starts=0,quick=0,forcedCpu=0,accepted=0;
        int[] hits=new int[Zones.Length];
        while(clock.ElapsedMilliseconds<duration)
        {
            // Three short lifetimes followed by one uninterrupted run of the same workload.
            starts++;
            bool inject=starts==2;
            long end=starts<=3 ? Math.Min(duration,clock.ElapsedMilliseconds+cycle) : duration;
            Console.WriteLine($"start={starts} gpu={(inject?"injected-init-failure":"auto")} sent={pace.Sent}");
            RunSession(end,inject);
            stats.Sample($"stop-{starts}");
        }
        var elapsed=clock.Elapsed;
        Console.WriteLine($"elapsed_s={elapsed.TotalSeconds:F1} starts={starts} quick={quick} zone_hits={string.Join(",",hits)} forced_cpu={forcedCpu} sent={pace.Sent} accepted={accepted}");
        if(seconds>=600 && (starts<4 || quick==0 || hits.Any(n=>n==0) || forcedCpu==0 || accepted==0 || pace.Sent<=50))
            throw new InvalidOperationException("Insufficient soak coverage");

        void RunSession(long end,bool inject)
        {
            using var vision=inject ? new Vision(static ()=>throw new InvalidOperationException("synthetic GPU failure")) : new Vision();
            var scanner=new RegionScanner(vision.Scan,batchZones:true)
            {
                OnRecognition=(id,_,rows)=>{if(rows.Length!=0)hits[id-1]++;}
            };
            var session=new Session(db);
            var queue=new TranslationQueue();
            Line[] previous=[];
            long start=clock.ElapsedMilliseconds,lastQuick=-1;
            bool warm=false;
            while(clock.ElapsedMilliseconds<end)
            {
                long now=clock.ElapsedMilliseconds,local=now-start,offset=local%cycle;
                string phase=offset<cycle/6 ? "static" : offset<cycle*5/12 ? "motion" : "multi";
                var zones=phase=="multi" ? Zones : Single;
                var frame=phase switch
                {
                    "static"=>moving[0],
                    "motion"=>moving[(local/100)%moving.Length],
                    _=>dialogue[(local/2000)%dialogue.Length]
                };
                var result=scanner.Next(frame,zones,now);
                if(result.Error!=null || result.Inferences>1)throw new InvalidOperationException("Scanner failure or broken round-robin");
                if(result.Inferences!=0)
                {
                    stats.Scan(vision);
                    if(inject)
                    {
                        if(vision.GpuError==null || vision.Backend!="CPU")throw new InvalidOperationException("Missing CPU fallback");
                        if(result.Detections>0)forcedCpu++;
                    }
                    if(!warm){stats.Sample("warm-"+phase);warm=true;}
                }
                queue.HeldIds=scanner.HeldIds;
                if(!result.Rows.Select(r=>r.Line).SequenceEqual(previous))
                {
                    previous=result.Rows.Select(r=>r.Line).ToArray();
                    var requests=session.Begin(previous);
                    queue.Update(requests,previous.Select(l=>l.Id).Except(session.Visible.Keys));
                    if(queue.Count>zones.Length)throw new InvalidOperationException("Stale queue entries");
                    stats.MaxQueue=Math.Max(stats.MaxQueue,queue.Count);
                }
                if(pace.Take(queue,0,clock.Elapsed) is {} request)
                {
                    if(session.Dispatch(request) is {} sent &&
                        session.Accept(sent.Epoch,sent.SafeLine.Id,sent.SafeLine.Revision,"离线译文")!=null)accepted++;
                }
                // One-shot OCR owns a second predictor, just as in QuickTranslation. The
                // live predictor remains resident, but the two never run concurrently.
                if(phase=="multi" && lastQuick!=local/cycle)
                {
                    lastQuick=local/cycle;
                    using var once=new Vision();
                    var rows=once.Scan(frame,"英语");
                    stats.Scan(once);
                    if(rows.Length!=0)quick++;
                    stats.Sample("quick",queue.Count,pace.Sent);
                }
                if(clock.ElapsedMilliseconds>=nextSample)
                {
                    stats.Sample(phase,queue.Count,pace.Sent,steady:now>=duration/2);
                    nextSample=clock.ElapsedMilliseconds+10000;
                }
                Thread.Sleep(50);
            }
            scanner.Reset();queue.Clear();session.Reset();
        }
    }

    sealed class Stats(Process process,GpuCounters gpu)
    {
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly List<SamplePoint> samples=[];
        TimeSpan lastCpu=process.TotalProcessorTime,lastTime;
        int scans,lastScans,gpuScans,cpuScans,errors;
        public int MaxQueue;
        record SamplePoint(double Ws,double Private,double Managed,int Handles,bool Steady);

        public void Scan(Vision vision)
        {
            scans++;
            if(vision.Backend.Contains("GPU"))gpuScans++;
            if(vision.Backend.Contains("CPU"))cpuScans++;
            if(vision.GpuError!=null)errors++;
        }

        public void Sample(string stage,int queue=0,int? sent=null,bool steady=false)
        {
            process.Refresh();
            var now=clock.Elapsed;
            var cpu=process.TotalProcessorTime;
            double elapsed=(now-lastTime).TotalSeconds;
            double load=100*(cpu-lastCpu).TotalSeconds/(elapsed*Environment.ProcessorCount);
            var s=new SamplePoint(process.WorkingSet64/1048576d,process.PrivateMemorySize64/1048576d,
                GC.GetTotalMemory(false)/1048576d,process.HandleCount,steady);
            samples.Add(s);
            string rate=elapsed<.1 ? "cpu_pct=na ocr_min=na" : $"cpu_pct={load:F2} ocr_min={(scans-lastScans)*60/elapsed:F1}";
            Console.WriteLine($"t={now.TotalSeconds:F2} stage={stage} {rate} ws={s.Ws:F1} private={s.Private:F1} managed={s.Managed:F1} handles={s.Handles} {gpu.Read()} ocr={scans} gpu_scans={gpuScans} cpu_scans={cpuScans} scans_with_gpu_error={errors} queue={queue} sent={sent?.ToString()??"-"}");
            lastCpu=cpu;lastTime=now;lastScans=scans;
        }

        public void Report()
        {
            var steady=samples.Where(s=>s.Steady).ToArray();
            string Range(Func<SamplePoint,double> get)=>steady.Length==0 ? "na" : $"{steady.Min(get):F1}..{steady.Max(get):F1}";
            Console.WriteLine($"sample_peak ws={samples.Max(s=>s.Ws):F1} private={samples.Max(s=>s.Private):F1} managed={samples.Max(s=>s.Managed):F1} handles={samples.Max(s=>s.Handles)} queue={MaxQueue} process_peak_ws={process.PeakWorkingSet64/1048576d:F1}");
            Console.WriteLine($"second_half_periodic n={steady.Length} ws={Range(s=>s.Ws)} private={Range(s=>s.Private)} managed={Range(s=>s.Managed)} handles={Range(s=>s.Handles)}");
        }
    }

    // Windows PDH English names work on localized systems. Select only this PID's
    // engines; adding engine percentages or using adapter-wide totals is misleading.
    internal sealed class GpuCounters : IDisposable
    {
        const uint Double=0x200,MoreData=0x800007D2;
        readonly string prefix=$"pid_{Environment.ProcessId}_";
        nint query,engine,dedicated,shared;
        public GpuCounters()
        {
            if(PdhOpenQueryW(null,0,out query)!=0)return;
            engine=Add(@"\GPU Engine(*)\Utilization Percentage");
            dedicated=Add(@"\GPU Process Memory(*)\Dedicated Usage");
            shared=Add(@"\GPU Process Memory(*)\Shared Usage");
        }
        nint Add(string path)=>PdhAddEnglishCounterW(query,path,0,out var handle)==0 ? handle : 0;
        public string Read()
        {
            if(query==0 || PdhCollectQueryData(query)!=0)return "gpu_pct=na dedicated=na shared=na";
            return $"gpu_pct={Value(engine,true)} dedicated={Value(dedicated,false)} shared={Value(shared,false)}";
        }
        string Value(nint counter,bool utilization)
        {
            uint size=0;
            if(counter==0 || PdhGetFormattedCounterArrayW(counter,Double,ref size,out _,0)!=MoreData || size==0 || size>16777216)return "na";
            var buffer=Marshal.AllocHGlobal((int)size);
            try
            {
                if(PdhGetFormattedCounterArrayW(counter,Double,ref size,out uint count,buffer)!=0)return "na";
                double? result=null;
                int stride=Marshal.SizeOf<Item>();
                for(int i=0;i<count;i++)
                {
                    var item=Marshal.PtrToStructure<Item>(buffer+i*stride);
                    if(item.Status>1 || Marshal.PtrToStringUni(item.Name)?.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)!=true)continue;
                    result=utilization ? Math.Max(result??0,item.Value) : (result??0)+item.Value/1048576;
                }
                return result?.ToString("F2")??"na";
            }
            finally {Marshal.FreeHGlobal(buffer);}
        }
        public void Dispose(){if(query!=0)PdhCloseQuery(query);}

        // PDH_FMT_COUNTERVALUE_ITEM_W, win-x64 (double aligned to eight bytes).
        [StructLayout(LayoutKind.Sequential)] struct Item {public nint Name;public uint Status;public double Value;}
        [DllImport("pdh.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern uint PdhOpenQueryW(string? source,nint data,out nint query);
        [DllImport("pdh.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern uint PdhAddEnglishCounterW(nint query,string path,nint data,out nint counter);
        [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(nint query);
        [DllImport("pdh.dll",ExactSpelling=true)] static extern uint PdhGetFormattedCounterArrayW(nint counter,uint format,ref uint bytes,out uint count,nint buffer);
        [DllImport("pdh.dll")] static extern uint PdhCloseQuery(nint query);
    }
}

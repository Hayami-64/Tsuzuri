using System.Diagnostics;
using System.Runtime.InteropServices;
using LingoLayer.Desktop;
using OpenCvSharp;

static class WarmupChecks
{
    public static void Run()=>Task.Run(async ()=>
    {
        await Lifecycle();
        await Compare();
        await SelectedModels();
        await IdleModels();
    }).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();

    static async Task Lifecycle()
    {
        int warms=0;
        using var pool=new VisionPool(TimeSpan.FromMilliseconds(60),_=>warms++);
        using var first=await pool.AcquireAsync();
        var original=first.Vision;
        using var cancel=new CancellationTokenSource();
        var waiting=pool.AcquireAsync(cancel.Token);
        if(waiting.IsCompleted)throw new Exception("parallel Vision lease");
        cancel.Cancel();
        try { await waiting;throw new Exception("ignored cancellation"); }
        catch(OperationCanceledException) { }
        var next=pool.AcquireAsync();
        first.Dispose();first.Dispose();
        using(var second=await next)
        {
            if(second.Vision!=original)throw new Exception("default reuse");
            pool.Configure("性能优先");pool.Configure("unknown");
        }
        await Task.Delay(220);
        using(var afterIdle=await pool.AcquireAsync())
        {
            if(afterIdle.Vision==original || warms!=0)throw new Exception("idle expiry or stale warmup");
            pool.Configure("节能");
        }
        using var pin=pool.Pin();
        Vision session;
        using(var live=await pool.AcquireAsync())session=live.Vision;
        using(var quick=await pool.AcquireAsync())
        {
            pin.Dispose();pin.Dispose();
            if(quick.Vision!=session)throw new Exception("pinned reuse");
        }
        using var active=await pool.AcquireAsync();
        if(active.Vision==session || warms!=0)throw new Exception("energy release");
        var pending=pool.AcquireAsync();
        pool.Dispose();pool.Dispose();
        try { await pending;throw new Exception("waiter survived shutdown"); }
        catch(ObjectDisposedException) { }
        _=active.Vision;

        Vision? failed=null;
        using var retry=new VisionPool(TimeSpan.FromMinutes(2),v=>{failed=v;throw new InvalidOperationException();});
        retry.Configure("性能优先");
        using var fresh=await retry.AcquireAsync();
        if(failed==null || fresh.Vision==failed)throw new Exception("failed warmup reused");
    }

    const System.Reflection.BindingFlags Flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
    static System.Reflection.FieldInfo Field(string name)=>typeof(Vision).GetField(name,Flags)!;
    static void CheckSessions(Vision vision,params string[] expected)
    {
        string[] names=["gpu","retryGpu","meiki","korean","detector","burmese","vietnamese"];
        var loaded=names.Where(name=>Field(name).GetValue(vision)!=null).ToList();
        foreach(var name in new[]{"engines","specialists"})
            if(Field(name).GetValue(vision) is System.Collections.IDictionary {Count:>0})loaded.Add(name);
        if(!loaded.SequenceEqual(expected))throw new Exception($"{vision.Choice} loaded {string.Join(',',loaded)}, expected {string.Join(',',expected)}");
    }

    static async Task IdleModels()
    {
        using var gpu=new SoakChecks.GpuCounters();
        using var pool=new VisionPool();
        using var pin=pool.Pin();
        using var lease=await pool.AcquireAsync();
        var vision=lease.Vision;
        vision.WarmUp();
        var primary=Field("gpu").GetValue(vision);
        var blank=new Pixels(Enumerable.Repeat((byte)255,768*224*4).ToArray(),768,224);
        var first=vision.Scan(blank,"英语");
        // Load the real review session without relying on a particular misread.
        vision.Choice=OcrModelChoice.Small;
        vision.WarmUp();
        vision.TrimIdle(Environment.TickCount64+60_001,false);
        CheckSessions(vision,"gpu","retryGpu","detector");
        vision.Choice=OcrModelChoice.Auto;
        Field("lastReview").SetValue(vision,Environment.TickCount64);
        var expiry=vision.NextExpiry(false);
        if(expiry-vision.NextExpiry(true)!=45_000)throw new Exception("review expiry policy");
        vision.TrimIdle(expiry-1,false);
        CheckSessions(vision,"gpu","retryGpu","detector");
        Console.WriteLine("before review expiry "+gpu.Read());
        vision.TrimIdle(expiry,false);
        CheckSessions(vision,"gpu","detector");
        Console.WriteLine("after review expiry "+gpu.Read());
        var last=Field("lastDetection");
        last.SetValue(vision,Environment.TickCount64-120_001);
        pool.Configure("性能优先");
        lease.Dispose();
        using(var live=await pool.AcquireAsync())
        {
            CheckSessions(live.Vision,"gpu","detector");
            pool.Configure("均衡");
            CheckSessions(live.Vision,"gpu","detector");
        }
        using(var live=await pool.AcquireAsync())
        {
            CheckSessions(live.Vision,"gpu");
            if(live.Vision!=vision || Field("gpu").GetValue(vision)!=primary)throw new Exception("primary retired");
            Console.WriteLine("after detector expiry "+gpu.Read());
            var clock=Stopwatch.StartNew();
            var again=vision.Scan(blank,"英语");
            if(!again.SequenceEqual(first) || vision.GpuError!=null)throw new Exception("detector reload mismatch");
            Console.WriteLine($"detector reload {clock.ElapsedMilliseconds} ms "+gpu.Read());
            pool.Configure("节能");
            last.SetValue(vision,Environment.TickCount64-29_920);
        }
        await Task.Delay(350);
        using var pinned=await pool.AcquireAsync();
        CheckSessions(pinned.Vision,"gpu");
        vision.Scan(blank,"拉丁字母");
        CheckSessions(vision,"gpu","engines");
        long cpuExpiry=vision.NextExpiry(true);
        if(cpuExpiry-Environment.TickCount64<14_900)throw new Exception("CPU idle timer included inference");
        vision.TrimIdle(cpuExpiry-1,true);
        CheckSessions(vision,"gpu","engines");
        vision.TrimIdle(cpuExpiry,true);
        CheckSessions(vision,"gpu");
        vision.Scan(blank,"拉丁字母");
        CheckSessions(vision,"gpu","engines");
        pinned.Dispose();
        pin.Dispose();
        // Fail construction once after eviction, then verify actual GPU recovery.
        int attempts=0;
        using var retry=new Vision(static ()=>new GpuRecognizer(),()=>++attempts==2
            ? throw new InvalidOperationException("synthetic detector reload failure") : new GpuDetector());
        retry.Scan(blank,"英语");
        retry.TrimIdle(retry.NextExpiry(true),true);
        CheckSessions(retry);
        retry.Scan(blank,"英语");
        if(retry.GpuError!="synthetic detector reload failure" || attempts!=2)
            throw new Exception("detector reload failure not exercised");
        CheckSessions(retry,"engines");
        retry.Scan(blank,"英语");
        CheckSessions(retry,"detector","engines");
        if(attempts!=3 || !retry.Backend.Contains("GPU"))throw new Exception("detector recovery");
        Console.WriteLine("Idle review, pinned detector, active lease, performance mode, CPU and failed detector reload PASS");
    }

    static async Task SelectedModels()
    {
        using var pool=new VisionPool();
        var blank=new Pixels(Enumerable.Repeat((byte)255,320*192*4).ToArray(),320,192);
        foreach(var (choice,primary) in new[]{(OcrModelChoice.Auto,"gpu"),(OcrModelChoice.Small,"retryGpu"),
            (OcrModelChoice.KoreanV6,"korean"),(OcrModelChoice.Meiki,"meiki"),(OcrModelChoice.Medium,"gpu")})
        {
            pool.Configure("性能优先",choice);
            using var lease=await pool.AcquireAsync();
            var vision=lease.Vision;
            if(vision.Choice!=choice)throw new Exception("stale warmup selection");
            CheckSessions(vision,primary);
            vision.Scan(blank,"基础");
            CheckSessions(vision,primary,"detector");
            Console.WriteLine($"{choice}: warm {primary} only, blank layout adds detector only");
        }
    }

    static async Task Compare()
    {
        using var mat=new Mat(48,256,MatType.CV_8UC4,Scalar.All(255));
        Cv2.PutText(mat,"HELLO 42",new Point(16,35),HersheyFonts.HersheySimplex,1,new Scalar(0,0,0,255),2);
        mat.GetArray(out Vec4b[] data);
        var pixels=new Pixels(MemoryMarshal.AsBytes(data.AsSpan()).ToArray(),mat.Width,mat.Height);
        Vision? warmed=null;
        int calls=0;
        using var pool=new VisionPool(TimeSpan.FromMinutes(2),v=>{calls++;v.WarmUp();warmed=v;});
        pool.Configure("节能");
        string[] cold;
        var clock=Stopwatch.StartNew();
        using(var first=await pool.AcquireAsync())
        {
            cold=first.Vision.Scan(pixels,"英语").Select(d=>d.Text).ToArray();
            Console.WriteLine($"synthetic cold {clock.ElapsedMilliseconds} ms ({first.Vision.Backend})");
        }
        using(var empty=await pool.AcquireAsync()) // Exclude the cold instance's teardown.
        {
            clock.Restart();
            pool.Configure("性能优先");
        }
        pool.Configure("性能优先");
        using var ready=await pool.AcquireAsync();
        long prepare=clock.ElapsedMilliseconds;
        if(ready.Vision!=warmed || calls!=1)throw new Exception("performance warmup");
        clock.Restart();
        var hot=ready.Vision.Scan(pixels,"英语").Select(d=>d.Text).ToArray();
        Console.WriteLine($"synthetic prepare {prepare} ms, first after warmup {clock.ElapsedMilliseconds} ms ({ready.Vision.Backend})");
        if(cold.Length==0 || !cold.SequenceEqual(hot))throw new Exception("synthetic OCR mismatch");
        // Same glyphs, brightness range 112..130. Compare actual recognition,
        // not just the contrast filter's pixel values.
        var faded=new Pixels(pixels.Bgra.Select((v,i)=>i%4==3?v:(byte)(112+v*18/255)).ToArray(),pixels.Width,pixels.Height);
        foreach(var filter in new[]{OcrFilter.Off,OcrFilter.Auto,OcrFilter.Contrast,OcrFilter.Dark})
        {
            var rows=OcrEnhance.Scan(ready.Vision,faded,"英语",new(){Filter=filter,Threshold=121});
            var actual=string.Concat(rows.Select(d=>d.Text)).Replace(" ","");
            Console.WriteLine($"Synthetic faint: filter={filter} exact={actual=="HELLO42"} confidence={rows.Select(d=>d.Confidence).DefaultIfEmpty().Average():F3}");
        }
    }
}

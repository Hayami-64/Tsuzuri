using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LingoLayer.Desktop;

// Only capture our own off-screen, layered window. Never fall back to a desktop capture.
static class DxRegionChecks
{
    public static void Run()
    {
        Exception? failure=null;
        var thread=new Thread(()=>{
            try { Check(1920);Check(2560); }
            catch(Exception ex){failure=ex;}
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();thread.Join();
        if(failure!=null)throw new Exception("DX11 selection test failed",failure);
    }

    static void Check(int width)
    {
        int height=width*9/16;
        var win=new Window {
            Title="LingoLayer synthetic texture",ShowInTaskbar=false,ShowActivated=false,
            WindowStyle=WindowStyle.None,AllowsTransparency=true,ResizeMode=ResizeMode.NoResize,
            Width=width,Height=height,Left=-6200,Top=-6200,
            Background=new LinearGradientBrush(Colors.DarkSlateBlue,Colors.Gold,35),
            Content=new System.Windows.Controls.TextBlock { Text="Sample subtitle 123",Foreground=Brushes.White,
                FontSize=width/38,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,
                Margin=new Thickness(0,0,0,height/10) }
        };
        win.Show();
        try
        {
            win.UpdateLayout();
            win.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            using var cap=new Capture(new WindowInteropHelper(win).Handle);
            var sync=SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try { Compare(cap); }
            finally { SynchronizationContext.SetSynchronizationContext(sync); }
        }
        finally {win.Close();}
    }

    static void Compare(Capture cap)
    {
        for(int i=0;i<60;i++)
        {
            Thread.Sleep(20);
            using var frame=cap.Lock(TimeSpan.MaxValue);
            if(frame==null)continue;
            var reference=frame.Copy().GetAwaiter().GetResult();
            if(reference.Bgra.Take(256*1024).Distinct().Count()<8)continue;
            int w=reference.Width,h=reference.Height;
            var at=frame.Times.Single();
            OcrZone[] zones=[new(1,new(.125,.75,.875,11.0/12),"英语")];
            var box=zones[0].Bounds(w,h);
            var reuse=new Pixels(new byte[reference.Bgra.Length],w,h);
            var selected=new Pixels(new byte[reference.Bgra.Length],w,h);
            Pixels? crop=null;
            var times=new[]{new double[48],new double[48]};
            for(int iFrame=-8;iFrame<48;iFrame++)
            {
                for(int j=0;j<2;j++)
                {
                    int path=(j+iFrame+8)%2;
                    // Lock the same surface and include dispatch, readback and the normal CPU crop.
                    using var locked=cap.Lock(at,path==0?null:zones,reuse:path==0?reuse:selected)??throw new Exception("missing sample");
                    if(locked.Times.Single()!=at)throw new Exception("sample drift");
                    var start=Stopwatch.GetTimestamp();
                    var result=locked.Copy().GetAwaiter().GetResult();
                    crop=RegionScanner.Crop(result,box.X,box.Y,box.Width,box.Height,crop);
                    var ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    if(iFrame>=0)times[path][iFrame]=ms;
                    for(int row=0;row<box.Height;row++)
                        if(!crop.Bgra.AsSpan(row*box.Width*4,box.Width*4).SequenceEqual(
                            reference.Bgra.AsSpan(((box.Y+row)*w+box.X)*4,box.Width*4)))
                            throw new Exception("selected pixels differ");
                }
            }
            foreach(var values in times)Array.Sort(values);
            Console.WriteLine($"{w}x{h} roi={box.Width}x{box.Height} median={times[0][24]:F3}->{times[1][24]:F3} ms p95={times[0][45]:F3}->{times[1][45]:F3} ms");
            OcrZone[] several=[zones[0],new(2,new(.021,.012,.198,.115),"英语"),
                new(3,new(.8,.815,1,1),"英语"),new(4,new(.25,.25,.6,.7),"英语",Paused:true)];
            var expected=new Pixels(new byte[reference.Bgra.Length],w,h);
            foreach(var z in several.Where(z=>!z.Paused))
            {
                int x=(int)(z.Area.Left*w),y=(int)(z.Area.Top*h);
                for(int row=y;row<(int)Math.Ceiling(z.Area.Bottom*h);row++)
                    Buffer.BlockCopy(reference.Bgra,(row*w+x)*4,expected.Bgra,(row*w+x)*4,((int)Math.Ceiling(z.Area.Right*w)-x)*4);
            }
            using var multi=cap.Lock(at,several)!;
            several[0]=several[0] with {Paused=true};
            if(!multi.Copy().Result.Bgra.AsSpan().SequenceEqual(expected.Bgra))throw new Exception("locked regions or blank gaps");
            var desktop=new Int32Rect(-w,-h,w*2,h*2);
            var combined=new Lazy<Pixels>(()=>ScreenCapture.Blank(desktop));
            var monitor=new Capture.MonitorCopy(desktop,new(0,0,w,h),[box],combined);
            using var screen=cap.Lock(at,monitor:monitor)!;
            if(combined.IsValueCreated)throw new Exception("eager desktop allocation during lock");
            var merged=screen.Copy().Result;
            if(!ReferenceEquals(merged,combined.Value) || !RegionScanner.Crop(merged,w+box.X,h+box.Y,box.Width,box.Height).Bgra.AsSpan().SequenceEqual(crop!.Bgra))
                throw new Exception("virtual desktop offset");
            using var whole=cap.Lock(at,[new(0,new(0,0,1,1),"英语")])!;
            if(!whole.Copy().Result.Bgra.AsSpan().SequenceEqual(reference.Bgra) || cap.RegionFallback)
                throw new Exception("whole window mismatch or silent DX fallback");
            // Exercise the automatic path, including a selection edit on a stationary frame.
            var frames=new WindowFrames();
            frames.Prepare(1);
            var current=cap.Read(frames.Spare,zones,1).GetAwaiter().GetResult()??throw new Exception("first read");
            frames.Accept(current);
            if(!current.Bgra.AsSpan().SequenceEqual(selected.Bgra))throw new Exception("automatic selection");
            frames.Prepare(2);
            var edited=cap.Read(frames.Spare,[zones[0] with {Paused=true}],2).GetAwaiter().GetResult();
            if(edited==null || edited.Bgra.Any(v=>v!=0) || cap.RegionFallback)throw new Exception("paused revision");
            // Make the hardware path unavailable and verify the same-frame system fallback.
            var reader=typeof(Capture).GetField("reader",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
            ((DxRegionReader)reader.GetValue(cap)!).Dispose();
            var fallback=multi.Copy().GetAwaiter().GetResult();
            if(!cap.RegionFallback || !fallback.Bgra.AsSpan().SequenceEqual(expected.Bgra))throw new Exception("fallback pixels");
            Console.WriteLine("Exact pixels, auto edit, overlap, pause, gaps, lock, desktop offset, full window and fallback PASS");
            return;
        }
        throw new Exception("non-uniform synthetic texture unavailable");
    }
}

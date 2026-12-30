using LingoLayer;
using LingoLayer.Desktop;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

// Opt-in, local WGC probe. Only replay a configured crop in memory. Do not log game text.
static class CursorProbe
{
    public static async Task Run(nint hwnd,uint pid)
    {
        using var process=Process.GetProcessById((int)pid);
        if(process.MainWindowHandle!=hwnd || Native.Process(hwnd)!=pid || Native.IsIconic(hwnd))throw new Exception("Target not available");
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(process.ProcessName)));
        var z=JsonSerializer.Deserialize<OcrZone[]>(File.ReadAllBytes(Path.Combine("portable/LingoLayer/data","zones-"+key+".json")))!.Single(z=>!z.Paused);
        var frames=new List<Pixels>();
        var capturedAt=new List<long>();
        using(var capture=new Capture(hwnd))
        {
            var clock=Stopwatch.StartNew();
            while(clock.ElapsedMilliseconds<4200 && frames.Count<48 && Native.Process(hwnd)==pid)
            {
                if(await capture.Read() is Pixels f)
                {
                    int x=(int)(z.Area.Left*f.Width),y=(int)(z.Area.Top*f.Height);
                    capturedAt.Add(clock.ElapsedMilliseconds);
                    frames.Add(RegionScanner.Crop(f,x,y,(int)Math.Ceiling(z.Area.Right*f.Width)-x,(int)Math.Ceiling(z.Area.Bottom*f.Height)-y));
                }
                await Task.Delay(z.Interval);
            }
        }
        if(frames.Count==0){Console.WriteLine("No frames");return;}
        using var vision=new Vision();
        var first=frames[0];int w=first.Width,h=first.Height;
        Console.WriteLine($"Crop {w}x{h}; {frames.Count} frames");
        var texts=new List<string>();
        string Label(string text){if(!texts.Contains(text))texts.Add(text);return $"T{texts.IndexOf(text)}({text.Length})"+new string(text.TakeLast(3).Where(c=>!char.IsLetterOrDigit(c)).ToArray());}
        var scanner=new RegionScanner(vision.Scan);z=z with {Area=new(0,0,1,1)};
        int calls=0,updates=0;string prev="";var unique=new HashSet<string>();
        for(int i=0;i<frames.Count;i++)
        {
            var f=frames[i];if(f.Width!=w || f.Height!=h)break;
            var result=scanner.Next(f,[z],capturedAt[i],tolerance:10);calls+=result.Inferences;
            var output=string.Join(" ",result.Rows.Select(r=>r.Line.Id+"="+Label(r.Line.Text)));
            if(prev!=output){updates++;prev=output;Console.WriteLine($"#{i} emitted [{output}]");}
            int l=w,r=-1,t=h,b=-1,n=0;
            for(int j=0;j<h;j++)for(int k=0;k<w;k++){
                int off=(j*w+k)*4+1;
                if(Math.Abs(f.Bgra[off]-first.Bgra[off])<24)continue;
                l=Math.Min(l,k);r=Math.Max(r,k);t=Math.Min(t,j);b=j;n++;
            }
            string delta=n==0?"same":$"{l},{t} {r-l+1}x{b-t+1} n={n}";
            if(!unique.Add(delta) || unique.Count>14)continue;
            var rows=vision.Scan(f,z.Language);
            Console.WriteLine($"#{i} delta {delta}; {vision.Backend} "+string.Join(" ",rows.Select(d=>$"{Label(d.Text)}@{d.X},{d.Y}/{d.Width}x{d.Height}")));
            if(vision.GpuError!=null)Console.WriteLine("GPU fallback error");
        }
        Console.WriteLine($"{unique.Count} change patterns, {calls} inferences, {updates} output changes including first");
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        using var app=Process.GetCurrentProcess();Console.WriteLine($"Test process: WS {app.WorkingSet64>>20} private commit {app.PrivateMemorySize64>>20} MiB; CPU Paddle loaded: {app.Modules.Cast<ProcessModule>().Any(m=>m.ModuleName.StartsWith("paddle_inference"))}");
    }
}

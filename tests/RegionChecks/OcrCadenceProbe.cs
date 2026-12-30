using System.Diagnostics;
using System.Runtime.InteropServices;
using LingoLayer.Desktop;
using OpenCvSharp;

// Optional short benchmark. Run actual OCR on synthetic pixels without capturing
// the desktop or sending requests. Wall-clock rates are observations, not gates.
static class OcrCadenceProbe
{
    public static async Task Run()
    {
        using var vision=new Vision();
        Pixels MakeFrame(string label)
        {
            using var mat=new Mat(48,256,MatType.CV_8UC4,Scalar.All(255));
            Cv2.PutText(mat,label,new Point(16,35),HersheyFonts.HersheySimplex,1,new Scalar(0,0,0,255),2);
            mat.GetArray(out Vec4b[] data);
            return new(MemoryMarshal.AsBytes(data.AsSpan()).ToArray(),mat.Width,mat.Height);
        }
        Pixels[] frames=[MakeFrame("HELLO 42"),MakeFrame("WORLD 57")];
        foreach(var frame in frames)
            if(vision.Scan(frame,"英语").Length==0)throw new Exception("Cannot read synthetic OCR sample");
        foreach(var (interval,legacy) in new[]{(80,true),(80,false),(50,false),(33,false)})
        {
            OcrZone[] specs=[new(1,new(0,0,1,1),"英语",interval)];
            var scanner=new RegionScanner(vision.Scan,true);
            var clock=Stopwatch.StartNew();
            int scans=0,passes=0;
            while(scans<15 && ++passes<60)
            {
                long started=clock.ElapsedMilliseconds;
                var result=scanner.Next(frames[scans%2],specs,started,tolerance:15);
                if(result.Error!=null || result.Inferences>0 && result.Detections==0)throw new Exception("Cadence OCR failed");
                scans+=result.Inferences;
                int delay=legacy?interval:PollCadence.Delay(true,result.Inferences,scanner.NextDue,clock.ElapsedMilliseconds);
                await Task.Delay(delay);
            }
            if(scans!=15)throw new Exception("Missing OCR observations");
            Console.WriteLine($"Synthetic 256x48 {vision.Backend}, {(legacy?"old":"new")} {interval} ms: {scans} inferences in {clock.ElapsedMilliseconds} ms ({scans/clock.Elapsed.TotalSeconds:F1}/s)");
        }
    }
}

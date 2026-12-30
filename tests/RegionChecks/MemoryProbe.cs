using System.Diagnostics;
using LingoLayer.Desktop;
using OpenCvSharp;

static class MemoryProbe
{
    static void Snap(string stage)
    {
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        using var p=Process.GetCurrentProcess();
        Console.WriteLine($"{stage,-18} WS {p.WorkingSet64>>20} private commit {p.PrivateMemorySize64>>20} managed {GC.GetTotalMemory(false)>>20} peak {p.PeakWorkingSet64>>20} MiB");
    }
    public static void Run()
    {
        var pixels=Vision.Sample(".tools/blink-off.png");
        using var raw=Mat.FromPixelData(pixels.Height,pixels.Width,MatType.CV_8UC4,pixels.Bgra);
        using var bgr=raw.CvtColor(ColorConversionCodes.BGRA2BGR);
        using var line=new Mat(bgr,new Rect(211,66,890,38));
        using var image=bgr.Resize(new Size(1843,235));
        Snap("base + OpenCV");
        using var gpu=new GpuRecognizer();gpu.Read(line);Snap("+ GPU rec");
        using var detector=new GpuDetector();
        detector.Detect(image);Snap("+ GPU det");
        using var cpu=new Sdcb.PaddleOCR.PaddleOcrAll(Sdcb.PaddleOCR.Models.Local.LocalFullModels.ChineseV5,Sdcb.PaddleInference.PaddleDevice.OneDnn(1,6)){Enable180Classification=false,AllowRotateDetection=false};
        cpu.Recognizer.Run(line);Snap("+ CPU fallback");
        cpu.Run(image);Snap("+ CPU detect");
        for(int i=1;i<=16;i++){using var crop=new Mat(image,new Rect(0,0,70+i*65,46));cpu.Recognizer.Run(crop);}
        Snap("+ 16 CPU widths");GC.KeepAlive(cpu);GC.KeepAlive(gpu);
    }
}

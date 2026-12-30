using System.IO;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace LingoLayer.Desktop;

internal sealed class GpuDetector : IDisposable
{
    readonly InferenceSession detector;
    readonly DetectorBuffers buffers=new();

    internal GpuDetector()
    {
        GpuRecognizer.EnsureRuntime();
        using var options=new SessionOptions{EnableMemoryPattern=false,ExecutionMode=ExecutionMode.ORT_SEQUENTIAL,IntraOpNumThreads=2};
        options.AppendExecutionProvider_DML(0);
        detector=new InferenceSession(Path.Combine(AppContext.BaseDirectory,"models","v6det","inference.onnx"),options);
    }

    public void Dispose()=>detector.Dispose();

    public Rect[] Detect(Mat image)
    {
        double scale=Math.Min(1280.0/Math.Max(image.Width,image.Height),Math.Min(2,480.0/Math.Min(image.Width,image.Height)));
        if(Math.Max(image.Width,image.Height)<=1280)scale=Math.Max(1,scale);
        int w=Math.Max(32,(int)Math.Round(image.Width*scale/32)*32),h=Math.Max(32,(int)Math.Round(image.Height*scale/32)*32);
        int plane=w*h;
        using(var resized=image.Resize(new Size(w,h)))
        {
            var inputData=buffers.Pack(resized);
            using var input=OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance,inputData,new long[]{1,3,h,w});
            using var run=new RunOptions();
            using var output=detector.Run(run,new Dictionary<string,OrtValue>{{detector.InputNames[0],input}},detector.OutputNames);
            var scores=output.First().GetTensorDataAsSpan<float>();
            if(scores.Length!=plane)throw new InvalidDataException();
            var map=buffers.MakeMask(scores);
            using var mask=Mat.FromPixelData(h,w,MatType.CV_8UC1,map);
            var contours=mask.FindContoursAsArray(RetrievalModes.External,ContourApproximationModes.ApproxSimple);
            var boxes=new List<Rect>();
            foreach(var contour in contours.Take(3000))
            {
                var b=Cv2.BoundingRect(contour);
                if(b.Height<4 || b.Width<4)continue;
                double total=0;int count=0;
                for(int y=b.Top;y<b.Bottom;y++)for(int x=b.Left;x<b.Right;x++)
                {
                    int at=y*w+x;
                    if(map[at]==0)continue;
                    total+=scores[at];count++;
                }
                if(total<.45*count || count<12)continue;
                double pad=1.4*b.Width*b.Height/(2*(b.Width+b.Height));
                int left=Math.Max(0,(int)((b.Left-pad)*image.Width/w));
                int top=Math.Max(0,(int)((b.Top-pad)*image.Height/h));
                int right=Math.Min(image.Width,(int)Math.Ceiling((b.Right+pad)*image.Width/w));
                int bottom=Math.Min(image.Height,(int)Math.Ceiling((b.Bottom+pad)*image.Height/h));
                if(bottom-top>=6 && right-left>=4)boxes.Add(new(left,top,right-left,bottom-top));
            }
            return boxes.ToArray();
        }
    }
}

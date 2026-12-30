using System.IO;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace LingoLayer.Desktop;

internal sealed class MeikiReader : IDisposable
{
    const int Width=960,Height=32,Plane=Width*Height,Limit=48;
    readonly InferenceSession session;
    static readonly string[] Outputs=["char_codes","boxes","scores"];

    internal MeikiReader()
    {
        GpuRecognizer.EnsureRuntime();
        using var options=new SessionOptions{ExecutionMode=ExecutionMode.ORT_SEQUENTIAL,IntraOpNumThreads=2,
            LogSeverityLevel=OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR};
        session=new InferenceSession(Path.Combine(AppContext.BaseDirectory,"models","meiki","inference.onnx"),options);
    }

    internal (string Text,double Score)? Read(Mat line)
    {
        if(line.Empty() || line.Width<line.Height*.45 || line.Width>=line.Height*(double)Limit)return null;
        int width=(int)Math.Round(line.Width*(double)Height/line.Height),height=Height;
        if(width>Width){height=(int)Math.Round(Height*(double)Width/width);width=Width;}
        using var resized=line.Resize(new Size(width,height));
        resized.GetArray(out Vec3b[] pixels);
        var data=new float[3*Plane];
        for(int y=0;y<height;y++)for(int x=0;x<width;x++)
        {
            var p=pixels[y*width+x];int i=y*Width+x;
            data[i]=p.Item0/255f;data[i+Plane]=p.Item1/255f;data[i+2*Plane]=p.Item2/255f;
        }
        using var image=OrtValue.CreateTensorValueFromMemory(data,new long[]{1,3,Height,Width});
        using var size=OrtValue.CreateTensorValueFromMemory(new long[]{Width,Height},new long[]{1,2});
        using var run=new RunOptions();
        using var output=session.Run(run,new Dictionary<string,OrtValue>{{"images",image},{"orig_target_sizes",size}},Outputs);
        return Decode(output.First().GetTensorDataAsSpan<int>(),output.ElementAt(1).GetTensorDataAsSpan<float>(),
            output.ElementAt(2).GetTensorDataAsSpan<float>(),width);
    }

    static (string Text,double Score)? Decode(ReadOnlySpan<int> labels,ReadOnlySpan<float> boxes,ReadOnlySpan<float> scores,int width)
    {
        if(labels.Length!=Limit || boxes.Length!=4*Limit || scores.Length!=Limit)throw new InvalidDataException();
        var candidates=new List<(float Left,float Right,int Code,float Score)>();
        for(int i=0;i<Limit;i++)
        {
            float score=scores[i];
            if(!(score is >=.1f and <=1f))continue;
            float left=Math.Max(0,boxes[4*i]),right=Math.Min(width,boxes[4*i+2]);
            if(!(left<right) || !Rune.IsValid(labels[i]) || Rune.IsControl(new Rune(labels[i])))continue;
            candidates.Add((left,right,labels[i],score));
        }
        // Each detection is a Unicode scalar; competing detections can occupy the same glyph.
        var accepted=new List<(float Left,float Right,int Code,float Score)>();
        foreach(var c in candidates.OrderByDescending(c=>c.Score))
        {
            float threshold=.3f*(c.Right-c.Left);
            if(!accepted.Any(a=>Math.Min(a.Right,c.Right)-Math.Max(a.Left,c.Left)>threshold))accepted.Add(c);
        }
        if(accepted.Count is 0 or >=Limit)return null;
        var text=new StringBuilder();double total=0;
        foreach(var glyph in accepted.OrderBy(c=>c.Left))
        {
            text.Append(char.ConvertFromUtf32(glyph.Code));total+=glyph.Score;
        }
        string value=text.ToString().Normalize();
        return string.IsNullOrWhiteSpace(value)?null:(value,total/accepted.Count);
    }

    public void Dispose()=>session.Dispose();
}

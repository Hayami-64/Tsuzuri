using System.IO;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;
using YamlDotNet.RepresentationModel;

namespace LingoLayer.Desktop;

// One sequential DirectML session per Vision worker. Never replace Paddle's native ORT.
internal sealed class GpuRecognizer : IDisposable
{
    static readonly Lazy<bool> runtime=new(()=>{
        string dir=Path.Combine(AppContext.BaseDirectory,"gpu");
        NativeLibrary.Load(Path.Combine(dir,"dml","DirectML.dll"));
        var ort=NativeLibrary.Load(Path.Combine(dir,"onnxruntime.dll"));
        NativeLibrary.SetDllImportResolver(typeof(InferenceSession).Assembly,(name,_,_)=>
            name is "onnxruntime" or "onnxruntime.dll" ? ort : 0);
        return true;
    });
    internal static void EnsureRuntime()=>_=runtime.Value;
    readonly OcrLineBuffer lineBuffer=new();
    readonly InferenceSession session;
    readonly string[] dict;
    public GpuRecognizer(string model="v6medium")
    {
        _=runtime.Value;
        var dir=Path.Combine(AppContext.BaseDirectory,"models",model);
        using var reader=File.OpenText(Path.Combine(dir,"inference.yml"));
        var yaml=new YamlStream();yaml.Load(reader);
        var labels=(YamlSequenceNode)yaml.Documents[0].RootNode["PostProcess"]["character_dict"];
        dict=new[]{""}.Concat(labels.Select(n=>((YamlScalarNode)n).Value??throw new InvalidDataException())).Append(" ").ToArray();
        using var options=new SessionOptions{EnableMemoryPattern=false,ExecutionMode=ExecutionMode.ORT_SEQUENTIAL,IntraOpNumThreads=2,LogSeverityLevel=OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR};
        options.AppendExecutionProvider_DML(0);
        session=new InferenceSession(Path.Combine(dir,"inference.onnx"),options);
    }
    // Reuse common shapes instead of compiling another graph for each new line length.
    public (string Text,double Score)? Read(Mat line)
    {
        int w=(int)Math.Ceiling(line.Width*48.0/line.Height);
        if(w<18 || w>3200)return null;
        int width=w<=1152?1152:w<=2048?2048:3200;
        using var resized=line.Resize(new Size(w,48));
        var data=lineBuffer.Pack(resized,width);
        using var input=OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance,data,new long[]{1,3,48,width});
        using var run=new RunOptions();
        using var output=session.Run(run,new Dictionary<string,OrtValue>{{session.InputNames[0],input}},session.OutputNames);
        var value=output.First();
        if(value.GetTensorTypeAndShape().Shape[^1]!=dict.Length)throw new InvalidDataException();
        var scores=value.GetTensorDataAsSpan<float>();
        int last=0,count=0;double total=0;var text=new StringBuilder();
        for(int t=0;t<scores.Length;t+=dict.Length)
        {
            var row=scores.Slice(t,dict.Length);
            // Vectorize the large alphabet scan; keep the first index on ties.
            float max=TensorPrimitives.Max(row);
            int best=row.IndexOf(max);
            if(float.IsNaN(max))
            {
                best=0;
                for(int j=1;j<row.Length;j++)if(row[j]>row[best])best=j;
            }
            if(best!=0 && best!=last){text.Append(dict[best]);total+=row[best];count++;}
            last=best;
        }
        return count==0?null:(text.ToString().Normalize(),total/count);
    }
    public void Dispose()=>session.Dispose();
}

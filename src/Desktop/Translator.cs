using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace LingoLayer.Desktop;

internal sealed class TranslationBurst(Func<long> milliseconds)
{
    const int Limit=8;
    readonly Queue<long> starts=new(Limit);
    public bool Available=>Check(false);
    public void Start(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!Check(true))throw new TranslationBurstException();
    }
    bool Check(bool reserve)
    {
        lock(starts)
        {
            long now=milliseconds();
            while(starts.TryPeek(out long at) && now-at>=1000)starts.Dequeue();
            if(starts.Count>=Limit)return false;
            if(reserve)starts.Enqueue(now);
            return true;
        }
    }
}

internal sealed class TranslationBurstException : Exception { }

// One immutable configuration for the entire operation.
internal sealed class Translator : IDisposable
{
    // New clients, service changes and live restarts share the same rolling second.
    static readonly TranslationBurst Shared=new(()=>Environment.TickCount64);
    internal TranslationBurst Burst {get;init;}=Shared;
    readonly Provider? custom;
    readonly HttpClient? google;
    readonly EdgeTranslation? edge;
    public bool IsGoogle=>google!=null;
    public bool IsMachine=>IsGoogle || edge!=null;
    public string ServiceName=>IsGoogle?"谷歌翻译":edge!=null?"Edge 翻译":"自定义 API";
    public TranslationTarget Output { get; }
    readonly bool streaming;
    readonly string? model;
    public Uri Destination=>IsGoogle?new Uri("https://translate.googleapis.com/translate_a/single"):edge?.Destination??custom!.Destination;
    public Uri ModelsDestination=>custom!.ModelsDestination;
    public string Profile=>IsGoogle?"google:web":edge!=null?"edge:web":custom!.Profile;

    Translator(TranslationTarget output,HttpMessageHandler? handler)
    {
        Output=output;
        edge=new(output,handler);
    }
    internal static Translator Edge(TranslationTarget output,HttpMessageHandler? handler=null)=>new(output,handler);

    Translator(HttpMessageHandler handler,TranslationTarget output)
    {
        Output=output;
        google=new(handler){MaxResponseContentBufferSize=1_000_000};
    }
    internal static HttpClientHandler GoogleHandler(bool systemProxy)=>new()
    {
        AllowAutoRedirect=false,UseCookies=false,UseProxy=systemProxy,
        Proxy=systemProxy?System.Net.WebRequest.GetSystemWebProxy():null
    };
    public static Translator Google(bool systemProxy,TranslationTarget output)=>new(GoogleHandler(systemProxy),output);
    internal static Translator Google(HttpMessageHandler handler,TranslationTarget? output=null)=>new(handler,output??TranslationTarget.Default);

    static string WebSource(Line line)=>line.Hint is "ja" or "ko" or "en" or "ar" or "th" or "my" or "vi"?line.Hint:"auto";
    public void LogRequest(DiagnosticLog? log,string run,Request r)
    {
        if(log?.Detailed!=true)return;
        if(IsMachine)log.Text("translation.request",new{run,r.Epoch,service=IsGoogle?"google":"edge",source=WebSource(r.SafeLine),target=Output.Code,text=r.SafeLine.Text});
        else log.Text("translation.request",new{run,r.Epoch,service="custom",model,streaming,target=Output.Code,system=custom!.SystemPrompt,request=custom.ForLog(r)});
    }
    async Task<string> GoogleText(Line line,CancellationToken ct)
    {
        var source=WebSource(line);
        var uri=$"{Destination}?client=gtx&sl={source}&tl={Output.Code}&dt=t&q={Uri.EscapeDataString(line.Text)}";
        using var response=await google!.GetAsync(uri,ct);
        response.EnsureSuccessStatusCode();
        using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var rows=json.RootElement;
        if(rows.ValueKind!=JsonValueKind.Array || rows.GetArrayLength()==0)throw new InvalidDataException();
        var result=string.Concat(rows[0].EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.Array && x.GetArrayLength()>0 && x[0].ValueKind==JsonValueKind.String).Select(x=>x[0].GetString())).Trim();
        if(result.Length is 0 or >8192)throw new InvalidDataException();
        return result;
    }

    public Translator(string key,string model,string address,TranslationTarget output,HttpMessageHandler? handler=null,bool streaming=true,AiOptions? ai=null)
    {
        Output=output;
        this.streaming=streaming;this.model=model.Trim();
        custom=new Provider(address,key,model,handler,output,ai);
    }
    public Task<string[]> Models(CancellationToken ct)=>custom!.Models(ct);
    public Task Probe(CancellationToken ct)
    {
        Burst.Start(ct);
        if(!IsMachine)return custom!.Probe(ct,streaming);
        string sample=Output.Code=="en"?"你好":"Hello";
        return edge?.Translate(sample,"auto",ct)??GoogleText(new("probe",0,"","","",sample),ct);
    }
    public Task<string> Translate(Request request,CancellationToken ct,Action<string>? preview=null)
    {
        Burst.Start(ct);
        if(edge!=null)return edge.Translate(request.SafeLine.Text,WebSource(request.SafeLine),ct);
        return IsGoogle?GoogleText(request.SafeLine,ct):custom!.Translate(request,ct,streaming,preview);
    }

    // Responses, reason phrases and exception messages may contain credentials or game text.
    public static string Error(Exception ex)=>ex switch
    {
        TranslationBurstException=>"翻译请求过于频繁，请稍后再试",
        OperationCanceledException or TimeoutException=>"请求超时",
        HttpRequestException {StatusCode:System.Net.HttpStatusCode.TooManyRequests}=>"请求被限流 (HTTP 429)，请稍后再试或切换服务",
        EdgeHttpException {UnsupportedClient:true}=>"Edge 翻译不支持当前客户端版本 (HTTP 400)，请更新 Tsuzuri 或切换服务",
        EdgeHttpException {StatusCode:System.Net.HttpStatusCode.BadRequest}=>"Edge 翻译拒绝了请求 (HTTP 400)，请检查语言设置或切换服务",
        EdgeHttpException {StatusCode: { } code}=>$"Edge 翻译服务不可用 (HTTP {(int)code})，请稍后再试或切换服务",
        HttpRequestException {StatusCode: { } status}=>$"HTTP {(int)status}，请检查地址、密钥、模型或配额",
        HttpRequestException=>"无法连接，请检查地址和网络",
        JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException=>"响应无效，请检查接口格式与模型",
        _=>"API 请求失败，请检查配置和配额"
    };

    public void Dispose()
    {
        google?.Dispose();
        edge?.Dispose();
        custom?.Dispose();
    }
}

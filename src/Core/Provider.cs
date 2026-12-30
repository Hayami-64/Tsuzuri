using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace LingoLayer;

// OpenAI-compatible Chat Completions. Never inherit keys, follow redirects or retry paid calls.
public sealed class Provider : IDisposable
{
    const string Route = "/chat/completions";
    readonly AiOptions ai;
    public string SystemPrompt { get; }
    public Request ForLog(Request request)=>ai.LimitRecent(request); // Never log private reference notes.
    readonly HttpClient http;
    readonly Uri endpoint;
    readonly string model;
    public Uri Destination=>endpoint;
    public Uri ModelsDestination=>new(endpoint.AbsoluteUri[..^Route.Length]+"/models");
    public string Profile=>"chat:"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new {endpoint.AbsoluteUri,model,SystemPrompt,ai.Reference,ai.RecentCount,ai.RecentLength})));
    public static Uri Endpoint(string address)
    {
        if (!Uri.TryCreate(address.Trim(),UriKind.Absolute,out var u) || u.Host.Length==0 ||
            !(u.Scheme=="https" || u.Scheme=="http" && u.IsLoopback) || u.Query.Length>0 ||
            u.Fragment.Length>0 || u.UserInfo.Length>0)
            throw new ArgumentException("请输入 HTTPS 地址或本机 HTTP 地址，不要包含凭证、查询参数或锚点。");
        var root=u.AbsoluteUri.TrimEnd('/');
        if (u.AbsolutePath.TrimEnd('/').Length==0) root+="/v1";
        return new(root.EndsWith(Route,StringComparison.OrdinalIgnoreCase)?root:root+Route);
    }
    public static bool ValidModel(string? id) => id is { Length: >0 and <=256 } &&
        !string.IsNullOrWhiteSpace(id) && !id.Any(c=>char.IsControl(c) || char.GetUnicodeCategory(c) is
            System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or
            System.Globalization.UnicodeCategory.ParagraphSeparator);

    public static void ValidateKey(Uri destination,string key)
    {
        if(key.Length==0 && !destination.IsLoopback || key.Any(c=>c<'!' || c>'~'))
            throw new ArgumentException("请填写有效的 API Key（仅本机可留空）。");
    }

    public Provider(string address,string key,string model,HttpMessageHandler? handler=null,TranslationTarget? target=null,AiOptions? ai=null)
    {
        this.ai=ai??new();
        if(!this.ai.Valid)throw new ArgumentException("请检查翻译质量设置。",nameof(ai));
        SystemPrompt=this.ai.Prompt(target??TranslationTarget.Default);
        endpoint=Endpoint(address);
        ValidateKey(endpoint,key.Trim());
        this.model=model.Trim();
        http=new(handler ?? new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=!endpoint.IsLoopback})
            {Timeout=TimeSpan.FromSeconds(30),MaxResponseContentBufferSize=2_000_000};
        if(!string.IsNullOrWhiteSpace(key)) http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",key.Trim());
    }
    public async Task<string[]> Models(CancellationToken ct)
    {
        using var response=await http.GetAsync(ModelsDestination,ct);
        response.EnsureSuccessStatusCode();
        using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        return json.RootElement.GetProperty("data").EnumerateArray().Select(x=>x.GetProperty("id").GetString()!)
            .Where(ValidModel).Distinct().Order(StringComparer.Ordinal).ToArray();
    }
    public Task<string> Probe(CancellationToken ct,bool stream=false) => Complete("只回复 OK。","ping",ct,stream,null);
    public Task<string> Translate(Request request,CancellationToken ct,bool stream=false,Action<string>? preview=null) =>
        Complete(SystemPrompt,ai.Content(request),ct,stream,preview);
    async Task<string> Complete(string system,string content,CancellationToken ct,bool stream,Action<string>? preview)
    {
        if(model.Length==0) throw new ArgumentException("请填写模型名称");
        var payload=new {model,stream,messages=new[]{new{role="system",content=system}, new{role="user",content}}};
        using var request=new HttpRequestMessage(HttpMethod.Post,endpoint){Content=JsonContent.Create(payload)};
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        response.EnsureSuccessStatusCode();
        if(string.Equals(response.Content.Headers.ContentType?.MediaType,"text/event-stream",StringComparison.OrdinalIgnoreCase))
        {
            using var body=await response.Content.ReadAsStreamAsync(ct);
            return await ReadStream(body,preview,ct);
        }
        // Servers ignoring stream:true often reply with ordinary JSON. Never resend a paid request.
        await response.Content.LoadIntoBufferAsync(http.MaxResponseContentBufferSize,ct);
        using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var choices=json.RootElement.GetProperty("choices");
        if(choices.GetArrayLength()==0) throw new InvalidDataException("未返回内容");
        var choice=choices[0];
        if(choice.TryGetProperty("finish_reason",out var reason) && reason.GetString() is not ("stop" or null))
            throw new InvalidDataException("服务未完成生成");
        var result=choice.GetProperty("message").GetProperty("content").GetString()?.Trim();
        if(string.IsNullOrWhiteSpace(result) || result.Length>4096 || result.Contains("<think",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("返回内容不适合覆盖");
        return result;
    }
    static async Task<string> ReadStream(Stream body,Action<string>? preview,CancellationToken ct)
    {
        var parser=System.Net.ServerSentEvents.SseParser.Create(body);
        var text=new System.Text.StringBuilder();
        bool complete=false;
        long next=0;
        await foreach(var item in parser.EnumerateAsync(ct))
        {
            var data=item.Data.Trim();
            if(data=="[DONE]"){complete=true;break;}
            if(data.Length==0)continue;
            using var packet=JsonDocument.Parse(data);
            var choices=packet.RootElement.GetProperty("choices");
            if(choices.GetArrayLength()==0)continue;
            var chunk=choices[0];
            if(chunk.TryGetProperty("index",out var index) && index.GetInt32()!=0)continue;
            if(chunk.TryGetProperty("delta",out var delta) && delta.TryGetProperty("content",out var content) && content.ValueKind==JsonValueKind.String)
            {
                text.Append(content.GetString());
                if(text.Length>4096)throw new InvalidDataException();
                var partial=text.ToString().Trim();
                if(partial.Contains("<think",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
                if(preview!=null && partial.Length>0 && Environment.TickCount64>=next)
                {
                    preview(partial);next=Environment.TickCount64+60;
                }
            }
            if(chunk.TryGetProperty("finish_reason",out var reason) && reason.ValueKind!=JsonValueKind.Null)
            {
                if(reason.GetString()!="stop")throw new InvalidDataException();
                complete=true;break;
            }
        }
        string result=text.ToString().Trim();
        if(!complete || result.Length==0)throw new InvalidDataException();
        return result;
    }
    public void Dispose()=>http.Dispose();
}

public sealed class TranslationPace
{
    readonly TimeSpan interval;
    TimeSpan next;
    public int Sent { get; private set; }
    public TranslationPace(int rpm)
    {
        if(rpm is <1 or >600) throw new ArgumentOutOfRangeException(nameof(rpm));
        interval=TimeSpan.FromTicks((TimeSpan.TicksPerMinute+rpm-1)/rpm);
    }
    // Poll on the capture dispatcher. Leave waiting lines in the live queue until due.
    public Request? Take(TranslationQueue queue,int active,TimeSpan elapsed)
    {
        if(elapsed<next) return null;
        var request=queue.Take(active,1).SingleOrDefault();
        if(request==null) return null;
        next=elapsed+interval;
        Sent++;
        return request;
    }
}

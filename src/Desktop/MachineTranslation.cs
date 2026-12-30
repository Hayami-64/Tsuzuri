using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace LingoLayer.Desktop;

internal sealed class EdgeHttpException(HttpStatusCode status,bool unsupportedClient=false) : HttpRequestException(null,null,status)
{
    internal bool UnsupportedClient {get;}=unsupportedClient;
}

internal sealed class EdgeTranslation : IDisposable
{
    readonly HttpClient http;
    readonly string target;
    internal Uri Destination {get;}=new("https://edge.microsoft.com/translate/translatetext");

    internal EdgeTranslation(TranslationTarget output,HttpMessageHandler? handler)
    {
        target=output.Code switch {"zh-CN"=>"zh-Hans","zh-TW"=>"zh-Hant",_=>output.Code};
        handler??=new HttpClientHandler();
        if(handler is HttpClientHandler h){h.UseProxy=false;h.AllowAutoRedirect=false;h.UseCookies=false;}
        if(handler is SocketsHttpHandler s){s.UseProxy=false;s.AllowAutoRedirect=false;s.UseCookies=false;}
        http=new(handler){Timeout=TimeSpan.FromSeconds(20),MaxResponseContentBufferSize=1_000_000};
        // Edge may reject an empty User-Agent as an unsupported browser (HTTP 400).
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36 Edg/141.0.0.0 Tsuzuri");
    }

    internal async Task<string> Translate(string text,string source,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(string.IsNullOrWhiteSpace(text) || text.Length>8192)throw new InvalidDataException();
        string from=source=="auto"?"":$"from={Uri.EscapeDataString(source)}&";
        var uri=$"{Destination}?{from}to={Uri.EscapeDataString(target)}&isEnterpriseClient=false";
        using var body=new StringContent(JsonSerializer.Serialize(new[]{text}),Encoding.UTF8,"application/json");
        using var response=await http.PostAsync(uri,body,ct).ConfigureAwait(false);
        if(!response.IsSuccessStatusCode)
        {
            bool unsupported=response.StatusCode==HttpStatusCode.BadRequest &&
                Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Trim()=="Client Browser Version not supported";
            throw new EdgeHttpException(response.StatusCode,unsupported);
        }
        using var doc=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        var rows=doc.RootElement;
        if(rows.ValueKind!=JsonValueKind.Array || rows.GetArrayLength()!=1 || rows[0].ValueKind!=JsonValueKind.Object ||
           !rows[0].TryGetProperty("translations",out var results) || results.ValueKind!=JsonValueKind.Array || results.GetArrayLength()!=1 ||
           results[0].ValueKind!=JsonValueKind.Object || !results[0].TryGetProperty("text",out var value) || value.ValueKind!=JsonValueKind.String)
            throw new InvalidDataException();
        var result=value.GetString()!.Trim();
        if(result.Length is 0 or >8192)throw new InvalidDataException();
        return result;
    }

    public void Dispose()=>http.Dispose();
}

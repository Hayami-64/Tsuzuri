using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using LingoLayer;
using LingoLayer.Desktop;

internal static class MachineTranslationChecks
{
    const string Private="DO_NOT_SEND",Text="日本語のテスト";
    static void Check(bool ok,string reason)
    {
        if(!ok)throw new Exception("Edge translation: "+reason);
    }
    sealed class Mock(bool probe=false,int parallel=1) : HttpMessageHandler
    {
        readonly TaskCompletionSource ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls;
        internal CancellationTokenSource? CancelOnSend;
        internal HttpStatusCode Status=HttpStatusCode.OK;
        internal string Body=probe ? """[{"translations":[{"text":"你好","to":"zh-Hans"}]}]"""
                                   : """[{"translations":[{"text":"測試","to":"zh-Hant"}]}]""";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            int call=Interlocked.Increment(ref Calls);
            string languages=probe?"to=zh-Hans":"from=ja&to=zh-Hant";
            Check(request.Headers.UserAgent.Any(item=>item.Product?.Name=="Edg" && item.Product.Version!=null),"Edge client version required");
            Check(request.Method==HttpMethod.Post && request.RequestUri!.AbsoluteUri==
                $"https://edge.microsoft.com/translate/translatetext?{languages}&isEnterpriseClient=false","POST destination and languages");
            var content=request.Content!;
            Check(content.Headers.ContentType?.MediaType=="application/json","JSON content type");
            string headers=request.Headers.ToString()+content.Headers.ToString();
            Check(!new[]{"Cookie","Authorization","Token","Key",Private}.Any(s=>headers.Contains(s,StringComparison.OrdinalIgnoreCase)),"anonymous headers without context");
            using var doc=JsonDocument.Parse(await content.ReadAsStringAsync(token));
            Check(doc.RootElement.EnumerateArray().Single().GetString()==(probe?"Hello":Text),"current text only");
            CancelOnSend?.Cancel();
            if(CancelOnSend!=null)Check(token.IsCancellationRequested,"transport cancellation token");
            token.ThrowIfCancellationRequested();
            if(call==parallel)ready.TrySetResult();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5),token);
            if(Status!=HttpStatusCode.OK)return new(Status){ReasonPhrase=Private,Content=new StringContent(Status==HttpStatusCode.BadRequest?Body:Text)};
            return new(Status){Content=new StringContent(Body,System.Text.Encoding.UTF8,"text/plain")};
        }
    }
    internal static async Task Run()
    {
        var mock=new Mock(parallel:4);
        var target=TranslationTarget.FromCode("zh-TW");
        using var api=Translator.Edge(target,mock);
        Check(api.IsMachine && !api.IsGoogle && api.Profile=="edge:web" && mock.Calls==0,"offline initialization");
        var line=new Line(Private,1,Private,Private,Private,Text,"ja");
        var request=new Request(1,line,[line with {Text=Private}],[line with {Text=Private}],[Private],[Private]);
        var results=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>api.Translate(request,default)));
        Check(results.All(s=>s=="測試") && mock.Calls==4,"parallel translations");

        var probe=new Mock(probe:true);
        using var simplified=Translator.Edge(TranslationTarget.FromCode("zh-CN"),probe);
        await simplified.Probe(default);
        Check(probe.Calls==1,"single auto probe");

        foreach(var status in new[]{HttpStatusCode.NotFound,HttpStatusCode.TooManyRequests})
        {
            mock.Status=status;
            int before=mock.Calls;
            try {await api.Translate(request,default);throw new Exception("HTTP error accepted");}
            catch(HttpRequestException ex) when(ex.StatusCode==status)
            {
                string error=Translator.Error(ex);
                Check(error.Contains(((int)status).ToString()) && !error.Contains(Private) && !error.Contains(Text),"safe HTTP error");
                if(status==HttpStatusCode.NotFound)
                    Check(error.Contains("Edge") && !new[]{"密钥","模型","key","model"}.Any(s=>error.Contains(s,StringComparison.OrdinalIgnoreCase)),"Edge 404 guidance");
            }
            Check(mock.Calls==before+1,"no retry or fallback");
        }
        try {await api.Translate(request,new CancellationToken(true));throw new Exception("cancellation ignored");}
        catch(OperationCanceledException){}
        Check(mock.Calls==6,"cancelled request sent");

        var rejected=new Mock(probe:true){Status=HttpStatusCode.BadRequest};
        using var auto=new EdgeTranslation(TranslationTarget.Default,rejected);
        foreach(string body in new[]{"Client Browser Version not supported\r\n",Private})
        {
            rejected.Body=body;
            try {await auto.Translate("Hello","auto",default);throw new Exception("HTTP 400 accepted");}
            catch(HttpRequestException ex) when(ex.StatusCode==HttpStatusCode.BadRequest)
            {
                string error=Translator.Error(ex);
                Check(error.Contains("400") && error.Contains("客户端版本")== (body!=Private) && !error.Contains(Private),"safe Edge 400 diagnosis");
            }
        }
        Check(rejected.Calls==2,"bad request retried");

        var malformed=new Mock();
        using var edge=new EdgeTranslation(target,malformed);
        foreach(string body in new[]{"{","[]"})
        {
            malformed.Body=body;
            try {await edge.Translate(Text,"ja",default);throw new Exception("malformed response accepted");}
            catch(Exception ex) when(ex is JsonException or InvalidDataException){}
        }
        Check(malformed.Calls==2,"malformed response retried");
        using var cancel=new CancellationTokenSource();
        malformed.CancelOnSend=cancel;
        try {await edge.Translate(Text,"ja",cancel.Token);throw new Exception("in-flight cancellation ignored");}
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
        Check(malformed.Calls==3,"cancelled request retried");
        Console.WriteLine("Keyless Edge POST, isolation, concurrency, probe, errors and cancellation PASS");
    }
}

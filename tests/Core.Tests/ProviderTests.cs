using System.Net;
using System.Text.Json;
using LingoLayer;

public class ProviderTests
{
    [Theory]
    [InlineData("https://example.org", "https://example.org/v1/chat/completions")]
    [InlineData("https://example.org/compatible/v1/", "https://example.org/compatible/v1/chat/completions")]
    [InlineData("https://example.org/api/chat/completions", "https://example.org/api/chat/completions")]
    [InlineData("http://127.0.0.1:9000/v1", "http://127.0.0.1:9000/v1/chat/completions")]
    public void Route(string input,string expected) => Assert.Equal(expected,Provider.Endpoint(input).AbsoluteUri);

    [Theory,InlineData("http://example.org/v1"),InlineData("file:///a"),InlineData("https://me:pw@example.org"),InlineData("https://example.org/?key=123"),InlineData("")]
    public void Invalid(string input) => Assert.Throws<ArgumentException>(()=>Provider.Endpoint(input));

    sealed class Wire(Func<HttpRequestMessage,Task<string>> response) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage m,CancellationToken token) =>
            new(HttpStatusCode.OK){Content=new StringContent(await response(m))};
    }
    sealed class StreamWire(string end) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage m,CancellationToken ct)
        {
            using var body=JsonDocument.Parse(await m.Content!.ReadAsStringAsync(ct));
            Assert.True(body.RootElement.GetProperty("stream").GetBoolean());
            const string events=": ping\n\ndata: {\"choices\":[{\"delta\":{\"reasoning_content\":\"private\"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"早\"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"上好\"}}]}\n\n";
            return new(HttpStatusCode.OK){Content=new StringContent(events+end,System.Text.Encoding.UTF8,"text/event-stream")};
        }
    }
    [Fact] public async Task StreamingShowsPartialAndRejectsTruncation()
    {
        var input=new Request(1,new("a",1,"story","dialogue","","Morning"),[],[],[],[]);
        using var api=new Provider("http://localhost","","m",new StreamWire("data: [DONE]\n\n"));
        var shown=new List<string>();
        Assert.Equal("早上好",await api.Translate(input,default,true,shown.Add));
        Assert.Equal("早",shown[0]);
        using var broken=new Provider("http://localhost","","m",new StreamWire(""));
        await Assert.ThrowsAsync<InvalidDataException>(()=>broken.Translate(input,default,true));
    }

    [Fact] public async Task NonChineseTargetTranslatesHanAndKeepsProtectedValues()
    {
        var target=TranslationTarget.FromCode("en");
        var source=new Line("1",1,"story","subtitle","","前往 120m","zh");
        Assert.Null(LanguageRouter.Prepare(source,[]));
        var item=LanguageRouter.Prepare(source,[],target:target.SessionKey)!;
        Assert.Equal("前往 ⟦0⟧",item.Body);
        using var api=new Provider("http://localhost:1234","","test",new Wire(async req=>{
            using var body=JsonDocument.Parse(await req.Content!.ReadAsStringAsync());
            var prompt=body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
            Assert.Contains("英语（en）",prompt);
            Assert.DoesNotContain("简体中文",prompt);
            return """{"choices":[{"message":{"content":"Go ⟦0⟧"}}]}""";
        }),target);
        var result=await api.Translate(new(1,source with {Text=item.Body},[],[],[],item.Languages),default);
        Assert.Equal("Go 120m",LanguageRouter.Restore(item,result));
    }
    [Fact] public async Task CustomApiUsesSafeRequestAndExactRoute()
    {
        using var api=new Provider("https://example.org/gateway/v1", "test-only", "custom",new Wire(async req=>{
            Assert.Equal("Bearer test-only",req.Headers.Authorization!.ToString());
            if (req.Method==HttpMethod.Get){Assert.Equal("/gateway/v1/models",req.RequestUri!.AbsolutePath);return """{"data":[{"id":"custom"}]}""";}
            Assert.Equal("/gateway/v1/chat/completions",req.RequestUri!.AbsolutePath);
            var body=JsonDocument.Parse(await req.Content!.ReadAsStringAsync()).RootElement;
            Assert.Equal("custom",body.GetProperty("model").GetString());
            var data=JsonDocument.Parse(body.GetProperty("messages")[1].GetProperty("content").GetString()!).RootElement;
            Assert.Equal("go",data.GetProperty("SafeLine").GetProperty("Text").GetString());
            Assert.Single(data.GetProperty("Recent").EnumerateArray());
            return """{"choices":[{"finish_reason":"stop","message":{"content":"  出发  "}}]}""";
        }));
        Assert.Equal("custom",Assert.Single(await api.Models(default)));
        var line=new Line("a",1,"team","chat","P1","go");
        Assert.Equal("出发",await api.Translate(new(2,line,[],[line with{Text="ready"}],[],["en"]),default));
    }
    [Theory,InlineData("https://example.org"),InlineData("https://localhost.example.org")]
    public void NeverSendAnonymousRequestsOutsideLoopback(string address) =>
        Assert.Throws<ArgumentException>(()=>new Provider(address,"  ","m"));

    [Fact] public async Task DiscoveryWithoutModelFiltersUnsafeIdsAndDeduplicates()
    {
        using var api=new Provider("http://[::1]:8000", "", "",new Wire(req=>{
            Assert.Null(req.Headers.Authorization);
            Assert.Equal("http://[::1]:8000/v1/models",req.RequestUri!.AbsoluteUri);
            return Task.FromResult("""{"data":[{"id":"z"},{"id":"a"},{"id":"a"},{"id":"\nextra"},{"id":"bad\u202Etxt"},{"id":""}]}""");
        }));
        Assert.Equal(new[]{"a","z"},await api.Models(default));
    }

    [Fact] public async Task ProbeUsesOnlySyntheticTextAndNeverRetries()
    {
        int calls=0;
        using var api=new Provider("http://localhost:1234", "", "demo",new Wire(async req=>{
            calls++;
            var body=JsonDocument.Parse(await req.Content!.ReadAsStringAsync()).RootElement;
            Assert.Equal("ping",body.GetProperty("messages")[1].GetProperty("content").GetString());
            Assert.Equal("demo",body.GetProperty("model").GetString());
            return """{"choices":[]}""";
        }));
        await Assert.ThrowsAsync<InvalidDataException>(()=>api.Probe(default));
        Assert.Equal(1,calls);
    }

    [Fact] public void CachePartitionsByNormalizedRouteAndModelNotCredentials()
    {
        using var api=new Provider("https://A.example/gateway/v1/", "session-secret", "m");
        using var same=new Provider("https://a.example/gateway/v1/chat/completions", "different", " m ");
        using var other=new Provider("https://b.example/gateway/v1", "session-secret", "m");
        using var path=new Provider("https://a.example/v1", "session-secret", "m");
        using var model=new Provider("https://a.example/gateway/v1", "session-secret", "M");
        Assert.Equal("https://a.example/gateway/v1/chat/completions",api.Destination.AbsoluteUri);
        Assert.Equal("https://a.example/gateway/v1/models",api.ModelsDestination.AbsoluteUri);
        Assert.Equal(api.Profile,same.Profile);
        Assert.NotEqual(api.Profile,other.Profile);
        Assert.NotEqual(api.Profile,path.Profile);
        Assert.NotEqual(api.Profile,model.Profile);
        Assert.DoesNotContain("session-secret",api.Profile);
        Assert.DoesNotContain("gateway",api.Profile);
    }

    [Fact] public void PacingRespectsConcurrencyAndNeverReservesStaleWork()
    {
        var pace=new TranslationPace(30);
        var queue=new TranslationQueue();
        Request Row(int id)=>new(id,new(id.ToString(),1,"team","chat","P1","go"),[],[],[],[]);
        queue.Update([Row(1),Row(2)],["1","2"]);
        Assert.Equal(1,pace.Take(queue,0,TimeSpan.Zero)!.Epoch);
        Assert.Null(pace.Take(queue,1,TimeSpan.FromMilliseconds(1999)));
        queue.Update([Row(3)],["3"]);
        Assert.Null(pace.Take(queue,TranslationQueue.MaxConcurrent,TimeSpan.FromSeconds(2)));
        Assert.Equal(3,pace.Take(queue,1,TimeSpan.FromSeconds(2))!.Epoch);
        Assert.Null(pace.Take(queue,0,TimeSpan.FromSeconds(10)));
        for(int i=4;i<=51;i++)
        {
            queue.Update([Row(i)],[i.ToString()]);
            Assert.Equal(i,pace.Take(queue,0,TimeSpan.FromSeconds(10+(i-4)*2))!.Epoch);
        }
        queue.Update([Row(52)],["52"]);
        Assert.Equal(52,pace.Take(queue,0,TimeSpan.FromHours(1))!.Epoch);
        Assert.Equal(51,pace.Sent);
    }

    [Theory,InlineData(0),InlineData(-1),InlineData(601)]
    public void RejectInvalidRate(int rpm)=>Assert.Throws<ArgumentOutOfRangeException>(()=>new TranslationPace(rpm));

    [Theory,InlineData("length"),InlineData("content_filter")]
    public async Task RejectPartial(string stop)
    {
        using var api=new Provider("http://localhost:3000", "", "local",new Wire(req=>{
            Assert.Null(req.Headers.Authorization);
            return Task.FromResult(JsonSerializer.Serialize(new{choices=new[]{new{finish_reason=stop,message=new{content="bad"}}}}));
        }));
        await Assert.ThrowsAsync<InvalidDataException>(()=>api.Probe(default));
    }
}

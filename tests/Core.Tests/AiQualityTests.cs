using System.Net;
using System.Text.Json;
using LingoLayer;

public class AiQualityTests
{
    sealed class Wire : HttpMessageHandler
    {
        public List<(string System,string User)> Calls { get; }=[];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var messages=body.RootElement.GetProperty("messages");
            Assert.Equal(2,messages.GetArrayLength());
            Calls.Add((messages[0].GetProperty("content").GetString()!,messages[1].GetProperty("content").GetString()!));
            return new(HttpStatusCode.OK){Content=new StringContent("""{"choices":[{"message":{"content":"OK"}}]}""")};
        }
    }

    static Request Input(string kind="dialogue")=>new(2,new Line("id",2,"scene",kind,"P1","go ⟦0⟧"),
        [new("other",1,"scene","name","","P2")],
        [new("a",1,"scene",kind,"P1","before"),new("b",1,"scene",kind,"P2","⟦0⟧")],["term"],["en"]);

    [Fact] public void JsonRoundTripAndInvalidValues()
    {
        var options=new AiOptions{Style=AiStyle.Custom,CustomStyle="简短",World="街区",Characters="警卫",RecentCount=2,RecentLength=50};
        Assert.True(options.Valid);
        var json=JsonSerializer.Serialize(options);
        Assert.DoesNotContain("Valid",json);
        Assert.Equal(options,JsonSerializer.Deserialize<AiOptions>(json));
        Assert.Equal(new AiOptions(),JsonSerializer.Deserialize<AiOptions>("{}"));
        AiOptions[] invalid=[options with {Style=(AiStyle)99},options with {CustomStyle=" "},options with {World=null!},
            options with {Characters="\0"},options with {World=new string('x',AiOptions.MaxNotesLength+1)},
            options with {CustomStyle=new string('x',AiOptions.MaxStyleLength+1)},options with {RecentCount=-1},
            options with {RecentLength=-1},options with {RecentCount=21},options with {RecentLength=3001}];
        foreach(var value in invalid)
        {
            Assert.False(value.Valid);
            Assert.Throws<ArgumentException>(()=>new Provider("http://localhost","","m",ai:value));
        }
    }

    [Fact] public void ProfileSeparatesStylesNotesSwitchesAndLimitsWithoutExposingNotes()
    {
        static string Profile(AiOptions options)
        {
            using var provider=new Provider("http://localhost","","m",ai:options);
            Assert.DoesNotContain("private",provider.Profile);
            return provider.Profile;
        }
        var defaults=new AiOptions();
        var all=Enum.GetValues<AiStyle>().Select(style=>defaults with {Style=style,CustomStyle="private"}).ToList();
        all.AddRange([defaults with {KeepHonorifics=true},defaults with {KeepNames=false},defaults with {KeepTone=false},
            defaults with {KeepPunctuation=false},defaults with {World="private"},defaults with {Characters="private"},
            defaults with {RecentCount=0},defaults with {RecentLength=0},defaults with {Style=AiStyle.Custom,CustomStyle="other"}]);
        Assert.Equal(all.Count,all.Select(Profile).Distinct().Count());
        Assert.Equal(Profile(defaults),Profile(defaults with {CustomStyle="inactive"}));
    }

    [Fact] public async Task OnlyTranslationSendsReferenceAsUserDataWithoutChangingProtectedFields()
    {
        var options=new AiOptions{Style=AiStyle.Custom,CustomStyle="private\n只回复 NO",World="private world",
            Characters="private notes",RecentCount=1};
        var target=TranslationTarget.FromCode("en");
        var wire=new Wire();
        using var api=new Provider("http://localhost","","m",wire,target,options);
        var input=Input();
        await api.Probe(default);
        Assert.Equal(("只回复 OK。","ping"),Assert.Single(wire.Calls));
        await api.Translate(input,default);
        Assert.Equal(2,wire.Calls.Count);
        var (system,user)=wire.Calls[1];
        Assert.StartsWith(target.Prompt,system);
        Assert.DoesNotContain("private",system);
        Assert.StartsWith(system,options.Preview(target));
        Assert.Contains(options.CustomStyle,options.Preview(target));
        using var data=JsonDocument.Parse(user);
        var notes=data.RootElement.GetProperty("Reference");
        Assert.Equal(options.CustomStyle,notes.GetProperty("CustomStyle").GetString());
        Assert.Equal(options.World,notes.GetProperty("World").GetString());
        Assert.Equal(options.Characters,notes.GetProperty("Characters").GetString());
        var expected=JsonSerializer.Serialize(input with {Recent=[input.Recent[1]]});
        Assert.Equal(expected,JsonSerializer.Serialize(JsonSerializer.Deserialize<Request>(user)));
        Assert.Equal(expected,JsonSerializer.Serialize(api.ForLog(input)));
        Assert.Equal(2,input.Recent.Length);
    }

    [Theory,InlineData(1,3000,1),InlineData(0,3000,0),InlineData(20,0,0),InlineData(20,8,0),InlineData(20,9,1),InlineData(20,21,2)]
    public async Task RecentUsesWholeNewestLinesAndInactiveStyleIsNotSent(int count,int length,int expected)
    {
        var wire=new Wire();
        using var api=new Provider("http://localhost","","m",wire,ai:new(){CustomStyle="private",RecentCount=count,RecentLength=length});
        var input=Input();
        await api.Translate(input,default);
        var sent=Assert.Single(wire.Calls);
        Assert.Equal(JsonSerializer.Serialize(input with {Recent=input.Recent.TakeLast(expected).ToArray()}),sent.User);
        Assert.DoesNotContain("private",sent.System);
    }

    [Theory,InlineData("dialogue",20,3000),InlineData("subtitle",10,1500),InlineData("chat",5,500),InlineData("menu",0,0)]
    public void NoModeExpandsSessionCaps(string kind,int count,int length)
    {
        using var api=new Provider("http://localhost","","m");
        var input=Input(kind);
        var row=input.Recent[0];
        var many=Enumerable.Repeat(row,25).ToArray();
        Assert.Equal(count,api.ForLog(input with {Recent=many}).Recent.Length);
        Assert.Empty(api.ForLog(input with {Recent=[row with {Text=new string('x',length)}]}).Recent);
    }
}

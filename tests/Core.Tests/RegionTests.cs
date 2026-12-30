using LingoLayer;

public class RegionTests
{
    [Theory]
    [InlineData("မင်္ဂလာပါ", "my")]
    [InlineData("สวัสดี", "th")]
    [InlineData("مرحبا", "und-Arab")]
    [InlineData("Tiếng Việt", "und-Latn")]
    public void ScriptAndMixedDigits(string source,string script)
    {
        var p=LanguageRouter.Prepare(new("A",1,"1","subtitle","",source+" 123"),[])!;
        Assert.Contains(script,p.Languages);
        Assert.Equal(source+" 123",LanguageRouter.Restore(p,p.Body));
    }

    [Fact] public void SplitChatWithCombiningMarks()
    {
        var row=Assert.Single(new Tracker().Push([new("[A] မောင်: စောင့်ပါ",0,0,280,40,.95)],300));
        Assert.Equal("မောင်",row.Line.Speaker);
        Assert.Equal("စောင့်ပါ",row.Line.Text);
    }
}

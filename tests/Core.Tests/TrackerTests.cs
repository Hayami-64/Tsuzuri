using LingoLayer;
public class TrackerTests
{
    static Detection D(string s,int y=700)=>new(s,50,y,300,30,0.98);
    [Fact] public void OnlyCompletedLinesReachSession()
    {
        var t=new Tracker();
        Assert.Empty(t.Push([D("こん")],900));
        Assert.Empty(t.Push([D("こんにちは")],900));
        var a=Assert.Single(t.Push([D("こんにちは")],900));
        Assert.Equal("dialogue",a.Line.Kind);
        Assert.Empty(t.Push([D("こんばんは")],900));
        var b=Assert.Single(t.Push([D("こんばんは")],900));
        Assert.NotEqual(a.Line.Id,b.Line.Id);
    }
    [Fact] public void ToleranceUsesStableAnchorAndManualRefreshIsExact()
    {
        var t=new Tracker();
        Tracked[] Frame(string text,int threshold=10,bool force=false)=>t.Push([D(text)],900,threshold,force);
        const string initial="abcdefghij";
        Frame(initial);
        var anchor=Assert.Single(Frame(initial)).Line;
        Assert.Equal(anchor,Assert.Single(Frame("abXdefghij")).Line);
        Assert.Equal(anchor,Assert.Single(Frame("abcdeXfghij")).Line);
        Assert.Empty(Frame("abXYefghij"));
        var latest=Assert.Single(Frame("abXYefghij")).Line;
        Assert.NotEqual(anchor.Id,latest.Id);
        Assert.Equal("abXYefghiZ",Assert.Single(Frame("abXYefghiZ",force:true)).Line.Text);
        Assert.Empty(Frame("abXYefghij",0));
        Assert.Empty(Frame("abcdefghijk"));
        Assert.Empty(Frame("abcdefghij1"));
        Assert.Empty(Frame("abcdefghij2"));
    }
    [Fact] public void ChatScrollAndTask()
    {
        var t=new Tracker();
        var a=t.Push([D("[TEAM] Alex: wait",200),D("[TEAM] K: go",240),D("Reach 120m",100)],900);
        var b=t.Push([D("[TEAM] K: go",200),D("[TEAM] Amy: go",240),D("Reach 119m",100)],900);
        Assert.Equal("Alex",a[0].Line.Speaker);
        Assert.Equal("wait",a[0].Line.Text);
        Assert.True(a[0].Box.X>50);
        Assert.Equal(a[1].Line.Id,b[0].Line.Id);
        Assert.NotEqual(a[1].Line.Id,b[1].Line.Id);
        Assert.Equal(a[2].Line.Id,b[2].Line.Id);
        Assert.Equal("task",b[2].Line.Kind);
        Assert.Empty(t.Push([],900));
    }
}

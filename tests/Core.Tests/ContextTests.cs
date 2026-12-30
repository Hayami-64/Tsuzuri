using LingoLayer;

public class ContextTests
{
    static Line Row(int i, string kind="dialogue", string scope="scene") =>
        new(i.ToString(), 1, scope, kind, "", "line"+i);

    [Fact] public void ChoiceIsNotHistory()
    {
        var window = new ContextWindow(20,3000,_=>1);
        Line[] frame = [Row(1,"name"),Row(2),Row(3,"choice"),Row(4,"menu")];
        Assert.Equal(new[]{"1","2"},window.Related(frame[2],frame).Select(l=>l.Id));
        foreach(var row in frame) window.Remember(row);
        window.Remember(frame[1]);
        Assert.Equal("2", Assert.Single(window.Recent("scene")).Id);
        Assert.Empty(window.Related(frame[3],frame));
    }

    [Fact] public void MixedChannel()
    {
        var w = new ContextWindow(5,500,_=>10);
        w.Remember(Row(1,"chat","team") with {Text="Go B"});
        w.Remember(Row(2,"chat","team") with {Text="잠깐"});
        Assert.Equal(new[]{"Go B","잠깐"}, w.Recent("team").Select(l=>l.Text));
        Assert.Empty(w.Recent("all"));
        w.Reset();
        Assert.Empty(w.Recent("team"));
    }

    [Fact] public void CorrectionKeepsFirstPositionAndRechecksLengthBudget()
    {
        var w = new ContextWindow(3,6,l=>l.Text.Length);
        var first = Row(1) with {Text="a"};
        var middle = Row(2) with {Text="b"};
        var last = Row(3) with {Text="c"};
        w.Remember(first);
        w.Remember(middle);
        w.Remember(last);
        var corrected = middle with {Text="fixed"};
        Assert.Equal(new[]{first,last},w.Before(corrected));
        w.Remember(corrected);
        Assert.Equal(new[]{corrected,last},w.Recent("scene"));
        w.Remember(last with {Text="oversize"});
        Assert.Empty(w.Recent("scene"));
    }

    [Theory, InlineData(5,500,200,2), InlineData(5,500,1,5), InlineData(10,1500,1,10),
        InlineData(20,3000,1,20), InlineData(0,500,1,0), InlineData(5,0,1,0)]
    public void FirstLimitWins(int rounds,int budget,int cost,int left)
    {
        var w = new ContextWindow(rounds,budget,_=>cost);
        for(int i=0;i<=rounds;i++) w.Remember(Row(i));
        Assert.Equal(Enumerable.Range(rounds+1-left,left).Select(i=>i.ToString()),w.Recent("scene").Select(l=>l.Id));
    }
}

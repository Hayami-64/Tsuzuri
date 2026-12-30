using System.Text.Json;
using LingoLayer;

public sealed class ReviewTests : IDisposable
{
    readonly string root = Path.Combine(AppContext.BaseDirectory,Guid.NewGuid().ToString("N"));
    readonly TermStore db;
    readonly Session s;
    public ReviewTests() { db = new(root,"game"); s = new(db); }
    public void Dispose() { db.Dispose(); Directory.Delete(root,true); }
    static Line Row(string id,string text,string kind="button",string speaker="") => new(id,1,"panel",kind,speaker,text);

    [Fact] public void NewlyKnownAliasRemovedFromHistoryAndMixedText()
    {
        Assert.NotNull(s.Dispatch(Assert.Single(s.Begin([Row("a","help Alex","chat","Bo")]))));
        var r = Assert.Single(s.Begin([Row("b","让Alex先走 wait","chat","Alex")]));
        Assert.DoesNotContain("Alex",r.SafeLine.Text);
        Assert.DoesNotContain("Alex",JsonSerializer.Serialize(r.Recent));
    }

    [Fact] public void NoTranslationBodyNoCache()
    {
        var line = Row("a","Reach 120m");
        var r = Assert.Single(s.Begin([line]));
        Assert.Null(s.Accept(r.Epoch,"a",1,"⟦0⟧!"));
        s.Reset();
        Assert.Single(s.Begin([line]));
    }

    [Fact] public void NicknameDoesNotIdentifyLanguage() =>
        Assert.Null(LanguageRouter.Prepare(Row("a","@ユキ 手紙","chat"),[]));

    [Fact] public void DictionaryDisambiguatesHan()
    {
        db.Confirm("Rin","先輩","学长");
        var req = Assert.Single(s.Begin([Row("a","先輩","dialogue","Rin"),Row("b","先輩","dialogue","Sora")]));
        Assert.Equal("a",req.SafeLine.Id);
        Assert.Contains("先輩=学长",req.Terms);
    }

    [Fact] public void BackIsNotAlwaysNavigation()
    {
        var back = Row("a","Back","menu");
        var r = s.Begin([back,Row("b","Next","menu")])[0];
        s.Accept(r.Epoch,"a",1,"返回");
        Assert.Contains(s.Begin([back,Row("c","Chest","menu")]), q=>q.SafeLine.Id=="a");
    }

    [Fact] public void ConcurrentButtonsShareOneTranslation()
    {
        var a = Row("a","Load 1"); var b = Row("b","Load 2");
        var r = Assert.Single(s.Begin([a,b]));
        Assert.Empty(s.Begin([b,a]));
        s.Accept(r.Epoch,"a",1,"读取 ⟦0⟧");
        Assert.Equal("读取 1",s.Visible["a"]);
        Assert.Equal("读取 2",s.Visible["b"]);
    }
}

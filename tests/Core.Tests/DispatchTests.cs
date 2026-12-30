using LingoLayer;

public class DispatchTests
{
    [Fact] public void DropObsoleteAndLimitConcurrentCalls()
    {
        var queue = new TranslationQueue();
        Request Make(long ticket, string id) => new(ticket,new(id,1,"team","chat","P1","wait"),[],[],[],[]);
        queue.Update([Make(1,"a"),Make(2,"b"),Make(3,"c")],["a","b","c"]);
        Assert.Equal(new long[]{1,2},queue.Take(2).Select(r=>r.Epoch));
        Assert.Empty(queue.Take(4));
        queue.Update([Make(4,"d")],["b","d"]);
        Assert.Equal(4,Assert.Single(queue.Take(1)).Epoch);
        Assert.Empty(queue.Take(0));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("toolbar")]
    [InlineData("button")]
    public void NewestRevisionWinsAndOrdinaryTextIsTranslated(string kind)
    {
        var queue = new TranslationQueue();
        var item = new Request(1,new("row",1,"hud","task","","Reach"),[],[],[],[]);
        queue.Update([item],["row"]);
        queue.Update([item with {Epoch=2},item with {Epoch=3, SafeLine=item.SafeLine with { Id="x",Kind=kind}}],["row","x"]);
        Assert.Equal(new long[]{2,3},queue.Take(0).Select(r=>r.Epoch));
        queue.Update([item],["row"]);
        queue.Clear();
        Assert.Empty(queue.Take(0));
    }
}

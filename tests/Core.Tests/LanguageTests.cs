using LingoLayer;

public class LanguageTests
{
    static Prepared? Route(string text, string? hint=null, string id="test") =>
        LanguageRouter.Prepare(new Line(id, 1, "room", "chat", "", text, hint), ["Alex"]);

    [Fact] public void MixedFrame()
    {
        Prepared?[] items = [Route("行こう", id:"jp"), Route("Reach B", id:"task"),
            Route("기다려", id:"kr"), Route("设置")];
        Assert.Equal(new[]{"jp","task","kr"}, items.OfType<Prepared>().Select(p=>p.Id));
    }

    [Fact] public void AmbiguousHan()
    {
        Assert.Null(Route("手紙"));
        Assert.NotNull(Route("手紙", "ja"));
        Assert.Contains("手紙", Route("手紙を読む")!.Body);
    }

    [Fact] public void BadPlaceholder()
    {
        var item = Route("先别动，@Alex wait 5s 빨리")!;
        Assert.DoesNotContain("Alex", item.Body);
        Assert.Equal("先别动，@Alex 等 5s 快", LanguageRouter.Restore(item, "⟦0⟧，⟦1⟧ 等 ⟦2⟧ 快"));
        foreach(var bad in new[]{"⟦0⟧", "⟦0⟧⟦0⟧⟦1⟧⟦2⟧", "⟦1⟧⟦0⟧⟦2⟧", "⟦0⟧⟦1⟧⟦2⟧⟦3⟧"})
            Assert.Null(LanguageRouter.Restore(item,bad));
        Assert.DoesNotContain("Alex", Route("go Alex now")!.Body);
        Assert.Null(Route("https://example.org/one"));
        Assert.Null(Route("[F] 80%"));
    }

    [Theory, InlineData("¡Atrás!"), InlineData("Équipe"), InlineData("Đợi tôi"), InlineData("Назад"),
     InlineData("รอฉัน"), InlineData("انتظر 5s"), InlineData("पीछे")]
    public void OpenLanguageSet(string text)
    {
        var item = Route(text)!;
        Assert.NotNull(item);
        Assert.DoesNotContain("en", item.Languages);
        Assert.Equal(text, LanguageRouter.Restore(item,item.Body));
    }
}

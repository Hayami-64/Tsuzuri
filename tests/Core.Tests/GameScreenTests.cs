using LingoLayer;

public class GameScreenTests
{
    static Detection At(string text,int y=720) => new(text,190,y,640,32,.97);

    [Fact] public void ToolbarNeverEntersConversation()
    {
        var t=new Tracker();
        Detection[] frame=[At("「明日はどこへ？"),At("Q.SAVEQ.LOADAUTOSKIPCONFIG",903),At("HideW.",905), At("QLOAD",903),At("□",23)];
        t.Push(frame,955);
        var result=t.Push(frame,955);
        Assert.Equal(new[]{"dialogue","toolbar","button","button"},result.Select(r=>r.Line.Kind));
        Assert.Equal("快读",GameText.Local(result[3].Line.Text));
        Assert.Null(GameText.Local(result[1].Line.Text));
        Assert.Equal("隐藏",GameText.Local(result[2].Line.Text));
    }
    [Fact] public void ScopeFiltersAndNormalizedArea()
    {
        var t=new Tracker();
        Detection[] frame=[At("Reach 120m",60),At("[TEAM] Lee: hello",160),At("Good night!"),At("SAVE",920)];
        t.Push(frame,955);
        var rows=t.Push(frame,955);
        Assert.Equal("Good night!",Assert.Single(GameText.Select(rows,1)).Line.Text);
        Assert.Equal("hello",Assert.Single(GameText.Select(rows,2)).Line.Text);
        var crop=new ScanArea(.10,.65,.90,.85);
        Assert.True(crop.Contains(frame[2],1280,955));
        Assert.False(crop.Contains(frame[3],1280,955));
        Assert.True(crop.Contains(new("s",400,1400,1200,64,.98),2560,1910));
        Assert.Equal(4,GameText.Select(rows,0).Length);
    }
    [Fact] public void AlreadyTranslatedButtonsAreNotDialogue()
    {
        var tracker=new Tracker();
        Detection[] frame=[At("またね"),At("读取",910),At("保存",910)];
        tracker.Push(frame,955);
        var rows=tracker.Push(frame,955);
        Assert.Equal("またね", Assert.Single(GameText.Select(rows,1)).Line.Text);
        Assert.Null(GameText.Local("读取"));
    }
    [Fact] public void LexiconDoesNotMistakeDialogueForCommands()
    {
        Assert.Null(GameText.Local("Please save me!"));
        Assert.Equal("快存",GameText.Local("Q. SAVE"));
        Assert.Equal("自动",GameText.Local("AUTO"));
        Assert.Equal("跳过",GameText.Local("▶▶SKIP"));
        Assert.Equal("设置",GameText.Local("CONFIG"));
        Assert.False(GameText.IsButton("Wait"));
    }
}

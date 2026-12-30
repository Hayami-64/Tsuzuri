using LingoLayer;
using System.Text.Json;

public sealed class ReplayTests : IDisposable
{
    readonly string root = Path.Combine(AppContext.BaseDirectory,Guid.NewGuid().ToString("N"));
    readonly TermStore db;
    readonly Session session;
    public ReplayTests() { db = new(root,"demo"); session = new(db); }
    public void Dispose() { db.Dispose(); Directory.Delete(root,true); }

    [Fact]
    public void SharedTemplateCannotRebindOldOwnerAfterTwoRevisions()
    {
        Line Button(string id,int value)=>new(id,value,"ui","button","",$"Load {value}");
        var b=Button("b",2);
        var first=session.Dispatch(Assert.Single(session.Begin([Button("a",1),b])))!;
        Assert.Single(session.Begin([Button("a",3),b]));
        Assert.Single(session.Begin([Button("a",4),b]));
        session.Accept(first.Epoch,"a",1,"旧 ⟦0⟧");
        Assert.False(session.Visible.ContainsKey("a"));
        Assert.Equal("旧 2",session.Visible["b"]);
    }

    [Fact]
    public void InterruptedLockRequeuesOnlyWaitingWorkAfterValidation()
    {
        var a=Block(1,"Arrival");var b=Block(1,"Departure","2:1:");
        var pair=session.Begin([a,b]);var sent=session.Dispatch(pair[0])!;
        var q=new TranslationQueue();q.Update([pair[1]],[b.Id]);q.CancelWaiting(session);
        Assert.Null(session.Dispatch(pair[1]));
        var replacement=Assert.Single(session.Begin([a,b]));
        Assert.Equal(b.Id,replacement.SafeLine.Id);
        Assert.NotEqual(pair[1].Epoch,replacement.Epoch);
        Assert.Equal("到达",session.Accept(sent.Epoch,a.Id,1,"到达"));
        Assert.Equal(1,session.HistoryCount);
    }

    static Line Chat(string id,string name,string msg) => new(id,1,"team","chat",name,msg);
    static Line Block(long revision,string text,string prefix="1:1:") =>
        new(prefix+"block",revision,prefix+"subtitle","subtitle","",text);
    Request Send(Line line,bool force=false) =>
        Assert.IsType<Request>(session.Dispatch(Assert.Single(session.Begin([line],force))));

    [Theory]
    [InlineData("Wait 5s {target}","Wait 6s {target}")]
    [InlineData("Wait 5s {target}","Wait 5m {target}")]
    [InlineData("Wait 5s {target}","Wait 5s {other}")]
    [InlineData("Go now","Do not go now")]
    [InlineData("[A] Continue","[B] Continue")]
    public void A05DistinctRevisionsSurviveEvenWhenMaskedBodiesMatch(string before,string after)
    {
        var first = Send(Block(1,before));
        var second = Send(Block(2,after));
        Assert.Equal(first.SafeLine,Assert.Single(second.Recent));
        Assert.Equal(2,session.HistoryCount);
        Assert.Null(session.Preview(first,first.SafeLine.Text));
        Assert.Equal(after,session.Accept(second.Epoch,second.SafeLine.Id,2,second.SafeLine.Text));
    }

    [Theory]
    [InlineData("等待 ⟦0⟧")]
    [InlineData("等待 ⟦0⟧ ⟦1⟧ ⟦1⟧")]
    [InlineData("等待 ⟦1⟧ ⟦0⟧")]
    [InlineData("等待 ⟦0⟧ ⟦1⟧ ⟦")]
    public void A05InvalidMarkersCannotPreviewOrCommit(string invalid)
    {
        var row = Block(1,"Wait 5s {target}");
        var r = Send(row);
        Assert.Equal("等待 5s {target}",session.Preview(r,"等待 ⟦0⟧ ⟦1⟧"));
        Assert.Null(session.Preview(r,invalid));
        Assert.Null(session.Accept(r.Epoch,row.Id,1,invalid,out var outcome));
        Assert.Equal("invalid_markers",outcome);
        Assert.Empty(session.Visible);
        Assert.Empty(session.Begin([row]));
    }

    [Fact] public void A05SpeakerChangeKeepsBothUtterances()
    {
        var first = new Line("line",1,"story","dialogue","Rin","Wait");
        Send(first);
        var second = Send(first with {Revision=2,Speaker="Kai"});
        Assert.Equal(first,Assert.Single(second.Recent));
        Assert.Equal("Kai",second.SafeLine.Speaker);
    }

    [Fact] public void DrawnZonesShareTwentyAcrossKindsAndRestartEmpty()
    {
        var kinds=new[]{"subtitle","chat","dialogue","task"};
        Request? latest=null;
        for(int i=1;i<=24;i++)
        {
            string kind=kinds[i%kinds.Length];
            latest=Send(Block(i,"Sample text "+(char)('A'+i)) with {Scope="1:1:"+kind,Kind=kind});
        }
        Assert.Equal(20,session.HistoryCount);
        Assert.Equal(Enumerable.Range(4,20).Select(i=>(long)i),latest!.Recent.Select(l=>l.Revision));
        using var api=new Provider("http://localhost","","m");
        Assert.Equal(20,api.ForLog(latest).Recent.Length);
        using var restricted=new Provider("http://localhost","","m",ai:new(){RecentCount=0});
        Assert.Empty(restricted.ForLog(latest).Recent);
        Assert.Equal(20,session.HistoryCount);
        Assert.Equal(0,new Session(db).HistoryCount);
        Assert.Empty(Send(Block(1,"Other region","11:2:")).Recent);
    }

    [Fact] public void ClearZoneDropsOnlyItsPendingRequestsAndPreservesOtherHistory()
    {
        var a=Block(1,"First message");var b=Block(1,"Second message","11:1:");
        var pair=session.Begin([a,b]);
        var left=session.Dispatch(pair[0])!;var right=session.Dispatch(pair[1])!;
        Assert.Equal(1,session.ClearZoneHistory(1));
        Assert.Equal(1,session.HistoryCount);
        Assert.Null(session.Preview(left,"旧"));
        Assert.Null(session.Accept(left.Epoch,a.Id,1,"旧"));
        Assert.Equal("右",session.Accept(right.Epoch,b.Id,1,"右"));
        Assert.Empty(session.Begin([a,b]));
        var next=session.Begin([a with{Revision=2,Text="Fresh start"},b with{Revision=2,Text="Another message"}]);
        Assert.Empty(next[0].Recent);Assert.Single(next[1].Recent);
        var q=new TranslationQueue();q.Update(next,[a.Id,b.Id]);
        session.ClearZoneHistory(1);Assert.Single(q.RemoveZone(1));
        Assert.Null(session.Dispatch(next[0]));
        Assert.Equal(b.Id,Assert.Single(q.Take(0)).SafeLine.Id);
        Assert.Single(session.Dispatch(next[1])!.Recent);
    }

    [Fact] public void A06RedrawRetiresOnlyTheOldRegionAndKeepsOtherResults()
    {
        var left = Block(1,"Wait");
        var right = Block(1,"Wait","2:10:");
        var both = session.Begin([left,right]);
        var a = session.Dispatch(both[0])!;
        var b = session.Dispatch(both[1])!;
        Assert.Empty(b.Recent);
        Assert.Equal(2,session.HistoryCount);
        session.RetireScopes(scope=>scope.StartsWith("1:1:",StringComparison.Ordinal));
        Assert.Equal(1,session.HistoryCount);
        var redrawn = Block(1,"Wait","1:11:");
        var c = session.Dispatch(Assert.Single(session.Begin([redrawn,right])))!;
        Assert.Empty(c.Recent);
        Assert.Equal("左",session.Accept(c.Epoch,redrawn.Id,1,"左"));
        Assert.Equal("右",session.Accept(b.Epoch,right.Id,1,"右"));
        Assert.Null(session.Preview(a,"过期"));
        Assert.Null(session.Accept(a.Epoch,left.Id,1,"过期"));
        Assert.Equal("右",session.Visible[right.Id]);
        Assert.Equal("左",session.Visible[redrawn.Id]);
        Assert.Empty(session.Begin([]));
        Assert.Equal(2,session.HistoryCount);
        session.RetireScopes(scope=>scope==redrawn.Scope);
        Assert.Equal(1,session.HistoryCount);
        Assert.Equal(b.SafeLine,Assert.Single(Send(right with {Revision=2}).Recent));
    }

    [Fact] public void A06FixedTemplateCannotCarryAnOldTicketAcrossScopesOrRevisions()
    {
        var left = new Line("left",1,"left-scope","button","","Load 1");
        var right = left with {Id="right",Scope="right-scope"};
        var requests = session.Begin([left,right]);
        Assert.Equal(2,requests.Length);
        var old = session.Dispatch(requests[0])!;
        var other = session.Dispatch(requests[1])!;
        var updated = left with {Revision=2,Text="Load 2"};
        var latest = Assert.Single(session.Begin([updated,right]));
        Assert.Null(session.Accept(old.Epoch,left.Id,1,"旧 ⟦0⟧"));
        Assert.Equal("右 1",session.Accept(other.Epoch,right.Id,1,"右 ⟦0⟧"));
        Assert.Equal("左 2",session.Accept(latest.Epoch,left.Id,2,"左 ⟦0⟧"));
        Assert.Equal(0,session.HistoryCount);
    }

    [Fact] public void A07LatestOccurrenceOnlyEvenAfterLeavingAndReentering()
    {
        var a = Send(Block(1,"Arrival"));
        var b = Send(Block(2,"Departure"));
        var latest = Send(Block(3,"Arrival"));
        Assert.Equal(new[]{a.SafeLine,b.SafeLine},latest.Recent);
        Assert.Null(session.Preview(a,"旧"));
        Assert.Null(session.Preview(b,"旧"));
        Assert.Equal("新",session.Preview(latest,"新"));
        Assert.Equal("新",session.Accept(latest.Epoch,latest.SafeLine.Id,3,"新"));
        Assert.Null(session.Accept(a.Epoch,a.SafeLine.Id,1,"旧"));
        Assert.Equal("新",session.Visible[a.SafeLine.Id]);
        Assert.Empty(session.Begin([]));
        var repeat = Send(Block(4,"Arrival"));
        Assert.Equal(new[]{a.SafeLine,b.SafeLine,latest.SafeLine},repeat.Recent);
    }

    [Fact] public void A08OnlyDispatchedRefreshCorrectsTheOriginalHistoryPosition()
    {
        var original = Block(1,"Meet at gate 5");
        var other = original with {Id="other",Text="Meanwhile"};
        var initial = session.Begin([original,other]);
        var first = session.Dispatch(initial[0])!;
        session.Dispatch(initial[1]);
        var corrected = original with {Text="Meet at lake 5"};
        var refresh = session.Begin([corrected,other],force:true);
        Assert.NotEqual(first.Epoch,refresh[0].Epoch);
        Assert.Null(session.Preview(first,"旧 ⟦0⟧"));
        Assert.Null(session.Accept(first.Epoch,original.Id,1,"旧 ⟦0⟧"));
        Assert.Equal(first.SafeLine,Assert.Single(refresh[1].Recent));
        Assert.Null(session.Preview(refresh[0],"早 ⟦0⟧"));
        var updated = session.Dispatch(refresh[0])!;
        Assert.Null(session.Dispatch(refresh[0]));
        Assert.Equal(other,Assert.Single(updated.Recent));
        Assert.Equal("Meet at lake ⟦0⟧",updated.SafeLine.Text);
        Assert.Equal(updated.SafeLine,Assert.Single(session.Dispatch(refresh[1])!.Recent));
        Assert.Equal(2,session.HistoryCount);
        Assert.Equal("湖 5",session.Accept(updated.Epoch,original.Id,1,"湖 ⟦0⟧"));
        Assert.Equal(new[]{updated.SafeLine,other},Send(Block(2,"Next")).Recent);
    }

    [Fact] public void A08ClearDoesNotResendRowsWhenNeighboursOrAliasesChange()
    {
        var speaker = new Line("story",1,"scene","dialogue","Rin","Wait");
        var chat = Chat("a","Bo","Help Alex");
        var initial = session.Begin([speaker,chat]);
        var sent = session.Dispatch(initial[0])!;
        Assert.Equal("等",session.Preview(sent,"等"));
        session.ClearHistory();
        Assert.Null(session.Preview(sent,"迟到"));
        Assert.Null(session.Dispatch(initial[1]));
        var answer = speaker with {Id="answer",Speaker="Kai"};
        var next = session.Begin([speaker,chat,answer,Chat("b","Alex","Help Bo")]);
        Assert.Equal(new[]{"answer","b"},next.Select(r=>r.SafeLine.Id));
        Assert.Empty(session.Dispatch(next[0])!.Recent);
        var masked = session.Dispatch(next[1])!;
        Assert.Empty(masked.Recent);
        Assert.DoesNotContain("Bo",JsonSerializer.Serialize(masked));
        Assert.DoesNotContain("Alex",JsonSerializer.Serialize(masked));
        session.Reset();
        Assert.Null(session.Preview(masked,"帮助 ⟦0⟧"));
        Assert.Null(session.Accept(masked.Epoch,"b",1,"帮助 ⟦0⟧"));
        Assert.Empty(session.Visible);
        Assert.Empty(Send(speaker).Recent);
    }

    [Fact] public void A08AliasDiscoveryReplacesQueuedTextAndRedactsDispatchedHistory()
    {
        var sent = Chat("a","Bo","Help Alex");
        var waiting = Chat("b","Bo","Follow Alex");
        var before = session.Begin([sent,waiting]);
        session.Dispatch(before[0]);
        var after = session.Begin([sent,waiting,Chat("c","Alex","Wait")]);
        Assert.Null(session.Dispatch(before[1]));
        Assert.Equal(new[]{"b","c"},after.Select(r=>r.SafeLine.Id));
        foreach (var request in after)
        {
            var dispatched = session.Dispatch(request)!;
            Assert.DoesNotContain("Alex",JsonSerializer.Serialize(dispatched));
            Assert.DoesNotContain("Bo",JsonSerializer.Serialize(dispatched));
        }
        Assert.Equal(3,session.HistoryCount);
    }

    [Fact] public void QueuedChatUsesNamesLearnedAfterItLeftTheScreen()
    {
        var queue = new TranslationQueue(session);
        var initial = session.Begin([Chat("a","Bo","Alex"),Chat("b","Bo","Help Alex")]);
        queue.Update(initial,["a","b"]);
        queue.Update(session.Begin([Chat("c","Alex","Wait")]),["c"]);
        var work = queue.Take(0);
        Assert.Equal(3,work.Length);
        Assert.Null(session.Dispatch(work[0]));
        Assert.Null(session.Dispatch(work[0]));
        var message = Assert.IsType<Request>(session.Dispatch(work[1]));
        Assert.DoesNotContain("Alex",JsonSerializer.Serialize(message));
        Assert.Equal("帮助 Alex",LanguageRouter.Restore(session.PrepareHistory(message)!,"帮助 ⟦0⟧"));
        Assert.DoesNotContain("Alex",JsonSerializer.Serialize(session.Dispatch(work[2])));
    }

    [Fact] public void ConfirmedBacklogRespectsScopeRetirementAndGoogleHistoryIsolation()
    {
        var queue = new TranslationQueue(session);
        var left = Block(1,"Open gate 42");
        var right = Block(1,"Wait here 17","2:1:");
        var pair = session.Begin([left,right]);
        queue.Update(pair,[left.Id,right.Id]);
        queue.Update(session.Begin([]),[]);
        session.RetireScopes(scope=>scope.StartsWith("1:1:",StringComparison.Ordinal));
        queue.Update([],[]);
        Assert.Null(session.Dispatch(pair[0]));
        var request = Assert.IsType<Request>(session.Dispatch(Assert.Single(queue.Take(0)),includeContext:false));
        Assert.Equal(0,session.HistoryCount);
        Assert.Equal("等待 17",LanguageRouter.Restore(session.PrepareHistory(request)!,"等待 ⟦0⟧"));
        Assert.Null(session.Accept(request.Epoch,right.Id,1,"等待 ⟦0⟧"));
        Assert.Empty(session.Visible);
    }

    [Fact] public void A09HeldAndReplacedCandidatesDoNotSpendBudgetOrEnterHistory()
    {
        var queue = new TranslationQueue();
        var pace = new TranslationPace(1);
        var row = Block(1,"First");
        var first = Send(row);
        var skipped = Assert.Single(session.Begin([Block(2,"Skipped")]));
        queue.Update([skipped],[row.Id]);
        queue.HeldIds = new HashSet<string>{row.Id};
        Assert.Null(pace.Take(queue,0,TimeSpan.Zero));
        var next = Block(3,"Next");
        queue.Update(session.Begin([next]),[row.Id]);
        queue.HeldIds = null;
        Assert.Null(session.Dispatch(skipped));
        Assert.Null(pace.Take(queue,TranslationQueue.MaxConcurrent,TimeSpan.Zero));
        Assert.Equal(0,pace.Sent);
        var released = session.Dispatch(pace.Take(queue,1,TimeSpan.Zero)!)!;
        Assert.Equal(first.SafeLine,Assert.Single(released.Recent));
        Assert.Equal(next,released.SafeLine);
        session.End(released.Epoch);
        Assert.Empty(session.Begin([next]));
        Assert.Null(session.Preview(released,"迟到"));
        Assert.Null(session.Accept(released.Epoch,row.Id,3,"迟到"));
        queue.Update(session.Begin([next],force:true),[row.Id]);
        Assert.Null(pace.Take(queue,0,TimeSpan.FromSeconds(59)));
        Assert.NotNull(session.Dispatch(pace.Take(queue,0,TimeSpan.FromMinutes(1))!));
        Assert.Equal(2,session.HistoryCount);
        Assert.Equal(2,pace.Sent);
    }

    [Fact] public void A09RepeatedFailuresAndManualRefreshStillRespectPacingPastFiftyCalls()
    {
        var queue = new TranslationQueue();
        var pace = new TranslationPace(1);
        var row = Block(1,"Wait");
        for (int i=0; i<60; i++)
        {
            queue.Update(session.Begin([row],force:true),[row.Id]);
            var sent = session.Dispatch(pace.Take(queue,0,TimeSpan.FromMinutes(i))!)!;
            session.End(sent.Epoch); // desktop finally, including timeout and cancellation
            Assert.Empty(session.Begin([row]));
            Assert.Null(session.Dispatch(sent));
        }
        queue.Update(session.Begin([row with {Text="Corrected"}],force:true),[row.Id]);
        Assert.Null(pace.Take(queue,0,TimeSpan.FromSeconds(3599)));
        Assert.Equal(60,pace.Sent);
        Assert.Equal(1,session.HistoryCount);
        var next = Assert.Single(session.Begin([Block(2,"Next")]));
        Assert.Equal(row,Assert.Single(next.Recent));
    }

    [Fact] public void SameTextAfterReset()
    {
        var chat = Chat("m","A","wait");
        var first = Assert.Single(session.Begin([chat]));
        session.Reset();
        var next = Assert.Single(session.Begin([chat]));
        Assert.Empty(next.Recent);
        Assert.Null(session.Accept(first.Epoch,"m",1,"过期"));
        Assert.Equal("等等",session.Accept(next.Epoch,"m",1,"等等"));
    }

    [Fact] public void ClearHistoryKeepsDisplayAndMasksButRetiresOldWork()
    {
        var shown=Chat("a","Alex","wait");
        var old=Chat("b","Bo","go");
        var waiting=Chat("c","Bo","wait");
        var requests=session.Begin([shown,old,waiting]);
        var a=session.Dispatch(requests[0])!;
        var b=session.Dispatch(requests[1])!;
        Assert.Equal("等等",session.Accept(a.Epoch,"a",1,"等等"));
        Assert.Equal(2,session.HistoryCount);
        session.ClearHistory();
        Assert.Equal(0,session.HistoryCount);
        Assert.Equal("等等",session.Visible["a"]);
        Assert.Null(session.Preview(b,"旧"));
        Assert.Null(session.Accept(b.Epoch,"b",1,"旧"));
        Assert.Null(session.Dispatch(requests[2]));
        Assert.Empty(session.Begin([shown,old,waiting]));
        var next=session.Dispatch(Assert.Single(session.Begin([Chat("d","Bo","help Alex")])));
        Assert.NotNull(next);
        Assert.Empty(next.Recent);
        Assert.DoesNotContain("Alex",next.SafeLine.Text);
    }

    [Fact] public void OutOfOrder()
    {
        var a = Chat("a","Alex","rush"); var b = Chat("b","Yuki","rush");
        var both = session.Begin([a,b]);
        Assert.Equal(2,both.Length);
        foreach(var request in both)Assert.NotNull(session.Dispatch(request));
        Assert.Empty(session.Begin([a,b]));
        Assert.Equal("冲",session.Accept(both[1].Epoch,"b",1,"冲"));
        var c = Assert.Single(session.Begin([b,Chat("c","Sam","@Alex wait Yuki")]));
        Assert.Equal("冲",session.Visible["b"]);
        Assert.Null(session.Accept(both[0].Epoch,"a",1,"冲啊"));
        Assert.Equal(new[]{"a","b"}, c.Recent.Select(x=>x.Id));
        var json = JsonSerializer.Serialize(c);
        foreach(var alias in new[]{"Alex","Yuki","Sam"}) Assert.DoesNotContain(alias,json);
        Assert.Null(session.Accept(c.Epoch,"c",1,"丢失标记"));
        Assert.False(session.Visible.ContainsKey("c"));
    }

    [Fact] public void AllScenes()
    {
        var task = new Line("t",1,"hud","task","","Reach 120m");
        var talk = new Line("d",1,"story","dialogue","Rin","先輩、待って");
        var choice = new Line("c",1,"story","choice","","待つ");
        var menu = new Line("m",1,"ui","menu","","设置");
        db.Confirm("Rin","先輩","学长");
        var req = session.Begin([task,talk,choice,menu,Chat("p","Alex","가자")]);
        Assert.Equal(4,req.Length);
        Assert.Equal("d",Assert.Single(req[2].Related).Id);
        Assert.Contains("先輩=学长",req[1].Terms);
        Assert.Empty(req[3].Related);
        Assert.Empty(session.Begin([task with {Text="Reach 119m"}]));
        Assert.Equal("前往 119m",session.Accept(req[0].Epoch,"t",1,"前往 ⟦0⟧"));
        Assert.Empty(session.Begin([task with {Text="Reach 118m"}]));
        Assert.Equal("前往 118m",session.Visible["t"]);
        Assert.Empty(session.Begin([]));
        Assert.Empty(session.Visible);
    }

    [Fact] public void FixedCacheSeparatesLanguagesAndTermChanges()
    {
        var menu = new Line("m",1,"ui","menu","","Gift","en");
        var req = Assert.Single(session.Begin([menu]));
        Assert.Equal("礼物",session.Accept(req.Epoch,"m",1,"礼物"));
        session.Reset();
        Assert.Empty(session.Begin([menu]));
        Assert.Equal("礼物",session.Visible["m"]);
        var german = Assert.Single(session.Begin([menu with{Hint="de",Revision=2}]));
        db.Confirm("","Gift","毒物");
        Assert.Null(session.Accept(german.Epoch,"m",2,"旧译"));
        Assert.Single(session.Begin([menu]));
    }
}

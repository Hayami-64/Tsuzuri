using System.Text;
using LingoLayer;

public sealed class StoreTests : IDisposable
{
    readonly string root = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root,true); }

    [Fact] public void Reopen()
    {
        using(var db = new TermStore(root,"A"))
        {
            db.Confirm("","先輩","学长");
            db.Confirm("Rin","先輩","前辈");
            Assert.True(db.Put(new Line("a",1,"ui","menu","","Load"),"k","读档"));
        }
        using var again = new TermStore(root,"A");
        Assert.Equal("学长",again.Lookup("Yuki","先輩"));
        Assert.Equal("前辈",again.Lookup("Rin","先輩"));
        Assert.Equal("读档",again.Get("k"));
        using var other = new TermStore(root,"B");
        Assert.Null(other.Lookup("Rin","先輩"));
        Assert.Null(other.Get("k"));
        again.Confirm("","先輩","学姐");
        Assert.Null(again.Get("k"));
    }

    [Fact] public void RefreshBypassesCacheAndRejectsStaleReplies()
    {
        using var db=new TermStore(root,"test");
        var session=new Session(db);
        Line[] frame=[new("a",1,"ui","menu","","Load")];
        var initial=Assert.Single(session.Begin(frame));
        Assert.Equal("读取",session.Accept(initial.Epoch,"a",1,"读取"));
        Assert.Empty(session.Begin(frame));
        var old=Assert.Single(session.Begin(frame,force:true));
        var fresh=Assert.Single(session.Begin(frame,force:true));
        Assert.Null(session.Accept(old.Epoch,"a",1,"过期"));
        Assert.Equal("读档",session.Accept(fresh.Epoch,"a",1,"读档"));
    }

    [Fact] public void PrivateKindsNeverReachDisk()
    {
        const string secret = "PRIVATE_原文_4321";
        void Check()
        {
            foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories))
            {
                using var input = File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete);
                var bytes = new byte[input.Length];
                input.ReadExactly(bytes);
                foreach(var enc in new[]{Encoding.UTF8,Encoding.Unicode})
                    Assert.True(bytes.AsSpan().IndexOf(enc.GetBytes(secret)) < 0);
            }
        }
        using(var db = new TermStore(root,"test"))
        {
            foreach(var kind in new[]{"dialogue","subtitle","chat","task","choice","unknown"})
                Assert.False(db.Put(new Line("s",0,"scene",kind,"",secret),secret,secret));
            Check();
        }
        Check();
    }
}

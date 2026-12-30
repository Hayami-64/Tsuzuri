using LingoLayer;
using LingoLayer.Desktop;
using System.IO;

static class SimilarityChecks
{
    const string Body="今朝は駅前の小さな喫茶店で温かい紅茶を飲みながら次の電車を静かに待っています";
    static readonly string One=Body.Replace('紅','緑'),Two=One.Replace('朝','夜'),
        Three=Two.Replace('前','裏'),Four=Three.Replace('静','密');
    static readonly OcrZone Zone=new(1,new(0,0,1,1),"日语");
    static Detection Box(string s)=>new(s,10,10,s.Length*12,24,.99);
    static void Check(bool ok,string message)
    {
        if(!ok)throw new Exception("P0-B: "+message);
    }
    static Tracked[] Step(ZoneBatch batch,string s,int ms,int pct=10,bool force=false)=>
        batch.Update(s==""?[]:[Box(s)],Zone,"1:1:",ms,pct,force,force);

    static void Replay(TermStore db,int pct,int duration)
    {
        var batch=new ZoneBatch();var session=new Session(db);
        Step(batch,Body,0,pct);
        var first=Step(batch,Body,200,pct).Single().Line;
        var queued=session.Begin([first]).Single();
        Request? sent=null;
        int hints=0;
        for(int elapsed=0;elapsed<=8000;elapsed+=100)
        {
            string variant=elapsed<=duration?Three:((elapsed/100)%4) switch {0=>One,1=>Body,2=>Two,_=>Three};
            var line=Step(batch,variant,300+elapsed,pct).Single().Line;
            if(batch.SimilarityHint)hints++;
            Check(line==first && !batch.Waiting && !batch.Hold && session.Begin([line]).Length==0,"variant replaced slow work");
            if(elapsed==0)Check(batch.Comparison is {Edits:3,Limit:3},"edit diagnostics");
            if(elapsed==200)sent=session.Dispatch(queued);
            if(elapsed==600)Check(sent!=null && session.Preview(sent,"片段")!=null,"preview lost");
        }
        Check(hints==1 && session.HistoryCount==1 && session.Accept(queued.Epoch,first.Id,first.Revision,"完成")!=null,"slow reply or hint count");
    }

    static void Manual(TermStore db)
    {
        var batch=new ZoneBatch();var session=new Session(db);
        Step(batch,Body,0);
        var first=Step(batch,Body,200).Single().Line;
        var old=session.Dispatch(session.Begin([first]).Single())!;
        // A real change of tea is deliberately indistinguishable from a one-character OCR error.
        Check(Step(batch,One,400).Single().Line==first && batch.SimilarityHint,"ordinary edit not reused");
        var corrected=batch.Update([Box(One)],Zone,"1:1:",500,10,true,true,[Box(Body)]).Single().Line;
        Check(corrected.Revision==first.Revision && corrected.Text==One && !batch.SimilarityHint && batch.Comparison.Forced,"manual baseline");
        var fresh=session.Dispatch(session.Begin([corrected],true).Single())!;
        Check(fresh.Epoch!=old.Epoch && fresh.Recent.Length==0 && session.HistoryCount==1,"manual ticket or history");
        Check(session.Preview(old,"旧片段")==null && session.Accept(old.Epoch,first.Id,first.Revision,"旧")==null,"late result");
        Check(Step(batch,Four,700).Single().Line==corrected && !batch.Waiting && !batch.SimilarityHint && batch.Comparison.Edits==3,"manual anchor drift");
        Check(session.Begin([Step(batch,Four,8700).Single().Line]).Length==0 &&
            session.Accept(fresh.Epoch,corrected.Id,corrected.Revision,"新")=="新" && session.Visible[corrected.Id]=="新","manual reply");
        Check(Step(batch,One+"よ",8900,force:true).Single().Line.Revision>corrected.Revision,"forced new sentence");
    }

    static void Boundaries()
    {
        var batch=new ZoneBatch();
        Step(batch,Body,0,15);var initial=Step(batch,Body,200,15).Single().Line;
        int ms=300;
        foreach(var s in new[]{One,Two,Three})
            Check(Step(batch,s,ms+=100,15).Single().Line==initial && !batch.Waiting,"chain drift");
        Step(batch,Four,800,15);
        Check(batch.Waiting && batch.Hold && batch.Comparison is {Edits:4,Limit:3},"cumulative cap");
        var next=Step(batch,Four,1000,15).Single().Line;
        Check(next.Revision>initial.Revision && batch.Comparison is {CandidateMs:200,Samples:2},"candidate stats");
        Step(batch,Three,1100,15);Check(batch.SimilarityHint,"new sentence hint");
        Step(batch,"",1200,15);Check(Step(batch,"",1700,15).Length==0,"departure");
        Step(batch,Four,1800,15);Check(Step(batch,Four,2000,15).Single().Line.Revision>next.Revision,"scene anchor");
        Step(batch,Three,2100,15);Check(batch.SimilarityHint,"scene hint");

        foreach(var (a,b,pct,reuse) in new[]{(Body,One,0,false),(Body[..15],Two[..15],10,false),
            (Body[..16],Two[..16],10,true),(Body[..19],Two[..19],10,false),(Body[..19],Two[..19],15,true),
            (Body,Body.Insert(10,"小"),10,true),(Body,Body.Remove(10,1),10,true),
            ("▶ "+Body,"▶ "+One,15,false),("Alice: "+Body,"Alice: "+One,15,false)})
        {
            var check=new ZoneBatch();
            Step(check,a,0,pct);var first=Step(check,a,200,pct).Single().Line;
            Step(check,b,400,pct);Check(check.SimilarityHint==reuse,"boundary hint");
            Step(check,b,600,pct);
            Check((Step(check,b,3800,pct).Single().Line==first)==reuse,"length, threshold or choice boundary");
        }
    }

    static void Counterexamples()
    {
        void Changed(Detection[] a,Detection[] b,string label)
        {
            var batch=new ZoneBatch();
            Tracked[] Frame(Detection[] rows,int ms,bool focus=false)=>batch.Update(rows,Zone,"1:1:",ms,15,false,focus);
            Frame(a,0);var first=Frame(a,200).Single().Line;
            Frame(b,300,true);
            Check(batch.Hold && !batch.SimilarityHint,label+" not held");
            Check(Frame(b,500).Single().Line.Revision>first.Revision && !batch.Hold,label+" swallowed");
        }
        foreach(var (a,b) in new[]{("+10%","-10%"),("120m","121m"),("120m","120s"),("3時間","3時半"),("2円","2枚"),
            ("行く","行かない"),("ある","ない"),("[X]","[Y]"),(" X "," Y "),("Xキー","Yキー"),("{who}","{why}"),
            ("⟦1⟧","⟦2⟧"),("@Aki ","@Ami "),("","よ"),("。","よ。")})
            Changed([Box(Body+a)],[Box(Body+b)],a+"→"+b);
        Changed([Box(Body) with {Speaker="春"}],[Box(Body) with {Speaker="夏"}],"speaker");
        Changed([Box(Body)],[Box(One) with {Y=110}],"position");
        Changed([Box(Body+"！")],[Box(One+"？")],"punctuation intent");
        Changed([Box(Body),Box("行く") with {Y=50}],[Box(Body),Box("戻る") with {Y=50}],"choice");
        var marks=new ZoneBatch();
        Tracked[] WithMark(string s,string mark,int ms)=>marks.Update([Box(s),new(mark,10,60,60,20,.99)],Zone,"1:1:",ms,10,false,false);
        WithMark(Body,"十",0);var original=WithMark(Body,"十",200).Single().Line;
        Check(WithMark(Body,"x",300).Single().Line==original && !marks.SimilarityHint,"decoration only");
        Check(WithMark(One,"x",400).Single().Line==original && marks.SimilarityHint,"body behind decoration");
    }

    static void Hints()
    {
        foreach(var (a,layout,b) in new[]{(Body+"！",Body.Insert(3," ")+"!",One+"!"),
            (Body+"。",Body,One),("おやっそう…？","おやっそう?","おやつそつ?"),
            ("コーヒーです！","コー ヒーです!","コ一ヒーです!")})
        {
            var batch=new ZoneBatch();
            Step(batch,a,0);var first=Step(batch,a,200).Single().Line;
            int now=200;
            foreach(var s in new[]{a,layout,b,a,b})
            {
                Check(Step(batch,s,now+=200).Single().Line==first && batch.SimilarityHint==(now==800),"layout/kana hint");
            }
        }
        var focus=new ZoneBatch();
        Step(focus,Body,0);Step(focus,Body,200);
        focus.Update([Box(One)],Zone,"1:1:",400,10,false,true);
        Check(focus.Hold && focus.Waiting && !focus.SimilarityHint,"refocus released too early");
        Check(Step(focus,One,600).Single().Line.Text==Body && !focus.Hold && focus.SimilarityHint,"refocus verification");
        var named=new ZoneBatch();
        Tracked[] Speech(string s,int ms)=>named.Update([Box(s) with {Speaker="春"}],Zone,"1:1:",ms,10,false,false);
        Speech(Body,0);var original=Speech(Body,200).Single().Line;
        Check(Speech(One,400).Single().Line==original && named.SimilarityHint && !named.Waiting,"same speaker");
    }

    public static void Run()
    {
        Check(Body.Length==38,"fixture length");
        Boundaries();Counterexamples();Hints();
        var path=Directory.CreateTempSubdirectory();
        try
        {
            using var db=new TermStore(path.FullName,"test");
            foreach(int pct in new[]{10,15})foreach(int ms in new[]{600,1000,1800,3000,8000})Replay(db,pct,ms);
            Manual(db);
        }
        finally {path.Delete(true);}
        Console.WriteLine("P0-B fixed baseline, semantic changes, hints and manual refresh (one intentional merge) PASS");
    }
}

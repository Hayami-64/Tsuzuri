using LingoLayer;
using LingoLayer.Desktop;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

static class BatchChecks
{
    static bool Replay(TermStore db,bool longRun)
    {
        const string body="駅のホームでコーヒーを飲みながら次の電車を待っています！";
        var zone=new OcrZone(1,new(0,0,1,1),"日语");
        Detection Box(string text,int x=0)=>new(text,x,10,text.Length*12,20,.99);
        Detection[] sample=[];
        var scanner=new RegionScanner((_,_)=>sample,true);
        var session=new Session(db);var queue=new TranslationQueue();
        var dark=new Pixels(new byte[400*48*4],400,48);
        var lit=new Pixels((byte[])dark.Bgra.Clone(),400,48);
        for(int y=0;y<48;y++)Array.Fill(lit.Bgra,(byte)255,y*400*4,32);
        var running=new List<(Request request,int start,int delay)>();
        int sent=0,accepted=0,stale=0,preview=0;
        int duration=longRun?45000:12000;
        for(int now=0;now<=duration+8000;now+=120)
        {
            if(now<duration)
            {
                int i=now/120;
                string text=longRun?(((i/4)%6) switch {
                    1=>body.Replace('ー','一'),2=>"日"+body,3=>"H"+body,4=>body.Insert(15,"字"),_=>body
                }):((i/10)%2==0?body:body.Replace("電車","電 車").Replace('！','!'));
                sample= i==55?[]:longRun && i%29==17?[Box(body[..12]),Box(body[12..],144)]:[Box(text)];
                var rows=scanner.Next(i%2==0?dark:lit,[zone],now,tolerance:15).Rows.Select(x=>x.Line).ToArray();
                queue.Update(session.Begin(rows),rows.Select(x=>x.Id));
            }
            foreach(var r in queue.Take(running.Count))running.Add((session.Dispatch(r)!,now,sent++%2==0?8000:3000));
            foreach(var job in running.ToArray())
            {
                var r=job.request;int age=now-job.start;
                if(age==600 || age==1800) {if(session.Preview(r,age==600?"片":"片段")!=null)preview++;}
                if(age<job.delay)continue;
                running.Remove(job);
                if(session.Accept(r.Epoch,r.SafeLine.Id,r.SafeLine.Revision,"完成")!=null)accepted++;else stale++;
            }
        }
        var history=session.Begin([new Line("probe",1,"1:1:subtitle","subtitle","","Next")]).Single().Recent.Length;
        Console.WriteLine($"Synthetic {duration}ms: sent={sent}, accepted={accepted}, stale={stale}, history={history}, previews={preview}");
        return sent==1 && accepted==1 && preview==2 && history==1;
    }
    static void KanaReplay(TermStore db)
    {
        var zone=new OcrZone(1,new(0,0,1,1),"日语");
        var batch=new ZoneBatch();var session=new Session(db);
        string[] forms=["おやっそう…？","おやつそつ…？","おやつそう…?","おやつそつ?"];
        Detection Box(string text,bool small)=>small?new(text,26,21,243,22,.97):new(text,15,1,260,54,.96);
        var work=new List<Request>();
        for(int i=0;i<100;i++)
        {
            int variant=(i%20) switch { <6=>0, <16=>1, <19=>2, _=>3 };
            var box=Box(forms[variant],variant!=0);
            if(variant==3)box=box with {X=-174,Width=443};
            var rows=batch.Update([box],zone,"1:1:",i*160,15,false,false);
            foreach(var r in session.Begin(rows.Select(t=>t.Line).ToArray()))work.Add(session.Dispatch(r)!);
        }
        Console.WriteLine($"Kana replay: sent={work.Count}");
        var first=work.Single();
        if(first.SafeLine.Text!=forms[0] || session.Accept(first.Epoch,first.SafeLine.Id,first.SafeLine.Revision,"完成")==null)
            throw new Exception("kana changed payload or invalidated reply");
        var forced=batch.Update([Box(forms[1],true)],zone,"1:1:",16100,15,true,false).Single();
        var refresh=session.Dispatch(session.Begin([forced.Line],true).Single())!;
        if(refresh.Recent.Length!=0 || refresh.SafeLine.Text!=forms[1])throw new Exception("kana refresh history");
        foreach(var (left,right,pct,reuse) in new[]{("バッテリー","バツテリー",15,true),("待ってよ！","待つてよ！",15,true),
            ("待ってよ！","待つてよ！",0,false),("やった…？","やった?",15,true),("うたう","うたつ",15,false),
            ("っ","つ",15,false),("待って！","待って？",15,false),("待って1秒","待つて2秒",15,false)})
        {
            var check=new ZoneBatch();
            Tracked[] Step(string text,long ms)=>check.Update([Box(text,false)],zone,"1:3:",ms,pct,false,false);
            Step(left,0);var original=Step(left,200).Single().Line;
            Step(right,350);Step(right,600);
            if((Step(right,3200).Single().Line==original)!=reuse)throw new Exception("kana boundary");
        }
    }
    public static void Run()
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try
        {
            using var db=new TermStore(path,"test");
            if(!Replay(db,false) | !Replay(db,true))throw new Exception("repeated automatic request");
            var session=new Session(db);
            var zone=new OcrZone(1,new(0,0,1,1),"日语");
            LiveChecks.Tickets(db);
            KanaReplay(db);
            ScheduleReplay.Run(db);
            var batch=new ZoneBatch();
            foreach(var (left,right,pct) in new[]{("次の電車は120m先です","次の電車は121m先です",15),
                ("次の電車は120m先です","次の電車は120s先です",15),("いまから食べるよ","いまから食べないよ",15),
                ("今日は一緒に出掛けます","今日は一緒に出掛けますよ",15),("いいえ","はい",15),
                ("Press [X] to confirm","Press [Y] to confirm",15),("電 車です！","電車です!",0)})
            {
                var check=new ZoneBatch();
                Tracked[] Step(string s,long now)=>check.Update([Row(s,10)],zone,"1:3:",now,pct,false,false);
                Step(left,0);var prev=Step(left,200).Single().Line;
                Step(right,320);var changed=Step(right,520).Single().Line;
                if(changed.Revision<=prev.Revision || changed.Text!=right)throw new Exception("semantic edit lost");
            }
            Detection Row(string s,int y)=>new(s,10,y,200,30,.98);
            var body=Row("あしたは天気がいいですね。",20);
            Line[] Frame(int now,string mark,string text="出発します",bool force=false)=>batch.Update([body,Row(text,60),Row(mark,100)],zone,"1:1:",now,10,force,false).Select(x=>x.Line).ToArray();
            if(Frame(0,"十").Length!=0 || Frame(80,"x").Length!=0)throw new Exception("settling");
            var first=session.Dispatch(session.Begin(Frame(200,"十")).Single())!;
            if(first.SafeLine.Text!=body.Text+"\n出発します\n十")throw new Exception("missing OCR lines");
            if(session.Begin(Frame(300,"x")).Length!=0 || session.Begin(Frame(1100,"X")).Length!=0)throw new Exception("decoration caused resend");
            if(session.Begin(Frame(1200,"十","到着しました")).Length!=0)throw new Exception("premature request");
            var next=session.Begin(Frame(1400,"x","到着しました")).Single();
            if(next.Recent.Length!=1 || session.Accept(first.Epoch,first.SafeLine.Id,first.SafeLine.Revision,"旧")!=null)throw new Exception("history or stale reply");
            if(session.Begin(Frame(1401,"十","到着しました",true),true).Length!=1)throw new Exception("refresh");
            var single=batch.Update([Row("X",5)],zone,"1:1:",1600,10,true,false);
            if(single.Single().Line.Text!="X")throw new Exception("standalone X");
            var chat=batch.Update([Row("[A] Alice: Hello",5),Row("Bob: Hi Alice",50)],zone,"1:1:",1800,10,true,false).Single().Line;
            if(chat.Kind!="chat" || chat.Text.Contains("Alice") || chat.Text.Contains("Bob"))throw new Exception("unmasked chat");
            var scan=new RegionScanner((_,_)=>[body,Row("x",70)],true);
            var frame=new Pixels(new byte[320*150*4],320,150);
            for(int i=0;i<5;i++)
            {
                var result=scan.Next(frame,[zone],i*80,tolerance:10);
                if(result.Rows.Length!=(i>=3?1:0) || result.Inferences!=(i==0?1:0))throw new Exception("static batch timing");
            }
            var near=new ZoneBatch();
            Tracked[] CheckNear(string text,long time)=>near.Update([Row(text,10)],zone,"1:2:",time,10,false,false);
            CheckNear("abcdefghij",0);
            var original=CheckNear("abcdefghij",200).Single().Line;
            if(CheckNear("abXdefghij",400).Single().Line!=original || !near.Waiting)throw new Exception("similarity window");
            CheckNear("abXdefghij",900);
            if(CheckNear("abXdefghij",1100).Single().Line.Text!="abXdefghij")throw new Exception("persistent change lost");
            var focus=new ZoneBatch();
            Tracked[] Observe(string text,long ms,bool revalidate=false)=>focus.Update(text==""?[]:[Row(text,10)],zone,"1:4:",ms,15,false,revalidate);
            Observe("before",0);var before=Observe("before",200).Single().Line;
            Observe("another sentence",500,true);
            if(!focus.Hold)throw new Exception("queued line released before refocus validation");
            Observe("another sentEnce",620);
            var after=Observe("another sentence",740).Single().Line;
            if(after.Revision==before.Revision || focus.Hold)throw new Exception("new but jittering line never confirmed");
            if(Observe("",900).Length!=1 || Observe("",1400).Length!=0)throw new Exception("scene timeout");
            Observe("another sentence",1500);
            if(Observe("another sentence",1700).Single().Line.Revision==after.Revision)throw new Exception("new scene reused old ticket");
            var old=Path.Combine(path,"lingo-2020-01-01.jsonl");File.WriteAllText(old,"old");
            using(var log=new DiagnosticLog(path,512))
                for(int i=0;i<12;i++)log.Write("api.error",DiagnosticLog.Failure(new HttpRequestException("PRIVATE_MARKER",null,HttpStatusCode.TooManyRequests)));
            var files=Directory.GetFiles(path,"*.jsonl");
            if(files.Length!=2 || File.Exists(old))throw new Exception("log rotation");
            foreach(var file in files)foreach(var row in File.ReadLines(file))
            {
                using var doc=JsonDocument.Parse(row);
                if(row.Contains("PRIVATE_MARKER") || doc.RootElement.GetProperty("metrics").GetProperty("http").GetInt32()!=429)throw new Exception("unsafe log");
            }
            var detail=Path.Combine(path,"detail");Directory.CreateDirectory(detail);
            var expired=Path.Combine(detail,"lingo-text-2020-01-01.1.jsonl");File.WriteAllText(expired,"expired");
            using(var logger=new DiagnosticLog(detail,512))
            {
                logger.Text("ocr.raw",new{text="MUST_NOT_LOG"});
                logger.Detailed=true;
                for(int i=0;i<12;i++)logger.Text("ocr.raw",new{zone=1,text="日文原文\n十"});
                logger.Detailed=false;
                logger.Text("ocr.raw",new{text="MUST_NOT_LOG"});
                logger.Write("live.stop",new{scans=12});
            }
            var traces=Directory.GetFiles(detail,"lingo-text-*.jsonl");
            if(traces.Length!=2 || File.Exists(expired))throw new Exception("detail rotation");
            foreach(var file in traces)foreach(var row in File.ReadLines(file))
            {
                using var doc=JsonDocument.Parse(row);
                if(!row.Contains("日文原文") || doc.RootElement.GetProperty("metrics").GetProperty("text").GetString()!="日文原文\n十")throw new Exception("detail switch or line breaks");
            }
            Console.WriteLine("Zone batch, decorations, chat, context, static frame, log rotation, text switch and redaction PASS");
        }
        finally {Directory.Delete(path,true);}
    }
}

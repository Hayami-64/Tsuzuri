using LingoLayer;
using LingoLayer.Desktop;
using System.IO;

static class ConsensusChecks
{
    const string Body="明日の朝は駅の東口で青い帽子をかぶった友達と一緒に図書館まで歩きます。";
    const string NextBody="夕暮れの海辺に小さな船が戻ってきたので港の灯りをつけましょう。";
    static readonly OcrZone Zone=new(1,new(0,0,1,1),"日语");
    static readonly Pixels Dark=new(new byte[800*80*4],800,80);
    static readonly Pixels Light=new((byte[])Dark.Bgra.Clone(),800,80);
    static ConsensusChecks()
    {
        // A strong edge outside the text makes changed captures pass the motion filter.
        for(int y=0;y<80;y++)Array.Fill(Light.Bgra,(byte)255,y*800*4,32);
    }
    static Detection Box(string text,int x=16)=>new(text,x,8,text.Length*12,20,.99);
    static void Check(bool ok,string reason)
    {
        if(!ok)throw new Exception("OCR consensus: "+reason);
    }

    sealed class Replay
    {
        readonly RegionScanner scanner;
        readonly Session session;
        readonly TranslationQueue queue=new();
        Pixels frame=Dark;
        Detection[] sample=[];
        int now;
        public int Calls {get;private set;}
        public readonly List<string> Sent=[];
        public Replay(TermStore db)
        {
            session=new Session(db);
            scanner=new RegionScanner((_,_)=>{Calls++;return sample;},batchZones:true,consensus:true);
        }
        public Line? Tick(string text,bool change=false,int x=16,bool force=false,bool revalidate=false,int stepMs=100)
        {
            if(change)frame=frame==Dark?Light:Dark;
            sample=text.Length==0?[]:[Box(text,x)];
            now+=stepMs;
            int before=Calls;
            var result=scanner.Next(frame,[Zone],now,revalidate,tolerance:30,force:force);
            Check(result.Error==null && result.Inferences==Calls-before,$"scan at {now}ms: {result.Error}");
            var lines=result.Rows.Select(r=>r.Line).ToArray();
            queue.HeldIds=force?null:scanner.HeldIds;
            queue.Update(session.Begin(lines,force),lines.Select(l=>l.Id));
            foreach(var r in queue.Take(0))Sent.Add(session.Dispatch(r)!.SafeLine.Text);
            return lines.SingleOrDefault();
        }
        public Line? Fresh(string text)
        {
            int before=Calls;
            var line=Tick(text,change:true,stepMs:180);
            Check(Calls==before+1,$"missing fresh observation at {now}ms");
            return line;
        }
        public Line Confirm(string text,Line? previous=null,bool refocus=false)
        {
            // Only the two plain, complete dialogue fixtures may bypass five votes.
            // Count actual OCR calls, then check that later frames keep the same ticket.
            int minimum=text is Body or NextBody?3:5;
            int start=Calls,sent=Sent.Count;
            for(int i=0;i<14;i++)
            {
                var line=Tick(text,change:i==0,revalidate:refocus && i==0);
                if(line!=null && line!=previous)
                {
                    string expected=text.Contains('：')?Tracker.MaskChatNames([text],out _):text;
                    Check(Calls-start>=minimum && Calls-start<=7 && line.Text==expected && line.Revision!=previous?.Revision,
                        $"wrong replacement after {Calls-start} fresh scans: {line.Text}");
                    var prepared=LanguageRouter.Prepare(line,[],target:TranslationTarget.Default.SessionKey);
                    Check(Sent.Count==sent+1 && Sent[^1]==prepared?.Body,"expected one complete request with protected tokens");
                    for(int j=0;j<2;j++)Check(Tick(text)==line && Sent.Count==sent+1,"stable frame reissued");
                    return line;
                }
                Check(Sent.Count==sent,"premature ticket");
                if(refocus && line!=null)Check(scanner.HeldIds.Contains(line.Id),"old ticket released on refocus");
            }
            throw new Exception("OCR consensus: static frame never confirmed");
        }
    }

    static void FastDialogue(TermStore db)
    {
        // Two consecutive captions, seven 180 ms observations each, no reset or blank.
        var r=new Replay(db);
        Line? previous=null;
        foreach(string text in new[]{Body,NextBody})
        {
            int sent=r.Sent.Count;
            for(int i=0;i<2;i++)
                Check(r.Fresh(text)==previous && r.Sent.Count==sent,"dialogue changed before three scans");
            var line=r.Fresh(text);
            Check(line!=null && line.Text==text && line.Revision>(previous?.Revision??0) &&
                r.Sent.Count==sent+1 && r.Sent[^1]==text,"complete dialogue not dispatched on third scan");
            for(int i=0;i<4;i++)Check(r.Fresh(text)==line && r.Sent.Count==sent+1,"dialogue reissued");
            previous=line;
        }
        // Short, chat and numeric (ManualAndContinuation) samples still need five votes.
        new Replay(db).Confirm("行こう。");
        new Replay(db).Confirm("Alice："+Body);
    }

    static void BoxJitter()
    {
        // Alternating full and split detections on the same baseline. Two splits
        // lose a letter; three observations support the complete real spelling.
        var batch=new ZoneBatch();
        for(int i=0;i<5;i++)
        {
            Detection[] rows=i switch {
                0 or 4=>[Box(Body)],
                2=>[Box(Body[9..],170) with {Y=6},Box(Body[..9])],
                _=>[Box(Body[..8]),Box(Body[9..],170) with {Y=9}]
            };
            var result=batch.Observe(rows,Zone,"1:1:",i*150,30,false,false);
            Check(i==4?result.SingleOrDefault()?.Line.Text==Body:result.Length==0,"flickering split line");
        }
        // Near-horizontal text boxes should not keep resetting the vote simply
        // because the left and right boxes swap vertical order by two pixels.
        batch=new ZoneBatch();
        for(int i=0;i<7;i++)
        {
            var left=Box("LEVEL 1");var right=Box("READY",220);
            Detection[] rows=i%2==0?[right with {Y=6},left]:[left,right];
            var result=batch.Observe(rows,Zone,"1:1:",i*150,30,false,false);
            Check(i<4?result.Length==0:result.Single().Line.Text=="LEVEL 1\nREADY" && batch.Revision==1,"unstable horizontal order");
        }
    }

    static void EdgeJitter(TermStore db)
    {
        void Rotate(string[] frames)
        {
            var r=new Replay(db);
            var seen=new List<string>();
            Line? confirmed=null;
            for(int i=0;i<16;i++)
            {
                string text=frames[i%frames.Length];
                seen.Add(text);
                var line=r.Fresh(text);
                if(confirmed!=null)
                {
                    Check(line==confirmed && r.Sent.Count==1,"edge jitter changed or resent the anchor");
                    continue;
                }
                Check(TextVotes.Consensus(seen,"")==null,"jitter fixture passed ordinary 5/7 voting");
                // At 180 ms cadence even a full seven-frame window spans only 1080 ms.
                if(i*180<1200)
                {
                    Check(line==null && r.Sent.Count==0,"edge jitter released before timeout");
                    continue;
                }
                Check(line!=null && seen.Count(s=>s==line.Text)>=2 && r.Sent.SequenceEqual([line.Text]),
                    "timeout must dispatch one repeated real frame at 1260ms");
                confirmed=line;
            }
        }
        Rotate([Body,Body[..^1]+"！",Body[..^1]+"？"]);
        Rotate(["…"+Body,"！"+Body,"？"+Body]);
    }

    static void Unstable(TermStore db)
    {
        void Reject(string reason,Func<int,string> sample)
        {
            var r=new Replay(db);
            for(int i=0;i<16;i++)Check(r.Fresh(sample(i))==null && r.Sent.Count==0,reason);
        }
        string[] captions=[Body,NextBody,"窓の向こうでは白い雪が静かに降り始めていました。"];
        // Keep growing past the timeout even when every prefix looks punctuated.
        Reject("growing prefix timed out",i=>Body[..(12+i)]+"。");
        Reject("unrelated captions timed out",i=>captions[i%captions.Length]);
        Reject("conflicting words timed out",i=>"明日は"+"東西南"[i%3]+"口で集合します。");
        var batch=new ZoneBatch();
        const string original="明日の朝は駅の東口で集合。",next="明日の夜は駅の西口で集合。";
        for(int i=0;i<5;i++)batch.Observe([Box(original)],Zone,"1:1:",i*150,10,false,false);
        for(int i=0;i<7;i++)batch.Observe([Box(i%3==2?next.Replace('夜','朝'):next)],Zone,"1:1:",750+i*150,10,false,false);
        Check(batch.Revision==2 && batch.Reason=="confirmed","near-anchor noise erased 5/7 votes");
        Reject("changing numbers timed out",i=>$"明日の朝は駅の東口に午前{7+i%3}時までに集合してください。");
        Reject("unrepeated punctuation timed out",i=>Body+"！？，；：、。…☆★○◎※～♪△"[i]);
    }

    static void Votes(TermStore db)
    {
        var r=new Replay(db);
        // At scan 8, 青 has five lifetime votes but only four in the last seven.
        // At scan 9 it has five aligned votes, without five identical whole strings.
        string miss=Body.Replace('青','赤');
        string[] samples=[Body,miss,miss,Body.Insert(3,"X"),Body.Remove(5,1),Body.Replace('帽','箱'),miss,Body.Insert(7,"9"),Body];
        for(int i=0;i<16;i++)
        {
            int index=r.Calls;
            // Keep rotating harmless errors so a whole-string majority cannot pass.
            var line=r.Tick(index<samples.Length?samples[index]:Body.Insert(index,"X"));
            if(line==null)continue;
            Check(r.Calls>=9 && line.Text==Body && r.Sent.SequenceEqual([Body]),"rolling 5/7 aligned vote");
            return;
        }
        throw new Exception("OCR consensus: aligned votes did not settle");
    }

    static void Changes(TermStore db)
    {
        var r=new Replay(db);
        var first=r.Confirm(Body);
        string[] noise=["!"+Body,"A7"+Body,Body.Insert(12,"?"),Body.Insert(17,"B2"),Body+"!!",Body+"9",Body];
        int start=r.Calls;
        for(int i=0;i<noise.Length*4;i++)
            Check(r.Tick(noise[i/2%noise.Length],change:true,x:16+256*(i%2))==first,"jitter changed version");
        Check(r.Calls-start>=noise.Length && r.Sent.Count==1,"jitter not exercised or resent");
        for(int i=0;i<10;i++)Check(r.Tick(Body)==first,"static anchor lost");
        start=r.Calls;
        for(int i=0;i<5;i++)Check(r.Tick(Body)==first,"idle version changed");
        Check(r.Calls==start && r.Sent.Count==1,"idle OCR or duplicate request");
        var next=r.Confirm(NextBody,first);
        string manual=NextBody+"K";
        Check(r.Tick(manual,force:true)?.Text==manual && r.Sent.SequenceEqual([Body,NextBody,manual]),"forced current frame");
        Check(next.Revision>first.Revision,"replacement revision");
    }

    static void Growth(TermStore db)
    {
        var r=new Replay(db);
        // The last letter and closing punctuation arrive together. A punctuation-only
        // change is not body growth and must not restart the 400 ms plateau.
        for(int n=Body.Length-10;n<Body.Length-1;n++)
            Check(r.Tick(Body[..n],change:true)==null,"emitted a growing prefix");
        Check(r.Tick(Body,change:true)==null,"sent on the last typewriter step");
        for(int elapsed=100;elapsed<400;elapsed+=100)
            Check(r.Tick(Body)==null && r.Sent.Count==0,"growth guard shorter than 400ms");
        Check(r.Tick(Body)?.Text==Body && r.Sent.SequenceEqual([Body]),"incomplete final sentence at plateau");
    }

    static void PositionReplay(TermStore db)
    {
        (int sent,int accepted) Compare(bool consensus)
        {
            var session=new Session(db);
            Detection[] raw=[];
            var scanner=new RegionScanner((_,_)=>raw,batchZones:true,consensus:consensus);
            int sent=0,accepted=0;
            for(int tick=0;tick<60;tick++)
            {
                bool jitter=(tick/6)%2!=0;
                raw=[jitter?Box(Body.Insert(9,"★"),272):Box(Body)];
                var result=scanner.Next(tick%2==0?Dark:Light,[Zone],tick*100,tolerance:30);
                foreach(var request in session.Begin(result.Rows.Select(x=>x.Line).ToArray()))
                {
                    var work=session.Dispatch(request)!;sent++;
                    if(session.Accept(work.Epoch,work.SafeLine.Id,work.SafeLine.Revision,"合成译文")!=null)accepted++;
                }
            }
            return (sent,accepted);
        }
        var before=Compare(false);var after=Compare(true);
        Console.WriteLine($"Synthetic one-symbol drift, X shift 256: requests/accepted {before.sent}/{before.accepted} -> {after.sent}/{after.accepted}");
        Check(before.sent>1 && after==(1,1),"geometry must not reissue translations");
    }

    static void ManualAndContinuation(TermStore db)
    {
        var r=new Replay(db);
        var initial=r.Confirm(Body+"3");
        for(int i=0;i<12;i++)
            Check(r.Tick(Body+"2",change:true,x:272)==initial,"small numeric change escaped tolerance");
        Check(r.Sent.Count==1,"number triggered automatic request");
        Check(r.Tick(Body+"2",force:true)?.Text==Body+"2" && r.Sent.Count==2,"manual numeric override lost");

        // A real extension may be smaller than 30% of an already long line.
        var more=new Replay(db);
        var original=more.Confirm(Body);
        const string suffix="一緒に行こう";
        for(int i=1;i<=suffix.Length;i++)
            Check(more.Tick(Body+suffix[..i],change:true)==original,"released growing continuation");
        for(int i=1;i<4;i++)Check(more.Tick(Body+suffix)==original && more.Sent.Count==1,"released before plateau");
        Check(more.Tick(Body+suffix)?.Text==Body+suffix && more.Sent.Count==2,"continuation swallowed by tolerance");
    }

    static void Zones()
    {
        OcrZone[] zones=[Zone with {Area=new(0,0,1,.5)},new(2,new(0,.5,1,1),"基础")];
        int a=0,b=0;
        var scanner=new RegionScanner((_,language)=>{
            if(language=="日语"){a++;return [Box(Body)];}
            b++;return [Box(NextBody)];
        },batchZones:true,consensus:true);
        Line[]? confirmed=null;
        for(int i=1;i<=30;i++)
        {
            var result=scanner.Next(Dark,zones,i*100,tolerance:30);
            Check(result.Error==null,"two-zone scan failed");
            // Each zone must earn its own three fresh observations, not share a global count.
            foreach(var row in result.Rows)
                Check(row.Line.Id.StartsWith("1:")?a>=3 && row.Line.Text==Body:
                    row.Line.Id.StartsWith("2:") && b>=3 && row.Line.Text==NextBody,"cross-zone votes");
            var lines=result.Rows.Select(r=>r.Line).ToArray();
            if(confirmed!=null)Check(lines.SequenceEqual(confirmed),"stable zones changed revisions");
            else if(lines.Select(l=>l.Text).SequenceEqual([Body,NextBody]))confirmed=lines;
            Check(a<3 || b<3 || confirmed!=null,"zone starvation after three scans each");
        }
        Check(confirmed!=null,"zone starvation");
    }

    public static void Run()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            using var db=new TermStore(dir.FullName,"test");
            FastDialogue(db);BoxJitter();EdgeJitter(db);Unstable(db);
            Votes(db);Changes(db);Growth(db);ManualAndContinuation(db);Zones();PositionReplay(db);
            var r=new Replay(db);
            var old=r.Confirm(NextBody,r.Confirm(Body),refocus:true);
            Line? visible=old;
            for(int i=0;i<15;i++)visible=r.Tick("",change:i==0);
            Check(visible==null && r.Sent.Count==2,"empty scene did not clear");
            Check(r.Confirm(NextBody).Revision!=old.Revision,"cleared scene reused old revision");
            Console.WriteLine("OCR text consensus PASS");
        }
        finally {dir.Delete(true);}
    }
}

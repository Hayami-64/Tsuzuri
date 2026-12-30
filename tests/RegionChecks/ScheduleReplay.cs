using LingoLayer;
using LingoLayer.Desktop;

// Synthetic inputs only. Segment numbers are fixture labels, never inferred from OCR revisions.
static class ScheduleReplay
{
    const string Body="明日の朝は駅の東口で青い帽子をかぶった友達と一緒に新しい図書館まで歩きます。";
    const int Seed=380123;
    static Detection Box(string text)=>new(text,12,8,Math.Min(460,text.Length*12),20,.99);
    static readonly OcrZone Zone=new(1,new(0,0,1,1),"日语");
    static readonly Pixels Dark=new(new byte[480*64*4],480,64);
    static readonly Pixels Light=new((byte[])Dark.Bgra.Clone(),480,64);
    static ScheduleReplay()
    {
        // Toggle one strong edge outside the text, not the trailer triangle.
        for(int y=0;y<64;y++)Array.Fill(Light.Bgra,(byte)255,y*480*4,32);
    }

    sealed record Reply(int Delay,string? Output=null,bool Fail=false);
    sealed record Call(Request Ticket,int Segment,bool Manual,int Start,Reply Reply);

    // Only the desktop dispatcher and service are simulated. RegionScanner owns the real
    // ZoneStability and ZoneBatch. A static tick passes the SAME pixels, not new detections.
    sealed class Replay
    {
        readonly string name;
        readonly int tolerance;
        readonly RegionScanner scanner;
        readonly Session session;
        readonly TranslationQueue queue;
        readonly TranslationPace pace;
        readonly Func<int,Reply> service;
        readonly List<Call> running=[];
        readonly Dictionary<long,(int Segment,bool Manual)> labels=[];
        readonly List<Call> sent=[];
        Detection[] boxes=[];
        Line[] previous=[];
        bool focused=true,validated;
        int now,fresh,reused,inferences,taken,peak,errors,cancelled,timeout,invalid,preview,latePreview,stale,accepted;
        public Replay(TermStore db,string name,int tolerance=10,int rpm=600,Func<int,Reply>? service=null)
        {
            this.name=name;this.tolerance=tolerance;
            this.service=service??(n=>new Reply(n%2==1?8000:3000));
            scanner=new RegionScanner((_,_)=>boxes,true);
            session=new Session(db);queue=new TranslationQueue(session);pace=new TranslationPace(rpm);
        }
        public void Check(bool ok,string reason)
        {
            if(!ok)throw new Exception($"Synthetic {name} {tolerance}% at {now}ms: {reason}");
        }
        public void Advance(int until)
        {
            Check(until>=now && until%10==0,"invalid clock");
            // At a tie, deliver callbacks first, then the 50 ms timer, then the capture.
            while(now<until)
            {
                now+=10;
                for(int i=0;i<running.Count;)
                {
                    var c=running[i];int age=now-c.Start;
                    if((age==600 || age==1800 || age==c.Reply.Delay-100) && focused && validated)
                    {
                        if(session.Preview(c.Ticket,c.Ticket.SafeLine.Text)!=null)preview++;else latePreview++;
                    }
                    if(age<Math.Min(20000,c.Reply.Delay)){i++;continue;}
                    running.RemoveAt(i);
                    var r=c.Ticket;var line=r.SafeLine;
                    if(age>=20000){timeout++;errors++;}
                    else if(c.Reply.Fail)errors++;
                    else
                    {
                        // Even after replacement, inject late callbacks to exercise the ticket guard.
                        string output=c.Reply.Output??"訳"+line.Text;
                        var display=session.Accept(r.Epoch,line.Id,line.Revision,output,out var outcome);
                        if(display!=null)accepted++;
                        else if(outcome=="superseded")stale++;
                        else if(outcome=="invalid_markers")invalid++;
                        else Check(false,"unexpected response: "+outcome);
                    }
                    session.End(r.Epoch);
                }
                if(now%50==0)SendDue();
            }
        }
        void SendDue()
        {
            if(!focused || !validated || errors>=3)return;
            if(pace.Take(queue,running.Count,TimeSpan.FromMilliseconds(now)) is not {} queued)return;
            taken++;
            var r=session.Dispatch(queued);
            if(r==null)return;
            var label=labels[r.Epoch];
            var call=new Call(r,label.Segment,label.Manual,now,service(sent.Count+1));
            running.Add(call);sent.Add(call);peak=Math.Max(peak,running.Count);
            Check(peak<=TranslationQueue.MaxConcurrent && r.SafeLine.Id.StartsWith($"{Zone.Id}:",StringComparison.Ordinal),"slot or zone");
        }
        public void Focus(int at,bool active)
        {
            Advance(at);focused=active;validated=false;
        }
        public void Clear(int at)
        {
            Advance(at);session.ClearHistory();queue.Clear();
            foreach(var call in running)
            {
                var r=call.Ticket;
                Check(session.Preview(r,"遅延")==null && session.Accept(r.Epoch,r.SafeLine.Id,r.SafeLine.Revision,"遅延")==null,"cancelled ticket revived");
                session.End(r.Epoch);cancelled++;
            }
            running.Clear();
        }
        public void Frame(int at,int segment,string text,bool force=false)=>Scan(at,segment,[Box(text)],force);
        public void Reuse(int at,int segment)=>Scan(at,segment,null);
        public void Scan(int at,int segment,Detection[]? input,bool force=false)
        {
            Advance(at);Check(focused,"capture while unfocused");
            if(input!=null){fresh++;boxes=input;}else reused++;
            if(force)queue.Clear();
            bool revalidate=!validated && inferences>0;
            var result=scanner.Next(fresh%2==0?Dark:Light,[Zone],now,revalidate,tolerance,force);
            Check(result.Error==null && result.Inferences==(input==null?0:1),"unexpected inference or scanner error");
            inferences+=result.Inferences;queue.HeldIds=scanner.HeldIds;
            var lines=result.Rows.Select(row=>row.Line).ToArray();
            bool changed=!validated || force || !previous.SequenceEqual(lines);
            validated=true;
            if(!changed)return;
            previous=lines;
            var incoming=session.Begin(lines,force);
            foreach(var r in incoming)labels.Add(r.Epoch,(segment,force));
            queue.Update(incoming,lines.Select(l=>l.Id).Except(session.Visible.Keys));
            SendDue();
        }
        public void Settle(int at,int segment,string text)
        {
            Frame(at,segment,text);Reuse(at+200,segment);
        }
        public int Count=>sent.Count;
        public Call this[int index]=>sent[index];
        public bool Held=>queue.HeldIds?.Count>0;
        public int Accepted=>accepted;
        public int Preview=>preview;
        public int LatePreview=>latePreview;
        public int Invalid=>invalid;
        public int Errors=>errors;
        public int Timeout=>timeout;
        public int Cancelled=>cancelled;
        public int Peak=>peak;
        public string? Visible=>session.Visible.Values.SingleOrDefault();
        public void Report(int[] expected,int history,bool baseline=false)
        {
            Advance(now+21000);
            var actual=sent.Select(c=>c.Segment).ToArray();
            int extra=actual.Length-actual.Distinct().Count(),missed=expected.Except(actual).Count();
            int unwanted=actual.Count(segment=>!expected.Contains(segment));
            string schedule=string.Join(",",sent.Select(c=>$"{c.Segment}{(c.Manual?"M":"")}@{c.Start}"));
            Console.WriteLine($"Synthetic {name} zone={Zone.Id} tol={tolerance}% fresh={fresh} static={reused} ocr={inferences} "+
                $"queued={labels.Count} taken={taken} sent={Count} auto={sent.Count(c=>!c.Manual)} manual={sent.Count(c=>c.Manual)} "+
                $"goal=[{string.Join(",",expected)}] actual=[{schedule}] repeat={extra} unwanted={unwanted} missed={missed} peak={peak} "+
                $"preview={preview} rejectedPreview={latePreview} accepted={accepted} stale={stale} invalid={invalid} "+
                $"timeout={timeout} errors={errors} cancelled={cancelled} history={session.HistoryCount}/{history}");
            Check(taken==pace.Sent && taken==Count && Count==accepted+stale+invalid+errors+cancelled,"ticket accounting");
            if(!baseline)Check(actual.SequenceEqual(expected) && session.HistoryCount==history,"segments or history");
        }
    }

    static void Variants(TermStore db,int pct)
    {
        foreach(var (label,a,b) in new[]{("space","電車を待っています！","電 車を待っています！"),
            ("punct","電車を待っています！","電車を待っています!"),("long","コーヒーを飲む","コ一ヒーを飲む"),
            ("kana","おやっそう…？","おやつそつ…？")})
        {
            var r=new Replay(db,"A01/"+label,pct);
            r.Settle(0,1,a);r.Settle(600,pct==0?2:1,b);
            r.Report(pct==0 ? [1,2] : [1],pct==0?2:1);
            r.Check(r.Accepted==1,"normalization final");
        }

        int[] positions=[1,5,8,12,19,25];new Random(Seed).Shuffle(positions);
        string Variant(int edits)
        {
            var chars=Body.ToCharArray();
            for(int i=0;i<edits;i++)chars[positions[i]]="森湖音雪紙花"[i];
            return new string(chars);
        }
        // Keep the entire matrix identical for the before/after runs. The P0-B goal is
        // printed, not asserted as already implemented. Exact mode is a negative control.
        foreach(int step in new[]{80,120,200,600,0})foreach(int edits in new[]{1,2,3})
        {
            string cadence=step==0?"static":$"{step}ms";
            var r=new Replay(db,$"A02/38/stable-{edits}/{cadence}",pct);
            string variant=Variant(edits);
            r.Check(Body.Length==38 && Body.Zip(variant).Count(p=>p.First!=p.Second)==edits,"bad fixture");
            for(int ms=0;ms<10800;ms+=step==0?120:step)
            {
                int segment=ms<1200 || pct!=0?1:2;
                if(step==0 && ms!=0 && ms!=1200)r.Reuse(ms,segment);
                else r.Frame(ms,segment,ms<1200?Body:variant);
            }
            r.Report(pct==0 ? [1,2] : [1],pct==0?2:1);
            r.Check(r.Count is 1 or 2 && r[0].Ticket.SafeLine.Text==Body && r.Accepted==1 && r.Visible!=null,"stable variant");
        }
        var swing=new Replay(db,"A02/38/oscillate",pct);
        for(int ms=0;ms<10800;ms+=120)
        {
            int edits=ms<1200?0:(ms/120)%4;
            swing.Frame(ms,1,Variant(edits));
        }
        swing.Report([1],1);
        var drift=new Replay(db,"A02/38/cumulative",pct);
        int limit=38*pct/100;
        drift.Settle(0,1,Body);
        // Change one further position per observation, then hold beyond the original anchor's limit.
        for(int i=1;i<=limit+1;i++)drift.Frame(600+i*120,i<=limit?1:2,Variant(i));
        for(int i=1;i<=12;i++)drift.Reuse(600+(limit+1+i)*120,2);
        drift.Report([1,2],2);
        drift.Check(drift[1].Ticket.SafeLine.Text==Variant(limit+1),"cumulative change lost");
    }

    static void Meaning(TermStore db,int pct)
    {
        string changed=Body.Replace('東','西');
        var semantic=new Replay(db,"A03/38/meaning",pct);
        semantic.Settle(0,1,Body);
        for(int ms=1200;ms<=6000;ms+=200)semantic.Frame(ms,2,changed);
        semantic.Report([1,2],2,baseline:pct!=0); // missed=1 measures an allowed false merge.
        var manual=new Replay(db,"A03/38/refresh",pct);
        manual.Settle(0,1,Body);manual.Frame(1200,2,changed);
        manual.Frame(1320,2,changed,true);
        manual.Report([1,2],pct==0?2:1);
        manual.Check(manual[1].Manual && manual[1].Ticket.SafeLine.Text==changed && manual.Accepted==1 &&
            manual.LatePreview>0 && manual.Visible=="訳"+changed,"late fragment or final replaced refresh");
    }

    static void ShortText(TermStore db)
    {
        // Label this drifting patch as background by construction; the same glyph below
        // represents a real key. Do not teach the fixture a blacklist of characters.
        var patch=new Replay(db,"A04/background-only",15);
        for(int i=0;i<18;i++)patch.Scan(i*120,0,[new Detection(i<9?"X":"十",30+i*4,32,52,20,.97)]);
        patch.Report([],0);

        var r=new Replay(db,"A04/background-key-reentry",15);
        r.Settle(0,1,Body);
        for(int i=0;i<20;i++)r.Scan(400+i*120,1,[Box(Body),new Detection(i%2==0?"十":"x",30+i*4,38,52,20,.97)]);
        r.Scan(3000,1,[]);r.Frame(3200,1,Body); // brief obstruction
        r.Settle(3600,2,"X");
        r.Scan(4200,2,[]);r.Reuse(4800,2); // leave, then deliberately repeat the same key
        r.Settle(5000,3,"X");r.Report([1,2,3],3);
        r.Check(r[1].Ticket.SafeLine.Text=="X" && r[2].Ticket.SafeLine.Text=="X","real key suppressed");
    }

    static void ProtectedChanges(TermStore db,int pct)
    {
        foreach(var (label,left,right) in new[]{("digit","120m","121m"),("unit","120m","120s"),
            ("negation","行ける","行けない"),("choice","[X]","[Y]"),("placeholder","{cat}","{car}"),("speaker","甲","乙")})
        {
            Detection Row(string value)=>label=="speaker"?Box(Body) with {Speaker=value}:Box(Body+value);
            var r=new Replay(db,"A05/"+label,pct);
            r.Scan(0,1,[Row(left)]);r.Reuse(200,1);
            r.Scan(600,2,[Row(right)]);r.Reuse(800,2);
            r.Check(r.Count==2,"protected change treated as near");
            r.Report([1,2],2);
            r.Check(r.Accepted==1 && r.Visible?.Contains(right,StringComparison.Ordinal)==true,"old value restored");
        }
        foreach(var (label,bad) in new[]{("missing","訳⟦0⟧"),("duplicate","訳⟦0⟧⟦0⟧⟦1⟧"),("order","訳⟦1⟧⟦0⟧")})
        {
            var r=new Replay(db,"A05/"+label,pct,service:_=>new Reply(300,bad));
            r.Settle(0,1,"進む[X]と戻る[Y]");r.Report([1],1);
            r.Check(r.Invalid==1 && r.Visible==null,"invalid markers displayed");
        }
    }

    static void Dispatch(TermStore db)
    {
        var focus=new Replay(db,"A09/focus-held",rpm:12);
        focus.Settle(0,1,"開始します");focus.Settle(600,2,"保留中の文字列");
        focus.Focus(1000,false);focus.Focus(5600,true);focus.Advance(5800);
        focus.Check(focus.Count==1,"sent before revalidation");
        focus.Frame(6000,3,"新しい場面へ進む");focus.Advance(6200);
        focus.Check(focus.Held && focus.Count==1,"held queue leaked");
        focus.Reuse(6300,3);focus.Report([1,2,3],3);
        focus.Check(!focus.Held && focus[1].Start==6300 && focus[1].Ticket.Recent.Single().Text=="開始します" &&
            focus[2].Ticket.Recent.Last().Text=="保留中の文字列" && focus.Visible=="訳新しい場面へ進む","refocus history");

        var slots=new Replay(db,"A09/four-slots");
        for(int i=0;i<5;i++)slots.Settle(i*400,i+1,$"第{i+1}場面");
        slots.Report([1,2,3,4,5],5);
        slots.Check(slots.Peak==4 && slots[4].Start==3600 && slots.Accepted==1 && slots.Visible=="訳第5場面","slot release or stale result");

        var slow=new Replay(db,"A09/backlog-blank",service:_=>new Reply(5000));
        for(int i=0;i<7;i++)slow.Settle(i*400,i+1,$"第{i+1}場面");
        slow.Frame(2800,0,"最後の");slow.Frame(2900,0,"最後の電車");
        slow.Settle(3000,8,"最後の電車を待っています");
        slow.Scan(3400,0,[]);slow.Reuse(4000,0);
        slow.Check(!slow.Held && slow.Count==4 && slow.Peak==4,"backlog did not survive until blank");
        slow.Report([1,2,3,4,5,6,7,8],8);
        slow.Check(slow[4].Start==5200 && slow[7].Ticket.SafeLine.Text=="最後の電車を待っています" &&
            slow.Preview==0 && slow.LatePreview>0 && slow.Accepted==0 && slow.Visible==null,"partial or late subtitle displayed");

        var cancel=new Replay(db,"A09/clear",rpm:30);
        cancel.Settle(0,1,"開始します");cancel.Settle(600,2,"待機中です");cancel.Clear(1000);
        cancel.Settle(1200,3,"再開します");cancel.Report([1,3],1);
        cancel.Check(cancel.Cancelled==1 && cancel[1].Start==2200 && cancel[1].Ticket.Recent.Length==0 && cancel.Accepted==1,"clear or RPM");

        var failure=new Replay(db,"A09/timeout-pause",service:n=>n==1?new Reply(25000):new Reply(300,Fail:true));
        failure.Settle(0,1,"最初の場面");failure.Advance(20200);
        failure.Focus(20300,false);failure.Focus(20400,true);failure.Frame(20500,1,"最初の場面");
        failure.Settle(21000,2,"次の画面です");failure.Settle(22000,3,"帰ります");failure.Settle(23000,4,"再試行しません");
        failure.Report([1,2,3],3);
        failure.Check(failure.Timeout==1 && failure.Errors==3 && failure.Visible==null,"timeout or automatic retry");

        var continuous=new Replay(db,"A09/continuous",service:_=>new Reply(100));
        for(int i=1;i<=100;i++)continuous.Settle(i*400,i,$"第{i}場面");
        continuous.Report(Enumerable.Range(1,100).ToArray(),20);
        continuous.Check(continuous.Accepted==100,"continuous translation stopped early");
    }

    public static void Run(TermStore db)
    {
        Console.WriteLine($"Synthetic schedule seed={Seed}; actual=segment[M]@dispatchMs, history=actual/goal");
        foreach(int pct in new[]{0,10,15})
        {
            Variants(db,pct);Meaning(db,pct);ProtectedChanges(db,pct);
        }
        ShortText(db);Dispatch(db);
    }
}

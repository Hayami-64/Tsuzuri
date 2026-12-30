using System.IO;
using LingoLayer;
using LingoLayer.Desktop;

static class NoiseChecks
{
    public static void Run()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        try
        {
            using var db=new TermStore(root,"A04");
            foreach(bool batch in new[]{false,true})
                foreach(int percent in new[]{0,10,15})Replay(db,batch,percent);
        }
        finally {if(Directory.Exists(root))Directory.Delete(root,true);}
        Console.WriteLine("A04 glyphs, occlusion, re-entry and force PASS");
    }

    // A moving edge triggers fresh OCR; reusing the same frame exercises Pending.
    static Pixels Frame(int edge,byte background=0)
    {
        var bytes=new byte[192*96*4];
        if(background!=0)Array.Fill(bytes,background);
        for(int y=0;y<96;y++)Array.Fill(bytes,(byte)255,(y*192+edge)*4,16);
        return new(bytes,192,96);
    }

    static void Replay(TermStore db,bool batch,int percent)
    {
        var zone=new OcrZone(1,new(0,0,1,1),"日语");
        var session=new Session(db);
        var sent=new List<Request>();
        Detection[] raw=[];
        var scanner=new RegionScanner((_,_)=>raw,batch);
        var frame=Frame(4);
        int edge=4;
        void Check(bool ok,string label)
        {
            if(!ok)throw new Exception($"A04 {batch}/{percent}% {label}: {sent.Count} dispatches");
        }
        Line[] Step(int ms,Detection[]? fresh=null,bool force=false,bool refocus=false,OcrZone[]? zones=null,byte background=0)
        {
            if(fresh!=null){raw=fresh;frame=Frame(edge+=4,background);}
            var result=scanner.Next(frame,zones??[zone],ms,refocus,percent,force);
            Check(result.Error==null && result.Inferences==(fresh==null?0:1),$"OCR at {ms}");
            var lines=result.Rows.Select(r=>r.Line).ToArray();
            foreach(var request in session.Begin(lines,force))
                sent.Add(session.Dispatch(request)??throw new Exception("A04 stale ticket"));
            return lines;
        }

        if(batch)
        {
            var originalBody=new Detection("Please open this door",8,8,162,18,.98);
            var key=new Detection("Q",10,62,20,20,.71);
            Step(0,[originalBody,key]);
            for(int i=200;i<2400;i+=200)Step(i);
            Check(sent.Count==1 && sent.Single().SafeLine.Text.Contains("Q"),"static weak key produced a partial ticket");
            scanner.Reset();session.Reset();sent.Clear();
        }
        var glyph=new Detection("門",10,12,20,20,.98);
        var weak=glyph with {Confidence=.71};
        Step(0,[weak]);Step(100);Step(200);Step(300,[]);
        Step(400,[glyph with {Width=40}]);Step(600);Step(700,[]);
        for(int i=0;i<10;i++)Step(800+i*100,[glyph with {X=10+4*i}]);
        Step(1800,[]);
        Check(sent.Count==0,"flash or drifting background");

        var body=new Detection("この橋を渡ります。",8,8,162,18,.98);
        for(int i=0;i<6;i++)Step(1900+i*100,[body,weak with {Y=62,X=10+i*5,Width=40}]);
        Check(sent.Count==1 && sent[0].SafeLine.Text==body.Text,"decoration in payload");
        foreach(var choice in new[]{glyph with {Text="X",Width=36},glyph with {Text="はい",Width=40},glyph})
        {
            int ms=2500+sent.Count*400;
            int before=sent.Count;
            Step(ms,[choice]);
            Check(Step(ms+200).Single().Text==choice.Text && sent.Count==before+1,"key, option or glyph");
        }
        var original=sent.Last();
        Check(Step(4100,[]).Length==1 && scanner.HeldIds.Contains(original.SafeLine.Id),"hold on occlusion");
        Step(4300,[glyph]);
        Check(sent.Count==4 && scanner.HeldIds.Count==0,"short dropout resent");
        Step(4500,[],background:160);Step(4700,[],background:80);
        Check(Step(4900,[]).Length==1 && Step(5000).Length==0,"fade timeout");
        Step(5100,[glyph]);Step(5300);
        Check(sent.Count==5 && sent.Last().Epoch!=original.Epoch && session.Preview(original,"旧")==null &&
            session.Accept(original.Epoch,original.SafeLine.Id,original.SafeLine.Revision,"旧")==null,"re-entry or stale response");

        Step(5400,[],force:true);
        Step(5500,[weak]);Step(5700);Step(5900);Step(6100);
        Check(sent.Count==6,"stable weak glyph never released");
        Step(6200,[]);Step(6400,[weak]);Step(6800);
        Check(sent.Count==6 && scanner.HeldIds.Count==0,"confirmed weak glyph lost on dropout");
        Check(Step(6900,[],force:true).Length==0 && sent.Count==6,"forced empty");
        Step(7000,[weak]);Step(7100);
        Step(9000,[weak],refocus:true);Step(9200);
        Check(sent.Count==6,"time away counted as evidence");
        Check(Step(9201,[weak],force:true).Single().Text==weak.Text && sent.Count==7,"force during observation");
        Check(Step(9300,zones:[zone with {Paused=true}]).Length==0,"pause");
        Step(9400,[glyph]);Step(9600);
        Check(Step(9700,zones:[]).Length==0,"delete");
        Step(9800,[glyph]);Step(10000);
        Check(sent.Count==9,"resume or recreate reused a ticket");
        Step(10100,[body],background:140);Step(10300);
        Step(10400,[glyph]);Step(10600);
        Check(sent.Count==11 && sent[^2].SafeLine.Text==body.Text && sent[^1].SafeLine.Text==glyph.Text,"scene cut A-B-A");
    }
}

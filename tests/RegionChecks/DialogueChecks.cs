using System.Diagnostics;
using System.IO;
using LingoLayer;
using LingoLayer.Desktop;

static class DialogueChecks
{
    public static void Layout()
    {
        Detection Box(string text,int x,int y,int w,int h)=>new(text,x,y,w,h,.98);
        var body=Box("街の喧噪の中に立っている時とは打って変わって、ここは",212,64,887,40);
        var tail=Box("とても静かだ…",217,113,276,34);
        var ruby=Box("けんそう",283,53,64,17);
        var prompt=Box("O",487,134,11,11);
        var rows=DialogueLayout.Join([ruby,body,tail,prompt]);
        if(rows.Length!=1 || rows[0].Text!=body.Text+tail.Text+"。")throw new Exception("Detached period/ruby");
        if(!rows.SequenceEqual(DialogueLayout.Join([body,tail with {Text="とても静かだ…。▼"},Box("√",523,120,16,19)])))throw new Exception("Cursor changed paragraph");
        if(DialogueLayout.Join([body,tail with {Text="待って！"}]).Single().Text==rows[0].Text) throw new Exception("Text change swallowed");
        if(DialogueLayout.Join([body with {Text="山田: 待って"},tail]).Length!=2 || DialogueLayout.Join([body,tail with {Y=260}]).Length!=2 ||
           DialogueLayout.Join([body with{Text="行きますか？"},tail with {Text="行きません"}]).Length!=2)throw new Exception("Chat, distant rows or choices merged");
        var chunks=new[]{Box("ハレ",414,0,82,27),Box("「そうだ！",409,48,180,46),Box("一緒にいて、これから恋人の好きになればいい",637,45,790,50),Box("じゃん。超名案！」",411,99,330,48)};
        var joined=DialogueLayout.Join(chunks);
        var tracker=new Tracker();tracker.Push(joined,235);
        var speech=tracker.Push(joined,235).Single().Line;
        if(speech.Speaker!="ハレ" || speech.Text!=string.Concat(chunks.Skip(1).Select(c=>c.Text)) || speech.Kind!="dialogue")throw new Exception("speaker or fragmented quotation");
        if(DialogueLayout.Join([Box("「そうだ！」",409,48,180,46),Box("「いいえ」",410,99,180,46)]).Length!=2)throw new Exception("Separate quotes merged");
        using var mat=new OpenCvSharp.Mat(160,1530,OpenCvSharp.MatType.CV_8UC3);
        var first=Box("…でも",56,6,99,37);var rest=Box("この前のお礼もまだなのに。",180,5,1118,37);
        string complete=first.Text+"、"+rest.Text;
        var combined=DialogueLayout.RejoinLine(mat,[rest,first],_=> (complete,.99));
        if(combined.Single().Text!=complete)throw new Exception("Reversed same-line subtitle");
        Stabilize();
        MovingCursor();
        Console.WriteLine("Dialogue layout PASS");
    }
    static void Stabilize()
    {
        var filter=new ZoneStability();
        var line=new Detection("これは画面の下に表示される長い台詞です。",369,27,1073,36,.99);
        var noise=new Detection("字",501,97,76,46,.95);
        for(int i=0;i<30;i++)
        {
            var rows=filter.Filter(i%8==7?[line]:[line,noise with {X=501+i%6*3,Text=i%8<3?"9":"字"}],10,i*80,false);
            if(rows.Length!=1 || rows[0]!=line)throw new Exception("wandering single glyph accepted");
        }
        var split=filter.Filter([line with{Text=line.Text[..8],Width=400},line with{Text=line.Text[8..],X=770,Width=672}],10,2500,false);
        if(split.Length!=1 || split[0]!=line)throw new Exception("whole zone split jitter");
        if(filter.Filter([line,noise],10,2600,true).Length!=2 || filter.Filter([noise],10,2700,false).Length!=1)throw new Exception("forced or standalone character lost");
        var scanner=new RegionScanner((_,_)=>[line,noise with {Width=36,Height=36}]);
        var zone=new OcrZone(1,new(0,0,1,1),"英语");
        var still=new Pixels(new byte[1500*180*4],1500,180);
        for(int i=0;i<8;i++)
        {
            var rows=scanner.Next(still,[zone],i*80,tolerance:10).Rows;
            if(i<5 && rows.Length>1 || i==7 && rows.Length!=2)throw new Exception("stable short choice not confirmed");
        }
    }
    static void MovingCursor()
    {
        var zone=new OcrZone(2,new(0,0,1,1),"基础");
        var line=new Detection("「次はテストです」",30,47,654,50,.99);
        var cursor=new Detection("V",717,66,29,23,.95);
        Pixels Frame(int top,bool edit=false)
        {
            var bytes=new byte[850*135*4];Array.Fill(bytes,(byte)95);
            for(int j=0;j<20;j++)for(int i=j*4/5;i<32-j*4/5;i++)
                Array.Fill(bytes,(byte)255,4*((top+j)*850+715+i),3);
            if(edit)Array.Clear(bytes,4*(65*850+434),120);
            return new(bytes,850,135);
        }
        var sample=Frame(69);
        using var bgra=OpenCvSharp.Mat.FromPixelData(sample.Height,sample.Width,OpenCvSharp.MatType.CV_8UC4,sample.Bgra);
        using var bgr=bgra.CvtColor(OpenCvSharp.ColorConversionCodes.BGRA2BGR);
        var marker=new OpenCvSharp.Rect(cursor.X,cursor.Y,cursor.Width,cursor.Height);
        if(!DialogueLayout.CursorBox(bgr,marker))throw new Exception("First-frame triangle not recognized");
        using(var filled=new OpenCvSharp.Mat(bgr,marker))filled.SetTo(OpenCvSharp.Scalar.White);
        if(DialogueLayout.CursorBox(bgr,marker))throw new Exception("Solid edit mistaken for cursor");
        var moving=new RegionScanner((p,_)=>[line]);
        var lit=Frame(69);var lower=Frame(82);
        if(!DialogueLayout.OnlyTriangle(lit,lower,0,0,line with {Width=720}))throw new Exception("Cursor merged into text box");
        int calls=0;
        for(int i=0;i<12;i++)calls+=moving.Next(Frame(i%2==0?69:82),[zone],i*180).Inferences;
        if(calls!=1 || moving.Next(Frame(82,true),[zone],2400).Inferences!=1)throw new Exception($"Bouncing triangle or real edit: {calls}");
    }
    public static void Run(string off,string on)
    {
        var page=Vision.Sample(off);var arrow=Vision.Sample(on);
        var zone=new OcrZone(1,new(0,0,1,1),"基础");
        using var vision=new Vision();
        int calls=0,requests=0;
        var scanner=new RegionScanner((p,lang)=>{
            var watch=Stopwatch.StartNew();var raw=vision.Scan(p,lang);calls++;
            Console.WriteLine($"{vision.Backend} {vision.GpuError} OCR {watch.ElapsedMilliseconds}ms: {string.Join("; ",raw.Select(d=>$"{d.Text} ({d.X},{d.Y} {d.Width}x{d.Height})"))}");
            return raw;
        });
        string scratch=Path.Combine(AppContext.BaseDirectory,Guid.NewGuid().ToString("N"));
        try
        {
            using var db=new TermStore(scratch,"sample");var session=new Session(db);
            List<Request> work=[];
            for(int i=0;i<16;i++)
            {
                var result=scanner.Next(i/2%2==0?page:arrow,[zone],i*250);
                if(result.Error!=null)throw new Exception(result.Error);
                var lines=result.Rows.Select(r=>r.Line).ToArray();
                var jobs=session.Begin(lines);requests+=jobs.Length;work.AddRange(jobs);
                if(i==12 && work.Count>0){var r=work[0];session.Accept(r.Epoch,r.SafeLine.Id,r.SafeLine.Revision,"这里很安静。");}
            }
            Console.WriteLine($"Blink 16 frames: {calls} inferences, {requests} requests, {session.Visible.Count} visible");
            if(requests!=1 || session.Visible.Count!=1 || calls>3)throw new Exception("page invalidated by cursor");
            var text=work.Single().SafeLine.Text;
            Console.WriteLine(text);
            if(!text.StartsWith("街の喧噪の中に立っている時とは打って変わって、ここはとても静かだ") || text.Contains('▼'))throw new Exception("Wrong paragraph");
            var warm=new List<long>();
            for(int i=0;i<5;i++)
            {
                var sw=Stopwatch.StartNew();var raw=vision.Scan(i%2==0?page:arrow,"基础");warm.Add(sw.ElapsedMilliseconds);
                if(DialogueLayout.Join(raw).Single().Text!=text) throw new Exception("Different first-frame interpretation");
            }
            Console.WriteLine($"Two-line warm ms: {string.Join(", ",warm)}; median {warm.Order().ElementAt(2)}");
            var changed=new Pixels((byte[])page.Bgra.Clone(),page.Width,page.Height);
            for(int y=119;y<=142;y++)for(int x=518;x<=541;x++)Array.Clear(changed.Bgra,4*(y*page.Width+x),3);
            if(scanner.Next(changed,[zone],4300).Inferences!=1)throw new Exception("Non-triangular edit ignored");
        }
        finally {if(Directory.Exists(scratch))Directory.Delete(scratch,true);}
    }
}

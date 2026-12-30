namespace LingoLayer.Desktop;

internal sealed record OcrZone(int Id,ScanArea Area,string Language,int Interval=80,bool Paused=false)
{
    public static readonly string[] Languages=["基础","阿拉伯文","越南语","泰语","缅甸语","韩语","拉丁字母","西里尔字母","天城文","日语","英语",VerticalText.Japanese,VerticalText.Chinese];
    public string? Hint=>Language switch {"泰语"=>"th","缅甸语"=>"my","阿拉伯文"=>"ar","越南语"=>"vi","韩语"=>"ko","日语" or VerticalText.Japanese=>"ja","英语"=>"en",_=>null};
    public static string Label(string language)=>language=="基础"?"自动 · 语言和横竖排":language;
    public string? SourceHint(string text)
    {
        if(Language!="基础")return Hint;
        if(text.Any(c=>c is >= 'ぁ' and <= 'ヿ' or >= 'ｦ' and <= 'ﾟ'))return "ja";
        if(text.Any(c=>c is >= '가' and <= '힣'))return "ko";
        if(text.Any(c=>c is >= '㐀' and <= '鿿'))return "zh";
        if(text.Any(c=>c is >= 'ก' and <= '๛'))return "th";
        if(text.Any(c=>c is >= 'ء' and <= 'ي'))return "ar";
        if(text.Any(c=>c is >= 'က' and <= '႟'))return "my";
        if(text.Any(c=>c is >= 'Ạ' and <= 'ỹ' or 'đ' or 'Đ'))return "vi";
        return text.Any(char.IsAsciiLetter) && !text.Any(c=>c>127 && char.IsLetter(c))?"en":null;
    }
    internal System.Windows.Int32Rect Bounds(int width,int height)
    {
        int x=(int)(Area.Left*width),y=(int)(Area.Top*height);
        return new(x,y,(int)Math.Ceiling(Area.Right*width)-x,(int)Math.Ceiling(Area.Bottom*height)-y);
    }
    public string? Name {get;init;}
    internal static string? CleanName(string? name)
    {
        if(string.IsNullOrWhiteSpace(name))return null;
        var trimmed=name.Trim();
        return trimmed.Length<=32 && !trimmed.Any(char.IsControl)?trimmed:null;
    }
    [System.Text.Json.Serialization.JsonIgnore] public int Number {get;init;}
    [System.Text.Json.Serialization.JsonIgnore] public string DefaultLabel=>Id==0?"全窗口":"区域 "+(Number==0?Id:Number);
    public string ShortLabel=>CleanName(Name)??DefaultLabel;
    public override string ToString()=>$"{ShortLabel}  ·  {Label(Language)}  {(Paused?"已暂停":Interval+" ms")}";
}

internal sealed record ScanResult(Tracked[] Rows,int Inferences,string? Error,int Suppressed=0,int Marks=0,int Detections=0,double ConfidenceSum=0);

// One worker owns all native predictors. Round-robin at most one inference per
// turn, so a cold model or animated area cannot queue stale captures behind it.
internal sealed class RegionScanner(Func<Pixels,string,Detection[]> scan,bool batchZones=false,bool consensus=false)
{
    public Action<int,bool>? OnSample {get;init;}
    public Action<int,long,Detection[]>? OnRecognition {get;init;}
    public Action<int,long,ZoneBatch>? OnDecision {get;init;}
    sealed class State(OcrZone zone,int serial)
    {
        public readonly OcrZone Zone=zone;
        public readonly string Prefix=$"{zone.Id}:{serial}:";
        public readonly Tracker Tracker=new();
        public readonly ZoneBatch Batch=new();
        public readonly ZoneStability Stability=new();
        public Pixels? Previous;
        public long Due,Audited;
        public Tracked[] Rows=[];
        public Detection[]? Pending;
        public Detection? Tail;
        public string? Error;
    }
    readonly Dictionary<int,State> states=[];
    int serial,cursor,width,height;
    public bool SimilarityHint {get;private set;}
    // Read after Next completes. A zone skipped by the one-inference budget
    // keeps its original deadline (zero for a new zone) and gets the next turn.
    internal long? NextDue
    {
        get
        {
            long? due=null;
            foreach(var s in states.Values)
                if(s.Error==null && (due==null || s.Due<due))due=s.Due;
            return due;
        }
    }
    public IReadOnlySet<string> HeldIds=>states.Values.Where(s=>s.Batch.Hold || s.Stability.HoldingLines).SelectMany(s=>s.Rows.Select(r=>r.Line.Id)).ToHashSet();
    public HashSet<string> ActivePrefixes()=>states.Values.Select(s=>s.Prefix).ToHashSet();
    public void Reset()=>states.Clear();
    public ScanResult Next(Pixels frame,OcrZone[] zones,long now,bool revalidate=false,int tolerance=0,bool force=false)
    {
        SimilarityHint=false;
        if(force)revalidate=true;
        if(frame.Width!=width || frame.Height!=height){Reset();width=frame.Width;height=frame.Height;}
        foreach(int key in states.Keys.Where(id=>!zones.Any(z=>z.Id==id && !z.Paused)).ToArray()) states.Remove(key);
        var active=zones.Where(z=>!z.Paused).Select(z=>{
            if(!states.TryGetValue(z.Id,out var s) || s.Zone!=z) states[z.Id]=s=new State(z,++serial);
            return s;
        }).ToArray();
        int calls=0,start=cursor,suppressed=0,marks=0,detections=0;
        double confidence=0;
        for(int i=0;i<active.Length;i++)
        {
            int index=(start+i)%active.Length;
            var s=active[index];var z=s.Zone;
            if(force)s.Error=null;
            if((!revalidate && now<s.Due) || s.Error!=null) continue;
            s.Due=now+z.Interval;
            var bounds=z.Bounds(width,height);
            int x=bounds.X,y=bounds.Y,w=bounds.Width,h=bounds.Height;
            if(w<8 || h<8) continue;
            bool vote=consensus && batchZones && z.Id>0 && tolerance>0;
            // Never count a cached Pending result as another vote. A static
            // caption needs a finite burst of real scans, then returns to idle.
            bool refresh=vote && (revalidate || s.Batch.Waiting || s.Stability.Waiting);
            bool same=!force && !refresh && s.Previous!=null && (Unchanged(frame,s.Previous,x,y,!revalidate && now-s.Audited<1500) ||
                (s.Tail!=null && DialogueLayout.OnlyTriangle(frame,s.Previous,x,y,s.Tail)));
            Detection[] boxes;
            if(same)
            {
                if(s.Pending==null) continue;
                boxes=s.Pending;s.Pending=null;
            }
            else
            {
                // Both change checks have finished reading this zone's last frame.
                // The synchronous scan borrows the crop only until it returns.
                var crop=Crop(frame,x,y,w,h,s.Previous);
                s.Previous=crop;s.Audited=now;
                cursor=index+1;calls++;
                try
                {
                    var raw=scan(crop,z.Language);
                    OnSample?.Invoke(z.Id,s.Batch.Waiting || s.Stability.Waiting);
                    OnRecognition?.Invoke(z.Id,now,raw);
                    detections+=raw.Length;confidence+=raw.Sum(d=>d.Confidence);
                    if(z.Language is "基础" or "日语")
                    {
                        s.Tail=raw.Where(d=>d.Width>d.Height && d.Text.Any(c=>c is >= 'ぁ' and <= 'ヿ' or >= '一' and <= '鿿' or '」' or '』' or '。'))
                            .OrderBy(d=>d.Y+d.Height/2).ThenBy(d=>d.X+d.Width).LastOrDefault();
                        raw=DialogueLayout.Join(raw);
                    }
                    boxes=raw.Where(d=>d.Confidence>=.62 && !string.IsNullOrWhiteSpace(d.Text))
                        .Select(d=>d with {X=d.X+x,Y=d.Y+y}).ToArray();
                }
                catch(Exception ex) {s.Error=$"{z.Language} 识别失败：{ex.GetType().Name}，请检查模型";s.Rows=[];continue;}
                s.Pending=vote?null:boxes;
            }
            bool waiting=s.Stability.Waiting;
            // In voting mode keep the isolated-glyph checks, but do not feed
            // copies of the old text into the window as fresh observations.
            var filtered=s.Stability.Filter(boxes,vote?0:tolerance,now,force,revalidate,s.Rows is [var visible]?visible.Box:null);
            if(batchZones && z.Id>0)
            {
                // Exclude unconfirmed glyphs from both the key and the payload.
                // Layout-only stabilization still compares against the anchor.
                var payload=s.Stability.ObservingGlyph?filtered:boxes;
                // Do not issue a partial ticket and then a second one for the same
                // static frame. Drifting decorations must not starve the main body.
                if(s.Stability.StableCandidate && s.Rows.Length==0 && filtered.Length!=0)
                {
                    if(!vote)s.Pending=boxes;
                    suppressed++;
                    if(!revalidate && calls!=0)break;
                    continue;
                }
                var previousReason=s.Batch.Reason;
                s.Rows=vote?s.Batch.Observe(payload,z,s.Prefix,now,tolerance,force,revalidate):
                    s.Batch.Update(payload,z,s.Prefix,now,tolerance,force,revalidate,s.Stability.Waiting?filtered:null);
                SimilarityHint|=s.Batch.SimilarityHint;
                if(previousReason!=s.Batch.Reason || force)OnDecision?.Invoke(z.Id,now,s.Batch);
                suppressed+=s.Batch.Suppressed;marks+=s.Batch.IgnoredMarks;
                if(!vote && (s.Batch.Waiting || s.Stability.Waiting))s.Pending=boxes;
                if(!revalidate && calls!=0)break;
                continue;
            }
            if(s.Stability.HoldLines(filtered,!revalidate && s.Rows.Length!=0,now))
            {
                s.Pending=boxes;suppressed++;
                if(calls!=0)break;
                continue;
            }
            if(s.Stability.Waiting)suppressed++;
            // An accepted delayed line still needs a second tracker sample on a static frame.
            if(s.Stability.Waiting || waiting)s.Pending=boxes;
            var rows=s.Tracker.Push(filtered,height,tolerance,force);
            s.Rows=rows.Select(r=>new Tracked(r.Line with {
                Id=s.Prefix+r.Line.Id,Scope=s.Prefix+r.Line.Scope,Hint=z.SourceHint(r.Line.Text),
                Kind=z.Id!=0 && r.Line.Kind=="unknown"?"subtitle":r.Line.Kind},r.Box)).ToArray();
            if(!revalidate && calls!=0) break;
        }
        return new(active.SelectMany(s=>s.Rows).ToArray(),calls,active.FirstOrDefault(s=>s.Error!=null)?.Error,suppressed,marks,detections,confidence);
    }

    internal static Pixels Crop(Pixels frame,int x,int y,int w,int h,Pixels? reuse=null)
    {
        if(x<0 || y<0 || w<=0 || h<=0 || w>frame.Width-x || h>frame.Height-y ||
            !OcrEnhance.Readable(frame)) throw new ArgumentOutOfRangeException(nameof(frame));
        int length=checked(w*h*4);
        var result=reuse!=null && reuse.Width==w && reuse.Height==h && reuse.Bgra.Length==length &&
            reuse.Bgra!=frame.Bgra ? reuse : new Pixels(new byte[length],w,h);
        if(NativePixels.Crop?.Invoke(frame.Bgra,(nuint)frame.Bgra.Length,(nuint)frame.Width,(nuint)frame.Height,
            (nuint)x,(nuint)y,(nuint)w,(nuint)h,result.Bgra,(nuint)length)==0) return result;
        for(int j=0;j<h;j++)
            Buffer.BlockCopy(frame.Bgra,((j+y)*frame.Width+x)*4,result.Bgra,j*w*4,w*4);
        return result;
    }

    // Compare signed strong edges in small tiles against the last *inferred*
    // frame. A one-character edit must not disappear into a screen-wide average.
    static bool Unchanged(Pixels frame,Pixels old,int x,int y,bool allowMotion)
    {
        int w=old.Width,h=old.Height,stride=frame.Width*4;
        bool exact=true;
        for(int j=0;j<h;j++) if(!frame.Bgra.AsSpan((j+y)*stride+x*4,w*4).SequenceEqual(old.Bgra.AsSpan(j*w*4,w*4))) {exact=false;break;}
        if(exact || !allowMotion) return exact;
        static int L(byte[] p,int i)=>(p[i]+p[i+1]*2+p[i+2])>>2;
        static int Edge(int d)=>d>56?1:d< -56?-1:0;
        for(int by=1;by<h-1;by+=16) for(int bx=1;bx<w-1;bx+=16)
        {
            int changes=0;
            for(int j=by;j<Math.Min(h-1,by+16);j+=2) for(int k=bx;k<Math.Min(w-1,bx+16);k++)
            {
                int a=(y+j)*stride+(x+k)*4,b=(j*w+k)*4;
                if(Edge(L(frame.Bgra,a+4)-L(frame.Bgra,a-4))!=Edge(L(old.Bgra,b+4)-L(old.Bgra,b-4)) ||
                   Edge(L(frame.Bgra,a+stride)-L(frame.Bgra,a-stride))!=Edge(L(old.Bgra,b+4*w)-L(old.Bgra,b-4*w)))
                    if(++changes>=7) return false;
            }
        }
        return true;
    }
}

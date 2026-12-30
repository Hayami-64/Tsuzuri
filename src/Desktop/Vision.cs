using OpenCvSharp;
using Sdcb.PaddleInference;
using Sdcb.PaddleOCR;
using Sdcb.PaddleOCR.Models.Local;
using System.IO;

namespace LingoLayer.Desktop;

// Saved numerically. Auto is the original Medium + Small review policy.
internal enum OcrModelChoice { Auto=0, Medium=1, Small=2, Meiki=3, KoreanV6=4 }

internal sealed class Vision : IDisposable
{
    internal OcrModelChoice Choice {get;set;}
    MeikiReader? meiki;
    GpuRecognizer? korean;
    bool ExtendedLatin(string lang)=>lang=="拉丁字母" && Choice is OcrModelChoice.Medium or OcrModelChoice.Small;
    bool UseKorean(string lang)=>Choice==OcrModelChoice.KoreanV6 && lang=="韩语";
    readonly Dictionary<string,(PaddleOcrAll Engine,long LastUse)> engines = [];
    long lastReview,lastDetection;
    // Allow one more attempt on the next use if an evicted session fails to reload.
    bool reloadingReview,reloadingDetector;
    BurmeseOcr? burmese,vietnamese;
    GpuRecognizer? gpu,retryGpu;
    GpuDetector? detector;
    readonly Func<GpuRecognizer> createGpu;
    public Vision() : this(static ()=>new GpuRecognizer()) { }
    readonly Func<GpuDetector> createDetector;
    internal Vision(Func<GpuRecognizer> createGpu,Func<GpuDetector>? createDetector=null)
    {
        this.createGpu=createGpu;
        this.createDetector=createDetector??(static ()=>new GpuDetector());
    }
    bool retryFailed;
    readonly Dictionary<string,GpuRecognizer> specialists=[];
    readonly HashSet<string> disabled=[];
    bool gpuFailed;
    public string Backend {get;private set;}="CPU";
    internal string? GpuError {get;private set;}
    (string Text,double Score) ReadLine(Mat line,string lang,bool vertical=false)
    {
        if(!vertical && Choice==OcrModelChoice.Meiki && lang is "基础" or "日语" && !disabled.Contains("meiki"))
        {
            try
            {
                if((meiki??=new()).Read(line) is {Score:>=.62} result)
                {Backend="MeikiOCR · CPU";return result;}
            }
            catch(Exception){disabled.Add("meiki");meiki?.Dispose();meiki=null;}
        }
        if(UseKorean(lang) && !disabled.Contains("korean-v6"))
        {
            try
            {
                if((korean??=new("korean-v6")).Read(line) is {Score:>=.62} result && !string.IsNullOrWhiteSpace(result.Text))
                {Backend="Korean v6 Small · GPU";return result;}
            }
            catch(Exception ex){GpuError=ex.GetBaseException().Message;disabled.Add("korean-v6");korean?.Dispose();korean=null;}
        }
        bool common=lang is "基础" or "日语" or "英语" || ExtendedLatin(lang);
        if(common && Choice==OcrModelChoice.Small && !retryFailed)
        {
            try
            {
                if((retryGpu??=new("v6retry")).Read(line) is {} result && !string.IsNullOrWhiteSpace(result.Text))
                {Backend="v6 Small · GPU";return result;}
            }
            catch(Exception){retryFailed=true;retryGpu?.Dispose();retryGpu=null;}
        }
        if(!gpuFailed && common)
        {
            try
            {
                var result=(gpu??=createGpu()).Read(line);
                // Tight detection boxes (especially a clipped speaker name) may need a margin.
                if((result==null || result.Value.Score<.87) && line.Height>=8 && line.Width>=line.Height*.45)
                {
                    int pad=Math.Max(2,line.Height/8);
                    using var padded=new Mat();
                    Cv2.CopyMakeBorder(line,padded,pad,pad,pad,pad,BorderTypes.Replicate|BorderTypes.Isolated);
                    var retry=gpu.Read(padded);
                    if(retry is {} alt && (result==null || alt.Score>result.Value.Score))result=retry;
                }
                if(result is {Score:>=.87} match && !string.IsNullOrWhiteSpace(match.Text))
                {Backend="v6 Medium · GPU";return match;}
                // Recheck difficult crops without loading the entire CPU detection stack.
                if(Choice==OcrModelChoice.Medium && result is {} medium && !string.IsNullOrWhiteSpace(medium.Text))
                {Backend="v6 Medium · GPU";return medium;}
                if(Choice is not (OcrModelChoice.Small or OcrModelChoice.Medium) && !retryFailed && line.Width>=line.Height*.4 && line.Width<=line.Height*66)
                {
                    try
                    {
                        var second=(retryGpu??=new("v6retry")).Read(line);
                        reloadingReview=false;
                        lastReview=Environment.TickCount64;
                        if(second is {} candidate && (result==null || candidate.Score>result.Value.Score))result=candidate;
                        Backend="v6 GPU · 复核";
                        return result??("",0);
                    }
                    catch(Exception)
                    {
                        retryFailed=!reloadingReview;
                        reloadingReview=false;
                        retryGpu?.Dispose();retryGpu=null;
                    }
                }
            }
            catch(Exception ex)
            {
                GpuError=ex.GetBaseException().Message;
                gpuFailed=true;gpu?.Dispose();gpu=null;
                detector?.Dispose();detector=null;
                // Rechecks are reachable only through the main GPU recognizer.
                retryGpu?.Dispose();retryGpu=null;
            }
        }
        if(lang is "泰语" or "阿拉伯文" && !disabled.Contains(lang))
        {
            try
            {
                if(!specialists.TryGetValue(lang,out var reader))
                    specialists[lang]=reader=new GpuRecognizer(lang=="泰语"?"gpu-th":"gpu-arabic");
                if(reader.Read(line) is {Score:>=.87} fast && !string.IsNullOrWhiteSpace(fast.Text))
                {Backend="v5 GPU";return fast;}
            }
            catch(Exception ex)
            {
                disabled.Add(lang);GpuError=ex.GetBaseException().Message;
                if(specialists.Remove(lang,out var failed))failed.Dispose();
            }
        }
        Backend="CPU";
        using var fallback=UseEngine(lang);
        var cpu=fallback.Engine.Recognizer.Run(line);
        return (cpu.Text,cpu.Score);
    }
    // Do not run fallback logic on synthetic text. VisionPool discards a failed warmup.
    internal void WarmUp()
    {
        using var image=new Mat(48,224,MatType.CV_8UC3,Scalar.All(255));
        Cv2.PutText(image,"TEST 123",new Point(12,35),HersheyFonts.HersheySimplex,1,Scalar.All(0),2);
        switch(Choice)
        {
            case OcrModelChoice.Small:
                if(!retryFailed)(retryGpu??=new("v6retry")).Read(image);
                break;
            case OcrModelChoice.Meiki:
                if(!disabled.Contains("meiki"))(meiki??=new()).Read(image);
                break;
            case OcrModelChoice.KoreanV6:
                if(!disabled.Contains("korean-v6"))(korean??=new("korean-v6")).Read(image);
                break;
            default:
                if(!gpuFailed)(gpu??=createGpu()).Read(image);
                break;
        }
    }

    public static Pixels Sample(string? file=null)
    {
        using var mat = Cv2.ImDecode(File.ReadAllBytes(file ?? Path.Combine(AppContext.BaseDirectory,"mixed.png")),ImreadModes.Color);
        if(mat.Empty() || (long)mat.Width*mat.Height>32000000) throw new InvalidDataException();
        using var bgra = mat.CvtColor(ColorConversionCodes.BGR2BGRA);
        bgra.GetArray(out Vec4b[] values);
        return new(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()).ToArray(), mat.Width, mat.Height);
    }

    // Start the idle interval after inference, even for a slow CPU page.
    readonly struct EngineLease(Vision owner,string name,PaddleOcrAll engine) : IDisposable
    {
        public PaddleOcrAll Engine=>engine;
        public void Dispose()=>owner.engines[name]=(engine,Environment.TickCount64);
    }

    EngineLease UseEngine(string name)
    {
        if(name is "英语" or "日语")name="基础";
        if(engines.TryGetValue(name,out var cached))return new(this,name,cached.Engine);
        var folder=name switch {
            "韩语"=>"korean", "越南语" or "拉丁字母"=>"latin", "西里尔字母"=>"cyrillic",
            "泰语"=>"th", "阿拉伯文"=>"arabic", "天城文"=>"devanagari", _=>null
        };
        var model=LocalFullModels.ChineseV5;
        if(folder!=null) model=new Sdcb.PaddleOCR.Models.FullOcrModel(model.DetectionModel,
            Sdcb.PaddleOCR.Models.RecognizationModel.FromDirectoryV5(Path.Combine(AppContext.BaseDirectory,"models",folder)));
        var engine=new PaddleOcrAll(model,PaddleDevice.OneDnn(1,6))
            {Enable180Classification=false,AllowRotateDetection=false};
        return new(this,name,engine);
    }

    public Detection[] Scan(Pixels pixels,string extra)
    {
        Backend="CPU";
        if(extra is "缅甸语" or "越南语")
        {
            var local=extra=="缅甸语"?(burmese??=new()):(vietnamese??=new("vie"));
            return local.Scan(pixels).Select(d=>d with {Text=d.Text.Normalize()}).ToArray();
        }
        if(Choice==OcrModelChoice.KoreanV6 && extra=="基础")extra="韩语";
        using var raw=Mat.FromPixelData(pixels.Height,pixels.Width,MatType.CV_8UC4,pixels.Bgra);
        using var bgr=raw.CvtColor(ColorConversionCodes.BGRA2BGR);
        bool vertical=extra is VerticalText.Japanese or VerticalText.Chinese;
        if(vertical || (extra is "基础" or "日语" && !UseKorean(extra) && pixels.Height>=36 && pixels.Width<=pixels.Height*3 && (long)pixels.Height*pixels.Width<=4000000))
        {
            string language=extra==VerticalText.Japanese?"日语":extra==VerticalText.Chinese?"基础":extra;
            var columns=VerticalText.Read(bgr,line=>ReadLine(line,language,vertical:true),vertical);
            if(columns.Length>0){Backend+=" · 竖排";return columns;}
            extra=language;
        }
        if(pixels.Height<=165 && pixels.Width>=pixels.Height*4 && SingleLine(bgr,extra,vertical) is Detection fast) return [fast];
        if(extra is "基础" or "日语" && pixels.Height<=420 && pixels.Width>=pixels.Height*2 &&
            DialogueBands.TryRead(bgr,line=>ReadLine(line,extra,vertical)) is { } paragraph) return paragraph;
        if((extra is "基础" or "日语" or "英语" || ExtendedLatin(extra) || UseKorean(extra)) && !gpuFailed && !detectorFailed)
        {
            var detected=ReadLayout(bgr,extra,vertical);
            if(detected!=null)return detected.SelectMany(d=>SeparateButtons(d,pixels)).OrderBy(d=>d.Y).ThenBy(d=>d.X).ToArray();
        }
        Backend="CPU";
        using var fallback=UseEngine(extra);
        var engine=fallback.Engine;
        List<Detection> results=[];
        foreach(var region in engine.Run(bgr).Regions)
        {
            var box=region.Rect.BoundingRect() & new Rect(0,0,bgr.Width,bgr.Height);
            if(box.Width<4 || box.Height<4) continue;
            string text=region.Text; double score=region.Score;
            if(score<.72 && box.Height<50)
            {
                using var line=new Mat(bgr,box);
                using var enhanced=new Mat();
                line.ConvertTo(enhanced,MatType.CV_8UC3,1.35,-32);
                var retry=engine.Recognizer.Run(enhanced);
                if(retry.Score>score) {text=retry.Text;score=retry.Score;}
            }
            if(score<.62 || string.IsNullOrWhiteSpace(text)) continue;
            results.Add(new Detection(extra=="阿拉伯文"?LogicalArabic(text.Normalize()):text.Normalize(),box.X,box.Y,box.Width,box.Height,score));
        }
        if(extra=="阿拉伯文") return results.OrderBy(r=>r.Y/Math.Max(10,r.Height)).ThenByDescending(r=>r.X).ToArray();
        return results.SelectMany(d=>SeparateButtons(d,pixels)).OrderBy(r=>r.Y).ThenBy(r=>r.X).ToArray();
    }

    bool detectorFailed;
    Detection[]? ReadLayout(Mat image,string lang,bool vertical)
    {
        Rect[] boxes;
        try
        {
            boxes=(detector??=createDetector()).Detect(image);
            reloadingDetector=false;
            lastDetection=Environment.TickCount64;
        }
        catch(Exception ex)
        {
            GpuError=ex.GetBaseException().Message;
            detectorFailed=!reloadingDetector;
            reloadingDetector=false;
            detector?.Dispose();detector=null;
            return null;
        }
        if(boxes.Length==0){Backend="v6 检测 · GPU";return [];}
        if(boxes.Length>32 || boxes.Any(b=>b.Height>b.Width*1.6))return null;
        var results=new List<Detection>();
        bool cpuUsed=false;
        foreach(var box in boxes)
        {
            if(box.Width<80 && box.Height<80 && boxes.Any(b=>b.Width>b.Height*3 &&
               b.Right<=box.Left && box.Left-b.Right<=b.Height*2 && box.Width<=b.Height*1.2 &&
               box.Top>=b.Top-b.Height/4 && box.Bottom<=b.Bottom+b.Height/2) && DialogueLayout.CursorBox(image,box))continue;
            using var crop=new Mat(image,box);
            var (text,score)=ReadLine(crop,lang,vertical);
            cpuUsed|=Backend=="CPU";
            if(score>=.62 && !string.IsNullOrWhiteSpace(text))results.Add(new(text.Normalize(),box.X,box.Y,box.Width,box.Height,score));
        }
        var rows=results.ToArray();
        if(lang is "基础" or "日语")rows=DialogueLayout.RejoinLine(image,rows,line=>ReadLine(line,lang,vertical));
        if(cpuUsed)Backend="v6 GPU + CPU";
        return rows.Length==0?null:rows;
    }

    // The Arabic recognizer emits visual (left-to-right) glyph order. Keep
    // Latin words and numbers intact, and move combining marks with their base.
    internal static string LogicalArabic(string visual)
    {
        if(!visual.Any(c=>c is >= 'ء' and <= 'ي')) return visual;
        var runs=System.Text.RegularExpressions.Regex.Matches(visual,@"[a-zA-Z0-9٠-٩]+(?:[.,:/-][a-zA-Z0-9٠-٩]+)*|.\p{M}*");
        return string.Concat(runs.Reverse().Select(m=>m.Value));
    }

    Detection? SingleLine(Mat image,string lang,bool vertical)
    {
        // A narrow band of high horizontal contrast can go directly to the
        // recognizer. Ambiguous/multiline crops fall back to regular detection.
        using var gray=image.CvtColor(ColorConversionCodes.BGR2GRAY);
        gray.GetArray(out byte[] data);
        int w=image.Width,h=image.Height,l=w,r=0,t=-1,b=-1;
        for(int y=1;y<h-1;y++)
        {
            int start=w,end=0,n=0;
            for(int x=1;x<w-1;x++)
            {
                int i=y*w+x;
                if(Math.Abs(data[i+1]-data[i-1])<83) continue;
                start=Math.Min(x,start);end=x;n++;
            }
            if(n<Math.Max(5,w/100)) continue;
            if(t<0)t=y;
            if(b>=0 && y-b>6) return null;
            b=y;l=Math.Min(l,start);r=Math.Max(r,end);
        }
        if(t<0 || b-t<10 || b-t>h*.85 || r-l<1.5*(b-t))return null;
        int pad=Math.Max(3,(b-t)/7);
        var box=new Rect(l-pad,t-pad,r-l+2*pad+1,b-t+2*pad+1) & new Rect(0,0,w,h);
        using var line=new Mat(image,box);
        var match=ReadLine(line,lang,vertical);
        if(match.Score<.87 || string.IsNullOrWhiteSpace(match.Text)) return null;
        string text=match.Text.Normalize();
        return new(lang=="阿拉伯文"?LogicalArabic(text):text,box.X,box.Y,box.Width,box.Height,match.Score);
    }

    // Split a merged toolbar only when its separators agree with the repeated button pitch.
    static Detection[] SeparateButtons(Detection d, Pixels frame)
    {
        var tokens = GameText.Toolbar(d.Text);
        if(tokens.Length<2 || d.Width<tokens.Length*d.Height*1.5 || d.Y<frame.Height*.75) return [d];
        double pitch=(double)d.Width/tokens.Length;
        var cuts=new List<int>{d.X};
        for(int i=1;i<tokens.Length;i++)
        {
            int mid=d.X+(int)(pitch*i), radius=(int)(pitch*.12);
            int hits=0;
            for(int x=mid-radius; x<=mid+radius; x++)
            {
                int strong=0;
                for(int y=d.Y+d.Height/4;y<d.Y+d.Height*3/4;y++)
                {
                    int pos=(y*frame.Width+x)*4;
                    if(Math.Abs(frame.Bgra[pos+1]-frame.Bgra[pos-3])>42) strong++;
                }
                if(strong>d.Height*.22) hits++;
            }
            if(hits<2) return [d];
            cuts.Add(mid);
        }
        cuts.Add(d.X+d.Width);
        return tokens.Select((word,i)=>d with {Text=word,X=cuts[i]+(int)(pitch*.12),Width=(int)(pitch*.76),
            Y=d.Y+d.Height/6,Height=d.Height*2/3}).ToArray();
    }

    // Only the exclusive VisionPool owner may inspect or detach a session.
    // The selected Small model shares the review field and is a primary.
    static int AuxiliaryIdleMs(bool energy)=>energy?15_000:60_000;

    internal long NextExpiry(bool energy)
    {
        long expiry=long.MaxValue;
        int shortIdle=AuxiliaryIdleMs(energy);
        if(detector!=null)expiry=lastDetection+2*shortIdle;
        if(retryGpu!=null && Choice!=OcrModelChoice.Small)
            expiry=Math.Min(expiry,lastReview+shortIdle);
        foreach(var entry in engines.Values)expiry=Math.Min(expiry,entry.LastUse+shortIdle);
        return expiry;
    }

    internal void TrimIdle(long now,bool energy)
    {
        int shortIdle=AuxiliaryIdleMs(energy);
        long cutoff=now-shortIdle;
        if(detector!=null && lastDetection<=now-2*shortIdle)
        {
            var old=detector;
            detector=null;
            reloadingDetector=true;
            Release(old);
        }
        if(retryGpu!=null && Choice!=OcrModelChoice.Small && lastReview<=cutoff)
        {
            var old=retryGpu;
            retryGpu=null;
            reloadingReview=true;
            Release(old);
        }
        foreach(var (name,entry) in engines)
        {
            if(entry.LastUse>cutoff)continue;
            engines.Remove(name);
            Release(entry.Engine);
        }

        static void Release(IDisposable resource)
        {
            try { resource.Dispose(); }
            catch(Exception) { /* Already detached. Never reuse a failed native session. */ }
        }
    }

    public void Dispose()
    {
        meiki?.Dispose();
        korean?.Dispose();
        detector?.Dispose();
        gpu?.Dispose();
        retryGpu?.Dispose();
        foreach(var model in specialists.Values)model.Dispose();
        burmese?.Dispose();
        vietnamese?.Dispose();
        foreach(var entry in engines.Values)entry.Engine.Dispose();
    }
}

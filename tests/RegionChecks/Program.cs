using LingoLayer;
using LingoLayer.Desktop;
using System.Diagnostics;

if(args is ["--machine-translation"]){await MachineTranslationChecks.Run();return;}
if(args is ["--dx-regions"]){DxRegionChecks.Run();return;}
if(args is ["--settings"]){FloatingChecks.RunSettings();return;}
if(args is ["--ocr-buffer", "rust" or "managed"]){OcrLineBufferChecks.Run(args[1]=="rust");return;}
if(args is ["--image-buffers", "rust" or "managed"]){ImageBufferChecks.Run(args[1]=="rust");return;}
if(args is ["--model-choices"]){ModelChoicesChecks.Run();return;}
if(args is ["--floating-text"]){FloatingChecks.RunText();return;}
if(args is ["--ocr-preview"]){QualityUiChecks.RunPreview();return;}
if(args is ["--layout-preview",var folder]){LayoutPreview.Run(folder);return;}
if(args is ["--ocr-cadence"]){CadenceChecks.Run();await OcrCadenceProbe.Run();return;}
if(args is ["--consensus"]){ConsensusChecks.Run();TextVotesChecks.Run();return;}
if(args is ["--screenshot"]){ScreenshotChecks.Run();return;}

var a=new OcrZone(1,new(0,0,.5,1),"泰语",50);
var b=new OcrZone(2,new(.5,0,1,1),"越南语",100);
int calls=0;
var engine=new RegionScanner((p,lang)=>{
    if(p.Width!=400 || p.Height!=100) throw new Exception("Full frame OCR");
    calls++;
    return [new Detection(lang=="泰语"?"สวัสดี":"Tiếng Việt",10,5,160,40,.97)];
});
Pixels Frame(int offset,bool change=false)
{
    byte[] data=new byte[800*100*4];
    for(int y=0;y<100;y++) for(int x=0;x<800;x++)
    {
        int col=(y>10 && y<38 && x%400 is >12 and <150 && x%10<3)?255:30+(x+y+offset)%42;
        if(change && x is >=52 and <=55 && y>10 && y<38) col=30;
        int i=(y*800+x)*4; data[i]=data[i+1]=data[i+2]=(byte)col; data[i+3]=255;
    }
    return new(data,800,100);
}
void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}
var first=engine.Next(Frame(0),[a,b],0);
var second=engine.Next(Frame(0),[a,b],5);
var stable=engine.Next(Frame(1),[a,b],110);
var rows=engine.Next(Frame(2),[a,b],115).Rows;
Check(rows.Length==2 && rows[1].Box.X==410 && rows[0].Line.Id!=rows[1].Line.Id && rows[0].Line.Scope!=rows[1].Line.Scope,"position/identity");
Check(rows[0].Line.Hint=="th" && rows[1].Line.Hint=="vi" && rows.All(x=>x.Line.Kind=="subtitle"),"language and manual areas");
var bench=Enumerable.Range(0,20).Select(i=>Frame(i*3)).ToArray();
var clock=Stopwatch.StartNew();
for(int i=0;i<20;i++) engine.Next(bench[i],[a,b],180+i*50);
Console.WriteLine($"20 moving backgrounds {clock.Elapsed.TotalMilliseconds:F2} ms; {calls} OCR calls incl. initial");
Check(calls==2,"Background triggered OCR");
engine.Next(Frame(2,true),[a,b],1310); engine.Next(Frame(2,true),[a,b],1320);
Check(calls==3,"Single character change not detected");
Check(engine.Next(Frame(1),[a with{Paused=true},b],1450).Rows.All(r=>r.Line.Hint=="vi"),"Pause");
Check(engine.Next(Frame(2),[b with{Paused=true}],1600).Rows.Length==0,"All paused");
Check(Vision.LogicalArabic("؟321 abc ابحرم")=="مرحبا abc 321؟","RTL preserves Latin order");
Check(Vision.LogicalArabic("؟123 ابحرم")=="مرحبا 123؟","Arabic number order");
var focus=new RegionScanner((p,lang)=>[new Detection(p.Bgra[0]<100?"before":"after",0,0,130,25,.96)]);
focus.Next(Frame(0),[a,b],0);focus.Next(Frame(0),[a,b],1);
var before=focus.Next(Frame(0),[a,b],101).Rows;
Check(before.Length==2,"Before refocus");
var replacement=Frame(0);
for(int i=0;i<replacement.Bgra.Length;i+=4) replacement.Bgra[i]=replacement.Bgra[i+1]=replacement.Bgra[i+2]=200;
var after=focus.Next(replacement,[a,b],102,revalidate:true);
Check(after.Inferences==2 && after.Rows.Length==0,"Refocus must not send stale work even when intervals have not expired");
var flicker=new RegionScanner((p,_)=>[new Detection(p.Bgra[0]<100?"これはテストの文章です":"これはテス卜の文章です",15,15,300,25,.96)]);
var stableZone=a with {Language="日语"};
flicker.Next(Frame(0),[stableZone],0,tolerance:10);
var original=flicker.Next(Frame(0),[stableZone],60,tolerance:10).Rows.Single().Line;
for(int i=2;i<14;i++)
{
    var output=flicker.Next(i%2==0?replacement:Frame(i),[stableZone],i*60,tolerance:10);
    Check(output.Inferences==1 && output.Rows.Single().Line==original,"moving background translated twice");
}
var manual=flicker.Next(replacement,[stableZone],781,tolerance:10,force:true);
Check(manual.Inferences==1 && manual.Rows.Single().Line.Text.Contains('卜'),"manual refresh must bypass interval and tolerance");
Console.WriteLine("Regions, high-motion OCR stabilization and forced refresh PASS");
DialogueChecks.Layout();
BatchChecks.Run();
PrivacyChecks.Run();
OcrQualityChecks.Run();
SimilarityChecks.Run();
NoiseChecks.Run();
CadenceChecks.Run();
TextVotesChecks.Run();
HistoryChecks.Run();
ConsensusChecks.Run();
CaptureTimingChecks.Run();
if(args is ["--warmup"])WarmupChecks.Run();
else if(args is ["--soak",var seconds])SoakChecks.Run(int.Parse(seconds));
else if(args is ["--memory"]) MemoryProbe.Run();
else if(args is ["--cursor",var hwnd,var pid]) await CursorProbe.Run(nint.Parse(hwnd),uint.Parse(pid));
else if(args is ["--picker"]) PickerChecks.Run();
else if(args is ["--live"]) LiveChecks.Run();
else if(args is ["--page",var page])
{
    using var ocr=new Vision();
    var input=Vision.Sample(page);
    foreach(string mode in new[]{VerticalText.Japanese,"基础"})
    {
        var result=ocr.Scan(input,mode);
        var body=string.Join("",result.Select(d=>d.Text));
        var hint=new OcrZone(1,new(0,0,1,1),mode).SourceHint(body);
        Console.WriteLine($"{mode}: {hint}, {result.Length} rows, {body.Length} chars, {ocr.Backend}: {body[..Math.Min(body.Length,60)]}");
    }
}
else if(args is ["--quality",var dir]) QualityChecks.Run(dir);
else if(args.Length==2) DialogueChecks.Run(args[0],args[1]);
else if(args.Length>0)
{
    var languages=new[]{"阿拉伯文","越南语","泰语","缅甸语"};
    var samples=new[]{"ar-SA","vi-VN","th-TH","my-MM"}.Select(k=>Vision.Sample(System.IO.Path.Combine(args[0],k+".png"))).ToArray();
    var image=new Pixels(samples.SelectMany(p=>p.Bgra).ToArray(),900,576);
    var zones=languages.Select((lang,i)=>new OcrZone(i+1,new(0,i*.25,1,(i+1)*.25),lang)).ToArray();
    using var vision=new Vision();
    var live=new RegionScanner(vision.Scan);
    foreach(var zone in zones) live.Next(image,zones,0);
    var result=live.Next(image,zones,100);
    foreach(var item in result.Rows) Console.WriteLine($"{item.Line.Hint}: {item.Line.Text} ({item.Box.Confidence:P1})");
    Check(result.Rows.Select(r=>r.Line.Hint).SequenceEqual(new[]{"ar","vi","th","my"}),result.Error??"missing script at real tracking threshold");
    Check(result.Rows[0].Line.Text=="هل أنت مستعد لبدء المغامرة؟" && result.Rows[1].Line.Text=="Hãy tìm chìa khóa để mở cánh cửa!" && result.Rows[2].Line.Text=="คุณพร้อมออกเดินทางหรือยัง" && result.Rows[3].Line.Text.StartsWith("ခရီးစဖို့ အဆင်သင့်ဖြစ်ပြီလား",StringComparison.Ordinal),"language regressions");
    Console.WriteLine("Four-language tracking PASS");
    for(int i=0;i<samples.Length;i++)
    {
        var elapsed=new List<double>();
        for(int j=0;j<7;j++)
        {
            clock.Restart();var lines=vision.Scan(samples[i],languages[i]);elapsed.Add(clock.Elapsed.TotalMilliseconds);
            Check(lines.Length==1 && lines[0].Text==result.Rows[i].Line.Text,"unstable warm inference");
        }
        Console.WriteLine($"{languages[i]} {vision.Backend} median {elapsed.Order().ElementAt(3):F1} ms {vision.GpuError}");
    }
}

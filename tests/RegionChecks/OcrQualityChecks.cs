using System.Text.Json;
using LingoLayer;
using LingoLayer.Desktop;

static class OcrQualityChecks
{
    public static void Run()
    {
        static void Check(bool condition,string name)
        {
            if(!condition)throw new InvalidOperationException("OCR quality: "+name);
        }
        var off=new OcrOptions();
        var color=new OcrOptions{Filter=OcrFilter.Color,Rgb=0xef2030,Tolerance=4};
        Check(off.Valid && JsonSerializer.Deserialize<OcrOptions>("{}")==off,"defaults");
        Check(JsonSerializer.Deserialize<OcrOptions>(JsonSerializer.Serialize(color))==color,"round trip");
        foreach(var invalid in new[]{off with {Filter=(OcrFilter)99},off with {Rgb=-1},off with {Rgb=0x1000000},
            off with {Threshold=256},off with {Tolerance=-1}})Check(!invalid.Valid,"invalid settings");

        var strip=new Pixels([48,32,239,0, 52,28,235,1, 53,32,239,255, 239,32,48,255],4,1);
        var bytes=strip.Bgra.ToArray();
        Check(ReferenceEquals(strip,OcrEnhance.Prepare(strip,off)),"no default copy");
        var mask=OcrEnhance.Prepare(strip,color);
        Check(mask.Bgra.SequenceEqual(new byte[]{0,0,0,255, 0,0,0,255, 255,255,255,255, 255,255,255,255}),"RGB tolerance and alpha");
        Check(strip.Bgra.SequenceEqual(bytes),"source untouched");
        var gray=new Pixels([110,110,110,255, 140,140,140,255],2,1);
        byte[] Apply(OcrFilter filter)=>OcrEnhance.Prepare(gray,off with {Filter=filter}).Bgra;
        var light=Apply(OcrFilter.Light);var dark=Apply(OcrFilter.Dark);
        Check(light[0]==255 && light[4]==0 && dark[0]==0 && dark[4]==255,"polarity");
        var auto=Apply(OcrFilter.Auto);var contrast=Apply(OcrFilter.Contrast);
        Check(auto[4]-auto[0]>30 && contrast[4]-contrast[0]>auto[4]-auto[0],"contrast stretch");
        Check(ReferenceEquals(mask,OcrEnhance.Prepare(mask,off with {Filter=OcrFilter.Auto})),"auto high contrast");

        var zoom=off with {Upscale=true};
        var tall=new Pixels(new byte[24*160*4],24,160);
        var vertical=OcrEnhance.Prepare(tall,zoom);
        Check(vertical.Width==48 && vertical.Height==320 && vertical.Bgra.Length==48*320*4,"vertical zoom");
        var wide=new Pixels(new byte[2049*12*4],2049,12);
        Check(ReferenceEquals(wide,OcrEnhance.Prepare(wide,zoom)),"local only");
        Check(!OcrEnhance.Fits(4096,2160) && !OcrEnhance.Fits(int.MaxValue,int.MaxValue) &&
            !OcrEnhance.Readable(new Pixels([1,2,3],1,1)),"buffer bounds");
        Detection right=new("右",31,3,19,317,.95){Speaker="甲"};
        Detection left=new("左",-3,-1,10,18,.82);
        var restored=OcrEnhance.Restore([right,left,new("外",int.MaxValue,0,20,20,.9)],24,160);
        Check(restored.Length==2 && restored[0]==(right with {X=15,Y=1,Width=9,Height=159}) &&
            restored[1]==(left with {X=0,Y=0,Width=4,Height=9}),"vertical order, metadata, odd edges and clipping");
        Console.WriteLine("OCR filters, local zoom and crop coordinates PASS");
    }
}

using LingoLayer;
using LingoLayer.Desktop;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class FontChecks
{
    static void MaskCases()
    {
        var data=new byte[84*44*4];
        void RectInk(int x,int y,int w,int h)
        {
            for(int j=y;j<y+h;j++) for(int k=x;k<x+w;k++) Array.Clear(data,4*(j*84+k),3);
        }
        void Letter(int x,int thickness)
        {
            RectInk(x,13,thickness,14);RectInk(x+10-thickness,13,thickness,14);RectInk(x,18,10,thickness);
        }
        GlyphPatch? Analyze(string text,int w,int h,string kind="dialogue")=>GlyphPatch.Analyze(new(data,84,44),
            new(new Line("1",1,"ui",kind,"",text),new Detection(text,10,20-h/2,w,h,1)));
        Array.Fill(data,(byte)255);Letter(11,2);Letter(23,2);Letter(35,2);
        var clipped=Analyze("HHH",26,20);
        Array.Fill(data,(byte)255);RectInk(11,13,14,14);Letter(30,2);Letter(40,2);
        var icon=Analyze("OK",41,20,"button");
        Array.Fill(data,(byte)255);Letter(11,4);Letter(23,4);Letter(35,4);
        var bold=Analyze("HHH",36,16);
        Console.WriteLine($"Clipped: {clipped?.Bounds}, short button: {icon?.Bounds}, bold: {bold?.Bounds}");
        if(clipped?.Bounds.Width!=34 || icon?.Bounds.X!=30 || bold?.Bounds.Width!=34 || bold.Ink.R>20)
            throw new Exception("Incorrect mask extent or polarity");
    }
    public static void Run()
    {
        MaskCases();
        const string sample="画面识别测试";
        var row=new Tracked(new Line("1",1,"story","dialogue","",sample),new Detection(sample,6,6,218,46,1));
        var raw=new byte[240*60*4];
        if(GlyphPatch.Analyze(new(raw,240,60),row)!=null) throw new Exception("Must skip blank images");
        foreach(var (name,weight,inverse) in new[]{("SimSun",FontWeights.Normal,false),("Microsoft YaHei UI",FontWeights.Bold,true)})
        {
            var v=new DrawingVisual();
            using(var dc=v.RenderOpen())
            {
                dc.DrawRectangle(inverse?Brushes.Black:Brushes.White,null,new Rect(0,0,240,60));
                var text=new FormattedText(sample,CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,
                    new Typeface(new FontFamily(name),FontStyles.Normal,weight,FontStretches.Normal),36,inverse?Brushes.White:Brushes.Black,1);
                dc.DrawText(text,new Point(6,5));
            }
            var bmp=new RenderTargetBitmap(240,60,96,96,PixelFormats.Pbgra32); bmp.Render(v);bmp.CopyPixels(raw,960,0);
            var patch=GlyphPatch.Analyze(new(raw,240,60),row) ?? throw new Exception("Blank mask");
            var actual=GlyphMatcher.Match(sample,patch);
            Console.WriteLine($"Known {name} {weight} -> {actual}");
            if(actual.Family!=name || actual.Weight!=weight || (patch.Ink.G>128)!=inverse || patch.Outline>0) throw new Exception("Incorrect font, polarity or spurious outline");
        }
    }
}

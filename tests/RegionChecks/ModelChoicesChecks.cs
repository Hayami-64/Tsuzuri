using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LingoLayer;
using LingoLayer.Desktop;

static class ModelChoicesChecks
{
    internal static void Run()
    {
        Exception? failure=null;
        var thread=new Thread(()=>{
            try { CheckModels(); }
            catch(Exception ex){failure=ex;}
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();thread.Join();
        if(failure!=null)throw new Exception("Offline OCR model checks failed",failure);
    }

    static void CheckModels()
    {
        using var vision=new Vision();
        var failures=new List<string>();
        void Check(OcrModelChoice choice,string language,string expected,string backend)
        {
            var pixels=Render(language,expected);
            vision.Choice=choice;
            for(int i=0;i<2;i++)
            {
                var timer=Stopwatch.StartNew();
                var detections=vision.Scan(pixels,language);
                timer.Stop();
                var actual=string.Concat(detections.Select(d=>d.Text));
                bool matches=expected.Normalize()==actual.Normalize();
                bool selected=vision.Backend.Contains(backend,StringComparison.OrdinalIgnoreCase);
                string result=$"{choice} / {language} #{i+1}: {vision.Backend}, {timer.Elapsed.TotalMilliseconds:F1} ms, '{actual}'";
                Console.WriteLine(result);
                if(!selected || !matches)failures.Add($"{result}; expected {backend}, '{expected}'");
            }
        }
        const string english="Open the treasure chest";
        const string japanese="明日も一緒に冒険しよう";
        Check(OcrModelChoice.Auto,"英语",english,"Medium");
        Check(OcrModelChoice.Small,"英语",english,"Small");
        Check(OcrModelChoice.Medium,"英语",english,"Medium");
        Check(OcrModelChoice.Medium,"基础","欢迎来到冒险世界","Medium");
        Check(OcrModelChoice.Medium,"日语",japanese,"Medium");
        Check(OcrModelChoice.Meiki,"日语",japanese,"Meiki");
        Check(OcrModelChoice.Meiki,"英语",english,"Medium");
        Check(OcrModelChoice.KoreanV6,"韩语","오늘도 좋은 하루입니다","Korean");
        Check(OcrModelChoice.KoreanV6,"日语",japanese,"Medium");
        Check(OcrModelChoice.Medium,"越南语","Xin chào Việt Nam","CPU");
        Check(OcrModelChoice.Medium,"拉丁字母","Bonjour le monde","Medium");
        Check(OcrModelChoice.Meiki,"基础",japanese,"Meiki");
        Check(OcrModelChoice.KoreanV6,"基础","오늘도 좋은 하루입니다","Korean");
        if(failures.Count!=0)throw new Exception(string.Join(Environment.NewLine,failures));
        Console.WriteLine("Offline OCR model switching, script recognition and language fallback PASS");
    }

    static Pixels Render(string language,string sample)
    {
        var (locale,font)=language switch {
            "日语"=>("ja-JP","Yu Gothic Medium"),"韩语"=>("ko-KR","Malgun Gothic"),
            "基础"=>("zh-CN","Microsoft YaHei UI"),"越南语"=>("vi-VN","Arial"),_ => ("en-US","Arial")};
        bool dialogue=language=="日语";
        var line=new FormattedText(sample,CultureInfo.GetCultureInfo(locale),FlowDirection.LeftToRight,
            new Typeface(font),40,dialogue?Brushes.White:Brushes.Black,1);
        int width=(int)Math.Ceiling(line.Width)+32,height=(int)Math.Ceiling(line.Height)+12;
        var visual=new DrawingVisual();
        using(var draw=visual.RenderOpen())
        {
            draw.DrawRectangle(dialogue?Brushes.MidnightBlue:Brushes.White,null,new Rect(0,0,width,height));
            draw.DrawText(line,new Point(16,6));
        }
        var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var data=new byte[width*height*4];bitmap.CopyPixels(data,width*4,0);
        return new(data,width,height);
    }
}

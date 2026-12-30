using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LingoLayer;
using LingoLayer.Desktop;

static class SourceChecks
{
    public static void Layout()
    {
        var subtitle=new SubtitleWindow();
        var surface=(FrameworkElement)subtitle.Content;
        const string original="明日の列車に乗って、海辺の小さな町へ行きましょう。";
        string translation=string.Concat(Enumerable.Repeat("明天搭乘列車前往海邊的小鎮，一起去看看風景吧。",4));
        foreach(int width in new[]{240,740})foreach(bool bilingual in new[]{false,true})
        {
            var style=new PresentationStyle(Original:bilingual,Size:28,Alignment:TextAlignment.Left);
            int? top=null;
            foreach(int length in new[]{4,16,translation.Length})
            {
                var value=style.Compose(original,translation[..length]);
                subtitle.UpdateAt(value,style,false,0,true);
                surface.Measure(new Size(width,105));surface.Arrange(new Rect(0,0,width,105));
                var bmp=new RenderTargetBitmap(width,105,96,96,PixelFormats.Pbgra32);bmp.Render(surface);
                var bytes=new byte[width*105*4];bmp.CopyPixels(bytes,width*4,0);
                var painted=Enumerable.Range(0,105).Where(y=>Enumerable.Range(0,Math.Min(width,48)).Any(x=>bytes[4*(y*width+x)]>200)).ToArray();
                if(painted.Length==0)throw new Exception("empty subtitle");
                top??=painted[0];
                if(painted[0]!=top || subtitle.Layout is not {EffectiveSize:28,Streaming:true} layout || layout.Breaks!=(bilingual?1:0))
                    throw new Exception("moving subtitle or unexpected size");
                if(length==translation.Length)
                {
                    if(layout.Pages<2)throw new Exception("missing overflow pages");
                    subtitle.UpdateAt(value,style,false,0,false);
                    subtitle.UpdateAt(value,style,false,4600,false);
                    if(subtitle.Page!=1)throw new Exception("page turn");
                }
                Console.WriteLine($"Layout width={width} bilingual={bilingual} length={length} top={painted[0]} bottom={painted[^1]}");
            }
        }
        subtitle.Close();
    }
    public static void Run()
    {
        using var system=Translator.GoogleHandler(true);using var direct=Translator.GoogleHandler(false);
        if(!system.UseProxy || system.Proxy==null || direct.UseProxy)throw new Exception("proxy choice");
        var both=new PresentationStyle(Original:true,Opacity:45);
        if(both.Compose("A","甲")!="A\n甲" || both.Backdrop.Opacity!=.45 || (both with{Translation=false}).Compose("A","甲")!="A")throw new Exception("style");
        var ui=new MainWindow(null);ui.Show();ui.Activate();
        ui.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,()=>{
            var dialog=ui.OwnedWindows.OfType<Window>().Single();
            if(dialog.ActualHeight<350)throw new Exception("settings height");
            dialog.Close();
        });
        ui.OpenSettings(ui,new());
        ui.InputSource.SelectedIndex=1;
        if(!ui.RefreshPreview.IsEnabled || ui.Targets.IsVisible || !ui.ScreenNotice.IsVisible)throw new Exception("screen choice");
        ui.Start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!ui.Status.Text.Contains("请先"))throw new Exception("no full screen fallback");
        ui.InputSource.SelectedIndex=0;
        if(!ui.Targets.IsVisible || ui.RefreshPreview.IsEnabled)throw new Exception("window choice");
        ui.Close();
        var b=ScreenPick.DesktopBounds;
        var region=new OcrZone(1,new(.25,.25,.3,.3),"基础");
        using(var capture=new ScreenCapture(b))
        {
            Pixels? sample=null;
            for(int i=0;i<80 && sample==null;i++)
            {
                sample=capture.Read([region],1).GetAwaiter().GetResult();
                if(sample==null)Thread.Sleep(25);
            }
            if(sample==null || sample.Bgra[0]!=0 || sample.Width!=b.Width || !sample.Bgra.Any(c=>c!=0))throw new Exception("monitor capture/zone mask");
            for(int i=0;i<12;i++)if(!ReferenceEquals(sample,capture.Read([region],1).GetAwaiter().GetResult()))throw new Exception("screen buffer");
            Console.WriteLine($"Monitor borderless: {capture.Borderless}");
            var empty=capture.Read([region with {Paused=true}],2).GetAwaiter().GetResult();
            if(empty==null || empty.Bgra.Any(c=>c!=0))throw new Exception("stale pixels after pause");
        }
        var subtitle=new SubtitleWindow();subtitle.Update("原文\n译文",both,true);
        if(!subtitle.IsVisible || !subtitle.Topmost)throw new Exception("desktop subtitles");
        subtitle.UpdateAt("first",both,false,0);
        subtitle.UpdateAt("",both,false,300);
        subtitle.UpdateAt("",both,false,900);
        if(!subtitle.IsVisible)throw new Exception("brief OCR gap hid subtitle");
        subtitle.UpdateAt("replacement",both,false,950);
        subtitle.UpdateAt("",both,false,1000);
        if(!subtitle.IsVisible)throw new Exception("replacement did not reset grace period");
        subtitle.UpdateAt("",both,false,1000+SubtitleWindow.GapMs);
        if(subtitle.IsVisible)throw new Exception("stale subtitle after timeout");
        subtitle.Close();
        Console.WriteLine("Continuous monitor capture, paused zone clearing and subtitle gap handling PASS");
        Console.WriteLine("Proxy, source selection, empty screen guard and settings PASS");
        var auto=new OcrZone(1,new(0,0,1,1),"基础");
        if(auto.SourceHint("今日は晴天")!="ja" || auto.SourceHint("测试")!="zh" || auto.SourceHint("Good morning")!="en" || auto.SourceHint("123")!=null)throw new Exception("source hints");
        using var vision=new Vision();
        foreach(var (mode,columns) in new[]{("基础",new[]{"今日は晴天","明日は雨天","今日天気","明日晴天","夏日晴天"}),("日语",new[]{"今日は晴天"}),(VerticalText.Japanese,new[]{"今日天気","明日晴天"}),(VerticalText.Chinese,new[]{"中文测试"})})
        {
            var input=Render(columns);
            var rows=vision.Scan(input,mode);
            string output=string.Concat(rows.Select(r=>r.Text));
            Console.WriteLine($"Vertical {mode} {output} ({vision.Backend})");
            if(output!=string.Concat(columns))throw new Exception("Vertical OCR expected "+string.Concat(columns));
        }
    }
    static Pixels Render(string[] columns)
    {
        int width=columns.Length*64,height=columns.Max(c=>c.Length)*52+12;
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White,null,new Rect(0,0,width,height));
            for(int col=0;col<columns.Length;col++)for(int row=0;row<columns[col].Length;row++)
            {
                var text=new FormattedText(columns[col][row].ToString(),System.Globalization.CultureInfo.GetCultureInfo("ja-JP"),FlowDirection.LeftToRight,
                    new Typeface("Microsoft YaHei UI, Yu Gothic UI"),40,Brushes.Black,1);
                dc.DrawText(text,new Point(width-52-col*64,6+row*52));
            }
        }
        var target=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);target.Render(visual);
        byte[] bytes=new byte[width*height*4];target.CopyPixels(bytes,width*4,0);
        return new(bytes,width,height);
    }
}

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LingoLayer;
using LingoLayer.Desktop;

static class QualityUiChecks
{
    const string ReviewModel="中日英 · Medium + Small 复核";

    static IEnumerable<T> Children<T>(DependencyObject root) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T match)yield return match;
            foreach(var nested in Children<T>(child))yield return nested;
        }
    }
    internal static void RunPreview()
    {
        Exception? error=null;
        var thread=new Thread(()=>{
            try
            {
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                PreviewPixels();ApiSaveChecks.Run();app.Shutdown();
            }
            catch(Exception ex){error=ex;}
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        if(error!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    internal static IEnumerable<T> ContentOf<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T found)yield return found;
        foreach(var node in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach(var item in ContentOf<T>(node))yield return item;
    }

    static void PreviewPixels()
    {
        const int w=1920,h=1080;
        var bytes=new byte[w*h*4];
        for(int y=0;y<h;y++)for(int x=0;x<w;x++)
        {
            int i=(y*w+x)*4;
            bytes[i]=(byte)(x%251);bytes[i+1]=(byte)(y%251);bytes[i+2]=(byte)((x^y)&255);bytes[i+3]=255;
        }
        var frame=new Pixels(bytes,w,h);
        var zone=new OcrZone(1,new(.125,.25,.5,.375),"基础");
        var temp=Directory.CreateTempSubdirectory("model-menu-");
        var path=Path.Combine(temp.FullName,"settings.dat");
        new LocalSettings{OcrModel=(OcrModelChoice)0}.Save(path);
        var ui=new MainWindow(path){ZoneRoot=temp.FullName};
        try
        {
            var modelMenu=ui.ModelChoices();
            var models=modelMenu.Items.OfType<MenuItem>().ToArray();
            if(models.Any(m=>m.Header.ToString()!.Contains("自动")) ||
               !Equals(modelMenu.Header,"识别模型 · "+ReviewModel) || !Equals(models.Single(m=>m.IsChecked).Header,ReviewModel))
                throw new Exception("Legacy Auto selection must display the Medium + Small review model");
            foreach(var (label,id) in new[]{("MeikiOCR",OcrModelChoice.Meiki),("韩语",OcrModelChoice.KoreanV6),(ReviewModel,OcrModelChoice.Auto)})
            {
                var model=ui.ModelChoices().Items.OfType<MenuItem>().Single(m=>m.Header.ToString()!.StartsWith(label));
                model.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                using var lease=ui.Models.AcquireAsync().GetAwaiter().GetResult();
                if(lease.Vision.Choice!=id || !ui.ModelChoices().Items.OfType<MenuItem>().Single(m=>m.IsChecked).Header.ToString()!.StartsWith(label))
                    throw new Exception("OCR menu did not change active recognizer");
            }
            Console.WriteLine("OCR quality menu / pooled recognizer switching PASS");
            ui.Reference(frame,manual:true,desktopBounds:ScreenPick.DesktopBounds);
            if(ui.Preview.Source is not System.Windows.Media.Imaging.BitmapSource{PixelWidth:960,PixelHeight:540})
                throw new Exception("main preview was not downsampled");
            var sample=ui.OcrSample(zone,out var note);
            if(sample is not {Width:720,Height:135} || !note.Contains("原始像素"))throw new Exception("quality sample used the thumbnail: "+note);
            for(int y=0;y<sample.Height;y++)
                if(!sample.Bgra.AsSpan(y*720*4,720*4).SequenceEqual(bytes.AsSpan(((270+y)*w+240)*4,720*4)))
                    throw new Exception("OCR sample pixels differ from original");
            new System.Windows.Interop.WindowInteropHelper(ui).EnsureHandle();
            var dialog=new OcrDialog(ui,zone,sample,note,new());
            try
            {
                var controls=ContentOf<CheckBox>(dialog).ToArray();
                var actual=controls.Single(c=>c.Content.ToString()!.Contains("1:1"));
                var image=ContentOf<Image>(dialog).Single(i=>i.Source!=null);
                var scroll=ContentOf<ScrollViewer>(dialog).Single(s=>s.Content==image);
                actual.IsChecked=true;actual.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var dpi=VisualTreeHelper.GetDpi(dialog);
                if(Math.Abs(image.Width*dpi.DpiScaleX-720)>.01 || Math.Abs(image.Height*dpi.DpiScaleY-135)>.01 ||
                    scroll.HorizontalScrollBarVisibility!=ScrollBarVisibility.Auto || dialog.Options.Upscale)
                    throw new Exception("1:1 viewing was not independent of OCR zoom");
                actual.IsChecked=false;actual.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!double.IsNaN(image.Width) || scroll.HorizontalScrollBarVisibility!=ScrollBarVisibility.Disabled)
                    throw new Exception("did not restore fit view");
            }
            finally{dialog.Close();}
            ui.Reference(frame);
            if(ui.OcrSample(zone,out note)!=null || !note.Contains("刷新预览"))throw new Exception("live thumbnail retained the stale source");
            var old=ScreenPick.DesktopBounds;old.X++;
            ui.Reference(frame,manual:true,desktopBounds:old);
            if(ui.OcrSample(zone,out note)!=null || !note.Contains("布局"))throw new Exception("accepted stale desktop bounds");
            ui.Reference(frame,offline:true);
            if(ui.OcrSample(zone,out _) is not {Width:720,Height:135})throw new Exception("offline import lost native pixels");
            Console.WriteLine("Native OCR preview: 1920x1080 -> 960x540 thumbnail; exact 720x135 tool crop, 1:1 display, stale frame rejection PASS");
        }
        finally{ui.Close();temp.Delete(true);}
    }

    internal static void Run(LayoutPreview? preview=null)
    {
        var temp=Directory.CreateTempSubdirectory("quality-check-");
        var path=Path.Combine(temp.FullName,"settings.dat");
        var ui=new MainWindow(path){Width=940,ZoneRoot=temp.FullName};
        try
        {
            ui.Show();ui.UpdateLayout();ui.Reference(Vision.Sample(),true);
            // Check adjacent controls on the same toolbar, including the narrower manual mode.
            void CheckRow(FrameworkElement left,FrameworkElement right)
            {
                if(left.TranslatePoint(new Point(left.ActualWidth,0),right).X>0)
                    throw new Exception($"{left.Name} overlaps {right.Name}");
            }
            CheckRow(ui.EditSubtitles,ui.RemoteVisible);
            CheckRow(ui.Quality,ui.TimingAuto);
            ui.TimingManual.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));ui.UpdateLayout();
            CheckRow(ui.Quality,ui.TimingAuto);
            CheckRow(ui.RefreshTranslation,ui.Start);
            ui.TimingAuto.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));ui.UpdateLayout();
            preview?.Main(ui);
            MenuItem Choose(string header)
            {
                ui.Quality.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var menu=ui.Quality.ContextMenu!;
                var item=menu.Items.OfType<MenuItem>().Single(m=>m.Header.ToString()!.StartsWith(header,StringComparison.Ordinal));
                menu.IsOpen=false;return item;
            }
            void Dialog(string menuName,string title,Action<Window> inspect)
            {
                var item=Choose(menuName);
                bool seen=false;Exception? error=null;
                ui.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(async ()=>{
                    var dialog=ui.OwnedWindows.OfType<Window>().SingleOrDefault(w=>w.IsVisible);
                    if(dialog==null)return;
                    try
                    {
                        if(!dialog.Title.Contains(title) || dialog.ActualHeight<200)throw new Exception("wrong dialog");
                        if(preview!=null && dialog is OcrDialog)
                        {
                            // The processed image is populated by a debounced UI timer.
                            for(int i=0;i<40 && ContentOf<Image>(dialog).Count(x=>x.Source!=null)<2;i++)await Task.Delay(25);
                        }
                        preview?.Save(dialog,menuName);
                        seen=true;inspect(dialog);
                    }
                    catch(Exception ex){error=ex;}
                    finally{if(dialog.IsVisible)dialog.Close();}
                }));
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if(error!=null || !seen)throw new Exception("quality dialog: "+title,error);
            }
            void Save(Window w,string text)=>Children<Button>(w).Single(b=>Equals(b.Content,text)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dialog("OCR","OCR",w=>{
                Children<ComboBox>(w).Single().SelectedIndex=1;
                Save(w,"确定");
            });
            Dialog("AI","翻译质量",w=>{
                Children<ComboBox>(w).Single().SelectedIndex=1;
                Save(w,"保存");
            });
            Dialog("简中","术语库",w=>{
                if(Children<DataGrid>(w).Single().Items.Count!=0)throw new Exception("glossary must be isolated");
            });
            Choose("识别模型").Items.OfType<MenuItem>().Single(m=>m.Header.ToString()!.StartsWith("MeikiOCR")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Choose("模型 · 节能").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var settings=LocalSettings.Load(path);
            if(settings.Ai.Style!=AiStyle.VisualNovel || settings.Ocr.Filter!=OcrFilter.Auto || settings.ModelMode!="节能" || settings.OcrModel!=OcrModelChoice.Meiki)
                throw new Exception("quality options not saved");
            using var db=new TermStore(temp.FullName,"desktop-screen");
            db.Confirm("","SAVE","存档");
            if(MainWindow.TranslateOnce("SAVE","en",null,default,terms:db).Result!="存档")throw new Exception("quick term priority");
            var session=new Session(db);
            var req=session.Begin([new Line("save",1,"ui","button","","SAVE")]).Single();
            if(session.LocalTranslation(req)!="存档")throw new Exception("continuous custom term priority");
            db.Confirm("Rin","Star","星辰");
            var batch=new ZoneBatch();
            var zone=new OcrZone(1,new(0,0,1,1),"英语");
            var row=batch.Update([new Detection("Meet Star here",0,0,160,25,.99) with {Speaker="Rin"}],zone,"1:1:",0,10,true,false).Single();
            if(!session.Begin([row.Line]).Single().Terms.Contains("Star=星辰"))throw new Exception("batch speaker lost");
            settings.Ai=settings.Ai with {World="fictional test"};
            settings.ReferenceDestination=Provider.Endpoint("https://example.org").AbsoluteUri;
            if(!settings.CanSendReferences("https://example.org/v1") || settings.CanSendReferences("https://example.net"))
                throw new Exception("references crossed endpoint");
            Console.WriteLine("Quality menu, OCR and AI editors, glossary, local quick term, encrypted settings PASS");
        }
        finally {ui.Close();temp.Delete(true);}
    }
}

using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LingoLayer;
using LingoLayer.Desktop;

static class FloatingChecks
{
    [DllImport("user32")] static extern nint WindowFromPoint(System.Drawing.Point p);
    static void Pump()=>Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
    static void Drag(FloatingWindow window,bool resize)
    {
        var r=window.BoundsNow();
        int x=r.X+(resize?r.Width-3:r.Width/2),y=r.Y+(resize?r.Height-3:r.Height/2);
        var previous=window.Pointer;
        try
        {
            window.Pointer=()=>new(x,y);
            if(WindowFromPoint(new(x,y))!=new WindowInteropHelper(window).Handle)throw new Exception("transparent window did not receive hits");
            window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent});
            if(!window.IsMouseCaptured)throw new Exception("mouse not captured");
            window.Pointer=()=>new(x-47,y-35);
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.PreviewMouseMoveEvent});
            window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.PreviewMouseLeftButtonUpEvent});
            Pump();
            var expected=resize?r with{Width=r.Width-47,Height=r.Height-35}:r with{X=r.X-47,Y=r.Y-35};
            if(window.BoundsNow()!=expected)throw new Exception($"drag {resize}: {window.BoundsNow()} expected {expected}");
        }
        finally {if(window.IsMouseCaptured)window.ReleaseMouseCapture();window.Pointer=previous;}
    }
    // Rasterize an unattached WPF root, never the desktop. Optionally export
    // synthetic references into a fresh directory for manual comparison.
    static void SubtitlePixels()
    {
        var surface=new SubtitleWindow.SubtitleSurface();
        string? output=Environment.GetEnvironmentVariable("LINGOLAYER_SUBTITLE_REFERENCES");
        if(!string.IsNullOrWhiteSpace(output))output=Directory.CreateDirectory(Path.Combine(output,Guid.NewGuid().ToString("N"))).FullName;
        else output=null;
        foreach(double scale in new[]{1,1.25,1.5,2})
        {
            VisualTreeHelper.SetRootDpi(surface,new DpiScale(scale,scale));
            foreach(int width in new[]{240,740})
            foreach(var alignment in new[]{TextAlignment.Left,TextAlignment.Center,TextAlignment.Right})
            foreach(bool both in new[]{false,true})
            {
                var style=new PresentationStyle(Original:both,Alignment:alignment);
                string name=$"{scale*96:0}-{width}-{alignment}-{both}";
                string source="明日の列車に乗って、海辺の小さな町へ行きましょう。";
                // Repeat the same ink so different ascenders cannot masquerade as a moving baseline.
                string target="海邊小鎮海邊小鎮海邊小鎮\n【亞歷山德拉·伊麗莎白·馮·施瓦茨】\n① 出發\r\n② 留下\n"+new string('W',96)+"\nمرحبا بالعالم 123!";
                int w=(int)(width*scale),h=(int)Math.Ceiling(105*scale);
                int? top=null;
                foreach(int length in new[]{4,12,target.Length})
                {
                    surface.Update(style.Compose(source,target[..length]),style,false,true,0);
                    surface.Measure(new Size(width,105));surface.Arrange(new Rect(0,0,width,105));
                    var bmp=new RenderTargetBitmap(w,h,96*scale,96*scale,PixelFormats.Pbgra32);bmp.Render(surface);
                    var pixels=new int[w*h];bmp.CopyPixels(pixels,w*4,0);
                    if(surface.Layout is not {EffectiveSize:28,Streaming:true} layout || layout.Dpi!=96*scale)
                        throw new Exception($"subtitle scale {name}: {surface.Layout}");
                    int gutter=(int)((layout.Width+14)*scale);
                    int start=Array.FindIndex(pixels,p=>(p&255)>180);
                    if(start<0 || start%w>=gutter || top is int first && Math.Abs(first-start/w)>1)
                        throw new Exception($"subtitle first line {name} length={length}");
                    top=start/w;
                    if(length!=target.Length)continue;
                    if(layout.Pages<2 || !Enumerable.Range(0,h).Any(y=>pixels.AsSpan(y*w+gutter,w-gutter).ContainsAnyExcept(0)))
                        throw new Exception($"missing page number {name}");
                    if(output!=null)
                    {
                        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
                        using var file=File.Create(Path.Combine(output,name+".png"));png.Save(file);
                    }
                }
                surface.Clear();
            }
        }
        // Each two-line page must have the same body as those lines alone,
        // including the one-line final page and the three-digit page label.
        var reference=new SubtitleWindow.SubtitleSurface();
        VisualTreeHelper.SetRootDpi(reference,new DpiScale(2,2));
        var right=new PresentationStyle(Alignment:TextAlignment.Right);
        var lines=Enumerable.Range(1,201).Select(i=>$"選項 {i}").ToArray();
        lines[2]="مرحبا 123";lines[^1]="末行 gy";
        int[] Render(SubtitleWindow.SubtitleSurface root)
        {
            root.Measure(new Size(240,105));root.Arrange(new Rect(0,0,240,105));
            var bmp=new RenderTargetBitmap(480,210,192,192,PixelFormats.Pbgra32);bmp.Render(root);
            var data=new int[480*210];bmp.CopyPixels(data,480*4,0);return data;
        }
        surface.Update(new string('W',160)+"\n最後",right,false,false,0);
        Render(surface);
        if(surface.Layout is not {Lines:>10} wrapped)throw new Exception("unbroken word did not wrap");
        for(int page=0;page<wrapped.Pages;page++)
        {
            var data=Render(surface);
            if(!Enumerable.Range(0,210).Any(y=>data.AsSpan(y*480,392).ContainsAnyExcept(0)))
                throw new Exception($"empty wrapped page {page}");
            surface.Turn(1,0);
        }
        surface.Update(string.Join("\n",lines),right,false,false,0);
        for(int page=0;page<101;page++)
        {
            var actual=Render(surface);
            reference.Update(string.Join("\n",lines.Skip(page*2).Take(2)),right,false,false,0);
            var expected=Render(reference);
            if(surface.Page!=page || surface.Layout is not {Pages:101,Lines:201} || !expected.Any(p=>(p&255)>180))
                throw new Exception($"unreachable subtitle page {page}");
            for(int y=0;y<210;y++)
                if(!actual.AsSpan(y*480,392).SequenceEqual(expected.AsSpan(y*480,392)))
                    throw new Exception($"page discontinuity or overlapping label {page} y={y}");
            surface.Turn(1,0);
        }
        if(surface.Page!=0)throw new Exception("last page did not wrap");
        surface.Turn(1,0);
        VisualTreeHelper.SetRootDpi(surface,new DpiScale(1.25,1.25));
        surface.Measure(new Size(240,105));surface.Arrange(new Rect(0,0,240,105));
        new RenderTargetBitmap(300,132,120,120,PixelFormats.Pbgra32).Render(surface);
        if(surface.Page!=1 || surface.Layout is not {Dpi:120,EffectiveSize:28})throw new Exception("DPI change lost page");
        if(output!=null)Console.WriteLine($"Synthetic subtitle references: {output}");
    }
    static void SubtitlePaging()
    {
        var win=new SubtitleWindow();
        var style=new PresentationStyle();
        (string Id,long Revision)[] rows=[("1:1:block",1),("2:2:block",1)];
        string text=string.Join("\n",Enumerable.Range(1,32).Select(i=>$"第 {i} 行"));
        void Wheel(int delta)=>win.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,delta){RoutedEvent=Mouse.MouseWheelEvent});
        try
        {
            win.UpdateAt(text,style,false,0,true,rows);Pump();Wheel(-120);
            if(win.Page!=1)throw new Exception("wheel did not advance");
            long now=Environment.TickCount64+9000;
            win.UpdateAt("首行增长\n"+text,style,false,now,true,rows);Pump();
            if(win.Page!=1)throw new Exception("stream reset wheel page");
            win.UpdateAt(text+"。",style,false,now+100,false,rows);Pump();
            if(win.Page!=1)throw new Exception("final reset wheel page");
            win.UpdateAt("",style,false,now+200,false,[]);
            if(!win.IsVisible || win.Page!=1)throw new Exception("transient gap reset page");
            win.UpdateAt(text,style,false,now+300,false,[("1:1:block",2)]);Pump();
            if(win.Page!=0)throw new Exception("new revision inherited page");
            win.UpdateAt("",style,false,now+400,false,[("3:3:block",1)]);
            if(win.IsVisible || win.Layout!=null)throw new Exception("old region leaked into pending translation");
            var pass=style with{PassThrough=true};
            win.UpdateAt(text,pass,false,0,true,rows);Pump();Wheel(-120);
            if(win.Page!=0 || win.Interactive)throw new Exception("wheel while transparent");
            win.UpdateAt(text+"…",pass,false,4500,true,rows);Pump();
            if(win.Page!=1)throw new Exception("streaming rotation while transparent");
            win.UpdateAt(text,pass,true,4600,true,rows);Pump();Wheel(120);
            if(win.Page!=0 || !win.Interactive)throw new Exception("edit did not restore wheel");
            Wheel(-120);
            if(!win.CaptureMouse())throw new Exception("cannot simulate drag during hide");
            win.Dismiss();Pump();
            if(win.Layout!=null || win.Page!=0)throw new Exception("explicit hide retained captured text");
            win.ReleaseMouseCapture();Pump();
            if(win.IsVisible)throw new Exception("dismiss after drag");
        }
        finally {win.Close();}
    }
    public static void RunText()=>RunSta(()=>{
        SubtitlePixels();SubtitleSelection();QuickSelection();ZoneNames();SharedMouseMode();HistoryChecks.WindowLayout();QuickCollectionChecks.Run();
        Console.WriteLine("Subtitle layout/DPI and selection, read-only quick text, display-only zone names, leave transitions PASS");
    });
    static void RunSta(Action checks)
    {
        Exception? error=null;
        var thread=new Thread(()=>{
            try
            {
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                try {checks();} finally {app.Shutdown();}
            }
            catch(Exception ex){error=ex;}
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        if(error!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
    static void Menu(FloatingWindow window,string label)=>window.ContextMenu!.Items.OfType<MenuItem>()
        .Single(m=>Equals(m.Header,label)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    static void ApplyStyle(Window owner,PresentationStyle style,bool cancel=false,bool? autoStart=null)
    {
        bool global=owner is MainWindow,temporary=owner is SubtitleWindow;
        owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,()=>{
            var dialog=owner.OwnedWindows.OfType<Window>().Single(w=>w.IsVisible &&
                (global?w.Title=="设置":w.Title.EndsWith(temporary?"临时样式":"样式设置")));
            var fields=QualityUiChecks.ContentOf<Control>(dialog).ToArray();
            static string Label(CheckBox box)=>box.Content is TextBlock label?label.Text:box.Content?.ToString()??"";
            var size=fields.OfType<Slider>().Single(s=>s.Maximum==72);
            var tabs=dialog.FindName("SettingsTabs") as TabControl;
            if(global)
            {
                if(tabs==null || tabs.SelectedIndex!=0 || !size.IsVisible ||
                    !tabs.Items.Cast<TabItem>().Select(t=>t.Header).SequenceEqual(new[]{"字幕样式","识别与翻译","日志与诊断"}))
                    throw new Exception("unexpected settings tabs or initial page");
                void Select(int page)
                {
                    tabs.SelectedIndex=page;dialog.UpdateLayout();
                    if(tabs.SelectedIndex!=page || tabs.SelectedContent is not FrameworkElement {IsVisible:true})
                        throw new Exception($"settings page {page} not displayed");
                }
                var original=fields.OfType<CheckBox>().Single(c=>Label(c)=="原文");
                var translation=fields.OfType<CheckBox>().Single(c=>Label(c)=="译文");
                var save=fields.OfType<Button>().Single(b=>Equals(b.Content,"保存设置"));
                var before=(original.IsChecked,translation.IsChecked);
                original.IsChecked=translation.IsChecked=false;
                if(save.IsEnabled)throw new Exception("empty display style allowed without Click");
                (original.IsChecked,translation.IsChecked)=before;
                if(!save.IsEnabled)throw new Exception("valid display style not restored");
                size.Value=style.Size;
                Select(1);
                if(autoStart!=null)
                {
                    var box=fields.OfType<CheckBox>().Single(c=>Label(c).StartsWith("开机自启动"));
                    if(!box.IsEnabled || box.IsChecked!=((MainWindow)owner).Startup!.Enabled)throw new Exception("startup checkbox mismatch");
                    box.IsChecked=autoStart;
                }
                var pass=fields.OfType<CheckBox>().Single(c=>Label(c).Contains("鼠标穿透"));
                if(size.IsVisible || !pass.IsVisible)throw new Exception("mouse mode not on recognition page");
                pass.IsChecked=style.PassThrough;
                Select(2);
                if(!fields.OfType<ComboBox>().Single(c=>c.Items.Contains("仅统计")).IsVisible)
                    throw new Exception("logging mode not on diagnostics page");
                Select(0);
                if(!size.IsVisible || size.Value!=style.Size)throw new Exception("switching tabs lost style draft");
                Select(1);
                if(pass.IsChecked!=style.PassThrough)throw new Exception("switching tabs lost mouse mode draft");
            }
            else
            {
                if(tabs!=null || fields.OfType<TabControl>().Any() || fields.OfType<CheckBox>().Any(c=>Label(c).Contains("鼠标穿透")))
                    throw new Exception("local style editor contains global settings");
                size.Value=style.Size;
                fields.OfType<CheckBox>().Single(c=>Label(c)=="原文").IsChecked=style.Original;
                fields.OfType<CheckBox>().Single(c=>Label(c)=="译文").IsChecked=style.Translation;
                fields.OfType<ComboBox>().Single(c=>c.Items.Contains(style.Font)).SelectedItem=style.Font;
                fields.OfType<ComboBox>().Single(c=>c.Items.Contains("右对齐")).SelectedItem=
                    style.Alignment switch {TextAlignment.Right=>"右对齐",TextAlignment.Left=>"左对齐",_=>"居中"};
                var colors=fields.OfType<TextBox>().Where(t=>Equals(t.ToolTip,"#RRGGBB")).ToArray();
                colors[0].Text=style.Ink;colors[1].Text=style.Background;
                fields.OfType<Slider>().Single(s=>s.Maximum==100).Value=style.Opacity;
            }
            if(cancel)
            {
                // Raising Click alone bypasses Button.OnClick's built-in IsCancel behavior.
                var button=fields.OfType<Button>().Single(b=>b.IsCancel && Equals(b.Content,"取消"));
                var peer=new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
                ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
                return;
            }
            var apply=fields.OfType<Button>().Single(b=>Equals(b.Content,temporary?"应用":"保存设置"));
            if(!apply.IsEnabled)throw new Exception("valid style rejected");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        if(owner is MainWindow ui)ui.OpenSettings(ui,new());
        else Menu((FloatingWindow)owner,temporary?"临时样式…":"样式设置…");
        Pump();
    }
    static string CheckPage(FloatingWindow window,PresentationStyle style)
    {
        var box=HistoryChecks.Controls((DependencyObject)window.Content).OfType<RichTextBox>().Single();
        var doc=box.Document;
        if(doc.FontSize!=style.Size || doc.FontFamily.Source!=style.Family.Source || doc.TextAlignment!=style.Alignment ||
            ((SolidColorBrush)doc.Foreground).Color!=style.Color || box.Background is not SolidColorBrush backdrop ||
            backdrop.Color!=style.Backdrop.Color || backdrop.Opacity!=style.Backdrop.Opacity)
            throw new Exception($"{window.Title} did not display {style}");
        return new System.Windows.Documents.TextRange(doc.ContentStart,doc.ContentEnd).Text;
    }
    static void StyleMigration(string path)
    {
        var defaults=new LocalSettings();
        var global=new PresentationStyle(Size:46,Ink:"#EECFAA",PassThrough:true);
        LocalSettings LoadFixture(object fields)
        {
            var data=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(fields);
            File.WriteAllBytes(path,System.Security.Cryptography.ProtectedData.Protect(data,null,System.Security.Cryptography.DataProtectionScope.CurrentUser));
            return LocalSettings.Load(path);
        }
        var settings=LoadFixture(new{Style=global});
        if(settings.Style!=global || settings.HistoryStyle!=defaults.HistoryStyle || settings.QuickStyle!=defaults.QuickStyle)
            throw new Exception("missing local styles inherited the global style");
        var quick=defaults.QuickStyle with{Size=39};
        settings=LoadFixture(new{Style=global,HistoryStyle=new{Size="invalid"},QuickStyle=quick});
        if(settings.HistoryStyle!=defaults.HistoryStyle || settings.QuickStyle!=quick || settings.Style!=global)
            throw new Exception("malformed history field discarded unrelated settings");
        settings.HistoryStyle=null!;settings.Save(path);
        settings=LocalSettings.Load(path);
        if(settings.HistoryStyle!=defaults.HistoryStyle || settings.QuickStyle!=quick || settings.Style!=global)
            throw new Exception("null history style recovery affected other styles");
        var history=defaults.HistoryStyle with{Size=31};
        settings.HistoryStyle=history;settings.QuickStyle=quick with{Original=false,Translation=false};settings.Save(path);
        settings=LocalSettings.Load(path);
        if(settings.QuickStyle!=defaults.QuickStyle || settings.HistoryStyle!=history || settings.Style!=global)
            throw new Exception("invalid quick style recovery affected other styles");
    }
    public static void RunSettings()=>RunSta(()=>{
        var root=Directory.CreateTempSubdirectory("lingo-settings-");
        var path=Path.Combine(root.FullName,"settings.dat");
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        static void Check(bool ok,string what){if(!ok)throw new Exception("Settings: "+what);}
        MainWindow Open()
        {
            var window=new MainWindow(path){ZoneRoot=root.FullName,ShowActivated=false};
            window.Show();Pump();return window;
        }
        LocalSettings Saved()=>LocalSettings.Load(path);
        var area=new ScanArea(.1,.25,.8,.9);
        var language=Array.IndexOf(OcrZone.Languages,"日语");
        var defaults=new LocalSettings();
        var historyStyle=new PresentationStyle(Original:true,Font:"Arial",Size:32,Ink:"#123456",Background:"#EEDDAA",Opacity:60,Alignment:TextAlignment.Right);
        var collectionStyle=new PresentationStyle(Original:true,Translation:false,Font:"Arial",Size:24,Ink:"#EEDDFF",Background:"#184055",Opacity:75,Alignment:TextAlignment.Left);
        var singleStyle=collectionStyle with{Original=false,Translation=true,Size=29,Alignment=TextAlignment.Center};
        var zoomed=singleStyle with{Size=31};
        var global=new PresentationStyle(Size:22);
        WindowPlacement? main,history,collectionBounds,singleBounds;
        try
        {
            var left=new Int32Rect(0,0,800,600);var right=new Int32Rect(800,0,800,600);
            Check(MainWindow.ScreenLayout([left,right])==MainWindow.ScreenLayout([right,left]) &&
                MainWindow.ScreenLayout([left,right])!=MainWindow.ScreenLayout([new(0,0,1600,600)]),"monitor layout identity");
            var ui=Open();
            try
            {
                Check(!File.Exists(path),"startup overwrote settings");
                ui.InputSource.SelectedIndex=1;Check(Saved().Screen,"screen");
                static void UseLanguage(ItemCollection items,string label)=>items.OfType<MenuItem>()
                    .Single(m=>Equals(m.Header,label)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                var version=typeof(MainWindow).GetField("zoneVersion",flags)!;
                int beforeLanguage=(int)version.GetValue(ui)!;
                UseLanguage(ui.ToolSourceLanguages().Items,"日语");
                Check(Saved().SourceLanguage=="日语" && (int)version.GetValue(ui)! == beforeLanguage+1,"toolbox default language");
                UseLanguage(ui.ToolTargetLanguages().Items,"繁體中文");
                Check(ui.OutputLanguage.SelectedItem is TranslationTarget {Code:"zh-TW"} && Saved().OutputCode=="zh-TW","toolbox target selection");
                var targetMenu=ui.ToolTargetLanguages();
                Check(Equals(targetMenu.Items.OfType<MenuItem>().Single(m=>m.IsChecked).Header,"繁體中文"),"toolbox target checkmark");
                ui.Options.IsEnabled=false;
                try
                {
                    UseLanguage(targetMenu.Items,"简体中文");
                    Check(ui.OutputLanguage.SelectedItem is TranslationTarget {Code:"zh-TW"} && Saved().OutputCode=="zh-TW","stale menu changed locked target");
                }
                finally {ui.Options.IsEnabled=true;}
                ui.Cover.IsChecked=false;Check(!Saved().ShowTranslation,"subtitles");
                ui.ShowHistory.IsChecked=true;Check(Saved().ShowHistory,"history visibility");
                var panel=Application.Current.Windows.OfType<HistoryWindow>().Single();
                Menu(panel,"重置位置和大小");
                history=panel.BoundsNow();Check(Saved().Windows["history"].Bounds==history,"history position");
                Check(defaults.HistoryStyle is {Valid:true,Size:17,Alignment:TextAlignment.Left,Background:"#FFFFFF",Opacity:100} &&
                    defaults.HistoryStyle.Color is {R:<100,G:<100,B:<100},"history default should be dark on white");
                CheckPage(panel,defaults.HistoryStyle);
                ApplyStyle(panel,historyStyle);
                CheckPage(panel,historyStyle);
                Check(Saved().HistoryStyle==historyStyle && Saved().Style==defaults.Style && Saved().QuickStyle==defaults.QuickStyle,"history save isolation");
                ui.ShowHistory.IsChecked=false;Check(!panel.IsVisible,"hide history");
                ui.ShowHistory.IsChecked=true;Check(panel.IsVisible,"show history");
                CheckPage(panel,historyStyle);
                panel.Close();ui.ShowHistory.IsChecked=true;Pump();
                panel=Application.Current.Windows.OfType<HistoryWindow>().Single();
                Check(panel.BoundsNow()==history,"reopened history placement");
                CheckPage(panel,historyStyle);

                var batch=QuickCollectionChecks.ShowResult(ui);
                Menu(batch,"重置位置和大小");collectionBounds=batch.BoundsNow();
                var text=CheckPage(batch,defaults.QuickStyle);
                Check(text.Contains("PRIVATE_CROP") && text.Contains("PRIVATE_RESULT"),"default quick display must be bilingual");
                ApplyStyle(batch,collectionStyle);
                text=CheckPage(batch,collectionStyle);
                Check(text.Contains("PRIVATE_CROP") && !text.Contains("PRIVATE_RESULT") && Saved().QuickStyle==collectionStyle &&
                    Saved().HistoryStyle==historyStyle && Saved().Style==defaults.Style,"collection save isolation");
                ui.Startup=new StartupShortcut(root.FullName,Environment.ProcessPath!);
                ApplyStyle(ui,global,autoStart:true);
                Check(ui.Startup.Enabled,"startup link not enabled");
                Check(Saved().Style==global && Saved().HistoryStyle==historyStyle && Saved().QuickStyle==collectionStyle,"global save changed local styles");
                ApplyStyle(ui,global with{Size=41,PassThrough=true},cancel:true,autoStart:false);
                Check(Saved().Style==global && panel.Interactive && ui.Startup.Enabled,"cancel applied settings from another tab");
                ApplyStyle(ui,global,autoStart:false);
                Check(!File.Exists(Path.Combine(root.FullName,"Tsuzuri.lnk")),"startup link not removed");
                Console.WriteLine("Isolated startup shortcut: enable, cancel, disable PASS");
                CheckPage(panel,historyStyle);CheckPage(batch,collectionStyle);
                batch.Close();

                var popup=QuickChecks.ShowResult(ui);
                Menu(popup,"重置位置和大小");singleBounds=popup.BoundsNow();
                var box=(TextBox)((Border)popup.Content).Child;
                Check(box.FontSize==collectionStyle.Size && popup.ResultText=="PRIVATE_CROP","single did not inherit collection style");
                ApplyStyle(popup,singleStyle);
                Check(popup.ResultText=="PRIVATE_RESULT" && Saved().QuickStyle==singleStyle,"single style save");
                Menu(popup,"放大文字");Check(box.FontSize==zoomed.Size && Saved().QuickStyle==zoomed,"zoom in not saved");
                Menu(popup,"缩小文字");Check(box.FontSize==singleStyle.Size && Saved().QuickStyle==singleStyle,"zoom out not saved");
                Menu(popup,"放大文字");Menu(popup,"关闭");
                Check(Saved().HistoryStyle==historyStyle && Saved().Style==global,"single zoom leaked into other styles");
                ui.RemoteVisible.IsChecked=true;Check(Saved().RemoteVisible,"remote");
                ui.TimingManual.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(Saved().ManualCapture,"manual");
                ui.OverlayMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(Saved().Style.PassThrough && !panel.Interactive && Saved().HistoryStyle==historyStyle,"global mouse mode with local history style");
                CheckPage(panel,historyStyle);
                ui.ModelChoices().Items.OfType<MenuItem>().Single(m=>m.Header.ToString()!.StartsWith("MeikiOCR")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Check(Saved().OcrModel==OcrModelChoice.Meiki,"OCR model");
                ui.Left+=14;Pump();main=WindowPlacement.Read(new WindowInteropHelper(ui).Handle);
                Check(main!=null && Saved().Windows["main"].Bounds==main,"main position");
                typeof(MainWindow).GetMethod("CommitZone",flags)!.Invoke(ui,[null,area]);
                ui.SetZoneName(1,"ZONE_ONLY");
                typeof(MainWindow).GetMethod("CommitZone",flags)!.Invoke(ui,[null,new ScanArea(.1,.1,.6,.2)]);
                UseLanguage(((MenuItem)ui.ToolSourceLanguages().Items[0]).Items,"西里尔字母（俄语等）");
                var file=Directory.GetFiles(Path.Combine(root.FullName,"data"),"zones-screen-*.json").Single();
                var storedZones=System.Text.Json.JsonSerializer.Deserialize<OcrZone[]>(File.ReadAllBytes(file))!;
                Check(storedZones is [{Language:"西里尔字母"},{Language:"日语"}] && storedZones[0].Area==area &&
                    Saved().SourceLanguage=="日语" && Saved().OutputCode=="zh-TW","toolbox changes only the chosen zone");
                var changedMenu=(MenuItem)ui.ToolSourceLanguages().Items[0];
                Check(changedMenu.Items.OfType<MenuItem>().Single(m=>m.IsChecked).Header.ToString()!.StartsWith("西里尔字母"),"toolbox current language checkmark");

                // Force a save while all three kinds of transient text are present.
                using var db=new TermStore(root.FullName,"test");
                var session=new Session(db);
                var line=new Line("1:7:block",1,"1:7:story","subtitle","","Private context sample");
                session.Dispatch(session.Begin([line]).Single());
                typeof(MainWindow).GetField("current",flags)!.SetValue(ui,session);
                var translated=(TranslationHistory)typeof(MainWindow).GetField("translatedHistory",flags)!.GetValue(ui)!;
                Check(session.HistoryCount==1 && translated.Record(line,"PRIVATE_HISTORY"),"seed context");
                batch=QuickCollectionChecks.ShowResult(ui);
                text=CheckPage(batch,zoomed);
                Check(!text.Contains("PRIVATE_CROP") && text.Contains("PRIVATE_RESULT") && batch.Interactive &&
                    batch.SavedBounds==collectionBounds && batch.BoundsNow()==collectionBounds,"collection lost shared zoom, input or placement");
                ui.LayoutChoice.SelectedIndex=0;Check(!Saved().SplitWindows,"layout");
                var data=System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(path),null,System.Security.Cryptography.DataProtectionScope.CurrentUser);
                try
                {
                    using var config=System.Text.Json.JsonDocument.Parse(data);
                    Check(config.RootElement.GetProperty("Windows").EnumerateObject().All(w=>
                        w.Value.EnumerateObject().All(p=>p.Name=="Bounds")),"per-window settings must contain only bounds");
                    var json=System.Text.Encoding.UTF8.GetString(data);
                    Check(json.Contains("SourceLanguage") && !json.Contains("PRIVATE_") && !json.Contains(line.Text) && !json.Contains("ZONE_ONLY"),"transient data in settings");
                }
                finally {System.Security.Cryptography.CryptographicOperations.ZeroMemory(data);}
            }
            finally {ui.Close();Pump();}
            var before=File.ReadAllBytes(path);
            var restored=Open();
            try
            {
                Check(before.SequenceEqual(File.ReadAllBytes(path)),"wrote during restoration");
                Check(restored.Languages.SelectedIndex==language && restored.OutputLanguage.SelectedItem is TranslationTarget {Code:"zh-TW"},"languages");
                Check(restored.InputSource.SelectedIndex==1 && restored.TimingManual.IsChecked==true && restored.RemoteVisible.IsChecked==true &&
                    restored.Cover.IsChecked==false && restored.ShowHistory.IsChecked==true && restored.LayoutChoice.SelectedIndex==0,"switches");
                var panel=Application.Current.Windows.OfType<HistoryWindow>().Single();
                Check(panel.IsVisible && !panel.Interactive && panel.SavedBounds==history && panel.BoundsNow()==history,"history placement/input");
                CheckPage(panel,historyStyle);
                var popup=QuickChecks.ShowResult(restored);
                var box=(TextBox)((Border)popup.Content).Child;
                Check(popup.Interactive && popup.SavedBounds==singleBounds && popup.BoundsNow()==singleBounds &&
                    box.FontSize==zoomed.Size && box.FontFamily.Source==zoomed.Family.Source && box.TextAlignment==zoomed.Alignment &&
                    popup.ResultText=="PRIVATE_RESULT","restart lost quick style, input or placement");
                restored.OverlayMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Menu(panel,"恢复默认样式");
                CheckPage(panel,defaults.HistoryStyle);
                Check(Saved().HistoryStyle==defaults.HistoryStyle && Saved().QuickStyle==zoomed && Saved().Style==global &&
                    panel.BoundsNow()==history && Saved().Windows["history"].Bounds==history && box.FontSize==zoomed.Size,"history reset isolation");
                ApplyStyle(panel,historyStyle);
                Menu(popup,"恢复默认样式");
                Check(Saved().QuickStyle==defaults.QuickStyle && Saved().HistoryStyle==historyStyle && Saved().Style==global &&
                    popup.BoundsNow()==singleBounds && Saved().Windows["quick"].Bounds==singleBounds && box.FontSize==defaults.QuickStyle.Size &&
                    popup.ResultText.ReplaceLineEndings("\n")=="PRIVATE_CROP\nPRIVATE_RESULT","quick reset isolation");
                Menu(popup,"关闭");
                var batch=QuickCollectionChecks.ShowResult(restored);
                CheckPage(batch,defaults.QuickStyle);
                Check(batch.BoundsNow()==collectionBounds && batch.SavedBounds==collectionBounds,"quick reset lost collection placement");
                batch.Close();
                Check(WindowPlacement.Read(new WindowInteropHelper(restored).Handle)==main,"restored main position");
                Check(restored.ZoneList.SelectedItem is OcrZone {Name:"ZONE_ONLY",Language:"西里尔字母"} z && z.Area==area,"screen zones");
                Check(restored.ModelChoices().Items.OfType<MenuItem>().Single(m=>m.IsChecked).Header.ToString()!.StartsWith("MeikiOCR"),"model selection");
                using var held=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                restored.RemoteVisible.IsChecked=false;
                Check(restored.Status.Text.Contains("保存失败"),"failed write was hidden");
            }
            finally {restored.Close();Pump();}
            StyleMigration(path);
            Console.WriteLine("Immediate settings, independent styles, restart, monitor zones, placement, write failure and transient text isolation PASS");
        }
        finally {root.Delete(true);}
    });
    static void SubtitleSelection()
    {
        var surface=new SubtitleWindow.SubtitleSurface();
        var style=new PresentationStyle(Alignment:TextAlignment.Left);
        const double width=250,height=108;
        void Render(string text)
        {
            surface.Update(text,style,false,false,0);
            surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));
            new RenderTargetBitmap((int)width,(int)height,96,96,PixelFormats.Pbgra32).Render(surface);
        }
        void Select(string text,FlowDirection flow,int first,int length)
        {
            Render(text);
            var layout=new FormattedText(text,System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),flow,
                new Typeface(style.Family,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal),28,Brushes.White,1)
                {MaxTextWidth=width-58,LineHeight=28*1.4,TextAlignment=style.Alignment,Trimming=TextTrimming.None};
            Point Edge(int start,int count,bool leading)
            {
                var r=layout.BuildHighlightGeometry(new Point(7,5),start,count).Bounds;
                bool left=leading==(flow==FlowDirection.LeftToRight);
                return new(left?r.Left+.3:r.Right-.3,r.Y+r.Height/2);
            }
            int[] starts=System.Globalization.StringInfo.ParseCombiningCharacters(text);
            int last=starts.Last(x=>x<first+length);
            int next=starts.FirstOrDefault(x=>x>first,text.Length);
            if(!surface.BeginSelection(Edge(first,next-first,true)))throw new Exception("subtitle hit");
            surface.DragSelection(Edge(last,first+length-last,false));
            if(surface.SelectedText!=text.Substring(first,length))throw new Exception($"wrong selected span: [{surface.SelectedText}]");
        }
        Select("A e\u0301 B 字 C",FlowDirection.LeftToRight,2,2);
        Select("字字字字字字字字字字字字",FlowDirection.LeftToRight,3,6);
        Select("مرحبا",FlowDirection.RightToLeft,0,3);
        surface.SelectAll();if(surface.SelectedText!="مرحبا")throw new Exception("subtitle select all");
        Render("新字幕");if(surface.SelectedText!="")throw new Exception("subtitle retained stale selected text");
    }
    static void QuickSelection()
    {
        var style=new PresentationStyle();
        var result=new QuickResult(style);
        try
        {
            var box=(TextBox)((Border)result.Content).Child;
            bool configured=false,reset=false;
            result.Configure+=()=>configured=true;result.UseDefault+=()=>reset=true;
            Menu(result,"样式设置…");Menu(result,"恢复默认样式");
            if(box.ContextMenu!=result.ContextMenu || !configured || !reset ||
                !result.ContextMenu!.Items.OfType<MenuItem>().Any(m=>m.IsCheckable && Equals(m.Header,"鼠标离开时关闭")))
                throw new Exception("quick result style or leave menu missing");
            box.ApplyTemplate();
            result.Result("Sample","字幕示例",style);
            box.Measure(new Size(360,100));box.Arrange(new Rect(0,0,360,100));
            var bitmap=new RenderTargetBitmap(360,100,96,96,PixelFormats.Pbgra32);bitmap.Render(box);
            var pixels=new int[360*100];bitmap.CopyPixels(pixels,360*4,0);
            if(!pixels.Any(p=>(p&255)>140))throw new Exception("quick text template did not render");
            box.Select(1,2);
            result.Result("Sample","字幕示例完成",style);
            if(!box.IsReadOnly || box.SelectedText!="幕示" || result.ResultText!="字幕示例完成" || result.Leave.Active || result.IsVisible)
                throw new Exception("quick selection or premature display");
            var bounds=new WindowPlacement(-100,-25,80,50);
            var leave=result.Leave;
            if(leave.Observe(bounds,new(-101,0)) || leave.Observe(bounds,new(-100,-25)) ||
               leave.Observe(bounds,new(-21,24)) || !leave.Observe(bounds,new(-20,24)) ||
               leave.Observe(bounds,new(-20,24)) || leave.Observe(bounds,new(-40,0)) || !leave.Observe(bounds,new(-40,25)))
                throw new Exception("physical leave bounds or duplicate dismissal");
            result.SetLeaveClose(false);result.SetLeaveClose(true);
            if(leave.Active || leave.Observe(bounds,new(-101,0)))throw new Exception("hidden popup armed leave");
            result.Result("Sample","另一段",style);
            if(box.SelectedText.Length!=0)throw new Exception("quick text retained a stale selection");
        }
        finally {result.Close();}
        var temp=Directory.CreateTempSubdirectory("lingo-leave-check-");
        try
        {
            string path=Path.Combine(temp.FullName,"settings.dat");
            if(!LocalSettings.Load(path).QuickCloseOnLeave ||
                System.Text.Json.JsonSerializer.Deserialize<LocalSettings>("{}")?.QuickCloseOnLeave!=true ||
                System.Text.Json.JsonSerializer.Deserialize<LocalSettings>("{\"QuickCloseOnOutsideClick\":false}")?.QuickCloseOnLeave!=true)
                throw new Exception("new or migrated settings did not default to close on leave");
            new LocalSettings{QuickCloseOnLeave=false}.Save(path);
            if(LocalSettings.Load(path).QuickCloseOnLeave)throw new Exception("leave opt-out did not round-trip");
        }
        finally {temp.Delete(true);}
    }
    static void SharedMouseMode()
    {
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var ui=new MainWindow(null);
        var frame=new Window{Content=new Canvas(),WindowStyle=WindowStyle.None,AllowsTransparency=true};
        var history=new HistoryWindow();var subtitle=new SubtitleWindow(0);var quick=new QuickCollectionWindow();
        var single=new QuickResult(new(PassThrough:true));
        var type=typeof(MainWindow);
        var tools=(Window)type.GetMethod("BuildTools",flags)!.Invoke(ui,null)!;
        try
        {
            foreach(Window w in new Window[]{frame,history,subtitle,quick,single})new WindowInteropHelper(w).EnsureHandle();
            type.GetField("quickResult",flags)!.SetValue(ui,single);
            type.GetField("desktopWindow",flags)!.SetValue(ui,frame);
            type.GetField("historyWindow",flags)!.SetValue(ui,history);
            type.GetField("collectionWindow",flags)!.SetValue(ui,quick);
            ((List<OcrZone>)type.GetField("zones",flags)!.GetValue(ui)!).Add(new(1,new(0,0,.5,.5),"日语"));
            ((Dictionary<int,SubtitleWindow>)type.GetField("subtitles",flags)!.GetValue(ui)!).Add(0,subtitle);
            type.GetMethod("RefreshTools",flags)!.Invoke(ui,null);
            var mode=QualityUiChecks.ContentOf<Button>(tools).Single(b=>b.Content is "可操作" or "鼠标穿透");
            void Check(Button button,bool locked)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!Equals(mode.Content,locked?"鼠标穿透":"可操作") || !Equals(mode.Content,ui.OverlayMode.Content) ||
                    ui.ShowHistory.IsChecked!=false || ui.Cover.IsChecked!=true)throw new Exception("mouse mode changed visibility or buttons disagree");
                foreach(Window w in new Window[]{frame,history,subtitle})
                    if(((Native.GetWindowLongW(new WindowInteropHelper(w).Handle,-20)&0x20)!=0)!=locked || w.IsVisible)
                        throw new Exception("wrong hidden overlay input: "+w.GetType().Name);
                foreach(FloatingWindow w in new FloatingWindow[]{quick,single})
                    if(!w.Interactive || (Native.GetWindowLongW(new WindowInteropHelper(w).Handle,-20)&0x20)!=0)
                        throw new Exception("quick result became mouse transparent: "+w.GetType().Name);
            }
            Check(mode,true);Check(ui.OverlayMode,false);
            Console.WriteLine("Shared mouse mode: frame, subtitle and history switch together; both quick windows stay interactive PASS");
        }
        finally {ui.Close();tools.Close();frame.Close();}
    }
    static void ZoneNames()
    {
        var temp=Directory.CreateTempSubdirectory("lingo-zone-name-");
        var ui=new MainWindow(null);
        try
        {
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var version=typeof(MainWindow).GetField("zoneVersion",flags)!;
            var specs=typeof(MainWindow).GetMethod("ScanSpecs",flags)!;
            var zone=new OcrZone(42,new(0,0,.5,.5),"日语");
            var list=(List<OcrZone>)typeof(MainWindow).GetField("zones",flags)!.GetValue(ui)!;
            list.Add(zone);version.SetValue(ui,19);
            var path=Path.Combine(temp.FullName,"zones-test.json");
            typeof(MainWindow).GetField("zonePath",flags)!.SetValue(ui,path);
            ui.SetZoneName(42," 主对话 ");
            var saved=System.Text.Json.JsonSerializer.Deserialize<OcrZone[]>(File.ReadAllBytes(path))!.Single();
            if(saved is not {Id:42,Name:"主对话"} || ui.ZoneList.SelectedItem is not OcrZone {ShortLabel:"主对话"} ||
                !Equals(version.GetValue(ui),19) || ((OcrZone[])specs.Invoke(ui,null)!).Single()!=zone)
                throw new Exception("rename changed capture identity or was lost");
            ui.SetZoneName(42," ");
            if(ui.ZoneList.SelectedItem is not OcrZone {Id:42,ShortLabel:"区域 1",Name:null})throw new Exception("reset zone name without renumbering identity");
        }
        finally {ui.Close();temp.Delete(true);}
    }
    public static void Run()
    {
        SubtitlePixels();SubtitlePaging();
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".dat");
        try
        {
            var ui=new MainWindow(path);ui.Show();ui.OverlayMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ui.EditSubtitles.IsChecked=true;Pump();
            var win=Application.Current.Windows.OfType<SubtitleWindow>().Single();
            if(!win.IsVisible || !win.Interactive)throw new Exception("preview without capture");
            Drag(win,false);Drag(win,true);
            var rect=win.BoundsNow();
            ui.ShowHistory.IsChecked=true;
            var panel=Application.Current.Windows.OfType<HistoryWindow>().Single();
            var defaults=new LocalSettings();
            ApplyStyle(win,new(Size:34,Alignment:TextAlignment.Right,Opacity:60));
            if(!win.Interactive || win.TemporaryStyle is not {Alignment:TextAlignment.Right,Opacity:60} || win.Layout?.Size!=34)
                throw new Exception("temporary subtitle style or layout input override missing");
            CheckPage(panel,defaults.HistoryStyle);
            ui.EditSubtitles.IsChecked=false;Pump();
            if(win.IsVisible)throw new Exception("subtitle preview did not hide");
            ui.EditSubtitles.IsChecked=true;Pump();
            if(!win.IsVisible || win.Layout?.Size!=34)throw new Exception("subtitle hide lost temporary style");
            Menu(win,"使用全局样式");Pump();
            if(win.TemporaryStyle!=null || win.Layout?.Size!=28)throw new Exception("subtitle did not return to global style");
            ui.ShowHistory.IsChecked=false;
            ApplyStyle(win,new(Size:34,Alignment:TextAlignment.Right,Opacity:60));
            // With no zones both layouts use desktop:0, but the window is recreated.
            ui.LayoutChoice.SelectedIndex=0;Pump();
            var replacement=Application.Current.Windows.OfType<SubtitleWindow>().Single();
            if(replacement==win || replacement.TemporaryStyle!=null || replacement.Layout?.Size!=28 || replacement.BoundsNow()!=rect)
                throw new Exception("reopened subtitle must reuse only placement");
            ui.Close();Pump();
            var persisted=LocalSettings.Load(path);
            if(persisted.Windows["desktop:0"].Bounds!=rect || persisted.Style!=new PresentationStyle(PassThrough:true))
                throw new Exception("subtitle placement or global style changed");
            var restored=new MainWindow(path);restored.Show();restored.EditSubtitles.IsChecked=true;Pump();
            var again=Application.Current.Windows.OfType<SubtitleWindow>().Single();
            if(again.BoundsNow()!=rect || again.TemporaryStyle!=null || again.Layout?.Size!=persisted.Style.Size)
                throw new Exception("subtitle placement or global style not restored");
            again.Update("译文",persisted.Style,false);Pump();
            if(again.Interactive || (Native.GetWindowLongW(new WindowInteropHelper(again).Handle,-20)&0x20)==0)throw new Exception("click-through missing");
            again.Update("译文",new(),false);Pump();Drag(again,false);
            restored.Close();Pump();
            Console.WriteLine("Pre-OCR placement, desktop drag/resize, window settings, persistence and click-through PASS");
        }
        finally { File.Delete(path); }
    }
}

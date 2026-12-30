using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using LingoLayer;
using LingoLayer.Desktop;

static class QuickChecks
{
    sealed class Mock(string target="zh-CN") : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var url=request.RequestUri!;
            if(url.Host!="translate.googleapis.com" || request.Headers.Authorization!=null || !url.Query.EndsWith("&q=Go%20%E2%9F%A60%E2%9F%A7") || !url.Query.Contains("sl=en&tl="+target+"&"))throw new Exception("Google request");
            return Task.FromResult(new HttpResponseMessage {Content=new StringContent("[[[\"走\"],[\"⟦0⟧\"]]]")});
        }
    }
    public static void Run()
    {
        if(ScreenPick.Map(new(15,10,90,110),new(120,100),240,200)!=new Int32Rect(30,20,180,180))throw new Exception("DPI crop");
        var rect=new Rect(10,20,150,90);
        if(ZoneEditor.EdgeAt(rect,new(20,30))!=ZoneEditor.Edge.Move || ZoneEditor.EdgeAt(rect,new(11,90))!=ZoneEditor.Edge.Left ||
           ZoneEditor.EdgeAt(rect,new(159,109))!=(ZoneEditor.Edge.Right|ZoneEditor.Edge.Bottom))throw new Exception("hit test");
        var keys=Shortcut.Defaults();
        if(!Shortcut.ValidSet(keys) || new Shortcut(Key.G,ModifierKeys.Control).Valid || new Shortcut(Key.W,ModifierKeys.None).Valid)throw new Exception("invalid shortcut");
        keys[0]=keys[1];if(Shortcut.ValidSet(keys))throw new Exception("duplicate");
        keys[0]=new(Key.F8,ModifierKeys.None);
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".dat");
        try
        {
            new LocalSettings{Keys=keys[..4],Mode=2,OutputCode="ja",CustomKey="test-not-a-key",Address="https://example.org",CustomModel="model-a"}.Save(path);
            if(Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("test-not-a-key"))throw new Exception("plaintext");
            var migrated=LocalSettings.Load(path);
            if(!migrated.Keys.SequenceEqual(keys))throw new Exception("legacy shortcut migration");
            var ui=new MainWindow(path);ui.Show();
            if(!ui.Quick.Content.ToString()!.Contains("F8"))throw new Exception("load shortcut");
            if(ui.OutputLanguage.SelectedItem is not TranslationTarget {Code:"ja"})throw new Exception("output language load");
            ui.OutputLanguage.SelectedItem=TranslationTarget.FromCode("zh-TW");
            ServiceDialogChecks.Inspect(ui,dialog=>{
                if(ui.Mode.Items.Count!=4 || ui.Mode.SelectedIndex!=1 || ui.StreamOutput.IsChecked!=true ||
                    ui.Secret.Password!="test-not-a-key" || ui.Model.Text!="model-a")throw new Exception("service migration");
                ui.Mode.SelectedIndex=2;dialog.UpdateLayout();
                if(ui.Secret.Password!="" || ui.Model.Text!="" || !ui.Network.IsVisible || !ui.GoogleHint.IsVisible ||
                    ui.Online.IsVisible || !ui.ServiceFields.IsEnabled)throw new Exception("Google settings");
            });
            if(!ui.Workspace.IsHitTestVisible || !ui.ConfigureService.IsEnabled)throw new Exception("settings close");
            ServiceDialogChecks.Inspect(ui,dialog=>{
                if(ui.Mode.SelectedIndex!=2 || !ui.GoogleHint.IsVisible)throw new Exception("Google settings on reopen");
                ui.Mode.SelectedIndex=3;dialog.UpdateLayout();
                if(ui.Secret.Password!="" || ui.Model.Text!="" || !ui.Network.IsVisible || !ui.PlatformHint.IsVisible ||
                    ui.GoogleHint.IsVisible || ui.Online.IsVisible || !ui.ServiceFields.IsEnabled)throw new Exception("Edge settings");
            });
            ServiceDialogChecks.Inspect(ui,dialog=>{
                if(ui.Mode.SelectedIndex!=3 || !ui.PlatformHint.IsVisible)throw new Exception("Edge settings on reopen");
                ui.Mode.SelectedIndex=1;
                if(ui.Secret.Password!="test-not-a-key" || ui.Model.Text!="model-a")throw new Exception("switch custom");
                ui.Endpoint.Text="https://example.net";
            });
            ui.Close();
            if(LocalSettings.Load(path) is not {CustomKey:"",OutputCode:"zh-TW"})throw new Exception("changed endpoint");
        }
        finally {File.Delete(path);}
        using var traditional=Translator.Google(new Mock("zh-TW"),TranslationTarget.FromCode("zh-TW"));
        if(MainWindow.TranslateOnce("Go 42","en",traditional,default).Result!="走42")throw new Exception("Google target");
        using var api=Translator.Google(new Mock());
        if(MainWindow.TranslateOnce("Go 42","en",api,default).Result!="走42" || MainWindow.TranslateOnce("wait\nSAVE",null,null,default).Result!="等等\n保存")throw new Exception("translation");
        var temp=Directory.CreateTempSubdirectory("lingo-quick-log-");
        try
        {
            using(var log=new DiagnosticLog(temp.FullName){Detailed=true})
                if(MainWindow.TranslateOnce("Go 42","en",api,default,log:log).Result!="走42")throw new Exception("quick trace result");
            var trace=File.ReadAllText(temp.GetFiles("lingo-text-*.jsonl").Single().FullName);
            if(!trace.Contains("走42") || !trace.Contains("Go ⟦0⟧") || trace.Contains("googleapis.com"))throw new Exception("quick trace fields");
        }
        finally {temp.Delete(true);}
        QuickPopup();
        var pick=new ScreenPick();bool positioned=false;
        pick.ContentRendered+=(_,_)=>{
            positioned=pick.ActualWidth>400 && pick.ActualHeight>300;
            pick.Close();
        };
        if(pick.Pick()!=null || !positioned)throw new Exception($"picker dimensions {pick.ActualWidth} {pick.ActualHeight}");
        CheckMenus();
        EndToEnd();
        Console.WriteLine("Quick translation, settings isolation, no plaintext, key validation, overlay and screen cancel PASS");
    }

    // Inject an already completed crop, keeping the real popup setup, menus and settings wiring.
    internal static QuickResult ShowResult(MainWindow ui)
    {
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        using var job=new CancellationTokenSource();
        ui.CreateQuickResult=style=>new QuickResult(style){Pointer=()=>null,MovePointer=(_,_)=>false};
        typeof(MainWindow).GetField("quickJob",flags)!.SetValue(ui,job);
        typeof(MainWindow).GetMethod("ShowQuick",flags)!.Invoke(ui,[job,"PRIVATE_CROP","PRIVATE_RESULT","test"]);
        return Application.Current.Windows.OfType<QuickResult>().Single(w=>w.IsVisible);
    }

    static void QuickPopup()
    {
        var style=new PresentationStyle(Original:true,Size:22,Alignment:TextAlignment.Right);
        System.Drawing.Point pointer=new(-100000,-100000);
        int moves=0;
        QuickResult Popup()=>new(style){Pointer=()=>pointer,MovePointer=(x,y)=>{pointer=new(x,y);moves++;return true;}};
        var popup=Popup();
        var box=(TextBox)((Border)popup.Content).Child;
        void Outside(){pointer=new(-100000,-100000);popup.Leave.Check();}
        void Inside(){var r=popup.BoundsNow();pointer=new(r.X+20,r.Y+20);popup.Leave.Check();}
        popup.Present("Sample","译文",style,false);
        var target=box.PointFromScreen(new Point(pointer.X,pointer.Y));
        if(!popup.Topmost || !popup.Leave.Active || !box.IsKeyboardFocused || moves!=1 ||
            box.CaretIndex!=box.Text.IndexOf('译') || !box.GetRectFromCharacterIndex(box.CaretIndex).IntersectsWith(
                new Rect(0,target.Y-1,box.ActualWidth,2)) || target.X<box.ActualWidth/2 || target.X>=box.ActualWidth)
            throw new Exception("quick focus or pointer not on translated line");
        var toggle=popup.ContextMenu.Items.OfType<MenuItem>().Single(i=>i.IsCheckable);
        var enlarge=popup.ContextMenu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"放大文字"));
        enlarge.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if(box.FontSize!=style.Size+2)throw new Exception("quick zoom did not update visible text");
        if(!toggle.IsChecked)throw new Exception("leave menu default");
        toggle.IsChecked=false;toggle.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Outside();
        if(!popup.IsVisible || popup.Leave.Active || popup.TemporaryLeaveClose!=false)throw new Exception("disabled leave");
        popup.SetLeaveClose(true);Outside();
        if(!popup.IsVisible)throw new Exception("closed before pointer entered");
        Inside();
        if(!box.CaptureMouse())throw new Exception("cannot simulate quick selection");
        Outside();box.ReleaseMouseCapture();Outside();
        if(!popup.IsVisible)throw new Exception("selection dismissed quick result");
        Inside();popup.ContextMenu.IsOpen=true;Outside();popup.ContextMenu.IsOpen=false;Outside();
        if(!popup.IsVisible)throw new Exception("menu dismissed quick result");
        Inside();var child=new Window{Owner=popup,ShowActivated=false};child.Show();Outside();child.Close();Outside();
        if(!popup.IsVisible)throw new Exception("settings dismissed quick result");
        Inside();popup.Hide();Outside();popup.Show();Outside();
        if(!popup.IsVisible || moves!=1)throw new Exception("old entry or focus replayed on show");
        Inside();Outside();
        if(popup.IsVisible || popup.Leave.Active)throw new Exception("leave did not close and detach");
        popup=Popup();popup.Present("Sample","译文",style with{PassThrough=true},false);
        if(!popup.IsVisible || !popup.Interactive || !((TextBox)((Border)popup.Content).Child).IsKeyboardFocused || moves!=2)
            throw new Exception($"overlay lock blocked quick result: visible={popup.IsVisible} interactive={popup.Interactive} moves={moves}");
        Outside();
        if(popup.IsVisible)throw new Exception("quick leave with overlay lock");
        popup=Popup();popup.DisplayError("识别失败");
        if(!popup.IsVisible || popup.HasTextFocus || moves!=2)throw new Exception("error stole focus");
        popup.ContextMenu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"关闭")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if(popup.IsVisible || popup.Leave.Active)throw new Exception("manual close");
    }

    static void CheckMenus()
    {
        var ui=new MainWindow(null);ui.Show();
        bool opened=false;
        ui.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,()=>{
            var dialog=ui.OwnedWindows.OfType<Window>().Single();
            opened=dialog.IsVisible && dialog.ActualHeight>160;dialog.Close();
        });
        typeof(MainWindow).GetMethod("EditKeys",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(ui,[ui,new RoutedEventArgs()]);
        if(!opened)throw new Exception("key dialog");
        int removed=0;
        var view=new Canvas();
        var zone=new OcrZone(7,new(0,0,1,1),"基础");
        var board=new Window{Content=view,Width=200,Height=120};board.Show();
        var pos=Mouse.GetPosition(view);
        var editor=new ZoneEditor(view,()=>new Rect(pos.X-50,pos.Y-20,100,40),()=>[zone],()=>7,_=>{},id=>removed=id,(_,_)=>{},()=>{},()=>{});
        editor.Draw();
        if(view.Children.OfType<System.Windows.Shapes.Rectangle>().Count()!=1 || view.Children.OfType<TextBlock>().Single().Text!=zone.ShortLabel)
            throw new Exception("frame missing its zone label");
        view.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Right){RoutedEvent=UIElement.MouseRightButtonUpEvent});
        view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        var menu=PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(x=>x.RootVisual).OfType<DependencyObject>().SelectMany(FindMenus).FirstOrDefault();
        if(menu==null)throw new Exception("right-click menu not shown");
        var delete=menu.Items.OfType<MenuItem>().Single(x=>x.Header.ToString()=="删除选区");
        delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));menu.IsOpen=false;
        if(removed!=7)throw new Exception("wrong zone id");
        board.Close();ui.Close();Console.WriteLine("Key dialog, single rectangle, right-click deletion PASS");
        static IEnumerable<ContextMenu> FindMenus(DependencyObject node)
        {
            if(node is ContextMenu menu)yield return menu;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                foreach(var child in FindMenus(VisualTreeHelper.GetChild(node,i)))yield return child;
        }
    }

    static void EndToEnd()
    {
        var label=new TextBlock{Text="SAVE",FontSize=48,Foreground=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        var game=new Window{Width=460,Height=300,Content=label,Background=Brushes.Black,Topmost=true,WindowStartupLocation=WindowStartupLocation.CenterScreen};
        game.Show();
        var ui=new MainWindow(null);
        var config=(LocalSettings)typeof(MainWindow).GetField("settings",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(ui)!;
        config.CollectQuickResults=false; // Single-popup compatibility path.
        ui.Show();ui.Activate();
        int moves=0;
        System.Drawing.Point? pointer=null;
        ui.CreateQuickResult=style=>new QuickResult(style){Pointer=()=>pointer,MovePointer=(x,y)=>{moves++;pointer=new(x,y);return true;}};
        ui.RemoteVisible.IsChecked=true;ui.RemoteVisible.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var frame=new DispatcherFrame();
        string? output=null;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(80)};
        var clock=System.Diagnostics.Stopwatch.StartNew();
        timer.Tick+=(_,_)=>{
            var windows=Application.Current.Windows.OfType<Window>().ToArray();
            var picker=windows.OfType<ScreenPick>().FirstOrDefault();
            if(clock.Elapsed.TotalSeconds>25){picker?.Close();frame.Continue=false;return;}
            if(picker is {IsVisible:true,ActualWidth:>400})
            {
                var first=picker.PointFromScreen(label.PointToScreen(new Point(-18,-8)));
                var last=picker.PointFromScreen(label.PointToScreen(new Point(label.ActualWidth+18,label.ActualHeight+8)));
                picker.Finish(new Rect(first,last));
            }
            if(windows.OfType<QuickResult>().FirstOrDefault() is {} popup)
            {
                PickerChecks.CheckAffinity(popup,0);
                if(popup.IsVisible){output=popup.ResultText;frame.Continue=false;}
            }
        };
        timer.Start();
        ui.Dispatcher.BeginInvoke(()=>ui.Quick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
        Dispatcher.PushFrame(frame);timer.Stop();ui.Close();game.Close();
        if(!string.Equals(output?.ReplaceLineEndings("\n"),"SAVE\n保存",StringComparison.OrdinalIgnoreCase) || moves!=1)
            throw new Exception($"quick bilingual OCR first result: {output}, pointer moves: {moves}");
        Console.WriteLine("Real screen crop -> OCR -> local translation -> pinned window PASS");
    }
}

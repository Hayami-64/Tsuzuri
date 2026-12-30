using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using LingoLayer;
using LingoLayer.Desktop;

static class LiveChecks
{
    [System.Runtime.InteropServices.DllImport("user32")] static extern nint SendMessage(nint hwnd,int msg,nint w,nint l);
    sealed class Mock(bool google,bool screen,bool manual=false) : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var uri=request.RequestUri!;
            var input=google?Uri.UnescapeDataString(uri.Query):await request.Content!.ReadAsStringAsync(token);
            if(uri.Host!=(google?"translate.googleapis.com":"127.0.0.1") || !input.Contains(Calls==0?"morning":manual && Calls==2?"night":"evening",StringComparison.OrdinalIgnoreCase))
                throw new Exception("wrong destination or source");
            if(!google)
            {
                using var json=System.Text.Json.JsonDocument.Parse(input);
                var payload=json.RootElement;
                using var context=System.Text.Json.JsonDocument.Parse(payload.GetProperty("messages")[1].GetProperty("content").GetString()!);
                int recent=context.RootElement.GetProperty("Recent").GetArrayLength();
                if(!payload.GetProperty("stream").GetBoolean() || (Calls==1 && screen && recent==0))throw new Exception("missing stream or context");
                if(!manual && Calls==2 && screen && recent!=0)throw new Exception("context survived clear");
            }
            Calls++;
            await Task.Delay(80,token);
            return new HttpResponseMessage {Content=google?new StringContent("[[[\"早上好\"]]]"):new StringContent("data: {\"choices\":[{\"delta\":{\"content\":\"早\"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"上好\"},\"finish_reason\":\"stop\"}]}\n\n",System.Text.Encoding.UTF8,"text/event-stream")};
        }
    }
    public static void Tickets(TermStore db)
    {
        var session=new Session(db);
        Line Line(long revision,string text)=>new("1:1:block",revision,"1:1:subtitle","subtitle","",text);
        Request Send(Line row,bool force=false)=>session.Dispatch(session.Begin([row],force).Single())!;
        var unsent=session.Begin([Line(1,"Skipped")]).Single();
        var a=Send(Line(2,"Arrival"));
        if(a.Recent.Length!=0 || session.Dispatch(unsent)!=null)throw new Exception("queued history");
        var b=Send(Line(3,"Departure"));var latest=Send(Line(4,"Arrival"));
        if(latest.Recent.Length!=2 || session.Preview(a,"迟到")!=null || session.Accept(b.Epoch,b.SafeLine.Id,3,"旧")!=null)
            throw new Exception("stale history/preview");
        var refresh=Send(Line(4,"Arrival"),true);
        if(refresh.Recent.Length!=2 || session.Preview(latest,"旧")!=null || session.Accept(refresh.Epoch,refresh.SafeLine.Id,4,"新")!="新" ||
            session.Accept(a.Epoch,a.SafeLine.Id,2,"旧")!=null || session.Visible[a.SafeLine.Id]!="新")throw new Exception("refresh race");
        var next=Send(Line(5,"Return"));
        if(next.Recent.Length!=3)throw new Exception("refresh history");
        session.End(next.Epoch);
        if(session.Begin([next.SafeLine]).Length!=0)throw new Exception("failed ticket retried");
        var other=Line(1,"Return") with {Scope="2:2:subtitle",Id="2:2:block"};
        if(Send(other).Recent.Length!=0)throw new Exception("zone leak");
        session.Reset();if(Send(Line(1,"Arrival")).Recent.Length!=0)throw new Exception("reset leak");
    }
    public static void Run()
    {
        Exception? error=null;
        var thread=new Thread(()=>{
            var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            app.Startup+=async (_,_)=>{
                try {await Check(app);}
                catch(Exception ex){error=ex;}
                finally {app.Shutdown();}
            };
            app.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        if(error!=null)throw error;
    }
    [System.Runtime.InteropServices.DllImport("user32")]
    static extern nint WindowFromPoint(System.Drawing.Point point);

    // A fixed screen zone needs a visible fixture, not a foreground application.
    // Verify the owner at the corners and centre before trusting its pixels.
    static bool Ready(Window game,Target target,bool screen)
    {
        if(!screen)return target.Active;
        if(!target.Available || !game.IsVisible)return false;
        foreach(double x in new[]{.05,.5,.95})foreach(double y in new[]{.05,.5,.95})
        {
            var point=game.PointToScreen(new Point(game.ActualWidth*x,game.ActualHeight*y));
            if(WindowFromPoint(new((int)point.X,(int)point.Y))!=target.Handle)return false;
        }
        return true;
    }
    static async Task EnsureSource(Window game,Target target,bool screen)
    {
        if(!screen && !target.Active)game.Activate();
        for(int attempt=0;attempt<125;attempt++)
        {
            if(Ready(game,target,screen))return;
            await Task.Delay(80);
        }
        throw new Exception(screen?"Synthetic screen region is obscured":"Mock window not foreground");
    }
    static async Task Check(Application app)
    {
        SourceChecks.Layout();
        var game=new Window {Title="LingoLayer Synthetic Live Target",Topmost=true,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Width=480,Height=130,Left=20,Top=20,
            Content=new TextBlock {Text="Good morning",FontSize=44,Margin=new Thickness(24,15,0,0)}};
        game.Show();await Task.Delay(200);
        var target=new Target(new WindowInteropHelper(game).Handle,(uint)Environment.ProcessId,"Live test");
        using(var probe=new Capture(target.Handle))Console.WriteLine($"Window borderless: {probe.Borderless}");
        // Complete all window-source checks before any desktop-source test
        // minimizes its owner and Windows is free to pick another foreground app.
        await Manual(game,target,false);
        foreach(bool screen in new[]{false,true})foreach(bool google in new[]{false,true})
        {
            ((TextBlock)game.Content).Text="Good morning";
            var mock=new Mock(google,screen);
            var temp=System.IO.Directory.CreateTempSubdirectory("lingo-trace-");
            var settingsPath=System.IO.Path.Combine(temp.FullName,"settings.dat");
            var config=new LocalSettings{DetailedLog=true};
            config.Save(settingsPath);
            var ui=new MainWindow(settingsPath){ShowActivated=false,ZoneRoot=temp.FullName,CreateHandler=()=>mock};ui.Show();
            ui.Mode.SelectedIndex=google?2:1;
            if(!google){ui.Endpoint.Text="http://127.0.0.1:1234";ui.Model.Text="mock";}
            ui.Languages.SelectedIndex=Array.IndexOf(OcrZone.Languages,"英语");
            if(screen)
            {
                ui.InputSource.SelectedIndex=1;
                var b=ScreenPick.DesktopBounds;
                var a=game.PointToScreen(new Point(0,0));var z=game.PointToScreen(new Point(480,130));
                var area=new ScanArea((a.X-b.X)/b.Width,(a.Y-b.Y)/b.Height,(z.X-b.X)/b.Width,(z.Y-b.Y)/b.Height);
                typeof(MainWindow).GetMethod("CommitZone",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(ui,[null,area]);
            }
            else {ui.Targets.ItemsSource=new[]{target};ui.Targets.SelectedIndex=0;}
            void Toggle()=>ui.Start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Toggle();
            // Finish pending startup/minimize work before activating the mock target.
            await game.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await EnsureSource(game,target,screen);
            var clock=Stopwatch.StartNew();
            while(!app.Windows.OfType<SubtitleWindow>().Any(w=>w.IsVisible))
            {
                if(clock.Elapsed.TotalSeconds>15 || Equals(ui.Start.Content,"开始识别"))
                    throw new Exception($"live screen={screen} google={google}: {ui.Status.Text} {ui.Count.Text}, calls={mock.Calls}");
                if(!Ready(game,target,screen))await EnsureSource(game,target,screen);
                await Task.Delay(50);
            }
            long cold=clock.ElapsedMilliseconds;
            if(mock.Calls!=1 || !ui.Count.Text.Contains("1 行已翻译"))throw new Exception("missing or duplicate translation");
            ((TextBlock)game.Content).Text="Good evening";
            clock.Restart();
            while(mock.Calls<2 || !ui.Count.Text.Contains("1 行已翻译"))
            {
                if(clock.Elapsed.TotalSeconds>10)throw new Exception("no second translation: "+ui.Status.Text);
                if(!Ready(game,target,screen))await EnsureSource(game,target,screen);
                await Task.Delay(50);
            }
            Console.WriteLine($"Mock visible probe screen={screen} google={google} coldMs={cold} warmMs={clock.ElapsedMilliseconds}");
            if(screen && !google)
            {
                if(ui.HistoryLabel.Text!="历史译文：2 条")throw new Exception("history count");
                _=ui.Dispatcher.BeginInvoke(new Action(()=>HistoryChecks.ChooseZones(0)));
                SendMessage(new WindowInteropHelper(ui).Handle,0x312,7,0);
                await Task.Delay(350);
                if(ui.HistoryLabel.Text!="历史译文：0 条" || mock.Calls!=2 || !ui.Count.Text.Contains("1 行已翻译"))
                    throw new Exception("clearing history reset the frame, lost the translation or resent the request");
            }
            await EnsureSource(game,target,screen);
            if(screen)ui.RefreshTranslation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else SendMessage(new WindowInteropHelper(ui).Handle,0x312,6,0);
            clock.Restart();
            while(mock.Calls<3 || !ui.Count.Text.Contains("1 行已翻译"))
            {
                if(clock.Elapsed.TotalSeconds>6)throw new Exception("manual refresh failed: "+ui.Status.Text);
                if(!Ready(game,target,screen))await EnsureSource(game,target,screen);
                await Task.Delay(50);
            }
            if(mock.Calls!=3)throw new Exception("duplicate manual refresh");
            Toggle();while(!ui.Start.IsEnabled)await Task.Delay(20);
            ui.Close();
            var logs=temp.GetDirectories("logs").Single();
            var trace=System.IO.File.ReadAllText(logs.GetFiles("lingo-text-*.jsonl").Single().FullName);
            foreach(string field in new[]{"ocr.raw","ocr.result","translation.request","translation.result","早上好","accepted",google?"google":"custom"})
                if(!trace.Contains(field))throw new Exception("missing trace field: "+field);
            if(trace.Contains("127.0.0.1") || trace.Contains("googleapis.com") || trace.Contains("Authorization"))throw new Exception("endpoint or header logged");
            var stats=System.IO.File.ReadAllText(logs.GetFiles().Single(f=>!f.Name.StartsWith("lingo-text-")).FullName);
            if(stats.Contains("早上好") || stats.Contains("morning",StringComparison.OrdinalIgnoreCase))throw new Exception("text in stats");
            temp.Delete(true);
            Console.WriteLine($"Live OCR → {(google?"Google":"custom")} mock → subtitle + isolated text log ({(screen?"screen zone":"full window")}) PASS");
        }
        await Manual(game,target,true);
        game.Close();
    }

    static async Task Manual(Window game,Target target,bool screen)
    {
        var source=(TextBlock)game.Content;
        source.Text="Good morning";
        var temp=System.IO.Directory.CreateTempSubdirectory("lingo-manual-");
        var path=System.IO.Path.Combine(temp.FullName,"settings.dat");
        var config=new LocalSettings{ManualCapture=true,DetailedLog=true};
        config.Keys[5]=new(System.Windows.Input.Key.F8,0);
        config.Save(path);
        var mock=new Mock(false,screen,true);
        var ui=new MainWindow(path){ShowActivated=false,ZoneRoot=temp.FullName,CreateHandler=()=>mock};ui.Show();
        if(ui.TimingManual.IsChecked!=true || !ui.RefreshTranslation.ToolTip.ToString()!.Contains("F8"))throw new Exception("manual mode or F8 not restored");
        var conflict=new MainWindow(path){ShowActivated=false};conflict.Show();
        if(!conflict.RefreshTranslation.ToolTip.ToString()!.Contains("工具箱"))throw new Exception("collision must use button");
        conflict.Close();
        if(!MainWindow.FrameInstruction(default,false).Contains("工具箱"))throw new Exception("disabled key hint");
        ui.Mode.SelectedIndex=1;ui.Endpoint.Text="http://127.0.0.1:1234";ui.Model.Text="mock";
        ui.Languages.SelectedIndex=Array.IndexOf(OcrZone.Languages,"英语");
        if(screen)
        {
            ui.InputSource.SelectedIndex=1;
            var bounds=ScreenPick.DesktopBounds;
            var a=game.PointToScreen(new Point(0,0));var z=game.PointToScreen(new Point(480,130));
            var area=new ScanArea((a.X-bounds.X)/bounds.Width,(a.Y-bounds.Y)/bounds.Height,(z.X-bounds.X)/bounds.Width,(z.Y-bounds.Y)/bounds.Height);
            typeof(MainWindow).GetMethod("CommitZone",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(ui,[null,area]);
        }
        else
        {
            ui.Targets.ItemsSource=new[]{target};ui.Targets.SelectedIndex=0;
            // Full-window unknown UI has no story history. Exercise a dialogue zone on both sources.
            typeof(MainWindow).GetMethod("CommitZone",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(ui,[null,new ScanArea(0,0,1,1)]);
        }
        void Click(System.Windows.Controls.Primitives.ButtonBase b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(ui.Start);
        await game.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        await EnsureSource(game,target,screen);await Task.Delay(500);
        var process=Process.GetCurrentProcess();var cpu=process.TotalProcessorTime;var idle=Stopwatch.StartNew();
        for(int i=0;i<10;i++){source.Text=i%2==0?"Good evening":"Good morning";await Task.Delay(160);}
        await Task.Delay(350);
        Console.WriteLine($"Manual standby screen={screen} cpuMs={(process.TotalProcessorTime-cpu).TotalMilliseconds:F1} wallMs={idle.ElapsedMilliseconds}");
        if(mock.Calls!=0 || ui.HistoryLabel.Text!="历史译文：0 条")throw new Exception("manual standby translated");
        await EnsureSource(game,target,screen);await Task.Delay(150);
        if(screen)Click(ui.RefreshTranslation);else SendMessage(new WindowInteropHelper(ui).Handle,0x312,6,0);
        Console.WriteLine("Trigger 1: "+string.Join(";",Application.Current.Windows.OfType<Window>().Select(w=>(w.Content as Border)?.Child).OfType<TextBlock>().Select(b=>b.Text)));
        source.Text="Good evening";
        async Task Wait(int n)
        {
            var time=Stopwatch.StartNew();
            while(mock.Calls<n || !ui.Count.Text.Contains("1 行已翻译"))
            {
                if(time.Elapsed.TotalSeconds>12)throw new Exception($"manual screen={screen} wanted={n} actual={mock.Calls} status={ui.Status.Text}");
                if(!Ready(game,target,screen))await EnsureSource(game,target,screen);
                await Task.Delay(50);
            }
        }
        await Wait(1);await EnsureSource(game,target,screen);await Task.Delay(700);
        if(mock.Calls!=1)throw new Exception("manual B leaked");
        Click(ui.RefreshTranslation);
        Console.WriteLine("Trigger 2: "+string.Join(";",Application.Current.Windows.OfType<Window>().Select(w=>(w.Content as Border)?.Child).OfType<TextBlock>().Select(b=>b.Text)));
        await Wait(2);
        Click(ui.TimingAuto);await Task.Delay(1300);
        if(mock.Calls!=2 || ui.HistoryLabel.Text!="历史译文：2 条")throw new Exception($"switch altered session {mock.Calls} {ui.HistoryLabel.Text}");
        source.Text="Good night";await Wait(3);
        Click(ui.TimingManual);source.Text="Good morning";await Task.Delay(1200);
        if(mock.Calls!=3)throw new Exception("auto did not stop");
        Click(ui.Start);while(!ui.Start.IsEnabled)await Task.Delay(20);Click(ui.TimingAuto);ui.Close();
        var logs=temp.GetDirectories("logs").Single();
        var raw=System.IO.File.ReadAllLines(logs.GetFiles("lingo-text-*.jsonl").Single().FullName);
        if(raw.TakeWhile(x=>!x.Contains("translation.request")).Count(x=>x.Contains("ocr.raw"))!=1)throw new Exception("unexpected pre-lock OCR");
        if(LocalSettings.Load(path).ManualCapture)throw new Exception("mode not saved");
        temp.Delete(true);
        Console.WriteLine($"A11-A14 manual screen={screen}: real capture A then B, F8 conflict, switching PASS");
    }
}

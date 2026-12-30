using LingoLayer;
using LingoLayer.Desktop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

static class ServiceDialogChecks
{
    internal static void Inspect(MainWindow ui,Action<Window> check)
    {
        // ShowDialog pumps the dispatcher before the button click returns.
        var visible=Application.Current.Windows.OfType<Window>().Where(w=>w.IsVisible).ToHashSet();
        Window? Dialog()=>Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>
            w.IsVisible && !visible.Contains(w) && (w.Owner==ui || w.Title=="翻译服务" || w==Window.GetWindow(ui.Mode)));
        var inspection=ui.Dispatcher.InvokeAsync(()=>{
            var dialog=Dialog();
            try
            {
                if(dialog==null || dialog.Owner!=ui || dialog.Title!="翻译服务" || Window.GetWindow(ui.Mode)!=dialog ||
                    Window.GetWindow(ui.ServiceDone)!=dialog || !ui.Mode.IsVisible || !ui.ServiceDone.IsVisible || !ui.ServiceDone.IsEnabled)
                    throw new Exception("expected owned translation service dialog with mode selector and Done button");
                check(dialog);
                ui.ServiceDone.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(dialog.IsVisible)throw new Exception("Done did not dismiss service dialog");
            }
            finally {if(dialog?.IsVisible==true)dialog.Close();}
        },DispatcherPriority.ApplicationIdle);
        try {ui.ConfigureService.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
        finally
        {
            if(inspection.Abort())Dialog()?.Close();
        }
        if(inspection.Status!=DispatcherOperationStatus.Completed)throw new Exception("service configuration was not modal");
        inspection.Task.GetAwaiter().GetResult();
    }
}

static class PickerChecks
{
    [System.Runtime.InteropServices.DllImport("user32")] static extern nint SendMessage(nint h,int msg,nint w,nint l);
    [System.Runtime.InteropServices.DllImport("user32")]
    static extern bool GetWindowDisplayAffinity(nint handle,out uint affinity);
    internal static void CheckAffinity(Window window,uint expected)
    {
        if(!GetWindowDisplayAffinity(new WindowInteropHelper(window).Handle,out uint actual) || actual!=expected)
            throw new Exception($"overlay affinity: expected {expected}, got {actual}");
    }
    public static void Run()
    {
        Exception? error=null;
        var thread=new Thread(()=>{
            try
            {
                var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
                var game=new Window {Title="Picker test target",Width=650,Height=450};game.Show();
                var target=new Target(new WindowInteropHelper(game).Handle,(uint)Environment.ProcessId,game.Title);
                var ui=new MainWindow(null);ui.Show();ui.Activate();
                void Pump()=>ui.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                Pump();ui.Targets.ItemsSource=new[]{target};ui.Targets.SelectedIndex=0;Pump();
                if(!ui.RefreshPreview.IsEnabled)throw new Exception("preview refresh unavailable");
                ui.ToggleDesktop();Pump();
                var editor=app.Windows.OfType<Window>().SingleOrDefault(w=>w!=game && w!=ui && w.IsVisible);
                if(editor==null || editor.ActualWidth<500)throw new Exception("desktop editor not positioned");
                ui.ToggleDesktop();Pump();if(app.Windows.Count!=2)throw new Exception("desktop editor did not hide");
                ui.ToggleDesktop();ui.Targets.SelectedIndex=-1;Pump();
                if(app.Windows.Count!=2)throw new Exception("selection layer still open");
                ui.Width=940;ui.Height=660;Pump();
                if(ui.ShowHistory.IsChecked!=false || ui.Cover.IsChecked!=true || !Equals(ui.EditSubtitles.Content,"预览译文位置") ||
                    !ui.OverlayMode.IsEnabled || ui.RefreshTranslation.Visibility!=Visibility.Collapsed)
                    throw new Exception("initial overlay and automatic capture controls");
                ui.TimingManual.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
                if(!ui.RefreshTranslation.IsVisible || ui.Quality.TranslatePoint(new Point(ui.Quality.ActualWidth,0),ui.TimingAuto).X>0)
                    throw new Exception("manual capture must fit beside quality controls at minimum width");
                ui.TimingAuto.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
                ServiceDialogChecks.Inspect(ui,dialog=>{
                    foreach(int mode in new[]{0,2,3,1})
                    {
                        ui.Mode.SelectedIndex=mode;dialog.UpdateLayout();
                        bool custom=mode==1;
                        if(ui.Mode.SelectedIndex!=mode || ui.CustomAddress.IsVisible!=custom || ui.Online.IsVisible!=custom ||
                            ui.Secret.IsVisible!=custom || ui.Model.IsVisible!=custom || ui.GoogleHint.IsVisible!=(mode==2) ||
                            (mode is 2 or 3 && !ui.Network.IsVisible) || (mode==3 && !ui.PlatformHint.IsVisible) ||
                            !ui.ServiceDone.IsVisible || !ui.ServiceFields.IsEnabled)
                            throw new Exception($"unexpected service fields for mode {mode}");
                    }
                });
                Pump();
                var frame=new Pixels(new byte[1920*1080*4],1920,1080);ui.Reference(frame);Pump();
                var bmp=ui.Preview.Source as WriteableBitmap;ui.Reference(frame);
                if(bmp is not {PixelWidth:960,PixelHeight:540} || !ReferenceEquals(bmp,ui.Preview.Source))throw new Exception("preview buffer");
                if(ui.ZoneOptions.IsVisible || !ui.ZoneHelp.IsVisible || ui.DeleteBtn.IsEnabled)throw new Exception("zone controls must stay hidden without a zone");
                var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                var add=typeof(MainWindow).GetMethod("CommitZone",flags)!;
                var preview=(ZoneEditor)typeof(MainWindow).GetField("previewEditor",flags)!.GetValue(ui)!;
                var a=new ScanArea(.2,.4,.7,.8);
                var moved=ZoneEditor.Adjust(a,ZoneEditor.Edge.Move,new Vector(-500,320),new Size(600,400));
                if(moved.Left!=0 || moved.Bottom!=1)throw new Exception("drag bounds");
                ui.PreviewAdd.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!preview.Drawing || !Equals(ui.PreviewAdd.Content,"取消画框") || app.Windows.Count!=2)throw new Exception("preview add must draw in place");
                preview.KeyPress(Key.Escape,ModifierKeys.None);
                if(preview.Drawing || !Equals(ui.PreviewAdd.Content,"新增框"))throw new Exception("cancel preview add");
                add.Invoke(ui,[null,a]);add.Invoke(ui,[null,moved]);add.Invoke(ui,[null,new ScanArea(.1,.1,.3,.3)]);Pump();
                ui.SetZoneName(1,"对话");
                if(!ui.Selection.Children.OfType<TextBlock>().Any(label=>label.Text=="对话"))throw new Exception("renamed frame label");
                HistoryChecks.SelectiveClear(ui);
                ui.ZoneList.SelectedIndex=2;
                ui.DeleteBtn.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Pump();
                if(ui.ZoneLanguage.ActualWidth<105 || ui.ZoneRate.ActualWidth<80 || ui.ZoneList.ActualWidth<80 || ui.Preview.ActualWidth<500)throw new Exception("compact workspace layout");
                preview.KeyPress(Key.Tab,ModifierKeys.None);
                if(!ui.ZoneOptions.IsVisible || ui.ZoneHelp.IsVisible || ui.DeleteBtn.Parent is not ContextMenu || !ui.DeleteBtn.IsEnabled || ui.ZoneList.SelectedItem is not OcrZone {Id:1})throw new Exception("tab cycle / delete menu");
                preview.KeyPress(Key.Right,ModifierKeys.None);preview.KeyPress(Key.Down,ModifierKeys.Shift);
                var adjusted=(OcrZone)ui.ZoneList.SelectedItem;
                if(adjusted.Area.Left<=a.Left || adjusted.Area.Bottom<=a.Bottom || adjusted.Id!=1)throw new Exception("move/resize");
                foreach(var key in new[]{Key.D,Key.N}){
                    preview.KeyPress(key,ModifierKeys.None);if(!preview.Drawing)throw new Exception("draw mode");
                    preview.KeyPress(Key.Escape,ModifierKeys.None);if(preview.Drawing)throw new Exception("cancel");
                }
                preview.KeyPress(Key.Delete,ModifierKeys.None);Pump();
                if(ui.ZoneList.Items.Count!=1 || ui.ZoneList.SelectedItem is not OcrZone {Id:2,ShortLabel:"区域 1"} ||
                    ui.Selection.Children.OfType<TextBlock>().Single().Text!="区域 1")throw new Exception("remaining zone not renumbered in place");
                ui.DeleteBtn.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Pump();
                if(ui.ZoneList.SelectedItem is not OcrZone {Id:0} || ui.DeleteBtn.IsEnabled)throw new Exception("full-window fallback");
                ui.InputSource.SelectedIndex=1;Pump();
                add.Invoke(ui,[null,a]);ui.EnableTray();ui.Close();Pump();
                var bar=app.Windows.OfType<Window>().Single(w=>w.Title=="Tsuzuri 工具箱");
                if(ui.IsVisible || !bar.Topmost || !bar.IsVisible || bar.ShowInTaskbar)throw new Exception("tray transition");
                if(bar.AllowsTransparency || bar.Background.Opacity<1 || bar.ActualWidth<300 || bar.ActualHeight<25 ||
                    !SystemParameters.WorkArea.Contains(new Rect(bar.Left,bar.Top,bar.ActualWidth,bar.ActualHeight)))
                    throw new Exception("toolbox must be opaque and on screen");
                CheckAffinity(bar,0x11);
                var children=QualityUiChecks.ContentOf<Control>(bar);
                var actions=children.OfType<Button>();
                void Click(Button button){button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();}
                var frames=actions.Single(b=>Equals(b.Content,"显示框"));
                var texts=actions.Single(b=>Equals(b.Content,"隐藏译文"));
                var history=actions.Single(b=>Equals(b.Content,"显示历史译文"));
                var mode=actions.Single(b=>b.Content is "可操作" or "鼠标穿透");
                void CheckMode(Button main,Button tool)
                {
                    var before=main.Content;
                    if(!main.IsEnabled || !tool.IsEnabled || !Equals(before,tool.Content) || before is not ("可操作" or "鼠标穿透"))
                        throw new Exception("overlay mode not synchronized");
                    Click(tool);
                    if(!Equals(main.Content,Equals(before,"可操作")?"鼠标穿透":"可操作") || !Equals(main.Content,tool.Content))
                        throw new Exception("toolbox to main mouse mode");
                    Click(main);
                    if(!Equals(main.Content,before) || !Equals(tool.Content,before))throw new Exception("main to toolbox mouse mode");
                }
                void Remote(bool enabled)
                {
                    ui.RemoteVisible.IsChecked=enabled;
                    ui.RemoteVisible.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
                }
                Remote(true);CheckAffinity(bar,0);
                var hwnd=new WindowInteropHelper(ui).Handle;
                void Hotkey(int id){SendMessage(hwnd,0x312,id,0);Pump();}
                ZoneEditor? Editor()=>(ZoneEditor?)typeof(MainWindow).GetField("desktopEditor",flags)!.GetValue(ui);
                var addFrame=actions.Single(b=>Equals(b.Content,"＋新增框"));
                Click(addFrame);
                if(Editor() is not {Drawing:true} first || !Equals(ui.FrameVisibility.Content,"隐藏框"))
                    throw new Exception($"add from tray {ui.Status.Text} {addFrame.ToolTip} {ui.FrameVisibility.Content} zones={ui.ZoneList.Items.Count}");
                var overlay=app.Windows.OfType<Window>().Single(w=>w.IsVisible && w.Content is Canvas);
                CheckAffinity(overlay,0);Remote(false);CheckAffinity(overlay,0x11);Remote(true);
                first.Cancel();add.Invoke(ui,[null,moved]);Pump();
                Hotkey(2);
                if(Editor()!=first || !first.Drawing || ui.ZoneList.Items.Count!=2)throw new Exception("add toggled existing frames");
                first.KeyPress(Key.Escape,ModifierKeys.None);
                Hotkey(5);
                if(Editor()!=null || !ui.FrameVisibility.Content.ToString()!.Contains("显示框"))throw new Exception("hide frames");
                Hotkey(5);
                if(Editor() is not {Drawing:false} || !ui.ZoneList.Items.Cast<OcrZone>().Select(z=>z.Area).SequenceEqual(new[]{a,moved}))throw new Exception("visibility changed zones");
                CheckMode(ui.OverlayMode,mode);
                if(!Equals(frames.Content,"隐藏框"))throw new Exception("toolbar frame action");
                Click(frames);
                if(Editor()!=null || !Equals(frames.Content,"显示框"))throw new Exception("toolbar hide frames");
                Console.WriteLine("Independent add, cancel, hide, restore two zones PASS");
                Hotkey(3);
                if(ui.Cover.IsChecked==true || !Equals(texts.Content,"显示译文"))throw new Exception("subtitle hotkey while hidden");
                Click(mode);
                Click(history);
                var historyWindow=app.Windows.OfType<HistoryWindow>().Single(w=>w.IsVisible);
                if(ui.ShowHistory.IsChecked!=true || !Equals(history.Content,"隐藏历史译文") || !Equals(ui.ShowHistory.Content,history.Content) || ui.Cover.IsChecked==true || Editor()!=null || historyWindow.Interactive)
                    throw new Exception("context visibility or inherited mouse mode");
                Click(ui.OverlayMode);
                if(!historyWindow.Interactive)throw new Exception("unlock visible history");
                CheckAffinity(historyWindow,0);Remote(false);CheckAffinity(historyWindow,0x11);Remote(true);
                ui.ShowHistory.IsChecked=false;Pump();
                if(historyWindow.IsVisible || !Equals(history.Content,"显示历史译文"))throw new Exception("hide context from main");
                Click(texts);
                if(ui.Cover.IsChecked!=true || historyWindow.IsVisible)throw new Exception("show subtitles from toolbox");
                ui.Cover.IsChecked=false;Pump();
                var capture=actions.Single(b=>Equals(b.Content,"截帧翻译"));
                if(capture.Visibility!=Visibility.Collapsed)throw new Exception("automatic capture action visible");
                var manual=children.OfType<RadioButton>().Single(b=>Equals(b.Content,"手动"));
                manual.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
                if(ui.TimingManual.IsChecked!=true || manual.IsChecked!=true || !capture.IsVisible || ui.RefreshTranslation.Visibility!=Visibility.Visible ||
                    capture.ClickMode!=ClickMode.Press || ui.RefreshTranslation.ClickMode!=ClickMode.Press)throw new Exception("toolbox to main timing");
                ui.TimingAuto.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
                if(ui.TimingAuto.IsChecked!=true || manual.IsChecked!=false || capture.Visibility!=Visibility.Collapsed || ui.RefreshTranslation.Visibility!=Visibility.Collapsed)
                    throw new Exception("main to toolbox timing");
                if(actions.Any(b=>Equals(b.Content,"清空上下文")))throw new Exception("duplicate clear action");
                Click(actions.Single(b=>Equals(b.Content,"预览译文位置")));
                if(app.Windows.OfType<SubtitleWindow>().Count(w=>w.IsVisible && w.Interactive)!=2)throw new Exception("offline per-zone preview from toolbar");
                foreach(var subtitle in app.Windows.OfType<SubtitleWindow>())CheckAffinity(subtitle,0);
                Remote(false);CheckAffinity(bar,0x11);
                foreach(var subtitle in app.Windows.OfType<SubtitleWindow>())CheckAffinity(subtitle,0x11);
                Console.WriteLine("Remote visibility: toolbox, screen frames, subtitles and default restoration PASS");
                Hotkey(4);
                if(app.Windows.OfType<SubtitleWindow>().Any(w=>w.IsVisible))throw new Exception("layout exit");
                Click(actions.Single(b=>Equals(b.Content,"—")));
                var grip=actions.Single(b=>Equals(b.Content,"綴"));
                if(!bar.IsVisible || !grip.IsVisible || addFrame.IsVisible)throw new Exception("toolbar collapse");
                Click(grip);
                if(!bar.IsVisible || !addFrame.IsVisible)throw new Exception("toolbar expand");
                SendMessage(hwnd,0x8000+73,1,0x202);Pump();
                if(!ui.IsVisible || bar.IsVisible)throw new Exception("tray restore");
                ui.ShowTools();Pump();ui.ExitApp();Pump();
                if(app.Windows.Count!=1)throw new Exception("tray did not exit");
                Console.WriteLine("Tray close/restore/exit, floating toolbar, hotkeys and zone retention PASS");
                game.Close();QualityUiChecks.Run();FloatingChecks.Run();QuickChecks.Run();SourceChecks.Run();app.Shutdown();
                Console.WriteLine("Desktop toggle, preview buffer, Tab, N, D, Esc, arrows, Shift+arrows, deletion PASS");
            }
            catch(Exception ex){error=ex;}
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        if(error!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}

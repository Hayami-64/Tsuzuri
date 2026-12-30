using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LingoLayer.Desktop;

// Render only WPF visuals belonging to the test instance, never the desktop.
internal sealed class LayoutPreview(string folder)
{
    public static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        Exception? error=null;
        var thread=new Thread(()=>{
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            try { QualityUiChecks.Run(new LayoutPreview(folder)); }
            catch(Exception ex){error=ex;}
            finally { app.Shutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        if(error!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    internal void Save(FrameworkElement view,string name)
    {
        view.UpdateLayout();
        if(view is Window { Content: FrameworkElement content })view=content;
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),(int)Math.Ceiling(view.ActualHeight),96,96,PixelFormats.Pbgra32);
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen())
        {
            var rect=new Rect(view.RenderSize);
            dc.DrawRectangle(Brushes.Silver,null,rect);
            var source=rect;
            source.Offset(VisualTreeHelper.GetOffset(view));
            dc.DrawRectangle(new VisualBrush(view){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=source},null,rect);
        }
        bmp.Render(visual);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var output=File.Open(Path.Combine(folder,name+".png"),FileMode.CreateNew);
        encoder.Save(output);
        Console.WriteLine($"{name} {bmp.PixelWidth}x{bmp.PixelHeight}");
    }

    internal void Main(MainWindow ui)
    {
        static void Click(ButtonBase button)=>button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        void Dialog(Button button)
        {
            var label=button.Name;
            bool seen=false;Exception? error=null;
            ui.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,()=>{
                var window=ui.OwnedWindows.OfType<Window>().SingleOrDefault(w=>w.IsVisible);
                if(window==null)return;
                try
                {
                    if(button==ui.SettingsButton)
                    {
                        var tabs=(TabControl)window.FindName("SettingsTabs");
                        foreach(string name in new[]{"style","recognition","diagnostics"})
                        {
                            Save(window,"settings-"+name);
                            tabs.SelectedIndex=(tabs.SelectedIndex+1)%3;
                        }
                    }
                    else Save(window,label);
                    seen=true;
                }
                catch(Exception ex){error=ex;}
                finally{window.Close();}
            });
            Click(button);
            if(!seen)throw new Exception(label,error);
        }
        ui.Width=ui.MinWidth;ui.Height=ui.MinHeight;
        Click(ui.TimingManual);Save(ui,"compact");Click(ui.TimingAuto);
        ServiceDialogChecks.Inspect(ui,window=>{
            foreach(var (mode,name) in new[]{(1,"service"),(3,"service-edge"),(2,"service-google")})
            {
                ui.Mode.SelectedIndex=mode;
                window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                if(ui.Mode.SelectedIndex!=mode)throw new Exception("missing preview mode: "+name);
                Save(window,name);
            }
            ui.Mode.SelectedIndex=0;
        });
        Dialog(ui.SettingsButton);Dialog(ui.KeysButton);
        ui.ShowTools();
        var bar=Application.Current.Windows.OfType<Window>().Single(w=>w.Title=="Tsuzuri 工具箱");
        var controls=QualityUiChecks.ContentOf<ButtonBase>(bar).ToArray();
        ButtonBase Tool(string name)=>controls.Single(b=>Equals(b.Content,name));
        void Snapshot(string name)
        {
            bar.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            Save(bar,name);
        }
        Snapshot("tools");
        if(bar.ActualWidth>550 || bar.ShowActivated || !bar.Topmost || Tool("截帧翻译").IsVisible)
            throw new Exception("unexpected automatic toolbox");
        ui.Options.IsEnabled=false;
        if(Tool("目标语言 ▾").IsEnabled || !Tool("源语言 ▾").IsEnabled)throw new Exception("toolbox language lock");
        ui.Options.IsEnabled=true;
        Click(Tool("手动"));Snapshot("tools-manual");
        if(!Tool("目标语言 ▾").IsEnabled || !Tool("截帧翻译").IsVisible || ui.TimingManual.IsChecked!=true || bar.ActualWidth>550)
            throw new Exception("manual toolbox");
        var expanded=bar.RenderSize;
        Click(Tool("—"));Snapshot("tools-mini");
        if(!bar.IsVisible || bar.ActualWidth>48 || bar.ActualHeight>48 || controls.Single(b=>b.IsVisible)!=Tool("綴"))
            throw new Exception("toolbox did not collapse");
        var work=SystemParameters.WorkArea;
        bar.Left=work.Right-bar.ActualWidth-2;bar.Top=work.Bottom-bar.ActualHeight-2;
        Click(Tool("綴"));Snapshot("tools-restored");
        if(!work.Contains(new Rect(bar.Left,bar.Top,bar.ActualWidth,bar.ActualHeight)))
            throw new Exception("restored toolbox extends beyond work area");
        if(bar.RenderSize!=expanded || !Tool("截帧翻译").IsVisible || ui.TimingManual.IsChecked!=true)
            throw new Exception("toolbox did not restore manual mode");
        bar.MaxWidth=420;Snapshot("tools-narrow");
        if(bar.ActualWidth>420 || controls.Where(b=>b.IsVisible).Any(b=>
            b.TranslatePoint(new Point(b.ActualWidth,b.ActualHeight),bar) is var end &&
            (end.X>bar.ActualWidth || end.Y>bar.ActualHeight)))throw new Exception("narrow toolbox clips buttons");
        bar.ClearValue(FrameworkElement.MaxWidthProperty);
        Click(Tool("自动"));Click(Tool("主窗口"));
        if(bar.IsVisible || !ui.IsVisible)throw new Exception("toolbox return to main");
    }
}

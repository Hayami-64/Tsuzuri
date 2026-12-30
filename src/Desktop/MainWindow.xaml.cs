using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Diagnostics;

namespace LingoLayer.Desktop;

public partial class MainWindow : Window
{
    [STAThread]
    public static int Main(string[] args)
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnMainWindowClose };
        var window=args.FirstOrDefault()=="--check"?new MainWindow(null):new MainWindow();
        if(args.Length is 2 or 3 && args[0]=="--check") window.Loaded+=async (_,_)=>await window.Check(args[1],args.Length==3?args[2]:null);
        if(window.settingsPath!=null)
        {
            if(Environment.ProcessPath is {} exe && Path.GetFileName(exe).Equals("LingoLayer.exe",StringComparison.OrdinalIgnoreCase))
                window.Startup=new StartupShortcut(Environment.GetFolderPath(Environment.SpecialFolder.Startup),exe);
            window.SourceInitialized+=(_,_)=>window.EnableTray();
            app.SessionEnding+=(_,_)=>window.exiting=true;
            if(args is ["--tray"])
            {
                new WindowInteropHelper(window).EnsureHandle();
                if(window.tray is {Ready:true})return app.Run();
            }
        }
        return app.Run(window);
    }

    CancellationTokenSource? running;
    Session? current;
    bool offlineImage;
    TranslationTarget Output=>OutputLanguage.SelectedItem as TranslationTarget??TranslationTarget.Default;
    int generation;
    public MainWindow():this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LingoLayer","settings.dat")) { }
    internal MainWindow(string? path)
    {
        settingsPath=path;
        if(path!=null)
        {
            log=new DiagnosticLog(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,"logs"));
            log.Write("start",DiagnosticLog.Memory());
            Closed+=(_,_)=>{log.Write("exit",DiagnosticLog.Memory());log.Dispose();};
        }
        InitializeComponent();
        InitializeService();
        var work=SystemParameters.WorkArea;
        Width=Math.Clamp(work.Width-12,MinWidth,Width);
        Height=Math.Clamp(work.Height-12,MinHeight,Height);
        Title += $"  {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        Languages.ItemsSource=OcrZone.Languages.Select(OcrZone.Label).ToArray();
        LoadSettings();
        Models.Configure(settings.ModelMode,settings.OcrModel);
        Closed+=(_,_)=>Models.Dispose();
        if(log!=null)log.Detailed=settings.DetailedLog && !loadFailed;
        LayoutChoice.SelectedIndex=settings.SplitWindows?1:0;
        OutputLanguage.ItemsSource=TranslationTarget.All;
        OutputLanguage.SelectionChanged+=(_,_)=>{
            Offline.Text=Output==TranslationTarget.Default?"只翻译词典内的短语。要翻译新台词，可选谷歌翻译，无需密钥。":$"本地词典只支持简体中文，当前只显示原文。要译为{Output.Name}，请选择谷歌翻译或 API。";
            if(IsLoaded && offlineImage)_=RescanImage();
        };
        OutputLanguage.SelectedItem=TranslationTarget.FromCode(settings.OutputCode);
        SourceInitialized+=(_,_)=>RegisterKeys();
        ZoneLanguage.ItemsSource=OcrZone.Languages.Select(x=>x=="基础"?"自动识别":x).ToArray();
        ZoneRate.ItemsSource=Intervals.Select(i=>i+" ms").ToArray();
        Languages.SelectionChanged+=(_,_)=>{
            if(zones.Count!=0)return;
            zoneVersion++; // Invalidate in-flight OCR/translation for the previous whole-window language.
            RefreshZones(0);HideSubtitles();
            if(offlineImage)_=RescanImage();
        };
        RefreshZones(0);
        previewEditor=MakeEditor(Selection,ImageBounds,UpdatePreviewDrawing,()=>Start.Focus());
        Refresh(this,new());
        Loaded+=RestoreWindows;
        void RestoreWindows(object sender,RoutedEventArgs e)
        {
            Loaded-=RestoreWindows;
            if(ScreenMode || Targets.SelectedItem!=null)ResetSource();
            if(ShowHistory.IsChecked==true)HistoryVisibilityChanged(ShowHistory,new());
            TrackPosition(this,"main");
        }
        Closing+=MainClosing;
        ShowHistory.Checked+=HistoryVisibilityChanged;
        ShowHistory.Unchecked+=HistoryVisibilityChanged;
        Closed+=(_,_)=>{historyWindow?.Close();translatedHistory.Clear();};
        Start.IsEnabledChanged+=(_,_)=>RefreshTools();
        Cover.Checked+=(_,_)=>RefreshWindows();
        Cover.Unchecked+=(_,_)=>{EditSubtitles.IsChecked=false;RefreshWindows();};
        EditSubtitles.Checked+=(_,_)=>{desktopWindow?.Close();Cover.IsChecked=true;RefreshWindows();};
        EditSubtitles.Unchecked+=(_,_)=>RefreshWindows();
        LayoutChoice.SelectionChanged+=(_,_)=>{CloseSubtitles();RefreshWindows();SaveSettings();};
        RemoteVisible.Checked+=RemoteVisibilityClick;
        RemoteVisible.Unchecked+=RemoteVisibilityClick;
        WatchSettings();
    }

    void MinimizeMain(object sender,RoutedEventArgs e)=>SystemCommands.MinimizeWindow(this);
    void MaximizeMain(object sender,RoutedEventArgs e)
    {
        if(WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    void CloseMain(object sender,RoutedEventArgs e)=>Close();

    void Refresh(object sender,RoutedEventArgs e)
    {
        var previous=Targets.SelectedItem as Target;
        Targets.ItemsSource=Target.List();
        Targets.SelectedItem=previous;
    }
    void Clear(object sender,RoutedEventArgs e)
    {
        generation++; offlineImage=false;current?.Reset();ClearTranslatedHistory(); HideSubtitles(); Preview.Source=null;
        previewRevision++;FinishPick();
        Hint.Visibility=Visibility.Visible; Results.ItemsSource=null; Count.Text=""; currentFrame=null; originalPreview=null;
        lastRows=[]; lastTranslations.Clear(); Status.Text="已清空本次历史译文";
    }
    async void Demo(object sender,RoutedEventArgs e)
    {
        try{await RunDemo();}catch(Exception ex){Status.Text="示例失败："+ex.GetType().Name;}
    }
    async Task RunDemo(string? file=null)
    {
        Import.IsEnabled=Try.IsEnabled=Start.IsEnabled=false;
        Status.Text="本地识别中…";
        try
        {
            FinishPick();Clear(this,new());
            Reference(Vision.Sample(file),true);offlineImage=true;
            await RescanImage();
        }
        finally { Import.IsEnabled=Try.IsEnabled=Start.IsEnabled=true; }
    }
    async void Toggle(object sender,RoutedEventArgs e)
    {
        if(running!=null) { running.Cancel(); HideSubtitles(); Start.IsEnabled=false; return; }
        if(keyTarget is not Target target) {Status.Text="请先选择需要识别的游戏窗口";return;}
        if(target.IsScreen && (zones.Count==0 || offlineImage)){Status.Text="请先刷新预览后拖框，或在工具箱中新增框";return;}
        bool online=SelectedService.Id!=0;
        using var api=online?ReadApi():null;
        TranslationPace? pace=null;
        if(online)
        {
            if(api==null) return;
            if(!int.TryParse(Rpm.Text,out int rpm) || rpm is <1 or >600)
            { Status.Text="每分钟请求数应为 1–600 的整数"; return; }
            pace=new TranslationPace(rpm);
        }
        using var stop=new CancellationTokenSource();
        EditSubtitles.IsChecked=false;
        running=stop;
        Import.IsEnabled=Try.IsEnabled=Options.IsEnabled=false;
        Start.Content="停止识别";RefreshTools();
        try
        {
            Clear(this,new());FinishPick();
            if(online)LinkState.Text=ServiceName+" · 已启用";
            var scope=target.IsScreen?"屏幕选区":zones.Count==0?"全窗口":"窗口选区";
            Notify($"{scope}识别已开始 · "+(api==null?"本地模式":NetworkHint(api)));
            using var pin=Models.Pin();
            using var db=new TermStore(AppContext.BaseDirectory,GlossaryScope);
            current=new Session(db,Output.SessionKey,api?.Profile??"offline");
            if(target.IsScreen && IsVisible)WindowState=WindowState.Minimized;
            await Loop(target,api,pace,stop.Token);
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested){Status.Text="已停止识别";}
        catch(Exception ex){log?.Write("live.error",DiagnosticLog.Failure(ex));Status.Text=$"无法继续：{ex.GetType().Name} (0x{ex.HResult:X})。请检查窗口或目录写权限。";}
        finally
        {
            stop.Cancel(); current?.ClearHistory();current=null; running=null;ClearTranslatedHistory();CloseSubtitles();RefreshWindows();
            if(online) LinkState.Text=ServiceName+" · 启动即联网";
            Start.Content="开始识别"; Import.IsEnabled=Try.IsEnabled=Options.IsEnabled=Start.IsEnabled=true;RefreshTools();
        }
    }

    async Task Check(string path,string? file)
    {
        try
        {
            await RunDemo(file);
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            var bitmap=new RenderTargetBitmap((int)ActualWidth,(int)ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(this);
            var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
            using(var f=File.Create(path)) png.Save(f);
            if(file==null && (!lastTranslations.ContainsValue("前往 120m") || !lastTranslations.ContainsValue("今天天气真不错。") || !lastTranslations.ContainsValue("等等"))) throw new InvalidDataException("demo");
            if(file!=null && lastRows.Length==0) throw new InvalidDataException("empty");
            using var capture=new Capture(new WindowInteropHelper(this).Handle);
            for(int i=0;i<30;i++)
            {
                await Task.Delay(100);
                if(await capture.Read() is {Width:>400,Height:>250} sample && sample.Bgra.Any(v=>v is >10 and <230))
                {Application.Current.Shutdown(0);return;}
            }
            throw new TimeoutException("no frame");
        }
        catch(Exception ex){ File.WriteAllText(path+".error",ex.ToString());Application.Current.Shutdown(1); }
    }
}

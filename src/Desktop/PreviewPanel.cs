using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace LingoLayer.Desktop;

public partial class MainWindow
{
    Pixels? currentFrame;
    Tracked[] lastRows=[];
    Dictionary<string,string> lastTranslations=[];
    bool onlineFrame,loading;
    int previewRevision;
    ZoneEditor? previewEditor,desktopEditor;
    bool picking=>previewEditor?.Busy==true;
    readonly List<OcrZone> zones=[];
    int nextZone,zoneVersion;
    internal string ZoneRoot {get;init;}=AppContext.BaseDirectory;
    string? zonePath;
    static readonly int[] Intervals=[33,50,80,150,300,600];
    string SelectedLanguage=>OcrZone.Languages[Math.Max(0,Languages.SelectedIndex)];
    OcrZone[] Snapshot()=>zones.Count==0?[new(0,new(0,0,1,1),SelectedLanguage,150)]:zones.ToArray();
    // Display labels must not invalidate OCR or translation identity.
    OcrZone[] ScanSpecs()
    {
        var specs=Snapshot();
        for(int i=0;i<specs.Length;i++)if(specs[i].Name!=null || specs[i].Number!=0)specs[i]=specs[i] with {Name=null,Number=0};
        return specs;
    }

    bool ScreenMode=>InputSource.SelectedIndex==1;
    void SourceChanged(object sender,SelectionChangedEventArgs e)
    {
        if(WindowChoice==null)return;
        ScreenNotice.Visibility=ScreenMode?Visibility.Visible:Visibility.Collapsed;
        WindowChoice.Visibility=ScreenMode?Visibility.Collapsed:Visibility.Visible;
        ResetSource();
    }
    void TargetChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!ScreenMode)ResetSource();
    }
    // The same virtual rectangle can contain different monitor arrangements. Keep
    // the desktop window keys independent of the per-layout zone file.
    internal static string ScreenLayout(IEnumerable<Int32Rect> monitors)
    {
        var rectangles=monitors.Select(r=>FormattableString.Invariant($"{r.X},{r.Y},{r.Width},{r.Height}"));
        var layout=string.Join(";",rectangles.Order(StringComparer.Ordinal));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(layout)));
    }
    readonly Dictionary<string,OcrZone[]> screenZones=[];
    string? screenLayout;
    string? ZoneFile=>screenLayout==null?zonePath:settingsPath==null?null:Path.Combine(ZoneRoot,"data","zones-screen-"+screenLayout+".json");
    void ScreenLayoutChanged()
    {
        if(!ScreenMode || exiting)return;
        try {if(ScreenLayout(ScreenCapture.Monitors().Values)==screenLayout)return;}
        catch(InvalidOperationException){ /* Discard stale geometry if enumeration fails. */ }
        running?.Cancel();
        ResetSource();
    }
    void ResetSource()
    {
        if(!IsLoaded)return;
        if(screenLayout!=null)screenZones[screenLayout]=zones.ToArray();
        screenLayout=null;
        CloseSubtitles();
        desktopWindow?.Close();keyTarget=ScreenMode?Target.Desktop:Targets.SelectedItem as Target;RegisterKeys();FinishPick();Clear(this,new());zones.Clear();zonePath=null;
        RefreshPreview.IsEnabled=keyTarget!=null;
        Status.Text=keyTarget==null?"请选择游戏窗口，或从工具箱新增桌面框":"刷新预览后拖画选框，或在工具箱点「新增框」"+keyWarning;
        try
        {
            if(ScreenMode)
            {
                Status.Text="预览拖画或用工具箱新增框，切换应用仍会识别"+keyWarning;
                screenLayout=ScreenLayout(ScreenCapture.Monitors().Values);
            }
            else if(keyTarget is Target target)
            {
                using var process=System.Diagnostics.Process.GetProcessById((int)target.Pid);
                string id=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(process.ProcessName)));
                zonePath=Path.Combine(ZoneRoot,"data","zones-"+id+".json");
            }
            if(screenLayout!=null && screenZones.TryGetValue(screenLayout,out var cached))zones.AddRange(cached);
            else if(ZoneFile is {} path && File.Exists(path))
            {
                var entries=JsonSerializer.Deserialize<OcrZone[]>(File.ReadAllBytes(path))??[];
                foreach(var z in entries)
                    if(z is {Id:>0 and <1000000} && !zones.Any(item=>item.Id==z.Id) && OcrZone.Languages.Contains(z.Language) && Intervals.Contains(z.Interval) &&
                       z.Area is {Left:>=0,Top:>=0,Right:<=1,Bottom:<=1} && z.Area.Left<z.Area.Right && z.Area.Top<z.Area.Bottom) zones.Add(z with {Paused=false,Name=OcrZone.CleanName(z.Name)});
            }
        }
        catch(Exception){Status.Text=ScreenMode?"未能加载屏幕选区配置":"未能加载该游戏的选区配置";}
        nextZone=zones.Select(z=>z.Id).DefaultIfEmpty().Max();RefreshZones(0);RefreshWindows();
    }
    void RefreshZones(int index)
    {
        for(int i=0;i<zones.Count;i++)
            if(zones[i].Number!=i+1)zones[i]=zones[i] with {Number=i+1};
        loading=true;ZoneList.ItemsSource=Snapshot();ZoneList.SelectedIndex=Math.Clamp(index,0,Math.Max(0,zones.Count-1));
        loading=false;ShowZone();DrawArea();UpdateFrameButton();
    }
    void Changed(int index)
    {
        zoneVersion++;RefreshZones(index);HideSubtitles();RefreshHistoryWindow();
        SaveZones();
        if(ScreenMode && !offlineImage && zones.Count==0){lastRows=[];lastTranslations.Clear();Redraw();}
        if(running==null && currentFrame!=null) _=RescanImage();
    }
    void SaveZones()
    {
        if(ZoneFile is {} path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path+".tmp",JsonSerializer.SerializeToUtf8Bytes(zones));
                File.Move(path+".tmp",path,true);
            }
            catch(IOException){Status.Text="选区仅本次生效，保存失败";}
            catch(UnauthorizedAccessException){Status.Text="选区仅本次生效，目录不可写";}
        }
        else if(ScreenMode && settingsPath!=null)Status.Text="选区仅本次生效，保存失败";
    }
    void RenameSelectedZone(object sender,RoutedEventArgs e)
    {
        if(ZoneList.SelectedItem is OcrZone {Id:>0} z)RenameZone(z.Id,this);
    }
    void RenameZone(int id,Window owner)
    {
        var zone=zones.FirstOrDefault(z=>z.Id==id);
        if(zone==null)return;
        var box=new TextBox{Text=zone.Name??"",MaxLength=32,Margin=new Thickness(0,6,0,10)};
        var ok=new Button{Content="确定",IsDefault=true,MinWidth=70};
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
            Children={ok,new Button{Content="取消",IsCancel=true,MinWidth=70,Margin=new Thickness(8,0,0,0)}}};
        var panel=new StackPanel{Margin=new Thickness(14),Children={new Label{Content="选区名称（留空恢复默认编号）",Target=box},box,actions}};
        var dialog=new Window{Owner=owner,ShowInTaskbar=false,Title="重命名选区",Width=360,SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,Resources=Resources,
            FontFamily=FontFamily,FontSize=FontSize,Background=Background,Content=panel};
        dialog.Loaded+=(_,_)=>{box.Focus();box.SelectAll();};
        ok.Click+=(_,_)=>dialog.DialogResult=true;
        if(dialog.ShowDialog()==true)SetZoneName(id,box.Text);
    }
    internal void SetZoneName(int id,string? name)
    {
        int i=zones.FindIndex(z=>z.Id==id);
        if(i<0)return;
        var clean=OcrZone.CleanName(name);
        if(zones[i].Name==clean)return;
        zones[i]=zones[i] with {Name=clean};
        RefreshZones(i);SaveZones();Redraw();RefreshHistoryWindow();
        if(subtitles.TryGetValue(id,out var subtitle))subtitle.Title=$"{zones[i].ShortLabel} · 译文窗口";
    }
    void ZoneSelected(object sender,SelectionChangedEventArgs e){if(!loading) ShowZone();}
    void ShowZone()
    {
        var z=ZoneList.SelectedItem as OcrZone;
        bool hasZone=z is {Id:>0};
        ZoneHelp.Visibility=hasZone?Visibility.Collapsed:Visibility.Visible;
        ZoneOptions.Visibility=hasZone?Visibility.Visible:Visibility.Collapsed;
        DeleteBtn.IsEnabled=ResizeBtn.IsEnabled=RenameBtn.IsEnabled=hasZone;
        ClearZonesBtn.IsEnabled=zones.Count>0;
        if(z==null) return;
        loading=true;
        ZoneLanguage.SelectedIndex=Array.IndexOf(OcrZone.Languages,z.Language);
        ZoneRate.SelectedIndex=Array.IndexOf(Intervals,z.Interval);
        loading=false;DrawArea();
    }
    void ZoneMenu(object sender,RoutedEventArgs e)
    {
        var button=(Button)sender;
        button.ContextMenu.PlacementTarget=button;
        button.ContextMenu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
        button.ContextMenu.IsOpen=true;
    }
    void ZoneEdited(object sender,SelectionChangedEventArgs e)
    {
        if(loading || ZoneList.SelectedItem is not OcrZone {Id:>0} z || ZoneLanguage.SelectedIndex<0 || ZoneRate.SelectedIndex<0) return;
        int i=ZoneList.SelectedIndex;
        zones[i]=z with {Language=OcrZone.Languages[ZoneLanguage.SelectedIndex],Interval=Intervals[ZoneRate.SelectedIndex]};Changed(i);
    }
    void DeleteZone(object sender,RoutedEventArgs e)
    {
        if(ZoneList.SelectedItem is OcrZone z) RemoveZone(z.Id);
    }
    void RemoveZone(int id)
    {
        int i=zones.FindIndex(z=>z.Id==id);
        if(i<0)return;
        if(zones.Count==1)StopBeforeFull();
        FinishPick();zones.RemoveAt(i);Changed(i);if(zones.Count==0)desktopWindow?.Close();
    }
    void StopBeforeFull()
    {
        if(ScreenMode || running==null || Mode.SelectedIndex==0)return;
        // Removing a crop is not consent to send the rest of the window.
        running.Cancel();
        Notify("已停止联网识别 · 再次开始将识别全窗口");
    }
    void FullClick(object sender,RoutedEventArgs e){StopBeforeFull();FinishPick();zones.Clear();Changed(0);desktopWindow?.Close();}
    async void ResizeZone(object sender,RoutedEventArgs e)
    {
        if(ZoneList.SelectedItem is not OcrZone {Id:>0} z)return;
        if(Preview.Source==null && !await FetchPreview())return;
        if(!zones.Any(item=>item.Id==z.Id))return;
        previewEditor?.Begin(z.Id);
        Status.Text=$"在预览中拖动重画「{z.ShortLabel}」，按 Esc 取消";
    }
    void CommitZone(int? id,ScanArea area)
    {
        int index=zones.FindIndex(z=>z.Id==id);
        if(id!=null && index<0)return;
        if(index>=0) zones[index]=zones[index] with {Area=area};
        else {index=zones.Count;zones.Add(new(++nextZone,area,SelectedLanguage));}
        FinishPick();Changed(index);
    }
    async void OpenImage(object sender,RoutedEventArgs e)
    {
        var dlg=new OpenFileDialog {Title="仅本地识别图片",Filter="图片|*.png;*.jpg;*.jpeg;*.bmp;*.webp"};
        if(dlg.ShowDialog(this)!=true) return;
        try {await RunDemo(dlg.FileName);}
        catch(Exception ex){Status.Text="图片无法读取，请更换图片。"+ex.GetType().Name;}
    }
    int sourceWidth,sourceHeight;
    byte[]? previewBytes;
    (Pixels Frame,Int32Rect? Desktop)? originalPreview;
    internal void Reference(Pixels frame,bool offline=false,bool manual=false,Int32Rect? desktopBounds=null)
    {
        currentFrame=offline?frame:null;
        // An explicit refresh owns an immutable frame. Live capture can reuse its
        // buffers, so it must not leave a full-size reference or a stale sample.
        originalPreview=manual?(frame,desktopBounds):null;
        sourceWidth=frame.Width;sourceHeight=frame.Height;
        Hint.Visibility=Visibility.Collapsed;
        double scale=Math.Min(1,Math.Min(960.0/frame.Width,540.0/frame.Height));
        int w=Math.Max(1,(int)Math.Round(frame.Width*scale)),h=Math.Max(1,(int)Math.Round(frame.Height*scale));
        bool resize=Preview.Source is not WriteableBitmap old || old.PixelWidth!=w || old.PixelHeight!=h;
        if(resize)Preview.Source=new WriteableBitmap(w,h,96,96,PixelFormats.Bgra32,null);
        var bitmap=(WriteableBitmap)Preview.Source;
        var bytes=frame.Bgra;
        if(scale<1)
        {
            if(previewBytes?.Length!=w*h*4)previewBytes=new byte[w*h*4];
            bytes=previewBytes;
            using var src=OpenCvSharp.Mat.FromPixelData(frame.Height,frame.Width,OpenCvSharp.MatType.CV_8UC4,frame.Bgra);
            using var dst=OpenCvSharp.Mat.FromPixelData(h,w,OpenCvSharp.MatType.CV_8UC4,bytes);
            OpenCvSharp.Cv2.Resize(src,dst,new OpenCvSharp.Size(w,h));
        }
        bitmap.WritePixels(new Int32Rect(0,0,w,h),bytes,w*4,0);
        if(resize)DrawArea();
    }
    const string PreviewHint="点「新增框」后拖画，也可直接拖动画面空白处";
    async void PreviewAddClick(object sender,RoutedEventArgs e)
    {
        if(previewEditor!.Drawing){FinishPick();return;}
        if(Preview.Source==null && !await FetchPreview())return;
        previewEditor.Begin();
    }
    void UpdatePreviewDrawing()
    {
        bool drawing=previewEditor?.Drawing==true;
        PreviewAdd.Content=drawing?"取消画框":"新增框";
        DrawHint.Text=drawing?"拖动画框，Esc 取消":"Shift + 拖动可叠加";
    }
    async void RefreshPreviewClick(object sender,RoutedEventArgs e)=>await FetchPreview();
    internal async Task<bool> FetchPreview()
    {
        if(keyTarget is not Target t || !t.Available)
        {Status.Text="请选择并恢复游戏窗口";return false;}
        FinishPick();int ticket=++previewRevision;
        bool Valid()=>ticket==previewRevision && keyTarget==t && t.Available;
        try
        {
            if(t.IsScreen)
            {
                var bounds=ScreenPick.DesktopBounds;
                var frame=await Task.Run(()=>ScreenPick.CaptureDesktop(bounds));
                if(!Valid())return false;
                if(bounds!=ScreenPick.DesktopBounds){Status.Text="显示器布局已变化，请重新刷新预览";return false;}
                if(offlineImage)Clear(this,new());
                Reference(frame,manual:true,desktopBounds:bounds);Status.Text=PreviewHint;return true;
            }
            using var capture=new Capture(t.Handle);
            for(int i=0;i<30 && Valid();i++)
            {
                var frame=await capture.Read();if(!Valid())return false;
                if(frame!=null)
                {
                    if(offlineImage)Clear(this,new());
                    Reference(frame,manual:true);Status.Text=PreviewHint;return true;
                }
                await Task.Delay(40);
            }
        }
        catch(Exception){ /* Target may have closed between the two operations. */ }
        if(Valid())Status.Text="暂时无法获取预览，请恢复游戏窗口再试";
        return false;
    }
    void Redraw()
    {
        var rows=lastRows;
        Results.ItemsSource=rows.Select(r=>{
            string kind=r.Line.Kind switch {"dialogue"=>"对白","subtitle"=>"字幕","task"=>"任务","chat"=>"聊天","button"=>"按钮","toolbar"=>"工具栏",_=>"其他"};
            bool done=lastTranslations.TryGetValue(r.Line.Id,out var text);
            string state=done?"":LanguageRouter.Prepare(r.Line,[],target:Output.SessionKey)==null?"保留原文":onlineFrame?"暂无译文":Output==TranslationTarget.Default?"本地词典未收录":"仅识别";
            var zone=r.Line.Id.Split(':')[0];
            var original=Tracker.DisplayText(r.Line.Text);
            string? label=int.TryParse(zone,out int id)?zones.FirstOrDefault(z=>z.Id==id)?.ShortLabel:null;
            return new {Kind=(label==null?"":label+" · ")+kind,Original=r.Line.Speaker.Length>0?$"{r.Line.Speaker}: {original}":original,Translation=text==null?state:Tracker.DisplayText(text),Ink=done?"#000080":"#555555"};
        }).ToArray();
        Count.Text=$"{rows.Length} 行   /   {rows.Count(r=>lastTranslations.ContainsKey(r.Line.Id))} 行已翻译";
    }
    ZoneEditor MakeEditor(Canvas board,Func<Rect> bounds,Action changed,Action exit,Window? owner=null)=>new(board,bounds,()=>zones,
        ()=>(ZoneList.SelectedItem as OcrZone)?.Id??0,id=>ZoneList.SelectedIndex=zones.FindIndex(z=>z.Id==id),
        RemoveZone,CommitZone,changed,exit,id=>RenameZone(id,owner??this));
    void FinishPick()=>previewEditor?.Cancel();
    Rect ImageBounds()
    {
        if(Preview.Source is not BitmapSource image || Selection.ActualWidth<=0 || Selection.ActualHeight<=0)return Rect.Empty;
        double w=Selection.ActualWidth,h=Selection.ActualHeight;
        double scale=Math.Min(w/image.PixelWidth,h/image.PixelHeight);
        double pw=image.PixelWidth*scale,ph=image.PixelHeight*scale;
        return new((w-pw)/2,(h-ph)/2,pw,ph);
    }
    void DrawArea(){previewEditor?.Draw();desktopEditor?.Draw();}
}

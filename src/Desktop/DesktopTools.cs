using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace LingoLayer.Desktop;

public partial class MainWindow
{
    TrayIcon? tray;
    Window? toolbox;
    StackPanel? toolRows;
    Button? windowsButton,addButton,frameButton,runButton,textButton,historyButton,retranslateButton,screenshotButton;
    Button? overlayModeButton;
    bool OverlayLocked=>settings.Style.PassThrough;
    RadioButton? toolsAuto,toolsManual;
    bool ManualCapture=>settings.ManualCapture;
    internal static string FrameInstruction(Shortcut key,bool registered)=>registered && key.Valid
        ? $"按 {key} 截帧翻译" : "请点击工具箱的『截帧翻译』";
    string CaptureInstruction=>FrameInstruction(settings.Keys[5],registeredKeys.Contains(6));
    void CaptureNotice(string message)=>Notify(message);
    void TimingClick(object sender,RoutedEventArgs e)
    {
        if(!IsEnabled || selectingScreen || exiting){SyncTiming();return;}
        bool manual=sender==TimingManual || sender==toolsManual;
        if(ManualCapture==manual)return;
        settings.ManualCapture=manual;
        SyncTiming();
        CaptureModeChanged();
        SaveSettings();
    }
    void SyncTiming()
    {
        if(TimingManual==null || TimingAuto==null || RefreshTranslation==null)return;
        TimingManual.IsChecked=ManualCapture;TimingAuto.IsChecked=!ManualCapture;
        RefreshTranslation.Visibility=ManualCapture?Visibility.Visible:Visibility.Collapsed;
        if(toolsAuto!=null)toolsAuto.IsChecked=!ManualCapture;
        if(toolsManual!=null)toolsManual.IsChecked=ManualCapture;
        string hint=CaptureInstruction+"。立即重新识别所有启用的选区，联网可能计费。";
        TimingManual.ToolTip="手动模式："+CaptureInstruction;
        if(toolsManual!=null)toolsManual.ToolTip=TimingManual.ToolTip;
        RefreshTranslation.ToolTip=hint;
        if(retranslateButton!=null)
        {
            retranslateButton.ToolTip=hint;
            retranslateButton.Visibility=RefreshTranslation.Visibility;
        }
    }
    bool exiting,wasMaximized;
    string frameKey="",addKey="";
    Window? notification;
    string NetworkHint(Translator api)=>api.IsMachine?api.ServiceName+" · 仅发送文字":
        (settings.RemoteVisible?"自定义 API":api.Destination.Authority)+" · 发送文字和上下文，可能计费";
    void Notify(string message)
    {
        if(exiting)return;
        notification?.Close();
        var area=SystemParameters.WorkArea;
        var tip=notification=new Window{
            WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,SizeToContent=SizeToContent.WidthAndHeight,
            ShowActivated=false,ShowInTaskbar=false,Topmost=true,AllowsTransparency=true,Background=Brushes.Transparent,
            Content=new Border{Background=Brushes.LightYellow,BorderBrush=Brushes.Black,BorderThickness=new Thickness(1),
                Padding=new Thickness(14,8,14,8),Child=new TextBlock{Text=message,FontSize=13,Foreground=Brushes.Navy,
                MaxWidth=400,TextWrapping=TextWrapping.Wrap}}};
        tip.SourceInitialized+=(_,_)=>{
            var handle=new WindowInteropHelper(tip).Handle;
            Native.SetWindowLongW(handle,-20,Native.GetWindowLongW(handle,-20)|0x08000000|0x80|0x20);
            ApplyVisibility(tip);
        };
        tip.Loaded+=(_,_)=>{tip.Left=area.Right-tip.ActualWidth-18;tip.Top=area.Bottom-tip.ActualHeight-18;};
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(2)};
        timer.Tick+=(_,_)=>tip.Close();
        tip.Closed+=(_,_)=>{timer.Stop();notification=null;};
        tip.Show();timer.Start();
    }
    internal void EnableTray()
    {
        tray??=new TrayIcon(this,RestoreMain,ShowTools,ExitApp);
    }
    internal void ExitApp(){exiting=true;Close();}
    void MainClosing(object? sender,CancelEventArgs e)
    {
        if(!exiting && tray is {Ready:true})
        {
            e.Cancel=true;
            ShowTools();return;
        }
        exiting=true;
        DisposeScreenshot();
        notification?.Close();
        tray?.Dispose();tray=null;
        toolbox?.Close();toolbox=null;
        previewRevision++;checking?.Cancel();running?.Cancel();SaveSettings();
        StopQuick();UnregisterKeys();CloseSubtitles();
    }
    internal void RestoreMain()
    {
        if(exiting || !IsEnabled)return;
        toolbox?.Hide();
        if(!IsVisible)Show();
        if(WindowState==WindowState.Minimized || wasMaximized)WindowState=wasMaximized?WindowState.Maximized:WindowState.Normal;
        wasMaximized=false;Activate();
    }
    void ToolsClick(object sender,RoutedEventArgs e)=>ShowTools();
    internal void ShowTools()
    {
        if(exiting || !IsEnabled)return;
        toolbox??=BuildTools();
        toolRows!.Visibility=Visibility.Visible;
        RefreshTools();
        if(!toolbox.IsVisible)toolbox.Show();
        toolbox.UpdateLayout();
        var work=SystemParameters.WorkArea;
        if(!hasPosition || WindowPlacement.Read(new WindowInteropHelper(toolbox).Handle)?.Reachable()!=true)
        {
            toolbox.Left=work.Left+Math.Max(0,(work.Width-toolbox.ActualWidth)/2);
            toolbox.Top=work.Top+Math.Min(80,work.Height/8);
            if(!hasPosition)TrackPosition(toolbox,"tools");
            hasPosition=true;
        }
        FitTools(toolbox);
        if(!toolbox.IsVisible || toolbox.ActualWidth<40 || toolbox.ActualHeight<16)return;
        if(IsVisible)
        {
            wasMaximized=WindowState==WindowState.Maximized;
            if(tray is {Ready:true}){SaveSettings();Hide();}
            else WindowState=WindowState.Minimized;
        }
    }
    bool hasPosition;
    void TrackPosition(Window window,string key)
    {
        if(settingsPath==null)return;
        var handle=new WindowInteropHelper(window).Handle;
        if(OptionsFor(key).Bounds is {} r && r.Reachable())
            Native.SetWindowPos(handle,0,r.X,r.Y,r.Width,r.Height,window==this?0x14u:0x15u); // toolbox sizes to content
        var last=WindowPlacement.Read(handle);
        bool dragging=false;
        void SavePosition()
        {
            if(dragging || exiting || !window.IsVisible || window.WindowState!=WindowState.Normal ||
               (Native.GetWindowLongW(handle,-16)&0x21000000)!=0)return; // WS_MINIMIZE / WS_MAXIMIZE
            var bounds=WindowPlacement.Read(handle);
            if(bounds==null || bounds==last || !bounds.Reachable())return;
            settings.Windows[key]=new(Bounds:bounds);
            if(SaveSettings())last=bounds;
        }
        // Commit a drag once on release, not once per pixel. Also handle keyboard snaps.
        HwndSource.FromHwnd(handle).AddHook((nint hwnd,int msg,nint w,nint l,ref bool handled)=>{
            if(msg==0x7E && window==this && ScreenMode)Dispatcher.InvokeAsync(ScreenLayoutChanged); // WM_DISPLAYCHANGE
            if(msg==0x231)dragging=true; // WM_ENTERSIZEMOVE
            if(msg==0x232){dragging=false;SavePosition();} // WM_EXITSIZEMOVE
            return 0;
        });
        window.LocationChanged+=(_,_)=>SavePosition();
        if(window==this)window.SizeChanged+=(_,_)=>SavePosition();
    }
    // Remote control software may mirror a local console session, so an RDP
    // session check cannot replace an explicit user choice.
    bool ApplyVisibility(Window? window)
    {
        if(window==null)return true;
        var handle=new WindowInteropHelper(window).Handle;
        return handle==0 || Native.SetWindowDisplayAffinity(handle,settings.RemoteVisible?0u:0x11u);
    }
    void RemoteVisibilityClick(object sender,RoutedEventArgs e)
    {
        settings.RemoteVisible=RemoteVisible.IsChecked==true;
        notification?.Close();
        bool ok=ApplyVisibility(toolbox) & ApplyVisibility(quickResult) & ApplyVisibility(historyWindow) & ApplyVisibility(collectionWindow);
        if(ScreenMode)ok&=ApplyVisibility(desktopWindow);
        foreach(var window in subtitles.Values)ok&=ApplyVisibility(window);
        Status.Text=!ok?"部分窗口无法切换捕获方式，请重新打开 Tsuzuri":settings.RemoteVisible?
            "远程可见：录屏和截图也能看到译文。请将浮窗移出屏幕识别区。":"已恢复浮窗捕获排除";
        SaveSettings();
    }
    private void OverlayModeClick(object sender,RoutedEventArgs e)=>ToggleOverlayMode();
    private void QuickVisibilityClick(object sender,RoutedEventArgs e)=>ToggleText();
    void ToggleOverlayMode()
    {
        settings.Style=settings.Style with {PassThrough=!OverlayLocked};
        ApplyOverlayMode();
        RefreshTools();
        SaveSettings();
    }
    void ApplyOverlayMode()
    {
        if(OverlayLocked && desktopEditor?.Busy==true)desktopEditor.Cancel();
        if(OverlayLocked && EditingWindows)EditSubtitles.IsChecked=false;
        UpdateFrameInput();
        foreach(var window in subtitles.Values)window.SetInput(OverlayLocked,EditingWindows);
        RefreshHistoryWindow();
    }
    void SyncMouseMode()
    {
        OverlayMode.Content=OverlayLocked?"鼠标穿透":"可操作";
        OverlayMode.ToolTip="选框、连续译文和历史译文：点击切换为"+(OverlayLocked?"可操作":"鼠标穿透");
        if(overlayModeButton==null)return;
        overlayModeButton.Content=OverlayMode.Content;overlayModeButton.ToolTip=OverlayMode.ToolTip;
    }
    void UpdateFrameButton()
    {
        if(FrameVisibility==null)return;
        bool shown=desktopWindow!=null;
        string action=shown?"隐藏框":"显示框";
        FrameVisibility.Content=action;
        FrameVisibility.ToolTip=action+frameKey+" · 隐藏不删除选区或停止识别";
        FrameVisibility.IsEnabled=shown || (keyTarget!=null && zones.Count>0 && !offlineImage);
        if(addButton!=null)addButton.ToolTip="在桌面新增框"+addKey;
        if(frameButton!=null)
        {
            frameButton.IsEnabled=FrameVisibility.IsEnabled;
            frameButton.Content=action;frameButton.ToolTip=FrameVisibility.ToolTip;
        }
    }
    bool TextShown=>collectionWindow?.IsVisible??quickResult?.IsVisible??(Cover.IsChecked==true);
    void RefreshTools()
    {
        UpdateFrameButton();
        if(EditSubtitles==null || RefreshTranslation==null || Cover==null || ShowHistory==null)return;
        // A one-shot result owns the visibility action, not the live subtitle preference.
        bool quick=QuickBusy || quickResult!=null || collectionWindow!=null;
        Cover.Visibility=quick?Visibility.Collapsed:Visibility.Visible;
        QuickVisibility.Visibility=quick?Visibility.Visible:Visibility.Collapsed;
        QuickVisibility.Content=QuickBusy && collectionWindow==null?"取消框译":TextShown?"隐藏译文":"显示译文";
        QuickVisibility.ToolTip=Cover.ToolTip;
        SyncMouseMode();
        if(textButton!=null){textButton.Content=QuickVisibility.Content;textButton.ToolTip=Cover.ToolTip;}
        Cover.Content=Cover.IsChecked==true?"隐藏译文":"显示译文";
        ShowHistory.Content=ShowHistory.IsChecked==true?"隐藏历史译文":"显示历史译文";
        EditSubtitles.Content=EditingWindows?"完成布局":"预览译文位置";
        if(historyButton!=null){historyButton.Content=ShowHistory.Content;historyButton.ToolTip=ShowHistory.ToolTip;}
        if(screenshotButton!=null)screenshotButton.ToolTip=ScreenshotButton.ToolTip;
        if(windowsButton!=null)
        {
            windowsButton.Content=EditSubtitles.Content;
            windowsButton.ToolTip=EditSubtitles.ToolTip;
        }
        RefreshTranslation.IsEnabled=running?.IsCancellationRequested==false;
        if(retranslateButton!=null)retranslateButton.IsEnabled=RefreshTranslation.IsEnabled;
        if(runButton==null)return;
        runButton.Content=running==null?"开始":"停止";
        runButton.ToolTip="开始或停止连续识别";
        runButton.Background=running==null?Start.Background:Brushes.LightSalmon;
        runButton.IsEnabled=Start.IsEnabled;
    }
    void ToggleText()
    {
        if(collectionWindow!=null)
        {
            collectionHidden=collectionWindow.IsVisible;
            if(collectionHidden)collectionWindow.Hide();else RefreshCollection();
            RefreshTools();return;
        }
        if(QuickBusy){StopQuick();return;}
        bool show=!TextShown;
        if(quickResult!=null){if(show)quickResult.Show();else quickResult.Hide();}
        else Cover.IsChecked=show;
        RefreshTools();
    }
    bool CanUseTools=>IsEnabled && !selectingScreen && !exiting;
    internal ContextMenu ToolSourceLanguages()
    {
        var menu=new ContextMenu();
        void AddLanguages(ItemCollection items,string current,Action<int> select)
        {
            for(int i=0;i<OcrZone.Languages.Length;i++)
            {
                int index=i;
                string language=OcrZone.Languages[i];
                var item=new MenuItem{Header=language=="西里尔字母"?"西里尔字母（俄语等）":OcrZone.Label(language),IsChecked=language==current};
                item.Click+=(_,_)=>{if(CanUseTools)select(index);};
                items.Add(item);
            }
        }
        foreach(var zone in zones)
        {
            var item=new MenuItem{Header=$"{zone.ShortLabel} · {OcrZone.Label(zone.Language)}"};
            AddLanguages(item.Items,zone.Language,index=>{
                int slot=zones.FindIndex(z=>ReferenceEquals(z,zone));
                if(slot<0 || zones[slot].Language==OcrZone.Languages[index])return;
                zones[slot]=zones[slot] with {Language=OcrZone.Languages[index]};
                Changed(slot);
            });
            menu.Items.Add(item);
        }
        if(zones.Count==0)AddLanguages(menu.Items,SelectedLanguage,index=>Languages.SelectedIndex=index);
        else
        {
            var defaults=new MenuItem{Header="默认源语言（框译／整窗／新选区）"};
            AddLanguages(defaults.Items,SelectedLanguage,index=>Languages.SelectedIndex=index);
            menu.Items.Add(new Separator());menu.Items.Add(defaults);
        }
        return menu;
    }
    bool CanChangeToolTarget=>CanUseTools && running==null && OutputLanguage.IsEnabled;
    internal ContextMenu ToolTargetLanguages()
    {
        var menu=new ContextMenu();
        foreach(var target in TranslationTarget.All)
        {
            var item=new MenuItem{Header=target.Name,IsChecked=target==Output};
            item.Click+=(_,_)=>{if(CanChangeToolTarget)OutputLanguage.SelectedItem=target;};
            menu.Items.Add(item);
        }
        return menu;
    }
    static void ShowLanguages(Button button,ContextMenu menu)
    {
        menu.PlacementTarget=button;
        menu.Placement=PlacementMode.Bottom;
        menu.IsOpen=true;
    }
    static void FitTools(Window bar)
    {
        if(!bar.IsVisible)return;
        var handle=new WindowInteropHelper(bar).Handle;
        if(WindowPlacement.Read(handle) is not {} r || QualityDialog.WorkArea(handle) is not {} area)return;
        var content=(FrameworkElement)bar.Content;
        content.MaxWidth=Math.Floor((area.Right-area.Left)/VisualTreeHelper.GetDpi(bar).DpiScaleX);
        int x=Math.Max(area.Left,Math.Min(r.X,area.Right-r.Width));
        int y=Math.Max(area.Top,Math.Min(r.Y,area.Bottom-r.Height));
        if(x!=r.X || y!=r.Y)Native.SetWindowPos(handle,0,x,y,0,0,0x15u);
    }
    Window BuildTools()
    {
        var work=SystemParameters.WorkArea;
        var panel=new DockPanel();
        var bar=new Window{Title="Tsuzuri 工具箱",WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
            ShowActivated=false,ShowInTaskbar=false,Topmost=true,Background=Brushes.Silver,
            SizeToContent=SizeToContent.WidthAndHeight,Resources=Resources,FontFamily=FontFamily,FontSize=13,
            Left=Math.Max(work.Left,work.Right-520),Top=work.Top+20,UseLayoutRounding=true,
            Content=new Border{Background=Background,BorderThickness=new Thickness(1),
                BorderBrush=Brushes.DimGray,Padding=new Thickness(2),
                Child=new Viewbox{StretchDirection=StretchDirection.DownOnly,Child=panel}}};
        bar.SourceInitialized+=(_,_)=>{
            var h=new WindowInteropHelper(bar).Handle;
            Native.SetWindowLongW(h,-20,Native.GetWindowLongW(h,-20)|0x08000000|0x80);
            ApplyVisibility(bar);
        };
        bar.Closing+=(_,args)=>{if(!exiting){args.Cancel=true;bar.Hide();}};
        bar.SizeChanged+=(_,_)=>bar.Dispatcher.InvokeAsync(()=>FitTools(bar));
        var rows=toolRows=new StackPanel{Margin=new Thickness(2,0,0,0)};
        var grip=new Button{Content="綴",Foreground=Brushes.White,Background=(Brush)FindResource("Caption"),
            FontWeight=FontWeights.Bold,FontSize=17,Width=32,MinHeight=32,Padding=new Thickness(0),Focusable=false,
            Cursor=Cursors.SizeAll,ToolTip="单击收起或展开，拖动移动，右键隐藏到托盘"};
        Point down=default;
        grip.PreviewMouseLeftButtonDown+=(_,e)=>down=e.GetPosition(grip);
        grip.PreviewMouseMove+=(_,e)=>{
            if(!grip.IsMouseCaptured || e.LeftButton!=MouseButtonState.Pressed)return;
            var delta=e.GetPosition(grip)-down;
            if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance &&
               Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            grip.ReleaseMouseCapture();
            bar.DragMove();
            FitTools(bar);
        };
        grip.Click+=(_,_)=>rows.Visibility=rows.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
        grip.MouseRightButtonUp+=(_,_)=>bar.Hide();
        panel.Children.Add(grip);panel.Children.Add(rows);
        var row=new DockPanel();rows.Children.Add(row);
        Button Add(string label,string hint,Action? click=null)
        {
            var b=new Button{Content=label,ToolTip=hint,Padding=new Thickness(4,2,4,2),Margin=new Thickness(1),MinHeight=25,Focusable=false};
            if(click!=null)b.Click+=(_,_)=>{if(CanUseTools)click();};
            row.Children.Add(b);return b;
        }
        void Divider()=>row.Children.Add(new Border{Width=2,Margin=new Thickness(3,3,3,3),
            Background=Brushes.Gray,BorderBrush=Brushes.White,BorderThickness=new Thickness(0,0,1,0)});
        addButton=Add("＋新增框","新增选区",AddFrame);
        Divider();
        frameButton=Add("显示框","显示框",ToggleFrames);
        textButton=Add("显示译文","显示译文",ToggleText);
        historyButton=Add("显示历史译文",(string)ShowHistory.ToolTip,()=>ShowHistory.IsChecked=ShowHistory.IsChecked!=true);
        Divider();
        overlayModeButton=Add("","",ToggleOverlayMode);
        overlayModeButton.Width=66;
        var fold=Add("—","缩小为悬浮窗，单击「綴」展开",()=>rows.Visibility=Visibility.Collapsed);
        fold.Width=26;DockPanel.SetDock(fold,Dock.Right);
        windowsButton=Add("预览译文位置","预览并摆放译文，右键可独立设置",ToggleWindows);
        windowsButton.MinWidth=92;

        row=new DockPanel();rows.Children.Add(row);
        var source=Add("源语言 ▾","切换选区或默认的 OCR 源语言");
        source.Click+=(_,_)=>{if(CanUseTools)ShowLanguages(source,ToolSourceLanguages());};
        var target=Add("目标语言 ▾","切换翻译目标语言，连续识别期间不可更改");
        target.SetBinding(IsEnabledProperty,new System.Windows.Data.Binding("IsEnabled"){Source=OutputLanguage});
        ToolTipService.SetShowOnDisabled(target,true);
        target.Click+=(_,_)=>{if(CanChangeToolTarget)ShowLanguages(target,ToolTargetLanguages());};
        Divider();
        Add("框译","一次框译",()=>QuickClick(this,new()));
        screenshotButton=Add("截图",(string)ScreenshotButton.ToolTip,()=>ScreenshotClick(this,new()));
        Divider();
        RadioButton Timing(string name)
        {
            var option=new RadioButton{Content=name,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(4,0,4,0),Focusable=false};
            option.Click+=TimingClick;row.Children.Add(option);return option;
        }
        toolsAuto=Timing("自动");toolsManual=Timing("手动");
        retranslateButton=Add("截帧翻译",CaptureInstruction,()=>RefreshLive(this,new()));
        retranslateButton.ClickMode=ClickMode.Press;
        DockPanel.SetDock(Add("主窗口","返回主窗口",RestoreMain),Dock.Right);
        runButton=Add("开始","开始或停止连续识别",()=>{
            if(running==null && (keyTarget==null || ScreenMode && (zones.Count==0 || offlineImage))){AddFrame();return;}
            Toggle(this,new());
        });
        runButton.Foreground=Start.Foreground;
        runButton.FontWeight=FontWeights.Bold;
        SyncTiming();
        return bar;
    }
}

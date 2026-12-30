using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LingoLayer.Desktop;

public partial class MainWindow
{
    internal StartupShortcut? Startup {get;set;}
    internal void OpenSettings(object sender,RoutedEventArgs e)=>EditStyle(null);
    sealed class StylePreviewScrollViewer : ScrollViewer
    {
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            // Let the outer settings pane scroll when the preview cannot move further.
            if((e.Delta>0 && VerticalOffset>0) || (e.Delta<0 && VerticalOffset<ScrollableHeight))base.OnMouseWheel(e);
        }
    }
    internal static (Border View,Action<PresentationStyle> Update) CreateStylePreview()
    {
        var sample=new TextBlock{TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
        // Constrain the viewport, not the glyphs: large type wraps and can be scrolled at full size.
        var scroll=new StylePreviewScrollViewer{Content=sample,Padding=new Thickness(10),HorizontalContentAlignment=HorizontalAlignment.Stretch,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var backdrop=new Border{Child=scroll};
        var view=new Border{MinHeight=124,MaxHeight=180,Child=backdrop,
            Background=new LinearGradientBrush(Color.FromRgb(63,85,104),Color.FromRgb(137,126,102),20)};
        return (view,draft=>{
            sample.TextAlignment=draft.Alignment;
            sample.Text=draft.Compose("今日はいい天気ですね。","今天天气真不错。");
            sample.FontFamily=draft.Family;sample.FontSize=draft.Size;
            sample.Foreground=new SolidColorBrush(draft.Color);backdrop.Background=draft.Backdrop;
            sample.Effect=new System.Windows.Media.Effects.DropShadowEffect{Color=draft.Stroke,BlurRadius=3,ShadowDepth=1};
        });
    }
    Window EditorDialog(Window owner,string title,double width,FrameworkElement body,WrapPanel buttons,TextBlock? header=null)
    {
        var dialog=new Window{Topmost=owner!=this,ResizeMode=ResizeMode.NoResize,SizeToContent=SizeToContent.Height};
        // Some floating owners have no classic resources of their own.
        if(owner!=this)dialog.Resources.MergedDictionaries.Add(Resources);
        var frame=QualityDialog.Frame(dialog,owner,title,width);
        frame.Margin=new Thickness(0);
        dialog.ShowInTaskbar=true;
        if(owner!=this)dialog.WindowStartupLocation=WindowStartupLocation.CenterScreen;
        dialog.FontFamily=FontFamily;dialog.FontSize=14;dialog.Foreground=Foreground;
        var layout=new Grid();
        frame.Children.Add(layout);
        layout.RowDefinitions.Add(new(){Height=GridLength.Auto});
        layout.RowDefinitions.Add(new());
        layout.RowDefinitions.Add(new(){Height=GridLength.Auto});
        if(header!=null)layout.Children.Add(header);
        var content=body is TabControl?body:EditorScroll(body);
        Grid.SetRow(content,1);layout.Children.Add(content);
        buttons.HorizontalAlignment=HorizontalAlignment.Right;
        var footer=new Border{BorderBrush=Brushes.Gray,BorderThickness=new Thickness(0,1,0,0),
            Padding=new Thickness(16,10,16,12),Child=buttons};
        Grid.SetRow(footer,2);layout.Children.Add(footer);
        return dialog;
    }
    static ScrollViewer EditorScroll(FrameworkElement body)=>new(){Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};

    // Keep the tab strip outside the page scrollers. The selected tab covers the top bevel.
    static TabControl SettingsTabs()=>(TabControl)System.Windows.Markup.XamlReader.Parse("""
        <TabControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Name="SettingsTabs" Margin="10,10,10,6">
          <TabControl.Template>
            <ControlTemplate TargetType="TabControl">
              <Grid SnapsToDevicePixels="True" KeyboardNavigation.TabNavigation="Local">
                <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition/></Grid.RowDefinitions>
                <TabPanel IsItemsHost="True" Panel.ZIndex="1" Margin="2,0,2,0" KeyboardNavigation.TabIndex="1"/>
                <Border Grid.Row="1" BorderThickness="0,0,1,1" BorderBrush="Black" Background="Silver">
                  <Border BorderThickness="0,0,1,1" BorderBrush="Gray">
                    <Border BorderThickness="1,1,0,0" BorderBrush="White">
                      <ContentPresenter x:Name="PART_SelectedContentHost" ContentSource="SelectedContent" KeyboardNavigation.TabIndex="2"/>
                    </Border>
                  </Border>
                </Border>
              </Grid>
            </ControlTemplate>
          </TabControl.Template>
          <TabControl.ItemContainerStyle>
            <Style TargetType="TabItem">
              <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
              <Setter Property="VerticalContentAlignment" Value="Stretch"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="TabItem">
                    <Border x:Name="edge" Margin="0,3,0,0" Background="Silver" BorderBrush="Black" BorderThickness="0,0,1,0">
                      <Border BorderBrush="White" BorderThickness="1,1,0,0">
                        <Border BorderBrush="Gray" BorderThickness="0,0,1,0" Padding="12,5">
                          <ContentPresenter ContentSource="Header" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                      </Border>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsSelected" Value="True">
                        <Setter Property="Panel.ZIndex" Value="2"/>
                        <Setter TargetName="edge" Property="Margin" Value="-2,0,-2,-2"/>
                        <Setter Property="Foreground" Value="Navy"/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
          </TabControl.ItemContainerStyle>
        </TabControl>
        """);

    void EditStyle(FloatingWindow? window)
    {
        Window owner=window is null?this:window;
        var style=StyleFor(window);
        var tabs=window==null?SettingsTabs():null;
        StackPanel Page(string title)
        {
            // One persistent control tree and scroll position per page, even when not presented.
            var page=new StackPanel{Margin=tabs==null?new Thickness(16,14,16,12):new Thickness(12,10,12,8)};
            tabs?.Items.Add(new TabItem{Header=title,Content=EditorScroll(page)});
            return page;
        }
        var panel=Page("字幕样式");
        var (heading,description)=window switch
        {
            null=>("全局默认样式","仅用于连续译文。历史译文和一次框译分别记住上次的样式，可在对应窗口右键设置。"),
            SubtitleWindow=>("当前窗口的临时样式","只对这个窗口生效。关闭后恢复全局默认，隐藏时保留。"),
            HistoryWindow=>("历史译文样式","仅用于历史译文。样式保存在本机，重启后仍生效。"),
            _=>("一次框译样式","单条和连框汇总共用此样式。样式保存在本机，重启后仍生效。")
        };
        var buttons=new WrapPanel();
        var dialog=EditorDialog(owner,window==null?"设置":owner.Title+(window is SubtitleWindow?" · 临时样式":" · 样式设置"),
            tabs==null?490:510,tabs==null?panel:tabs,buttons);
        if(tabs!=null)
        {
            NameScope.SetNameScope(dialog,new NameScope());
            dialog.RegisterName(tabs.Name,tabs);
            tabs.SelectedIndex=0;
            dialog.SizeToContent=SizeToContent.Manual;
            dialog.Height=Math.Min(dialog.MaxHeight,660);
        }
        double indent=dialog.Width<(tabs==null?460:476)?0:103;
        void Heading(string title)=>panel.Children.Add(new TextBlock{Text=title,
            FontWeight=FontWeights.Bold,Foreground=Brushes.Navy,FontSize=16});
        Heading(heading);
        panel.Children.Add(new TextBlock{Text=description,
            TextWrapping=TextWrapping.Wrap,FontSize=13,Margin=new Thickness(0,4,0,10)});
        var preview=CreateStylePreview();
        panel.Children.Add(preview.View);
        void Row(string title,UIElement field)
        {
            var line=new DockPanel{Margin=new Thickness(0,9,0,0)};
            var label=new TextBlock{Text=title,Foreground=Brushes.DarkSlateGray,VerticalAlignment=VerticalAlignment.Center};
            if(indent==0){DockPanel.SetDock(label,Dock.Top);label.Margin=new Thickness(0,0,0,3);}
            else label.Width=indent;
            line.Children.Add(label);line.Children.Add(field);panel.Children.Add(line);
        }
        CheckBox Toggle(string label,bool value)=>new(){IsChecked=value,Foreground=Foreground,Margin=new Thickness(0,3,0,3),
            Content=indent>0?label:new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap,MaxWidth=Math.Max(1,dialog.Width-96)}};
        var original=Toggle("原文",style.Original);var translation=Toggle("译文",style.Translation);
        original.Margin=new Thickness(0,3,16,3);
        var visibility=new WrapPanel();visibility.Children.Add(original);visibility.Children.Add(translation);
        Row("悬浮窗显示",visibility);
        var fonts=new ComboBox{ItemsSource=Fonts.SystemFontFamilies.Select(x=>x.Source).Append(style.Font).Distinct().Order().ToArray(),SelectedItem=style.Font};
        Row("字体",fonts);
        TextAlignment[] choices=[TextAlignment.Left,TextAlignment.Center,TextAlignment.Right];
        var alignment=new ComboBox{ItemsSource=new[]{"左对齐","居中","右对齐"},SelectedIndex=Array.IndexOf(choices,style.Alignment)};
        Row("文字对齐",alignment);
        Slider Range(string title,int low,int high,int value,string unit)
        {
            var bar=new Slider{Minimum=low,Maximum=high,Value=value,TickFrequency=1,IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center};
            var number=new TextBlock{Text=value+unit,Width=62,TextAlignment=TextAlignment.Right,Foreground=Brushes.Navy};
            var field=new DockPanel();DockPanel.SetDock(number,Dock.Right);field.Children.Add(number);field.Children.Add(bar);
            bar.ValueChanged+=(_,_)=>number.Text=bar.Value+unit;Row(title,field);return bar;
        }
        var size=Range("字号",12,72,style.Size," px");
        TextBox Swatch(string title,string initial,string[] colors)
        {
            var field=new WrapPanel();
            var box=new TextBox{Text=initial,MaxLength=7,Width=96,VerticalContentAlignment=VerticalAlignment.Center,ToolTip="#RRGGBB"};field.Children.Add(box);
            foreach(string hex in colors)
            {
                var chip=new Button{Width=31,Height=31,Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),Margin=new Thickness(7,0,0,0),ToolTip=hex};
                chip.Click+=(_,_)=>box.Text=hex;field.Children.Add(chip);
            }
            Row(title,field);return box;
        }
        var ink=Swatch("文字颜色",style.Ink,["#FFFFFF","#FFE393","#83E7D4","#B4D6FF","#000000"]);
        var back=Swatch("背景颜色",style.Background,["#000000","#111723","#203D42","#482B38","#FFFFFF"]);
        var opacity=Range("背景不透明度",0,100,style.Opacity,"%");
        var hint=new TextBlock{Margin=new Thickness(indent,5,0,12),Foreground=Brushes.DarkSlateGray,FontSize=12,TextWrapping=TextWrapping.Wrap};panel.Children.Add(hint);
        CheckBox? autoStart=null;
        bool started=false;
        if(tabs!=null)
        {
            panel=Page("识别与翻译");
            autoStart=Toggle("开机自启动（登录后驻留托盘）",false);
            try
            {
                autoStart.IsEnabled=Startup!=null;
                autoStart.IsChecked=started=Startup?.Enabled==true;
            }
            catch(Exception){autoStart.IsEnabled=false;autoStart.ToolTip="无法读取 Windows 启动快捷方式。";}
            Row("启动",autoStart);
        }
        var pass=Toggle("鼠标穿透（选框、连续译文和历史译文）",OverlayLocked);
        if(window==null)Row("连续识别",pass);
        CheckBox? closeOnLeave=null,collect=null;
        if(window==null)
        {
            collect=Toggle("多次框译汇总到临时译文框",settings.CollectQuickResults);
            collect.ToolTip="每次按快捷键只框一处，结果按顺序追加。Alt + 左键单击临时框关闭并清空。";
            collect.IsEnabled=!QuickBusy;
            Row("一次框译",collect);
            closeOnLeave=Toggle("鼠标离开结果窗时关闭",settings.QuickCloseOnLeave);
            closeOnLeave.IsEnabled=collect.IsChecked!=true;
            collect.Click+=(_,_)=>closeOnLeave.IsEnabled=collect.IsChecked!=true;
            closeOnLeave.ToolTip="仅对一次框译生效。关闭后可用 Esc 或右键菜单关闭结果窗。";
            Row("单条模式",closeOnLeave);
        }
        Slider? screenshotDuration=null,tolerance=null;
        if(window==null)
        {
            screenshotDuration=Range("截图保留时间",LocalSettings.MinScreenshotSeconds,LocalSettings.MaxScreenshotSeconds,settings.ScreenshotSeconds," 秒");
            screenshotDuration.SmallChange=1;screenshotDuration.LargeChange=10;
            screenshotDuration.ToolTip="框选截图复制到剪贴板后的保留时间（1–300 秒）。";
            tolerance=Range("文字变化阈值",0,30,settings.TextTolerance,"%");
            panel.Children.Add(new TextBlock{Margin=new Thickness(indent,4,0,2),FontSize=12,TextWrapping=TextWrapping.Wrap,Foreground=Brushes.DarkSlateGray,
                Text="自定义 API 整框自动模式：忽略阈值内的小改动（含数字），逐字显示时等待文字稳定。设为 0% 关闭多帧去抖；立即重译请用截帧翻译。"});
        }
        var proxy=Toggle("使用 Windows 系统代理",settings.GoogleProxy);
        proxy.IsEnabled=running==null && checking==null && !QuickBusy;
        if(window==null)Row("谷歌翻译",proxy);
        if(window==null)panel.Children.Add(new TextBlock{Margin=new Thickness(indent,2,0,8),TextWrapping=TextWrapping.Wrap,FontSize=12,Foreground=Brushes.DarkSlateGray,Text=proxy.IsEnabled?"取消勾选则直连。不影响其他翻译服务。":"请在翻译停止后修改代理。"});
        bool temporary=log?.Detailed==true && !settings.DetailedLog;
        var logging=new ComboBox{ItemsSource=new[]{"仅统计",$"临时明文诊断（{DiagnosticLog.TemporaryDuration.TotalMinutes} 分钟）","持续记录明文（重启后仍开启）"},
            SelectedIndex=settings.DetailedLog?2:temporary?1:0,IsEnabled=log!=null};
        if(window==null)
        {
            panel=Page("日志与诊断");
            Row("日志模式",logging);
            panel.Children.Add(new TextBlock{Margin=new Thickness(indent,5,0,8),TextWrapping=TextWrapping.Wrap,FontSize=12,Foreground=Brushes.DarkSlateGray,
                Text="保存设置后生效。明文日志会在本机保存识别内容、原文、请求上下文和译文，可能含聊天和隐私信息。按日期轮转，通常保留三天。临时诊断到期或退出后恢复仅统计。关闭不删除旧文件。"});
            if(temporary && log!=null)
            {
                // Saving an unrelated change must not extend a running diagnostic window.
                var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
                timer.Tick+=(_,_)=>{
                    if(log.Detailed)return;
                    timer.Stop();temporary=false;
                    if(logging.SelectedIndex==1)logging.SelectedIndex=0;
                };
                dialog.Closed+=(_,_)=>timer.Stop();timer.Start();
            }
            if(log!=null)AddLogActions(dialog,panel,log,indent);
            var logs=new Button{Content="打开日志",Margin=new Thickness(0,0,10,0),ToolTip="lingo-text 为详细内容，lingo 为统计信息，summary 为手动导出的摘要"};
            logs.Click+=OpenLogs;buttons.Children.Add(logs);
        }
        var save=new Button{Content=window is SubtitleWindow?"应用":"保存设置",MinWidth=84,Background=Start.Background,Foreground=Start.Foreground,Margin=new Thickness(0,0,8,0)};
        buttons.Children.Add(save);buttons.Children.Add(new Button{Content="取消",MinWidth=84,IsCancel=true});
        PresentationStyle Current()=>new(original.IsChecked==true,translation.IsChecked==true,fonts.SelectedItem as string??style.Font,(int)size.Value,ink.Text,back.Text,(int)opacity.Value,choices[Math.Max(0,alignment.SelectedIndex)],window==null && pass.IsChecked==true);
        void PreviewStyle(object? sender,RoutedEventArgs e)
        {
            var draft=Current();save.IsEnabled=draft.Valid;
            hint.Text=!draft.Original&&!draft.Translation?"请至少选择原文或译文。":!draft.Valid?"请输入 #RRGGBB 格式的颜色。":"0% 只显示文字，不影响字色。可输入 #RRGGBB。";
            if(draft.Valid)preview.Update(draft);
        }
        alignment.SelectionChanged+=PreviewStyle;fonts.SelectionChanged+=PreviewStyle;
        original.Checked+=PreviewStyle;original.Unchecked+=PreviewStyle;
        translation.Checked+=PreviewStyle;translation.Unchecked+=PreviewStyle;
        ink.TextChanged+=PreviewStyle;back.TextChanged+=PreviewStyle;size.ValueChanged+=PreviewStyle;opacity.ValueChanged+=PreviewStyle;
        PreviewStyle(null,new());save.Click+=(_,_)=>{
            if(Startup!=null && autoStart is {IsEnabled:true} && autoStart.IsChecked!=started)
            {
                try { Startup.Set(autoStart.IsChecked==true); }
                catch(Exception)
                {
                    MessageBox.Show(dialog,"无法更改开机自启动。请检查启动文件夹权限及同名快捷方式，或恢复原选项再保存。","设置未保存",MessageBoxButton.OK,MessageBoxImage.Warning);
                    return;
                }
            }
            dialog.DialogResult=true;
        };
        if(dialog.ShowDialog()!=true)return;
        if(window!=null)
        {
            ApplyWindowStyle(window,Current());
            return;
        }
        settings.Style=Current();settings.GoogleProxy=proxy.IsChecked==true;settings.TextTolerance=(int)tolerance!.Value;
        settings.DetailedLog=logging.SelectedIndex==2;
        if(log!=null)
        {
            if(logging.SelectedIndex!=1)log.Detailed=settings.DetailedLog;
            else if(!temporary)log.StartTemporary();
        }
        if(OverlayLocked!=style.PassThrough)ApplyOverlayMode();
        if(!QuickBusy)settings.CollectQuickResults=collect!.IsChecked==true;
        settings.QuickCloseOnLeave=closeOnLeave!.IsChecked==true;
        settings.ScreenshotSeconds=(int)screenshotDuration!.Value;
        RefreshWindows();
        if(SaveSettings())Status.Text="已保存全局设置";
        else if(log!=null)MessageBox.Show(owner,"设置仅对本次运行生效。重启后将沿用磁盘上的日志模式，请检查配置和目录权限。","设置未保存",MessageBoxButton.OK,MessageBoxImage.Warning);
    }

    static void AddLogActions(Window dialog,StackPanel panel,DiagnosticLog logger,double indent)
    {
        var actions=new WrapPanel{Margin=new Thickness(indent,0,0,5)};
        var export=new Button{Content="导出统计摘要",Margin=new Thickness(0,0,8,0)};
        var delete=new Button{Content="删除详细日志…"};
        actions.Children.Add(export);actions.Children.Add(delete);panel.Children.Add(actions);
        var note=new TextBlock{Margin=new Thickness(indent,0,0,12),FontSize=12,TextWrapping=TextWrapping.Wrap,Foreground=Brushes.DarkSlateGray,
            Text="操作立即生效。摘要只含本次启动的版本、时间、结果计数、耗时和匿名区域编号，保存在日志目录，不自动清理。"};
        panel.Children.Add(note);
        export.Click+=(_,_)=>{
            try {note.Text="已导出到日志目录："+System.IO.Path.GetFileName(logger.ExportSummary());}
            catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException){note.Text="导出失败，请检查日志目录和写入权限。";}
        };
        delete.Click+=(_,_)=>{
            if(MessageBox.Show(dialog,"立即永久删除本机日志目录中所有日期的详细日志及其轮转副本（lingo-text-日期.jsonl、lingo-text-日期.1.jsonl），并丢弃本进程待写的旧明文记录？\n\n不清空上下文，不删除统计、摘要、设置或词典。此操作不可撤销，不改变日志模式，明文模式下还会写入新记录。",
                "确认删除详细日志",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            try
            {
                var (deleted,failed)=logger.DeleteDetailedLogs(confirmed:true);
                note.Text=$"已删除 {deleted} 个详细日志文件。"+(failed>0?$"另有 {failed} 个未删除，请检查占用和权限。":"");
            }
            catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException){note.Text="未能完成删除，请检查日志目录、文件占用和权限。";}
        };
    }
}

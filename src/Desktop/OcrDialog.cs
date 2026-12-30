using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LingoLayer.Desktop;

public partial class MainWindow
{
    void EditOcr()
    {
        var zone=zones.Count==0?Snapshot()[0]:ZoneList.SelectedItem as OcrZone??zones[0];
        var sample=OcrSample(zone,out string note);
        var dialog=new OcrDialog(this,zone,sample,note,settings.Ocr);
        if(dialog.ShowDialog()!=true || dialog.Options==settings.Ocr)return;
        settings.Ocr=dialog.Options;
        if(SaveSettings())Status.Text="已保存 OCR 预处理设置";
        if(offlineImage)_=RescanImage();
    }

    internal Pixels? OcrSample(OcrZone zone,out string note)
    {
        note="请先点「刷新预览」获取原始画面，或打开图片。";
        if(originalPreview?.Desktop is {} bounds && bounds!=ScreenPick.DesktopBounds)
        {
            originalPreview=null;
            note="显示器布局已变化，请重新刷新预览。";return null;
        }
        var frame=currentFrame??originalPreview?.Frame;
        if(frame==null || !OcrEnhance.Readable(frame))return null;
        int w=frame.Width,h=frame.Height;
        var a=zone.Area;
        int x=Math.Clamp((int)(a.Left*w),0,w),y=Math.Clamp((int)(a.Top*h),0,h);
        int width=Math.Clamp((int)Math.Ceiling(a.Right*w),0,w)-x;
        int height=Math.Clamp((int)Math.Ceiling(a.Bottom*h),0,h)-y;
        if(width<8 || height<8){note="选区太小，请扩大后再试";return null;}
        if(!OcrEnhance.Fits(width,height)){note="画面过大，请框选文字区域";return null;}
        note=$"{width} × {height}（原始像素）";
        return width==w && height==h?frame:RegionScanner.Crop(frame,x,y,width,height);
    }
}

internal sealed class OcrDialog : Window
{
    readonly Pixels? sample;
    readonly string language;
    readonly ComboBox mode=new(){Width=140,ItemsSource=new[]{"关闭","自动","高对比","亮字 · 深底","暗字 · 浅底","指定颜色"}};
    readonly CheckBox zoom=new(){Content="局部小字放大 2 倍",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,14,0)};
    readonly Image before=new(){Cursor=Cursors.Cross},after=new();
    readonly ScrollViewer beforeScroll=new(),afterScroll=new();
    readonly CheckBox nativeSize=new(){Content="按原像素查看（1:1）",VerticalAlignment=VerticalAlignment.Center,
        ToolTip="可滚动查看细节。只改变显示大小，不改变识别输入。"};
    readonly TextBlock processed=Label("处理图"),amount=Label(""),status=Label("");
    readonly Slider slider=new(){Width=180,Minimum=0,Maximum=255,TickFrequency=1,IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center};
    readonly Border swatch=new(){Width=25,Height=23,BorderBrush=Brushes.Black,BorderThickness=new Thickness(1)};
    readonly TextBox hex=new(){Width=110,MaxLength=7,Margin=new Thickness(5,0,0,0)};
    readonly TextBox result=new(){IsReadOnly=true,Height=96,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,TextWrapping=TextWrapping.Wrap};
    readonly Button test=new(){Content="本地测试",MinWidth=106},ok=new(){Content="确定",MinWidth=86,IsDefault=true};
    readonly DispatcherTimer refresh=new(){Interval=TimeSpan.FromMilliseconds(120)};
    static bool testing;
    bool updating;
    internal OcrOptions Options {get;private set;}

    static TextBlock Label(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,3,0,3)};

    internal OcrDialog(MainWindow owner,OcrZone zone,Pixels? sample,string note,OcrOptions initial)
    {
        this.sample=sample;language=zone.Language;
        Options=initial is {Valid:true}?initial:new();
        ResizeMode=ResizeMode.NoResize;SizeToContent=SizeToContent.Height;
        var root=QualityDialog.Frame(this,owner,"OCR 预处理与调试",768);
        var actions=new DockPanel{Margin=new Thickness(0,10,0,0)};
        DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);
        var body=new StackPanel();
        root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        body.Children.Add(Label($"{zone.ShortLabel}    {OcrZone.Label(language)}    {note}"));
        var panes=new Grid{Margin=new Thickness(0,0,0,8)};
        panes.ColumnDefinitions.Add(new ColumnDefinition());
        panes.ColumnDefinitions.Add(new ColumnDefinition());
        panes.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        panes.RowDefinitions.Add(new RowDefinition{Height=new GridLength(Math.Clamp(MaxHeight-362,108,185))});
        void Pane(int column,TextBlock title,Image view,ScrollViewer scroll)
        {
            var gap=column==0?new Thickness(0,0,4,0):new Thickness(4,0,0,0);
            title.Margin=gap;Grid.SetColumn(title,column);panes.Children.Add(title);
            view.Style=(Style)FindResource("pixel");scroll.Content=view;
            var pane=new Border{Margin=gap,BorderBrush=Brushes.White,BorderThickness=new Thickness(0,0,2,2),Child=new Border{
                BorderBrush=Brushes.Black,BorderThickness=new Thickness(2,2,0,0),Background=(Brush)FindResource("Soft"),Child=scroll}};
            Grid.SetRow(pane,1);Grid.SetColumn(pane,column);panes.Children.Add(pane);
        }
        Pane(0,Label("原图（单击文字取色）"),before,beforeScroll);Pane(1,processed,after,afterScroll);body.Children.Add(panes);
        nativeSize.IsEnabled=sample!=null;
        nativeSize.Click+=(_,_)=>UpdateViewSize();
        StackPanel Group(string text,params UIElement[] inputs)
        {
            var label=Label(text);label.Width=72;
            var group=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,14,0)};
            group.Children.Add(label);
            foreach(var input in inputs)group.Children.Add(input);
            return group;
        }
        body.Children.Add(new WrapPanel{Children={Group("滤镜",mode),zoom,nativeSize}});
        amount.Width=96;
        slider.Width=Math.Clamp(Width-370,116,256);
        var threshold=new StackPanel{Orientation=Orientation.Horizontal,Children={amount,slider}};
        body.Children.Add(new WrapPanel{Margin=new Thickness(0,6,0,8),Children={Group("文字颜色",swatch,hex),threshold}});
        body.Children.Add(new Border{Style=(Style)FindResource("statusCell"),Margin=new Thickness(0,0,0,4),Child=status});
        body.Children.Add(result);
        var cancel=new Button{Content="取消",IsCancel=true,MinWidth=86,Margin=new Thickness(7,0,0,0)};
        var local=Label("仅本机识别，不翻译、不保存图片");
        if(Width<326)
        {
            DockPanel.SetDock(test,Dock.Top);
            test.Margin=new Thickness(0,0,0,6);
        }
        actions.Children.Add(test);
        foreach(var button in new[]{cancel,ok}){DockPanel.SetDock(button,Dock.Right);actions.Children.Add(button);}
        if(Width<570)
        {
            actions.LastChildFill=false;
            body.Children.Add(local);
        }
        else
        {
            local.Margin=new Thickness(10,0,8,0);
            actions.Children.Add(local);
        }

        if(sample!=null)ShowPixels(before,sample);
        UpdateViewSize();
        mode.SelectedIndex=(int)Options.Filter;zoom.IsChecked=Options.Upscale;hex.Text=$"#{Options.Rgb:X6}";
        mode.SelectionChanged+=(_,_)=>ChangeMode();
        zoom.Click+=(_,_)=>Update();hex.TextChanged+=(_,_)=>Update();slider.ValueChanged+=(_,_)=>Update();
        before.MouseLeftButtonDown+=Pick;
        refresh.Tick+=(_,_)=>RenderPreview();Closed+=(_,_)=>refresh.Stop();
        test.Click+=Test;ok.Click+=(_,_)=>DialogResult=true;
        ChangeMode();
    }

    void ChangeMode()
    {
        var filter=(OcrFilter)mode.SelectedIndex;
        updating=true;
        slider.IsEnabled=filter is OcrFilter.Color or OcrFilter.Light or OcrFilter.Dark;
        slider.Value=filter==OcrFilter.Color?Options.Tolerance:Options.Threshold;
        hex.IsEnabled=filter==OcrFilter.Color;
        if(!hex.IsEnabled)hex.Text=$"#{Options.Rgb:X6}";
        updating=false;Update();
    }

    void Update()
    {
        if(updating)return;
        refresh.Stop();result.Clear();test.IsEnabled=false;
        string text=hex.Text.Trim();if(text.StartsWith('#'))text=text[1..];
        if(text.Length!=6 || !int.TryParse(text,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out int rgb))
        {
            ok.IsEnabled=false;status.Text="请输入六位颜色值，例如 #FFCC00，或从原图取色";after.Source=null;return;
        }
        ok.IsEnabled=true;
        var filter=(OcrFilter)mode.SelectedIndex;
        Options=Options with {Filter=filter,Upscale=zoom.IsChecked==true,Rgb=rgb,
            Tolerance=filter==OcrFilter.Color?(int)slider.Value:Options.Tolerance,
            Threshold=filter is OcrFilter.Light or OcrFilter.Dark?(int)slider.Value:Options.Threshold};
        swatch.Background=new SolidColorBrush(Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb));
        amount.Text=filter==OcrFilter.Color?$"容差 ±{Options.Tolerance}":$"亮度阈值 {Options.Threshold}";
        amount.IsEnabled=slider.IsEnabled;
        status.Text=sample==null?"暂无可测试画面，可先保存全局设置。":"正在更新预览…";
        if(sample!=null)refresh.Start();
    }

    static void ShowPixels(Image view,Pixels p)
    {
        if(view.Source is not WriteableBitmap bitmap || bitmap.PixelWidth!=p.Width || bitmap.PixelHeight!=p.Height)
            view.Source=bitmap=new WriteableBitmap(p.Width,p.Height,96,96,PixelFormats.Bgr32,null);
        bitmap.WritePixels(new Int32Rect(0,0,p.Width,p.Height),p.Bgra,p.Width*4,0);
    }

    void UpdateViewSize(DpiScale? scale=null)
    {
        var dpi=scale??VisualTreeHelper.GetDpi(this);
        void Size(Image view,ScrollViewer scroll)
        {
            bool native=nativeSize.IsChecked==true && view.Source is BitmapSource;
            scroll.HorizontalScrollBarVisibility=scroll.VerticalScrollBarVisibility=native?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled;
            view.Stretch=native?Stretch.Fill:Stretch.Uniform;
            view.HorizontalAlignment=native?HorizontalAlignment.Left:HorizontalAlignment.Stretch;
            view.VerticalAlignment=native?VerticalAlignment.Top:VerticalAlignment.Stretch;
            var bitmap=view.Source as BitmapSource;
            view.Width=native?bitmap!.PixelWidth/dpi.DpiScaleX:double.NaN;
            view.Height=native?bitmap!.PixelHeight/dpi.DpiScaleY:double.NaN;
        }
        Size(before,beforeScroll);Size(after,afterScroll);
    }

    protected override void OnDpiChanged(DpiScale oldDpi,DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi,newDpi);
        UpdateViewSize(newDpi);
    }

    void RenderPreview()
    {
        refresh.Stop();if(sample==null)return;
        try
        {
            var p=OcrEnhance.Prepare(sample,Options);ShowPixels(after,p);UpdateViewSize();
            processed.Text=$"处理图   {p.Width} × {p.Height}"+(Options.Upscale && p.Width==sample.Width?"（超出局部放大范围）":"");
            status.Text="本地测试将显示每行置信度和总耗时（含模型加载）";test.IsEnabled=true;
        }
        catch(Exception ex){after.Source=null;status.Text="无法预览，请检查本地组件："+ex.GetType().Name;}
    }

    void Pick(object sender,MouseButtonEventArgs e)
    {
        if(sample==null)return;
        var point=e.GetPosition(before);
        double sx=before.ActualWidth/sample.Width,sy=before.ActualHeight/sample.Height;
        if(nativeSize.IsChecked!=true)sx=sy=Math.Min(sx,sy);
        if(sx<=0 || sy<=0)return;
        int x=(int)Math.Floor((point.X-(before.ActualWidth-sample.Width*sx)/2)/sx);
        int y=(int)Math.Floor((point.Y-(before.ActualHeight-sample.Height*sy)/2)/sy);
        if(x<0 || y<0 || x>=sample.Width || y>=sample.Height)return;
        int i=(y*sample.Width+x)*4;var data=sample.Bgra;
        mode.SelectedIndex=(int)OcrFilter.Color;
        hex.Text=$"#{data[i+2]:X2}{data[i+1]:X2}{data[i]:X2}";
    }

    async void Test(object sender,RoutedEventArgs e)
    {
        if(sample==null)return;
        if(testing){status.Text="上次本地测试尚未结束，请稍后再试";return;}
        var options=Options;
        testing=true;test.IsEnabled=false;result.Clear();status.Text="正在本机识别…";
        try
        {
            var pool=((MainWindow)Owner).Models;
            var (rows,ms)=await Task.Run(async ()=>{
                var timer=Stopwatch.StartNew();
                using var lease=await pool.AcquireAsync();
                var lines=OcrEnhance.Scan(lease.Vision,sample,language,options);
                return (lines,timer.ElapsedMilliseconds);
            });
            if(!IsVisible || Options!=options || !ok.IsEnabled)return;
            status.Text=rows.Length==0?$"未识别到文字，尝试调整滤镜或缩小选区。耗时 {ms} ms":
                $"{rows.Length} 行    平均置信度 {rows.Average(d=>d.Confidence):P1}    耗时 {ms} ms";
            result.Text=string.Join(Environment.NewLine,rows.Select(d=>$"{d.Confidence:P1}    {d.Text}"));
        }
        catch(Exception ex){if(IsVisible && Options==options)status.Text="识别失败，请检查本地模型："+ex.GetType().Name;}
        finally{testing=false;if(IsVisible && Options==options && ok.IsEnabled)test.IsEnabled=true;}
    }
}

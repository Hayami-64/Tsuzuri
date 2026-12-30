using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LingoLayer.Desktop;

internal sealed class QuickResult : FloatingWindow
{
    readonly TextBox text=new(){IsReadOnly=true,IsReadOnlyCaretVisible=true,TextWrapping=TextWrapping.Wrap,
        Background=Brushes.Transparent,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    [System.Runtime.InteropServices.DllImport("user32")] static extern bool SetCursorPos(int x,int y);
    internal Func<int,int,bool> MovePointer {get;set;}=SetCursorPos;
    internal PointerLeave Leave {get;}
    readonly MenuItem closeOnLeave;
    string? original,translated,pendingText;
    PresentationStyle? applied;
    internal event Action<PresentationStyle>? StyleChanged;
    internal string ResultText=>text.Text;
    internal bool? TemporaryLeaveClose {get;private set;}
    protected override bool TextAt(object source,Point point)
    {
        for(var element=source as Visual;element!=null;element=VisualTreeHelper.GetParent(element) as Visual)
            if(element==text)return true;
        return false;
    }
    public void Apply(PresentationStyle style,bool editing=false)
    {
        SetInput(false,editing);
        if(applied!=style)
        {
            applied=style;
            text.TextAlignment=style.Alignment;
            text.FontFamily=style.Family;text.FontSize=style.Size;text.Foreground=new SolidColorBrush(style.Color);
            text.Effect=new System.Windows.Media.Effects.DropShadowEffect{Color=style.Stroke,BlurRadius=3,ShadowDepth=1};
            ((Border)Content).Background=style.Backdrop;
        }
        if(original!=null)SetText(style.Compose(original,translated));
    }
    void SetText(string value,bool reset=false)
    {
        if(!reset && text.IsMouseCaptureWithin){pendingText=value;return;}
        pendingText=null;
        if(value==text.Text && !reset)return;
        int start=text.SelectionStart,length=text.SelectionLength;
        double offset=text.VerticalOffset;
        bool preserve=!reset && length>0 && start+length<=value.Length &&
            value.AsSpan(start,length).SequenceEqual(text.Text.AsSpan(start,length));
        text.Text=value;
        if(preserve)text.Select(start,length);
        text.ScrollToVerticalOffset(reset?0:offset);
    }
    internal void Result(string source,string value,PresentationStyle style,bool editing=false)
    {
        original=source;translated=value;Apply(style,editing);
    }
    public QuickResult(PresentationStyle style):base(-1)
    {
        Title="一次框译";
        // A minimal template keeps the editable-control chrome off the float.
        var host=new FrameworkElementFactory(typeof(ScrollViewer),"PART_ContentHost");
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty,new TemplateBindingExtension(ScrollViewer.VerticalScrollBarVisibilityProperty));
        text.Template=new ControlTemplate(typeof(TextBox)){VisualTree=host};
        text.ContextMenu=ContextMenu;
        var frame=new Border{BorderThickness=new Thickness(1),Padding=new Thickness(13,9,13,9),Child=text};
        Content=frame;Apply(style);
        text.PreviewMouseLeftButtonDown+=(_,_)=>FocusText(text);
        text.LostMouseCapture+=(_,_)=>{
            if(pendingText is {} value)SetText(value);
        };
        MouseEnter+=(_,_)=>frame.BorderBrush=Brushes.Aquamarine;
        MouseLeave+=(_,_)=>frame.BorderBrush=null;
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;Close();}};
        AddAction("复制选中文字",()=>CopyText(text.SelectedText));
        AddAction("复制全部文字",()=>CopyText(text.Text));
        void ResizeText(int delta)
        {
            var current=applied??style;
            var resized=current with {Size=Math.Clamp(current.Size+delta,12,72)};
            if(resized==current)return;
            if(StyleChanged==null)Apply(resized,Editing);
            else StyleChanged(resized);
        }
        AddAction("放大文字",()=>ResizeText(2));
        AddAction("缩小文字",()=>ResizeText(-2));
        Leave=new(this);
        closeOnLeave=new MenuItem{Header="鼠标离开时关闭",IsCheckable=true,IsChecked=true,StaysOpenOnClick=true};
        ContextMenu.Items.Add(closeOnLeave);
        closeOnLeave.Click+=(_,_)=>{
            TemporaryLeaveClose=closeOnLeave.IsChecked;
            SetLeaveClose(closeOnLeave.IsChecked);
        };
        AddAction("关闭",Close);
    }
    internal void SetLeaveClose(bool enabled)
    {
        closeOnLeave.IsChecked=enabled;Leave.Enable(enabled);
    }
    internal void DisplayError(string value)
    {
        original=translated=null;SetText(value,reset:true);Show();
    }
    // Only the initial, completed result takes focus. Re-showing a hidden
    // result, applying a style or receiving an error must never move the mouse.
    internal void Present(string source,string value,PresentationStyle style,bool editing)
    {
        Result(source,value,style,editing);
        Show();
        if(!IsVisible || !Interactive || Leave.Busy || text.Text.Length==0)return;
        UpdateLayout();
        int index=0;
        if(style.Original && style.Translation)
        {
            int prefix=Tracker.DisplayText(source).Length;
            if(prefix<text.Text.Length)index=prefix;
        }
        while(index+1<text.Text.Length && char.IsWhiteSpace(text.Text[index]))index++;
        FocusText(text);
        text.Select(index,0);
        int line=text.GetLineIndexFromCharacterIndex(index);
        if(line>=0 && (line<text.GetFirstVisibleLineIndex() || line>text.GetLastVisibleLineIndex()))
            text.ScrollToLine(line);
        text.UpdateLayout();
        if(!IsVisible || !Interactive || Leave.Busy)return;
        var first=text.GetRectFromCharacterIndex(index);
        var last=text.GetRectFromCharacterIndex(index,true);
        if(first.IsEmpty || last.IsEmpty || text.ActualWidth<2 || text.ActualHeight<2)return;
        var point=text.PointToScreen(new Point(Math.Clamp((first.X+last.X)/2,1,text.ActualWidth-1),
            Math.Clamp(first.Y+first.Height/2,1,text.ActualHeight-1)));
        if(MovePointer((int)Math.Round(point.X),(int)Math.Round(point.Y)))Leave.Check();
    }
}

public partial class MainWindow
{
    bool selectingScreen;
    CancellationTokenSource? quickJob;
    QuickResult? quickResult;
    internal Func<PresentationStyle,QuickResult> CreateQuickResult {get;set;}=style=>new(style);
    void StopQuick()
    {
        var job=quickJob;quickJob=null;
        job?.Cancel();quickResult?.Close();
        if(collectionWindow!=null || collection.Busy)CloseCollection();
        if(job!=null && !exiting){Status.Text="已取消一次框译";RefreshTools();}
    }
    void ShowQuick(CancellationTokenSource job,string source,string? output,string status)
    {
        if(exiting || quickJob!=job)return;
        quickJob=null;
        Status.Text=status;
        var style=settings.QuickStyle;
        var popup=quickResult=CreateQuickResult(style);
        AttachWindow(popup,QuickKey);
        popup.SetLeaveClose(settings.QuickCloseOnLeave);
        popup.Closed+=(_,_)=>{if(quickResult==popup)quickResult=null;RefreshTools();};
        popup.IsVisibleChanged+=(_,_)=>RefreshTools();
        if(output==null)popup.DisplayError(source);
        else popup.Present(source,output,style,EditingWindows);
    }

    async void QuickClick(object sender,RoutedEventArgs e)
    {
        if(selectingScreen || checking!=null)return;
        bool collect=settings.CollectQuickResults;
        if(collect && !collection.CanAdd){Notify("已有 8 个框选正在处理，请稍后再框选");return;}
        bool online=Mode.SelectedIndex!=0;
        using var api=online?ReadApi():null;
        if(online && api==null){RestoreMain();return;}
        var destination=Output;
        var options=settings.Ocr;
        var lang=new OcrZone(1,new(0,0,1,1),SelectedLanguage);
        var previous=Native.GetForegroundWindow();
        var minimize=IsActive;
        selectingScreen=true;
        bool hideTools=toolbox?.IsVisible==true;
        bool restoreResult=quickResult?.IsVisible==true;
        bool restoreHistory=historyWindow?.IsVisible==true;
        Pixels? crop=null;
        try
        {
            if(hideTools)toolbox!.Hide();
            notification?.Close();
            EditSubtitles.IsChecked=false;desktopWindow?.Close();HideSubtitles();
            if(quickJob!=null)StopQuick();
            else quickResult?.Hide();
            collectionWindow?.Hide();
            if(restoreHistory)historyWindow!.Hide();
            if(minimize){WindowState=WindowState.Minimized;await Task.Delay(220);}
            if(exiting)return;
            crop=new ScreenPick().Pick();
            if(!minimize && previous!=0)SetForegroundWindow(previous);
        }
        catch(Exception){Status.Text="无法截取屏幕，请检查桌面显示状态";}
        finally
        {
            selectingScreen=false;
            if(!exiting)
            {
                if(restoreHistory && ShowHistory.IsChecked==true)historyWindow?.Show();
                if(crop==null || collect)RefreshCollection();
            }
            if(hideTools && !exiting && (!IsVisible || WindowState==WindowState.Minimized))toolbox!.Show();
            if(crop==null && !exiting)
            {
                if(minimize && WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
                if(restoreResult)quickResult?.Show();
            }
        }
        if(crop==null || exiting)return;
        quickResult?.Close();
        using var job=new CancellationTokenSource();
        if(collect)
        {
            collectionHidden=false;
            collection.Begin(job);
            RefreshCollection();
        }
        else
        {
            if(collectionWindow!=null || collection.Busy)CloseCollection();
            quickJob=job;
        }
        bool Current()=>!exiting && (collect?collection.Contains(job):quickJob==job);
        void Finish(string original,string? translated,string status)
        {
            if(!Current())return;
            if(!collect){ShowQuick(job,original,translated,status);return;}
            if(!collection.Finish(job,translated,translated==null?status:null))return;
            Status.Text=status;RefreshCollection();RefreshTools();
        }
        RefreshTools();
        Status.Text=api==null?"正在识别…":"正在识别… · "+NetworkHint(api);
        var run=NextTrace("quick");
        long start=Environment.TickCount64;
        string source="",backend="";
        try
        {
            await imageWorker.WaitAsync(job.Token);
            try
            {
                source=await Task.Run(async ()=>{
                    using var lease=await Models.AcquireAsync(job.Token);
                    var vision=lease.Vision;
                    var rows=OcrEnhance.Scan(vision,crop,lang.Language,options);
                    if(log?.Detailed==true)log.Text("ocr.raw",new{run,zone=1,boxes=rows});
                    backend=vision.Backend;
                    if(lang.Language is "日语" or "基础")rows=DialogueLayout.Join(rows);
                    return string.Join("\n",rows.OrderBy(d=>d.Y).ThenBy(d=>d.X).Select(d=>d.Text.Trim()).Where(t=>t.Length>0));
                },job.Token);
            }
            finally {imageWorker.Release();}
            if(!Current())return;
            if(collect){collection.Source(job,source);RefreshCollection();}
            if(log?.Detailed==true)log.Text("ocr.result",new{run,source});
            log?.Write("quick.ocr",new{run,chars=source.Length,ms=Environment.TickCount64-start,gpu=backend.Contains("GPU")});
            if(source.Length==0)
            {
                const string empty="没有识别到文字，请重新框选";
                Finish(empty,null,empty);return;
            }
            string? hint=lang.SourceHint(source);
            var layout=backend.Contains("竖排")?"竖排":"横排";
            Status.Text=$"一次框译  ·  {hint??lang.Language}  ·  {layout}  ·  {source.Length} 字 · 正在翻译…";
            await quickRequests.WaitAsync(job.Token);
            string output;
            try
            {
                job.Token.ThrowIfCancellationRequested();
                job.CancelAfter(TimeSpan.FromSeconds(20));
                // A one-off selection is not bound to a game. Never send terms
                // from an unrelated selected window, or borrow its dialogue history.
                using var terms=destination==TranslationTarget.Default && api is not {IsMachine:true} && settingsPath!=null
                    ?new TermStore(AppContext.BaseDirectory,"desktop-screen"):null;
                output=api==null && destination!=TranslationTarget.Default?source:
                    await TranslateOnce(source,hint,api,job.Token,log,run,terms);
            }
            finally {quickRequests.Release();}
            if(!Current())return;
            job.Token.ThrowIfCancellationRequested();
            if(log?.Detailed==true)log.Text("quick.display",new{run,source,translation=output});
            log?.Write("quick.done",new{run,ms=Environment.TickCount64-start,mode=Mode.SelectedIndex});
            Finish(source,output,$"一次框译完成 · 已识别 {source.Length} 字 · 结果见浮窗");
        }
        catch(Exception ex)
        {
            if(!Current())return;
            log?.Write("quick.error",new{run,failure=DiagnosticLog.Failure(ex)});
            string error=source.Length==0?"识别失败，请检查语言和模型":Translator.Error(ex);
            Finish(source.Length==0?error:error+"\n"+source,null,
                source.Length==0?error:$"已识别 {source.Length} 字 · {error}");
        }
        finally {if(quickJob==job){quickJob=null;RefreshTools();}}
    }

    internal static async Task<string> TranslateOnce(string source,string? hint,Translator? api,CancellationToken token,DiagnosticLog? log=null,string run="quick",TermStore? terms=null)
    {
        var line=new Line("quick",1,"quick","subtitle","",source,hint);
        if(api==null)return string.Join("\n",source.Split('\n').Select(row=>{
            if(terms?.Lookup("",row) is string exact)return exact;
            var part=LanguageRouter.Prepare(line with {Text=row},[]);
            return part!=null && GameText.Local(part.Body) is string match?LanguageRouter.Restore(part,match)??row:row;
        }));
        if(api.IsMachine || api.Output!=TranslationTarget.Default)terms=null;
        var item=LanguageRouter.Prepare(line,[],confirmedTerm:terms?.Lookup("",source)!=null,target:api.Output.SessionKey);
        if(item==null)return source;
        var request=new Request(1,line with {Text=item.Body},[],[],terms?.Matches("",item.Body)??[],item.Languages);
        api.LogRequest(log,run,request);
        var translated=await api.Translate(request,token);
        var result=LanguageRouter.Restore(item,translated);
        if(log?.Detailed==true)log.Text("translation.result",new{run,request.Epoch,response=translated,translation=result,outcome=result==null?"rejected":"accepted"});
        return result??source+"\n未收到有效译文";
    }
}

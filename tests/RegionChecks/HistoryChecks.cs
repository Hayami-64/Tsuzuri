using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LingoLayer;
using LingoLayer.Desktop;

static class HistoryChecks
{
    static Line Sample(string id,long revision=1,string scope="1:7:story")=>
        new(id,revision,scope,"dialogue","speaker","source only");

    static void VideoReplay()
    {
        var temp=System.IO.Directory.CreateTempSubdirectory();
        try
        {
            using var db=new TermStore(temp.FullName,"test");
            var session=new Session(db);
            var history=new TranslationHistory();
            var queue=new TranslationQueue(session);
            Request SendNext()
            {
                var request=session.Dispatch(queue.Take(0,1).Single())!;
                history.Reserve(request.SafeLine,request.Epoch,session.PrepareHistory(request));return request;
            }
            var first=Sample("1:7:block",1) with {Text="Open gate 42",Speaker="",Kind="subtitle"};
            queue.Update(session.Begin([first]),[first.Id]);
            var second=first with {Revision=2,Text="Close door 17"};
            queue.Update(session.Begin([second]),[second.Id]);
            var slow=SendNext();
            var restore=session.PrepareHistory(slow)??throw new Exception("missing history restoration ticket");
            var fast=SendNext();
            var current=session.Accept(fast.Epoch,fast.SafeLine.Id,2,"关闭 ⟦0⟧");
            if(!history.Complete(fast.Epoch,current) || current!="关闭 17")throw new Exception("current caption lost");
            if(session.Accept(slow.Epoch,slow.SafeLine.Id,1,"打开 ⟦0⟧",out var status)!=null || status!="superseded")
                throw new Exception("late translation replaced visible caption");
            if(!history.Complete(slow.Epoch,LanguageRouter.Restore(restore,"打开 ⟦0⟧")) ||
                !history.Entries.Select(e=>e.Source).SequenceEqual(new[]{"Open gate 42","Close door 17"}) ||
                !history.Entries.Select(e=>e.Text).SequenceEqual(new[]{"打开 42","关闭 17"}) ||
                session.Visible[fast.SafeLine.Id]!="关闭 17" || session.HistoryCount!=2 ||
                LanguageRouter.Restore(restore,"缺少标记")!=null)
                throw new Exception("late history used another line's tokens or polluted live context");
        }
        finally{temp.Delete(true);}
    }

    internal static IEnumerable<Control> Controls(DependencyObject root)
    {
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if(child is Control control)yield return control;
            else foreach(var nested in Controls(child))yield return nested;
    }

    internal static void ChooseZones(params int[] indices)
    {
        var dialog=Application.Current.Windows.OfType<Window>().Single(w=>w.Title=="清空上下文");
        var controls=Controls((DependencyObject)dialog.Content).ToArray();
        var list=(StackPanel)controls.OfType<ScrollViewer>().Single().Content;
        var confirm=controls.OfType<Button>().Single(b=>b.IsDefault);
        if(confirm.IsEnabled)throw new Exception("must explicitly select zones");
        if(indices.Length==0){dialog.Close();return;}
        foreach(int i in indices)((CheckBox)list.Children[i]).IsChecked=true;
        if(!confirm.IsEnabled)throw new Exception("selection ignored");
        confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    internal static void SelectiveClear(MainWindow ui)
    {
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var history=(TranslationHistory)typeof(MainWindow).GetField("translatedHistory",flags)!.GetValue(ui)!;
        foreach(var zone in ui.ZoneList.Items.Cast<OcrZone>())history.Record(Sample($"{zone.Id}:7:block",scope:$"{zone.Id}:7:story"),zone.ShortLabel);
        ui.ShowHistory.IsChecked=true;
        var window=Application.Current.Windows.OfType<HistoryWindow>().Single(w=>w.IsVisible);
        var buttons=Controls((DependencyObject)window.Content).OfType<Button>().ToArray();
        void Choose(params int[] indices)
        {
            ui.Dispatcher.BeginInvoke(new Action(()=>ChooseZones(indices)));
            buttons.Single(b=>Equals(b.Content,"清空上下文…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Choose();
        if(history.Entries.Count!=3)throw new Exception("cancel deleted history");
        Choose(0,2);
        if(history.Entries.Single().Zone!=2 || ui.HistoryLabel.Text!="历史译文：1 条")throw new Exception("wrong regions cleared");
        buttons.Single(b=>Equals(b.Content,"×")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(ui.ShowHistory.IsChecked==true || history.Entries.Count!=1)throw new Exception("close cleared history or left switch on");
        ui.ShowHistory.IsChecked=true;
        if(history.Entries.Single().Zone!=2)throw new Exception("reopening cleared history");
        ui.ShowHistory.IsChecked=false;
    }

    static void StylePreview()
    {
        var (view,update)=MainWindow.CreateStylePreview();
        update(new PresentationStyle(Original:true,Size:72,Alignment:TextAlignment.Right));
        view.Measure(new Size(200,double.PositiveInfinity));
        view.Arrange(new Rect(0,0,200,view.DesiredSize.Height));
        view.UpdateLayout();
        var scroll=(ScrollViewer)((Border)view.Child).Child;
        var sample=(TextBlock)scroll.Content;
        var unit=sample.TransformToAncestor(view).TransformBounds(new Rect(0,0,1,1));
        if(sample.FontSize!=72 || unit.Width!=1 || unit.Height!=1 || sample.TextAlignment!=TextAlignment.Right ||
            scroll.ScrollableHeight<=0 || scroll.ScrollableWidth!=0)
            throw new Exception("large bilingual preview must wrap and scroll at the configured font size");
        scroll.ScrollToEnd();view.UpdateLayout();
        if(scroll.VerticalOffset<=0)throw new Exception("cannot reach the end of the large preview");
    }

    internal static void CheckChrome(RenderTargetBitmap bitmap,string name)
    {
        var pixel=new byte[4];
        void PixelAt(int x,int y)=>bitmap.CopyPixels(new Int32Rect(x,y,1,1),pixel,4,0);
        void Stroke(int x,int y,byte shade)
        {
            PixelAt(x,y);
            if(pixel[3]!=255 || pixel[0]!=shade || pixel[1]!=shade || pixel[2]!=shade)
                throw new Exception($"{name} missing opaque dark/light frame at ({x},{y})");
        }
        int w=bitmap.PixelWidth,h=bitmap.PixelHeight;
        Stroke(0,h/2,0);Stroke(1,h/2,255);
        Stroke(w-1,h/2,0);Stroke(w-2,h/2,128);
        Stroke(w/2,0,0);Stroke(w/2,1,255);
        Stroke(w/2,h-1,0);Stroke(w/2,h-2,128);
        for(int inset=2;inset<6;inset++)
        {
            Stroke(inset,h/2,192);Stroke(w-1-inset,h/2,192);
            Stroke(w/2,inset,192);Stroke(w/2,h-1-inset,192);
        }
        PixelAt(8,8);
        if(pixel[3]!=255 || pixel[0]<=pixel[2])throw new Exception($"{name} lost its opaque blue caption");
        int y=8;
        while(y<h/2 && pixel[3]==255 && pixel[0]>pixel[2])PixelAt(8,++y);
        for(int row=y;row<y+4;row++)Stroke(w/2,row,192);
        Stroke(8,h/2,192);Stroke(w-9,h/2,192);Stroke(w/2,h-8,192);
    }

    static void BackgroundOpacity(HistoryWindow window,TranslationHistory history,FrameworkElement content)
    {
        var pixel=new byte[4];
        foreach(var (opacity,alpha) in new[]{(0,0),(50,128),(100,255)})
        {
            window.Update(history,_=>"选区",false,PresentationStyle.HistoryDefault with{Opacity=opacity,Background="#D04020"});
            content.UpdateLayout();
            // Blank page pixels must blend with the desktop; text and frame retain their own colors.
            var bitmap=new RenderTargetBitmap(240,300,96,96,PixelFormats.Pbgra32);
            bitmap.Render(content);
            bitmap.CopyPixels(new Int32Rect(120,270,1,1),pixel,4,0);
            if(Math.Abs(pixel[3]-alpha)>1 || (opacity==100 && (pixel[2]!=0xD0 || pixel[1]!=0x40 || pixel[0]!=0x20)))
                throw new Exception($"history opacity {opacity}% yielded BGRA {string.Join(",",pixel)}");
            CheckChrome(bitmap,"history");
        }
    }

    internal static void WindowLayout()
    {
        StylePreview();
        var window=new HistoryWindow();
        bool closed=false;
        window.Closed+=(_,_)=>closed=true;
        try
        {
            var history=new TranslationHistory();
            history.Reserve(Sample("1:7:block"),1);
            window.Update(history,_=>"选区",false);
            var content=(FrameworkElement)window.Content;
            content.Measure(new Size(240,300));
            content.Arrange(new Rect(0,0,240,300));
            BackgroundOpacity(window,history,content);
            if(!window.Interactive || !window.Topmost)throw new Exception("history default interaction");
            var text=Controls(content).OfType<RichTextBox>().Single();
            var row=(Section)text.Document.Blocks.FirstBlock!;
            var header=(Paragraph)row.Blocks.FirstBlock!;
            var body=(Run)((Paragraph)row.Blocks.LastBlock!).Inlines.LastInline!;
            if(body.Text!="翻译中…")throw new Exception("history pending text");
            history.Complete(1,"历史译文");
            window.Update(history,_=>"选区",true);
            if(window.Interactive || window.IsHitTestVisible || body.Text!="历史译文")throw new Exception("history click-through");
            var style=new PresentationStyle(Original:true,Font:"Arial",Size:32,Ink:"#FFEEAA",Alignment:TextAlignment.Right);
            window.Update(history,_=>"对白",false,style);
            if(!window.Interactive || ((Run)header.Inlines.FirstInline!).Text!="对白" || header.TextAlignment!=TextAlignment.Left ||
                body.Text!="source only\n历史译文" || body.FontSize!=32 || body.FontFamily.Source!=style.Family.Source ||
                ((SolidColorBrush)body.Foreground).Color!=style.Color || text.Document.TextAlignment!=TextAlignment.Right)
                throw new Exception("history name, bilingual text or custom style");
            window.Update(history,_=>"对白",false,style with{Translation=false});
            if(body.Text!="source only")throw new Exception("history source only");
            text.Selection.Select(body.ContentStart,body.ContentEnd);
            history.Record(Sample("1:7:other"),"下一条");
            window.Update(history,_=>"重命名",false,style with{Translation=false});
            if(text.Selection.Text!="source only" || text.Document.Blocks.Count!=2)throw new Exception("history selection lost on append");

            bool configured=false,restored=false,requested=false;
            window.Configure+=()=>configured=true;window.UseDefault+=()=>restored=true;window.ClearRequested+=()=>requested=true;
            if(text.ContextMenu!=window.ContextMenu)throw new Exception("history text must share window actions");
            foreach(var item in text.ContextMenu!.Items.OfType<MenuItem>().Where(m=>m.Header is "样式设置…" or "恢复默认样式"))
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var buttons=Controls(content).OfType<Button>().ToArray();
            var close=buttons.Single(b=>Equals(b.Content,"×"));
            if(close.Foreground is not SolidColorBrush ink || ink.Color!=Colors.White ||
                close.Template.FindName("face",close) is not Border{Background:SolidColorBrush face} || face.Color!=Colors.Firebrick)
                throw new Exception("history close must render a white cross on a red face");
            buttons.Single(b=>Equals(b.Content,"清空上下文…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!configured || !restored || !requested || closed || history.Entries.Count!=2)
                throw new Exception("history menu or clear request must not clear before confirmation");
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!closed || history.Entries.Count!=2)throw new Exception("history close must preserve entries");
        }
        finally {if(!closed)window.Close();}
    }

    public static void Run()
    {
        VideoReplay();
        var history=new TranslationHistory();
        Line a=Sample("1:7:block"),b=Sample("10:3:block",1,"10:3:chat");
        if(history.Record(a," \n ") || history.Record(Sample("quick"),"忽略") || history.Entries.Count!=0)
            throw new Exception("Empty or unscoped history");
        if(!history.Record(b,"乙") || !history.Record(a,"甲") || history.Record(a,"甲") || history.Record(b,"乙"))
            throw new Exception("Repeated frames or reversed completion order");
        if(!history.Record(b,"第一行\n第二行") || !history.Record(a with{Revision=2},"甲") ||
            !history.Entries.Select(e=>e.Text).SequenceEqual(new[]{"第一行\n第二行","甲","甲"}) ||
            !history.Entries.Select(e=>e.Zone).SequenceEqual(new[]{10,1,1}))
            throw new Exception("In-place correction, multiline text or distinct revision");
        var corrected=b with{Text="new source"};
        if(!history.Record(corrected,"第一行\n第二行") || history.Record(corrected,"第一行\n第二行") ||
            history.Entries.Count!=3 || history.Entries[0].Source!="new source")
            throw new Exception("history must correct source in place even when translation is unchanged");

        // More than a full window from both Tracker and ZoneBatch, including
        // late arrivals on opposite sides of a bit-page boundary.
        history.Clear();
        var order=Enumerable.Range(1,85).Except(new[]{63,64}).Concat(new[]{64,63}).ToArray();
        foreach(int n in order)
            if(!history.Record(Sample($"1:7:{n}"),$"行 {n}") || !history.Record(b with{Revision=n},$"段 {n}"))
                throw new Exception("New history identity lost");
        foreach(int n in order.Reverse())
            if(history.Record(b with{Revision=n},$"段 {n}") || history.Record(Sample($"1:7:{n}"),$"行 {n}"))
                throw new Exception("Evicted history replayed");
        if(history.Entries.Count!=40 || !history.Entries.Select(e=>e.Text).SequenceEqual(
            order.TakeLast(20).SelectMany(n=>new[]{$"行 {n}",$"段 {n}"})))
            throw new Exception("History limit or relative order across zones");

        history.Clear(1);
        if(history.Entries.Count!=20 || history.Entries.Any(e=>e.Zone!=10) || history.Record(b,"乙") ||
            !history.Record(Sample("1:7:1"),"重开") || !history.Record(Sample("1:8:1",1,"1:8:story"),"新选区"))
            throw new Exception("Per-zone history clear");
        history.Retire(scope=>scope=="10:3:chat" || scope==a.Scope);
        if(history.Entries.Single().Text!="新选区" || !history.Record(b,"乙") || !history.Record(Sample("1:7:1"),"甲"))
            throw new Exception("Scope retirement must also release evicted identities");
        history.Clear();
        if(history.Entries.Count!=0 || !history.Record(b,"乙") || !history.Record(Sample("0:1:block",1,"0:1:subtitle"),"全窗口"))
            throw new Exception("History reset or whole-window zone");

        history.Clear();
        history.Reserve(a,1);history.Reserve(b,2);history.Reserve(a with{Revision=2},3);
        if(!history.Complete(3,"最新") || history.Record(a,"过期缓存") || !history.Complete(2,"另一选区") ||
            !history.Entries.Select(e=>e.Text).SequenceEqual(new[]{"翻译中…","另一选区","最新"}) ||
            !history.Complete(1,"最早") || history.Complete(1,"重复") || history.Record(a,"最早") ||
            !history.Entries.Select(e=>e.Text).SequenceEqual(new[]{"最早","另一选区","最新"}))
            throw new Exception("Dispatch order must survive reversed replies and frame replay");
        history.Reserve(a,4);history.Reserve(a,5);
        if(history.Complete(4,"旧请求") || history.Entries.Count!=3 || history.Entries[0].Text!="翻译中…" ||
            !history.Complete(5,"重译") || history.Entries[0].Text!="重译")
            throw new Exception("Superseded reservation");
        history.Reserve(a,6);
        if(!history.Complete(6,null) || history.Complete(6,"迟到") || history.Entries.Count!=2)
            throw new Exception("Failed reservation must disappear");

        history.Clear();
        history.Reserve(b,7);
        for(int i=1;i<=21;i++)history.Reserve(a with{Revision=i},100+i);
        if(history.Entries.Count!=21 || history.Complete(101,"已淘汰") || history.Record(a,"已淘汰") ||
            !history.Complete(102,"仍保留") || history.Entries[1].Text!="仍保留")
            throw new Exception("Eviction must revoke only the oldest reservation of that zone");
        history.Clear(1);history.Reserve(a,200);
        if(history.Complete(121,"已清除") || !history.Complete(7,"未清除") || history.Entries.Count!=2)
            throw new Exception("Late reply after zone clear");
        history.Retire(scope=>scope==a.Scope);
        if(history.Complete(200,"已移除") || history.Entries.Single().Text!="未清除")
            throw new Exception("Late reply after retirement");
        history.Reserve(b,201);history.Clear();history.Reserve(b,202);
        if(history.Complete(201,"已清空") || !history.Complete(202,"有效") || history.Entries.Single().Text!="有效")
            throw new Exception("Late reply after full reset");
    }
}

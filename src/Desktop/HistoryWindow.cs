using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace LingoLayer.Desktop;

internal sealed class TranslationHistory
{
    internal sealed class Entry(int zone,Line line,string text)
    {
        internal int Zone {get;}=zone;
        internal string Id {get;}=line.Id;
        internal long Revision {get;}=line.Revision;
        internal string Scope {get;}=line.Scope;
        internal string Source {get;set;}=line.Text;
        internal string Text {get;set;}=text;
        internal long? Pending {get;set;}
    }

    const int Limit=20;
    readonly List<Entry> entries=[];
    internal IReadOnlyList<Entry> Entries=>entries;

    // A frame can contain more rows than the display limit. Remember identities
    // independently of the visible tail, without retaining evicted text or Lines.
    readonly Dictionary<(int Zone,string Scope,string Stream,long Revision,long Page),ulong> seen=[];

    bool Evicted(Entry entry,bool mark=false)
    {
        // Tracker increments the numeric suffix; ZoneBatch increments Revision on
        // a fixed ID. Pack either sequence into bits, leaving gaps for late replies.
        string stream=entry.Id;
        int suffix=stream.LastIndexOf(':')+1;
        long revision=0,index=entry.Revision;
        var number=stream.AsSpan(suffix);
        if(number.Length>0 && (number.Length==1 || number[0]!='0') &&
            long.TryParse(number,NumberStyles.None,CultureInfo.InvariantCulture,out long row))
        {
            stream=stream[..suffix];revision=entry.Revision;index=row;
        }
        var key=(entry.Zone,entry.Scope,stream,revision,index>>6);
        ulong bits=seen.GetValueOrDefault(key),mask=1UL<<(int)(index&63);
        if(mark)seen[key]=bits|mask;
        return (bits&mask)!=0;
    }

    internal bool Record(Line line,string translation)=>!string.IsNullOrWhiteSpace(translation) && Put(line,translation,null);

    internal void Reserve(Line line,long epoch,Prepared? prepared=null)
    {
        // SafeLine contains placeholders. Resolve them at dispatch, before the next
        // frame can replace the source or change the protected values.
        if(prepared!=null && prepared.Id==line.Id && LanguageRouter.Restore(prepared,prepared.Body) is {} source)
            line=line with{Text=source};
        Put(line,"翻译中…",epoch);
    }

    internal bool Complete(long epoch,string? translation)
    {
        // Only a live reservation owns the reply. Replacing its epoch revokes
        // the old request, as do removal, retirement and per-zone eviction.
        int i=entries.FindIndex(e=>e.Pending==epoch);
        if(i<0)return false;
        if(string.IsNullOrWhiteSpace(translation))entries.RemoveAt(i);
        else {entries[i].Pending=null;entries[i].Text=translation;}
        return true;
    }

    bool Put(Line line,string translation,long? pending)
    {
        int first=line.Id.IndexOf(':'),second=line.Id.IndexOf(':',first+1);
        if(first<=0 || second<=first+1 || second==line.Id.Length-1 ||
            !int.TryParse(line.Id.AsSpan(0,first),NumberStyles.None,CultureInfo.InvariantCulture,out int zone))return false;

        int count=0,oldest=-1;
        for(int i=entries.Count-1;i>=0;i--)
        {
            var entry=entries[i];
            if(entry.Zone!=zone)continue;
            if(entry.Id==line.Id && entry.Revision==line.Revision)
            {
                if(pending==null && (entry.Pending!=null || (entry.Text==translation && entry.Source==line.Text)))return false;
                entry.Pending=pending;entry.Source=line.Text;entry.Text=translation;
                return true;
            }
            count++;oldest=i;
        }
        var next=new Entry(zone,line,translation){Pending=pending};
        if(pending==null && Evicted(next))return false;
        if(count==Limit)
        {
            Evicted(entries[oldest],mark:true);
            entries.RemoveAt(oldest);
        }
        entries.Add(next);
        return true;
    }

    internal void Clear(int? zone=null)
    {
        if(zone==null){entries.Clear();seen.Clear();return;}
        entries.RemoveAll(e=>e.Zone==zone);
        foreach(var key in seen.Keys.Where(k=>k.Zone==zone).ToArray())seen.Remove(key);
    }

    internal void Retire(Func<string,bool> retired)
    {
        entries.RemoveAll(e=>retired(e.Scope));
        foreach(var key in seen.Keys.Where(k=>retired(k.Scope)).ToArray())seen.Remove(key);
    }
}

internal sealed class HistoryWindow : FloatingWindow
{
    PresentationStyle? applied;
    readonly RichTextBox text=new(){IsReadOnly=true,IsUndoEnabled=false,AllowDrop=false,IsInactiveSelectionHighlightEnabled=true,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
        BorderThickness=new Thickness(1),BorderBrush=Brushes.Gray,
        Document=new FlowDocument{PagePadding=new Thickness(9,6,9,6)}};
    readonly TextBlock caption=new(){Foreground=Brushes.White,FontWeight=FontWeights.Bold,VerticalAlignment=VerticalAlignment.Center,
        Padding=new Thickness(6,0,2,0),TextTrimming=TextTrimming.CharacterEllipsis};
    readonly DockPanel actions=new(){LastChildFill=false,Margin=new Thickness(2,3,3,3)};
    readonly Paragraph empty=new(new Run("暂无历史译文。每个区域保留最近 20 条记录。"))
        {TextAlignment=TextAlignment.Left,FontSize=14,Margin=new Thickness(0)};
    readonly Dictionary<TranslationHistory.Entry,(Section Block,Run Label,Run Body)> rows=[];
    internal event Action? ClearRequested;

    protected override bool TextAt(object source,Point point)=>text.IsMouseOver || actions.IsMouseOver;

    internal HistoryWindow():base(-2)
    {
        Title="历史译文";
        Resources=new ResourceDictionary{Source=new Uri($"/{typeof(HistoryWindow).Assembly.GetName().Name};component/Classic.xaml",UriKind.Relative)};
        FontFamily=new FontFamily("Tahoma, Microsoft YaHei UI");FontSize=14;
        UseLayoutRounding=true;TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        var panel=new DockPanel();
        Content=ClassicFrame(panel);
        var bar=new DockPanel{Background=(Brush)FindResource("Caption")};
        DockPanel.SetDock(bar,Dock.Top);panel.Children.Add(bar);
        DockPanel.SetDock(actions,Dock.Right);bar.Children.Add(actions);
        caption.Text=Title;bar.Children.Add(caption);
        // The classic template keeps this face color on hover; only its rim changes.
        var close=new Button{Content="×",ToolTip="关闭历史译文",Style=(Style)FindResource("captionButton"),
            Background=Brushes.Firebrick,Foreground=Brushes.White,FontWeight=FontWeights.Bold,FontSize=16,Cursor=Cursors.Hand};
        var clear=new Button{Content="清空上下文…",ToolTip="选择要清空上下文的区域",Style=(Style)FindResource("compact"),
            Height=22,Padding=new Thickness(5,0,5,0),Cursor=Cursors.Hand};
        close.Click+=(_,_)=>Close();clear.Click+=(_,_)=>ClearRequested?.Invoke();
        DockPanel.SetDock(close,Dock.Right);actions.Children.Add(close);
        DockPanel.SetDock(clear,Dock.Right);actions.Children.Add(clear);
        bar.SizeChanged+=(_,e)=>clear.Content=e.NewSize.Width<195?"清空…":"清空上下文…";
        panel.Children.Add(ClassicBody(text));
        empty.FontFamily=FontFamily;
        text.Document.Blocks.Add(empty);
        text.PreviewMouseLeftButtonDown+=(_,_)=>FocusText(text);
        text.Loaded+=(_,_)=>text.ScrollToEnd();

        // Keep position reset first for existing history users.
        var menu=ContextMenu!.Items;
        var reset=menu[2];menu.RemoveAt(2);menu.Insert(0,reset);
        AddAction("跳到最新译文",text.ScrollToEnd);
        AddAction("复制选中文字",()=>CopyText(text.Selection.Text));
        text.ContextMenu=ContextMenu;
    }

    internal void Update(TranslationHistory history,Func<int,string> label,bool locked,PresentationStyle? style=null)
    {
        if(locked && InMenu)ContextMenu!.IsOpen=false;
        SetInput(locked,false);
        caption.Text=locked?Title+"（已锁定）":Title;
        style??=PresentationStyle.HistoryDefault;

        // Keep the same paragraph and selection alive across appends. An absolute
        // scroll offset alone would jump forward when an older row rolls off.
        bool follow=text.Selection.IsEmpty && text.VerticalOffset+text.ViewportHeight>=text.ExtentHeight-1;
        var anchor=follow || !text.IsVisible?null:text.GetPositionFromPoint(new Point(10,2),true);
        var before=anchor?.GetCharacterRect(LogicalDirection.Forward)??Rect.Empty;
        var blocks=text.Document.Blocks;
        bool changed=applied!=style;
        if(changed)
        {
            text.Background=style.Backdrop;
            text.Document.Foreground=new SolidColorBrush(style.Color);
            text.Document.FontFamily=style.Family;
            text.Document.FontSize=style.Size;
            text.Document.TextAlignment=style.Alignment;
            applied=style;
        }
        foreach(var old in rows.Keys.Except(history.Entries).ToArray())
        {
            blocks.Remove(rows[old].Block);rows.Remove(old);changed=true;
        }
        if(history.Entries.Count==0)
        {
            if(!blocks.Contains(empty))blocks.Add(empty);
            return;
        }
        if(blocks.Contains(empty))blocks.Remove(empty);
        foreach(var entry in history.Entries)
        {
            string name=label(entry.Zone);
            if(!rows.TryGetValue(entry,out var row))
            {
                var header=new Run{FontFamily=FontFamily,FontSize=13,FontWeight=FontWeights.Bold};
                var body=new Run();
                var section=new Section{Margin=new Thickness(0,0,0,9)};
                section.Blocks.Add(new Paragraph(header){Margin=new Thickness(0),TextAlignment=TextAlignment.Left});
                section.Blocks.Add(new Paragraph(body){Margin=new Thickness(0)});
                blocks.Add(section);rows.Add(entry,row=(section,header,body));
                changed=true;
            }
            if(row.Label.Text!=name){row.Label.Text=name;changed=true;}
            string display=style.Compose(entry.Source,entry.Text);
            if(row.Body.Text!=display){row.Body.Text=display;changed=true;}
        }
        if(!changed)return;
        if(follow)text.ScrollToEnd();
        else if(anchor!=null && !before.IsEmpty)
        {
            text.UpdateLayout();
            var after=anchor.GetCharacterRect(LogicalDirection.Forward);
            if(!after.IsEmpty)text.ScrollToVerticalOffset(Math.Max(0,text.VerticalOffset+after.Top-before.Top));
        }
    }
}

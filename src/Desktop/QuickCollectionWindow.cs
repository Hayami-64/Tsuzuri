using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace LingoLayer.Desktop;

internal sealed class QuickCollectionWindow : FloatingWindow
{
    PresentationStyle? applied;
    readonly RichTextBox text=new(){IsReadOnly=true,IsUndoEnabled=false,AllowDrop=false,
        IsInactiveSelectionHighlightEnabled=true,
        ToolTip="单击正文后按 Ctrl+C，或右键复制。\n有选区时复制选中文字；无选区时复制连框内全部文字。",
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
        BorderThickness=new Thickness(1),BorderBrush=Brushes.Gray,
        Document=new FlowDocument{PagePadding=new Thickness(10,7,10,7)}};
    readonly TextBlock caption=new(){Foreground=Brushes.White,FontWeight=FontWeights.Bold,VerticalAlignment=VerticalAlignment.Center,
        Padding=new Thickness(6,0,2,0),TextTrimming=TextTrimming.CharacterEllipsis};
    readonly DockPanel actions=new(){LastChildFill=false,Margin=new Thickness(2,3,3,3)};
    readonly Dictionary<long,(Section Block,Run Source,Run Result)> rows=[];

    protected override bool TextAt(object source,Point point)=>text.IsMouseOver || actions.IsMouseOver;

    internal QuickCollectionWindow(Action<string>? copyText=null):base(-3)
    {
        Title="连框译文　Alt+左键关闭";
        Resources=new ResourceDictionary{Source=new Uri($"/{typeof(QuickCollectionWindow).Assembly.GetName().Name};component/Classic.xaml",UriKind.Relative)};
        FontFamily=new FontFamily("Tahoma, Microsoft YaHei UI");FontSize=14;
        UseLayoutRounding=true;TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        var panel=new DockPanel();
        Content=ClassicFrame(panel);
        var bar=new DockPanel{Background=(Brush)FindResource("Caption")};
        DockPanel.SetDock(bar,Dock.Top);panel.Children.Add(bar);
        DockPanel.SetDock(actions,Dock.Right);bar.Children.Add(actions);
        caption.Text=Title;bar.Children.Add(caption);
        panel.Children.Add(ClassicBody(text));

        var close=new Button{Content="× 关闭",Focusable=false,Cursor=Cursors.Hand,Margin=new Thickness(2,0,0,0),
            Padding=new Thickness(7,2,7,2),Background=Brushes.Firebrick,Foreground=Brushes.White,FontWeight=FontWeights.Bold};
        close.Click+=(_,_)=>Close();
        DockPanel.SetDock(close,Dock.Right);actions.Children.Add(close);
        var writeCopy=copyText??CopyText;
        void Copy()
        {
            if(text.Document.Blocks.Count==0)return;
            writeCopy(text.Selection.IsEmpty?new TextRange(text.Document.ContentStart,text.Document.ContentEnd).Text:text.Selection.Text);
        }
        var menuCopy=new MenuItem{Header="复制全部文字",InputGestureText="Ctrl+C"};
        menuCopy.Click+=(_,_)=>Copy();
        ContextMenu!.Items.Insert(0,menuCopy);
        text.ContextMenu=ContextMenu;
        text.SelectionChanged+=(_,_)=>menuCopy.Header=text.Selection.IsEmpty?"复制全部文字":"复制选中文字";
        text.Loaded+=(_,_)=>text.ScrollToEnd();

        // Like history, take focus only on a deliberate click in the text.
        text.PreviewMouseLeftButtonDown+=(_,e)=>{if(!OnScroll(e.OriginalSource))FocusText(text);};
        text.InputBindings.Add(new KeyBinding(ApplicationCommands.Copy,Key.C,ModifierKeys.Control));
        // Override the editor's selection-only copy, including when the selection is empty.
        CommandManager.AddPreviewCanExecuteHandler(text,(_,e)=>{
            if(e.Command!=ApplicationCommands.Copy)return;
            e.CanExecute=text.Document.Blocks.Count!=0;e.Handled=true;
        });
        CommandManager.AddPreviewExecutedHandler(text,(_,e)=>{
            if(e.Command!=ApplicationCommands.Copy)return;
            Copy();e.Handled=true;
        });
    }

    internal void Update(IReadOnlyList<QuickEntry> entries,PresentationStyle style)
    {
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
        // Evict first so the remaining sections (including selections) stay attached.
        foreach(var id in rows.Keys.Except(entries.Select(e=>e.Id)).ToArray())
        {
            blocks.Remove(rows[id].Block);rows.Remove(id);changed=true;
        }
        var next=blocks.FirstBlock;
        var seen=new HashSet<long>();
        foreach(var entry in entries)
        {
            if(!seen.Add(entry.Id))continue;
            if(!rows.TryGetValue(entry.Id,out var row))
            {
                var number=new Run($"第 {entry.Id} 框"){FontFamily=FontFamily,FontSize=14,FontWeight=FontWeights.Bold};
                var source=new Run();var result=new Run();
                var body=new Paragraph(source){Margin=new Thickness(0)};
                body.Inlines.Add(result);
                var section=new Section{Margin=new Thickness(0,0,0,12)};
                section.Blocks.Add(new Paragraph(number){Margin=new Thickness(0),TextAlignment=TextAlignment.Left});
                section.Blocks.Add(body);
                rows.Add(entry.Id,row=(section,source,result));
            }
            // Replies mutate existing entries. Only move a paragraph if the input order changed.
            if(row.Block==next)next=next.NextBlock;
            else
            {
                if(row.Block.Parent!=null)blocks.Remove(row.Block);
                if(next==null)blocks.Add(row.Block);else blocks.InsertBefore(next,row.Block);
                changed=true;
            }
            // Status is not a translation: even source-only mode must show failures and progress.
            bool hasSource=!string.IsNullOrWhiteSpace(entry.Source);
            string original=style.Original && hasSource?Tracker.DisplayText(entry.Source):"";
            string output;
            if(entry.Translation is {} translation)
            {
                if(!hasSource && style.Original)original="未识别到原文";
                output=style.Translation?Tracker.DisplayText(translation):"";
                if(output==original)output="";
            }
            else
            {
                if(!hasSource && entry.Error!=null)original="未识别到原文";
                output=entry.Error??(hasSource?"翻译中…":"正在识别…");
            }
            if(original.Length!=0 && output.Length!=0)output="\n"+output;
            if(row.Source.Text!=original){row.Source.Text=original;changed=true;}
            if(row.Result.Text!=output){row.Result.Text=output;changed=true;}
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

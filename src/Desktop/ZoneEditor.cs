using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace LingoLayer.Desktop;

// The two views have different bounds, but all edits use the same normalized coordinates.
internal sealed class ZoneEditor
{
    readonly Canvas view;
    readonly Func<Rect> bounds;
    readonly Func<IReadOnlyList<OcrZone>> zones;
    readonly Func<int> selected;
    readonly Action<int> select,delete;
    readonly Action<int?,ScanArea> commit;
    readonly Action changed,exit;
    internal static readonly Brush HitArea=new SolidColorBrush(Color.FromArgb(1,0,0,0));
    static readonly FontFamily LabelFont=new("Tahoma, Microsoft YaHei UI");
    readonly Dictionary<int,TextBlock> labels=[];
    readonly Rectangle draft=new(){Stroke=Brushes.Aquamarine,StrokeThickness=2,Fill=HitArea,IsHitTestVisible=false};
    [Flags] internal enum Edge { Move=0,Left=1,Right=2,Top=4,Bottom=8 }
    record Drag(Point Origin,Rect Bounds,OcrZone? Zone,Edge Edge);
    Drag? drag;
    int? replace;
    public bool Drawing {get;private set;}
    public bool Busy=>Drawing || drag!=null;
    public ZoneEditor(Canvas view,Func<Rect> bounds,Func<IReadOnlyList<OcrZone>> zones,Func<int> selected,
        Action<int> select,Action<int> delete,Action<int?,ScanArea> commit,Action changed,Action exit,Action<int>? rename=null)
    {
        this.view=view;this.bounds=bounds;this.zones=zones;this.selected=selected;this.select=select;
        this.delete=delete;this.commit=commit;this.changed=changed;this.exit=exit;
        view.Focusable=true;view.FocusVisualStyle=null;
        view.SizeChanged+=(_,_)=>{if(drag!=null)Cancel();else Draw();};
        view.MouseLeftButtonDown+=Down;view.MouseMove+=Move;view.MouseLeftButtonUp+=Up;
        view.LostMouseCapture+=(_,_)=>{if(drag!=null)Cancel();};
        view.MouseRightButtonUp+=(_,e)=>{
            e.Handled=true;
            if(Busy){Cancel();return;}
            if(bounds().IsEmpty || Hit(e.GetPosition(view)).Zone is not {} z){exit();return;}
            view.Focus();select(z.Id);
            var menu=new ContextMenu{PlacementTarget=view};
            void Add(string title,Action action)
            {
                var item=new MenuItem{Header=title};item.Click+=(_,_)=>action();menu.Items.Add(item);
            }
            if(rename!=null)Add("重命名选区…",()=>rename(z.Id));
            Add("重画",()=>Begin(z.Id));
            Add("删除选区",()=>delete(z.Id));
            menu.IsOpen=true;
        };
        view.PreviewKeyDown+=(_,e)=>e.Handled=(e.IsRepeat && e.Key==Key.Delete) || KeyPress(e.Key,Keyboard.Modifiers);
    }
    public void Begin(int? id=null)
    {
        Cancel();replace=id;Drawing=true;view.Cursor=Cursors.Cross;view.Focus();Draw();changed();
    }
    public void Cancel()
    {
        drag=null;replace=null;Drawing=false;view.ReleaseMouseCapture();view.Cursor=Cursors.Arrow;Draw();changed();
    }
    static Rect Project(ScanArea a,Rect b)=>new(b.X+a.Left*b.Width,b.Y+a.Top*b.Height,(a.Right-a.Left)*b.Width,(a.Bottom-a.Top)*b.Height);
    static void Position(FrameworkElement box,Rect r)
    {
        Canvas.SetLeft(box,r.X);Canvas.SetTop(box,r.Y);box.Width=r.Width;box.Height=r.Height;
    }
    static void PositionLabel(TextBlock label,Rect r,Rect b)
    {
        // Keep the text outside the OCR area unless the frame touches the top edge.
        var size=label.DesiredSize;
        Canvas.SetLeft(label,Math.Max(b.Left,Math.Min(r.Left,b.Right-size.Width)));
        Canvas.SetTop(label,r.Top-size.Height>=b.Top?r.Top-size.Height:r.Top);
    }
    public void Draw()
    {
        if(drag!=null)return;
        view.Children.Clear();labels.Clear();var b=bounds();if(b.IsEmpty || b.Width<1 || b.Height<1)return;
        foreach(var zone in zones().OrderBy(z=>z.Id==selected()))
        {
            var r=Project(zone.Area,b);bool active=zone.Id==selected();
            var ink=active?Brushes.Aquamarine:Brushes.LightSkyBlue;
            var rect=new Rectangle{Stroke=ink,StrokeThickness=active?2:1,Fill=HitArea,IsHitTestVisible=false,Tag=zone.Id};
            Position(rect,r);view.Children.Add(rect);
            var label=new TextBlock{Text=zone.ShortLabel,FontFamily=LabelFont,FontSize=12,Padding=new Thickness(4,1,4,1),
                Background=active?Brushes.Navy:Brushes.DarkSlateGray,Foreground=Brushes.White,IsHitTestVisible=false,
                MaxWidth=Math.Min(200,b.Width),TextTrimming=TextTrimming.CharacterEllipsis};
            labels[zone.Id]=label;view.Children.Add(label);
            label.Measure(b.Size);PositionLabel(label,r,b);
        }
    }
    internal static Edge EdgeAt(Rect r,Point p)
    {
        double h=Math.Min(6,r.Width*.25),v=Math.Min(6,r.Height*.25);
        var x=p.X<=r.Left+h?Edge.Left:p.X>=r.Right-h?Edge.Right:Edge.Move;
        var y=p.Y<=r.Top+v?Edge.Top:p.Y>=r.Bottom-v?Edge.Bottom:Edge.Move;
        return x|y;
    }
    internal static Cursor Pointer(Edge edge)=>edge switch{
        Edge.Move=>Cursors.SizeAll,Edge.Left or Edge.Right=>Cursors.SizeWE,Edge.Top or Edge.Bottom=>Cursors.SizeNS,
        (Edge.Top|Edge.Left) or (Edge.Bottom|Edge.Right)=>Cursors.SizeNWSE,_=>Cursors.SizeNESW};
    (OcrZone? Zone,Edge Edge) Hit(Point p,bool forceNew=false)
    {
        if(!Drawing && !forceNew)
        {
            var b=bounds();
            foreach(var z in zones().Reverse().OrderByDescending(z=>z.Id==selected()))
            {
                var r=Project(z.Area,b);var hit=r;hit.Inflate(5,5);
                if(hit.Contains(p))return (z,EdgeAt(r,p));
                if(labels.TryGetValue(z.Id,out var label) &&
                    new Rect(new Point(Canvas.GetLeft(label),Canvas.GetTop(label)),label.DesiredSize).Contains(p))return (z,Edge.Move);
            }
        }
        return (null,Edge.Move);
    }
    void Down(object sender,MouseButtonEventArgs e)
    {
        var p=e.GetPosition(view);var b=bounds();if(b.IsEmpty || drag!=null)return;
        var (zone,edge)=Hit(p,Keyboard.Modifiers==ModifierKeys.Shift);if(zone==null && !b.Contains(p))return;
        view.Focus();if(!view.CaptureMouse())return;
        e.Handled=true;drag=new(p,b,zone,edge);
        if(zone!=null)
        {
            select(zone.Id);
            foreach(Rectangle rect in view.Children.OfType<Rectangle>())if(Equals(rect.Tag,zone.Id))rect.Visibility=Visibility.Hidden;
        }
        Position(draft,zone==null?new Rect(p,p):Project(zone.Area,b));view.Children.Add(draft);
    }
    internal static ScanArea Adjust(ScanArea a,Edge edge,Vector delta,Size size,double minWidth=10,double minHeight=8)
    {
        double dx=delta.X/size.Width,dy=delta.Y/size.Height;
        if(edge==Edge.Move)
        {
            dx=Math.Clamp(dx,-a.Left,1-a.Right);dy=Math.Clamp(dy,-a.Top,1-a.Bottom);
            return new(a.Left+dx,a.Top+dy,Math.Min(1,a.Right+dx),Math.Min(1,a.Bottom+dy));
        }
        double w=Math.Min(minWidth/size.Width,a.Right-a.Left),h=Math.Min(minHeight/size.Height,a.Bottom-a.Top);
        return new(edge.HasFlag(Edge.Left)?Math.Clamp(a.Left+dx,0,Math.Max(0,a.Right-w)):a.Left,
            edge.HasFlag(Edge.Top)?Math.Clamp(a.Top+dy,0,Math.Max(0,a.Bottom-h)):a.Top,
            edge.HasFlag(Edge.Right)?Math.Clamp(a.Right+dx,Math.Min(1,a.Left+w),1):a.Right,
            edge.HasFlag(Edge.Bottom)?Math.Clamp(a.Bottom+dy,Math.Min(1,a.Top+h),1):a.Bottom);
    }
    static ScanArea Area(Drag d,Point p)
    {
        var b=d.Bounds;
        if(d.Zone!=null)return Adjust(d.Zone.Area,d.Edge,p-d.Origin,b.Size);
        var r=Rect.Intersect(new Rect(d.Origin,p),b);
        return new((r.Left-b.Left)/b.Width,(r.Top-b.Top)/b.Height,Math.Min(1,(r.Right-b.Left)/b.Width),Math.Min(1,(r.Bottom-b.Top)/b.Height));
    }
    void Move(object sender,MouseEventArgs e)
    {
        var p=e.GetPosition(view);
        if(drag is {} d)
        {
            var r=Project(Area(d,p),d.Bounds);Position(draft,r);
            if(d.Zone!=null && labels.TryGetValue(d.Zone.Id,out var label))PositionLabel(label,r,d.Bounds);
            return;
        }
        if(bounds().IsEmpty)return;
        var (z,edge)=Hit(p,Keyboard.Modifiers==ModifierKeys.Shift);
        view.Cursor=z==null?Cursors.Cross:Pointer(edge);
    }
    void Up(object sender,MouseButtonEventArgs e)
    {
        if(drag is not {} d)return;
        var a=Area(d,e.GetPosition(view));var r=Project(a,d.Bounds);int? id=d.Zone?.Id??replace;
        drag=null;view.ReleaseMouseCapture();e.Handled=true;
        if(d.Zone==null && (r.Width<10 || r.Height<8)){Draw();return;}
        Cancel();if(d.Zone?.Area!=a)commit(id,a);
    }
    internal bool KeyPress(Key key,ModifierKeys mods)
    {
        if(key==Key.Escape){if(Busy)Cancel();else exit();return true;}
        if(drag!=null || (mods&~ModifierKeys.Shift)!=0)return false;
        if(key==Key.N){Begin();return true;}
        var list=zones();if(list.Count==0)return false;
        var z=list.FirstOrDefault(q=>q.Id==selected());if(z==null)return false;
        if(key==Key.D){Begin(z.Id);return true;}
        if(Drawing)return false;
        if(key==Key.Delete){delete(z.Id);return true;}
        if(key==Key.Tab){int i=list.ToList().IndexOf(z);select(list[(i+(mods==ModifierKeys.Shift?-1:1)+list.Count)%list.Count].Id);return true;}
        Vector v=key switch{Key.Left=>new(-1,0),Key.Right=>new(1,0),Key.Up=>new(0,-1),Key.Down=>new(0,1),_=>default};
        if(v.LengthSquared==0 || bounds().IsEmpty)return false;
        var edge=mods==ModifierKeys.Shift?Edge.Right|Edge.Bottom:Edge.Move;
        var area=Adjust(z.Area,edge,v,bounds().Size);if(area!=z.Area)commit(z.Id,area);return true;
    }
}

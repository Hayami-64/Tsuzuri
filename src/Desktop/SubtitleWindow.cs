using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Input;

namespace LingoLayer.Desktop;

internal sealed record SubtitleLayout(string Mode,int Breaks,int Lines,double Width,double Height,double Dpi,int Size,double EffectiveSize,bool Streaming,int Pages);

internal sealed class SubtitleWindow : FloatingWindow
{
    readonly SubtitleSurface surface=new();
    long? emptySince;
    bool showingLiveText,dismissPending;
    (string Id,long Revision)[]? rows;
    internal const int GapMs=750;
    internal SubtitleLayout? Layout=>surface.Layout;
    internal int Page=>surface.Page;
    internal Action? Painted {set=>surface.Painted=value;}
    internal Action<SubtitleLayout>? Report {set=>surface.Report=value;}
    protected override bool TextAt(object source,Point point)=>ReferenceEquals(source,surface) && surface.TextHit(point);
    public SubtitleWindow(int index=0):base(index)
    {
        Content=surface;surface.Focusable=true;
        surface.MouseLeftButtonDown+=(_,e)=>{
            if(!surface.BeginSelection(e.GetPosition(surface)))return;
            FocusText(surface);
            surface.CaptureMouse();e.Handled=true;
        };
        surface.MouseMove+=(_,e)=>{
            if(surface.IsMouseCaptured && e.LeftButton==MouseButtonState.Pressed)surface.DragSelection(e.GetPosition(surface));
        };
        surface.MouseLeftButtonUp+=(_,e)=>{
            if(!surface.IsMouseCaptured)return;
            surface.DragSelection(e.GetPosition(surface));surface.ReleaseMouseCapture();e.Handled=true;
        };
        AddAction("复制选中文字",()=>CopyText(surface.SelectedText));
        AddAction("复制全部文字",()=>CopyText(surface.Text));
        PreviewKeyDown+=(_,e)=>{
            if((Keyboard.Modifiers&ModifierKeys.Control)!=0 && e.Key==Key.C)
            {CopyText(surface.SelectedText);e.Handled=true;}
            else if((Keyboard.Modifiers&ModifierKeys.Control)!=0 && e.Key==Key.A)
            {surface.SelectAll();e.Handled=true;}
        };
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)Reset();};
        LostMouseCapture+=(_,_)=>FinishDismiss();
        ContextMenu!.Closed+=(_,_)=>FinishDismiss();
        MouseEnter+=(_,_)=>surface.InvalidateVisual();
        MouseLeave+=(_,_)=>surface.InvalidateVisual();
        MouseWheel+=(_,e)=>{
            if(Interactive && e.Delta!=0 && Layout?.Pages>1)
            {
                surface.Turn(e.Delta>0?-1:1,Environment.TickCount64);
                e.Handled=true;
            }
        };
    }
    void Reset()
    {
        emptySince=null;showingLiveText=false;rows=null;surface.Clear();dismissPending=false;
    }
    internal void FinishDismiss()
    {
        if(dismissPending && IsVisible && !InMenu && !IsMouseCaptureWithin && OwnedWindows.Count==0)Hide();
    }
    internal void Dismiss()
    {
        // A settings dialog, menu or drag may need its owner longer than the text.
        if(!IsVisible)return;
        Reset();dismissPending=true;
        FinishDismiss();
    }
    public void Update(string text,PresentationStyle style,bool editing,bool streaming=false)=>UpdateAt(text,style,editing,Environment.TickCount64,streaming);
    internal void UpdateAt(string text,PresentationStyle style,bool editing,long now,bool streaming=false,(string Id,long Revision)[]? source=null)
    {
        // A missing frame has no identity. A different identified sentence waiting
        // for its first translation must not inherit the gap, even if the text matches.
        bool sameRows=rows!=null && source!=null && rows.AsSpan().SequenceEqual(source);
        if(!editing && string.IsNullOrWhiteSpace(text))
        {
            if(!IsVisible)return;
            if(showingLiveText && (source is not {Length:>0} || sameRows) && now-(emptySince??=now)<GapMs)return;
            Dismiss();
            return;
        }
        if(!sameRows && (rows!=null || source!=null))surface.Clear();
        rows=source;dismissPending=false;
        emptySince=null;showingLiveText=!editing;
        SetInput(style.PassThrough,editing);
        surface.Update(text,style,editing,streaming,now,sameRows);
        if(!IsVisible)Show();
    }

    internal sealed class SubtitleSurface : FrameworkElement
    {
        const int RotationMs=4500;
        (string Text,PresentationStyle Style,bool Editing,bool Streaming) state=("",new(),false,false);
        public SubtitleLayout? Layout {get;private set;}
        public Action<SubtitleLayout>? Report;
        public Action? Painted;
        public int Page {get;private set;}
        long turnAt;
        string normalized="";
        int anchor,caret;
        Rect body;
        readonly List<TextBlockLayout> visible=[];
        sealed record TextBlockLayout(FormattedText Text,int Offset,string Paragraph,Point Origin);
        internal string Text=>state.Text;
        internal string SelectedText=>normalized[Math.Min(anchor,caret)..Math.Max(anchor,caret)];
        internal void SelectAll(){anchor=0;caret=normalized.Length;InvalidateVisual();}
        internal bool TextHit(Point p)=>!body.IsEmpty && body.Contains(p) && visible.Count!=0;
        internal bool BeginSelection(Point p)
        {
            if(!TextHit(p))return false;
            anchor=caret=CharacterAt(p);InvalidateVisual();return true;
        }
        internal void DragSelection(Point p)
        {
            if(visible.Count==0)return;
            caret=CharacterAt(p);InvalidateVisual();
        }
        static double Distance(Rect r,Point p)
        {
            double dx=Math.Max(0,Math.Max(r.Left-p.X,p.X-r.Right));
            double dy=Math.Max(0,Math.Max(r.Top-p.Y,p.Y-r.Bottom));
            return dx*dx+dy*dy*16;
        }
        static double DistanceToInk(Geometry? geometry,Point p)
        {
            if(geometry==null || geometry.IsEmpty())return double.PositiveInfinity;
            if(geometry.FillContains(p))return 0;
            // A selection across wrapped lines or mixed-direction runs is not
            // one rectangle. Compare its individual edges rather than its bounds.
            double best=double.PositiveInfinity;
            foreach(var figure in geometry.GetFlattenedPathGeometry().Figures)
            {
                var previous=figure.StartPoint;
                void EdgeTo(Point next)
                {
                    best=Math.Min(best,Distance(new Rect(previous,next),p));previous=next;
                }
                foreach(var segment in figure.Segments)
                {
                    if(segment is PolyLineSegment poly)foreach(var point in poly.Points)EdgeTo(point);
                    else if(segment is LineSegment line)EdgeTo(line.Point);
                }
                if(figure.IsClosed)EdgeTo(figure.StartPoint);
            }
            return best;
        }
        int CharacterAt(Point p)
        {
            p=new Point(Math.Clamp(p.X,body.Left,body.Right),Math.Clamp(p.Y,body.Top,Math.Max(body.Top,body.Bottom-.1)));
            var block=visible.MinBy(b=>Distance(new Rect(b.Origin.X,b.Origin.Y,body.Width,b.Text.Height),p))!;
            int[] offsets=[..StringInfo.ParseCombiningCharacters(block.Paragraph),block.Paragraph.Length];
            Geometry? Range(int a,int b)=>block.Text.BuildHighlightGeometry(block.Origin,offsets[a],offsets[b]-offsets[a]);
            Rect Bounds(int a,int b)=>Range(a,b)?.Bounds??Rect.Empty;
            int lo=0,hi=offsets.Length-1;
            while(hi-lo>1)
            {
                int mid=(lo+hi)/2;
                if(DistanceToInk(Range(lo,mid),p)<=DistanceToInk(Range(mid,hi),p))hi=mid;
                else lo=mid;
            }
            var bounds=Bounds(lo,hi);
            bool second=!bounds.IsEmpty && p.X>=bounds.X+bounds.Width/2;
            // In a RTL run the leading edge lies on the right. Neighbour geometry
            // distinguishes mixed-direction runs without reshaping the text.
            bool rtl=Direction(block.Paragraph)==FlowDirection.RightToLeft;
            if(hi<offsets.Length-1 && Bounds(hi,hi+1) is {IsEmpty:false} next && Math.Abs(next.Y-bounds.Y)<1)
                rtl=next.X<bounds.X;
            else if(lo>0 && Bounds(lo-1,lo) is {IsEmpty:false} prev && Math.Abs(prev.Y-bounds.Y)<1)
                rtl=bounds.X<prev.X;
            return block.Offset+offsets[second!=rtl?hi:lo];
        }
        bool manual;
        public void Clear()
        {
            if(state.Text.Length==0 && !state.Editing)return;
            anchor=caret=0;normalized="";visible.Clear();body=Rect.Empty;
            state=("",new(),false,false);Page=0;Layout=null;manual=false;turnAt=0;InvalidateVisual();
        }
        public void Turn(int step,long now,bool byWheel=true)
        {
            if(Layout is not {Pages:>1} layout)return;
            Page=(Page+step+layout.Pages)%layout.Pages;
            manual=byWheel;turnAt=now+RotationMs;InvalidateVisual();
        }
        public void Update(string text,PresentationStyle style,bool editing,bool streaming,long now,bool sameRows=false)
        {
            var next=(text,style,editing,streaming);
            // A preview can grow in the middle of a bilingual/multi-row block,
            // and the final response can replace punctuation or placeholders.
            bool continuation=sameRows || text==state.Text ||
                ((state.Streaming || streaming) && text.StartsWith(state.Text,StringComparison.Ordinal));
            if(!continuation || state.Text.Length==0)
            {
                Page=0;manual=false;Layout=null;turnAt=now+RotationMs;
            }
            else if((state.Streaming && !streaming) || editing ||
                (!style.PassThrough && (IsMouseOver || manual && streaming)) || Layout is not {Pages:>1})
                turnAt=now+RotationMs;
            else if(now>=turnAt)Turn(1,now,byWheel:false);
            if(state==next)return;
            if(text!=state.Text)
            {
                var updated=text.ReplaceLineEndings("\n").TrimEnd();
                if(!updated.StartsWith(normalized,StringComparison.Ordinal))anchor=caret=0;
                normalized=updated;visible.Clear();body=Rect.Empty;
            }
            state=next;InvalidateVisual();
        }
        static FlowDirection Direction(string paragraph)
        {
            foreach(char c in paragraph)
                if(char.IsLetter(c))return c is >= '\u0590' and <= '\u08ff' or >= '\ufb1d' and <= '\ufdff' or >= '\ufe70' and <= '\ufefc'
                    ?FlowDirection.RightToLeft:FlowDirection.LeftToRight;
            return FlowDirection.LeftToRight;
        }
        protected override void OnDpiChanged(DpiScale oldDpi,DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi,newDpi);
            InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            visible.Clear();body=Rect.Empty;
            double w=ActualWidth,h=ActualHeight;
            if(w<=12 || h<=12 || (!state.Editing && state.Text.Length==0)){Layout=null;return;}
            var style=state.Style;
            dc.DrawRectangle(style.Backdrop,null,new Rect(RenderSize));
            if(state.Editing || IsMouseOver)
                dc.DrawRectangle(ZoneEditor.HitArea,new Pen(Brushes.LightSkyBlue,1),new Rect(.5,.5,w-1,h-1));
            if(string.IsNullOrWhiteSpace(state.Text)){Layout=null;return;}

            // Keep the same body and baseline from the first chunk onwards. The
            // gutter never borrows body width when a page count gains a digit.
            double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double gutter=Math.Min(44,w/3),width=Math.Max(1,w-gutter-14),height=h-10;
            double size=Math.Min(style.Size,Math.Min(height/1.4,width/1.3));
            double pitch=size*1.4;
            var ink=new SolidColorBrush(style.Color);
            var face=new Typeface(style.Family,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
            var culture=CultureInfo.GetCultureInfo("zh-CN");
            int perPage=Math.Max(1,(int)Math.Floor(height/pitch+1e-6));
            int lines=0;
            var blocks=new List<(FormattedText Text,int Start,int End,int Offset,string Paragraph)>();
            int offset=0;
            foreach(string paragraph in normalized.Split('\n'))
            {
                if(paragraph.Length==0){lines++;offset++;continue;}
                var text=new FormattedText(paragraph,culture,Direction(paragraph),face,size,ink,dpi)
                    {MaxTextWidth=width,LineHeight=pitch,TextAlignment=style.Alignment,Trimming=TextTrimming.None};
                int start=lines;
                lines+=Math.Max(1,(int)Math.Round(text.Height/pitch));
                blocks.Add((text,start,lines,offset,paragraph));offset+=paragraph.Length+1;
            }
            int pages=(lines+perPage-1)/perPage;
            Page=Math.Min(Page,pages-1);
            string mode=style.Original?style.Translation?"both":"original":"translation";
            var layout=new SubtitleLayout(mode,state.Text.Count(c=>c=='\n'),lines,width,height,dpi*96,style.Size,size,state.Streaming,pages);
            if(layout!=Layout){Layout=layout;Report?.Invoke(layout);}

            var outline=new Pen(new SolidColorBrush(style.Stroke),Math.Max(1,size*.14)){LineJoin=PenLineJoin.Round};
            int first=Page*perPage;
            body=new Rect(0,5,w-gutter,perPage*pitch);
            dc.PushClip(new RectangleGeometry(body));
            foreach(var (text,start,end,index,paragraph) in blocks)
            {
                if(end<=first || start>=first+perPage)continue;
                var origin=new Point(7,5+(start-first)*pitch);
                visible.Add(new(text,index,paragraph,origin));
                int low=Math.Max(index,Math.Min(anchor,caret)),high=Math.Min(index+paragraph.Length,Math.Max(anchor,caret));
                if(high>low && text.BuildHighlightGeometry(origin,low-index,high-low) is {} highlight)
                    dc.DrawGeometry(Brushes.RoyalBlue,null,highlight);
                var glyphs=text.BuildGeometry(origin);
                dc.DrawGeometry(null,outline,glyphs);
                dc.DrawGeometry(ink,null,glyphs);
                if(!state.Editing && style.Translation && !style.Original && Page==0 && pages==1)Painted?.Invoke();
            }
            dc.Pop();
            if(pages>1)
            {
                var label=new FormattedText($"{Page+1}/{pages}",culture,FlowDirection.LeftToRight,face,11,ink,dpi);
                var number=label.BuildGeometry(new Point());
                var bounds=number.Bounds;
                if(bounds.IsEmpty)return;
                double scale=Math.Min(1,Math.Min((gutter-4)/bounds.Width,(h-6)/bounds.Height));
                dc.PushTransform(new MatrixTransform(scale,0,0,scale,w-2-scale*bounds.Right,h-3-scale*bounds.Bottom));
                dc.DrawGeometry(null,new Pen(outline.Brush,2){LineJoin=PenLineJoin.Round},number);dc.DrawGeometry(ink,null,number);
                dc.Pop();
            }
        }
    }
}

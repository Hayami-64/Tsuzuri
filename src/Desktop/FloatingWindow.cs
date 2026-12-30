using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace LingoLayer.Desktop;

// All bounds are physical desktop pixels. They never use the target HWND or OCR rectangle.
internal sealed record WindowPlacement(int X,int Y,int Width,int Height)
{
    [DllImport("user32")] static extern nint MonitorFromRect(ref Native.Bounds rect,uint flags);
    [DllImport("user32")] static extern bool GetWindowRect(nint hwnd,out Native.Bounds bounds);
    internal static WindowPlacement? Read(nint handle)=>GetWindowRect(handle,out var r)
        ?new(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top):null;
    public bool Reachable()
    {
        if(Width<80 || Height<32 || Width>65536 || Height>65536 || X is < -100000 or >100000 || Y is < -100000 or >100000)return false;
        var rect=new Native.Bounds{Left=X+24,Top=Y+12,Right=X+Width-24,Bottom=Y+Height-12};
        return MonitorFromRect(ref rect,0)!=0;
    }
}
internal sealed record WindowOptions(WindowPlacement? Bounds=null);

internal abstract class FloatingWindow : Window
{
    [DllImport("user32")] static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("user32")] static extern uint GetDpiForSystem();
    readonly int slot;
    readonly nint handle;
    WindowPlacement? dragBounds;
    DpiScale dragDpi;
    System.Drawing.Point start,lastPointer;
    internal Func<System.Drawing.Point?> Pointer {get;set;}=()=>GetCursorPos(out var p)?p:null;
    ZoneEditor.Edge edge;
    bool interactive=true,first=true,textFocus,altClick;
    internal bool HasTextFocus=>InMenu || textFocus && Native.GetForegroundWindow()==handle;
    protected virtual bool TextAt(object source,Point point)=>false;
    protected void FocusText(IInputElement input)
    {
        textFocus=true;ApplyInput();
        if(!IsActive)Activate();
        Keyboard.Focus(input);
    }
    protected static void CopyText(string text)
    {
        if(text.Length!=0)try {Clipboard.SetText(text);}catch(ExternalException) { }
    }
    internal WindowPlacement? SavedBounds {get;set;}
    internal PresentationStyle? TemporaryStyle {get;set;}
    internal event Action<WindowPlacement>? Placed;
    internal event Action? Configure,UseDefault;
    internal bool InMenu=>ContextMenu?.IsOpen==true;
    internal bool Editing {get;private set;}
    internal bool Interactive=>interactive;
    protected FloatingWindow(int slot)
    {
        this.slot=slot;
        WindowStyle=WindowStyle.None;AllowsTransparency=true;ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=ShowActivated=false;Topmost=true;
        Background=ZoneEditor.HitArea;Width=480;Height=150;
        ContextMenu=new ContextMenu();
        bool temporary=this is SubtitleWindow;
        AddAction(temporary?"临时样式…":"样式设置…",()=>Configure?.Invoke());
        AddAction(temporary?"使用全局样式":"恢复默认样式",()=>UseDefault?.Invoke());
        AddAction("重置位置和大小",ResetPlacement);
        handle=new WindowInteropHelper(this).EnsureHandle();
        Native.SetWindowDisplayAffinity(handle,0x11);
        IsVisibleChanged+=(_,_)=>{
            if(!IsVisible){textFocus=false;return;}
            if(first){first=false;MoveTo(SavedBounds is {} saved && saved.Reachable()?saved:DefaultBounds());}
            ApplyInput();
        };
        Deactivated+=(_,_)=>{textFocus=false;ApplyInput();};
        LostMouseCapture+=(_,_)=>{if(dragBounds!=null){dragBounds=null;Remember();}};
    }
    protected void AddAction(string title,Action click)
    {
        var command=new MenuItem{Header=title};
        command.Click+=(_,_)=>click();ContextMenu.Items.Add(command);
    }
    // Classic raised chrome like the main window, without painting behind the text.
    protected Border ClassicFrame(UIElement content) => new(){SnapsToDevicePixels=true,
        BorderBrush=Brushes.Black,BorderThickness=new Thickness(1),Child=new Border{
            BorderBrush=Brushes.White,BorderThickness=new Thickness(1,1,0,0),Child=new Border{
                BorderBrush=Brushes.Gray,BorderThickness=new Thickness(0,0,1,1),Child=new Border{
                    BorderBrush=(Brush)FindResource("Face"),BorderThickness=new Thickness(4),Child=content}}}};
    // The title bar meets a solid inset around the content; only its center can show the desktop.
    protected Border ClassicBody(UIElement content) => new(){SnapsToDevicePixels=true,
        BorderBrush=(Brush)FindResource("Face"),BorderThickness=new Thickness(4),Child=content};
    protected void ResetPlacement(){MoveTo(DefaultBounds());Remember();}
    WindowPlacement DefaultBounds()
    {
        // WorkArea describes the primary monitor in system DIPs, not the DPI
        // of a floating window that may have been moved to another monitor.
        double scale=GetDpiForSystem()/96d;
        var work=SystemParameters.WorkArea;
        if(slot==-3)
        {
            int width=(int)(Math.Min(work.Width*.46,520)*scale);
            int height=(int)(Math.Min(work.Height*.52,420)*scale);
            return new((int)((work.Left+24)*scale),(int)((work.Top+32)*scale),width,height);
        }
        if(slot==-2)
        {
            int width=(int)(Math.Min(work.Width*.42,430)*scale);
            int height=(int)(Math.Min(work.Height*.46,360)*scale);
            return new((int)((work.Right-24)*scale)-width,(int)((work.Top+92)*scale),width,height);
        }
        int w=(int)(Math.Min(work.Width*.85,slot<0?480:680)*scale);
        int h=(int)(Math.Min(work.Height*.2,slot<0?158:116)*scale);
        int x=(int)((work.Left+work.Width/2)*scale)-w/2;
        int y=slot<0?(int)((work.Top+work.Height/2)*scale)-h/2:
            (int)(work.Bottom*scale)-h-54-(slot%Math.Max(1,(int)((work.Height*scale-64)/(h+12))))*(h+12);
        return new(x,y,w,h);
    }
    internal WindowPlacement BoundsNow()=>WindowPlacement.Read(handle)??DefaultBounds();
    void MoveTo(WindowPlacement r)=>Native.SetWindowPos(handle,0,r.X,r.Y,r.Width,r.Height,0x14);
    void Remember()
    {
        var actual=BoundsNow();
        if(!actual.Reachable()){actual=DefaultBounds();MoveTo(actual);}
        SavedBounds=actual;Placed?.Invoke(actual);
    }
    internal void SetInput(bool passThrough,bool editing)
    {
        Editing=editing;
        bool enabled=editing || !passThrough;
        if(interactive==enabled)return;
        if(IsMouseCaptureWithin)Mouse.Capture(null);
        interactive=enabled;if(!enabled)textFocus=false;ApplyInput();
    }
    void ApplyInput()
    {
        IsHitTestVisible=interactive;
        int style=Native.GetWindowLongW(handle,-20)|0x80;
        style=textFocus?style&~0x08000000:style|0x08000000;
        Native.SetWindowLongW(handle,-20,interactive?style&~0x20:style|0x20);
        Cursor=interactive?Cursors.SizeAll:null;
    }
    protected static bool OnScroll(object source)
    {
        for(var v=source as Visual;v!=null;v=VisualTreeHelper.GetParent(v) as Visual)if(v is ScrollBar)return true;
        return false;
    }
    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        bool canClose=slot==-3 && Keyboard.Modifiers==ModifierKeys.Alt;
        if(!interactive || (!canClose && OnScroll(e.OriginalSource)) || Pointer() is not {} position)return;
        var bounds=BoundsNow();
        var dpi=VisualTreeHelper.GetDpi(this);
        var local=new Point((position.X-bounds.X)/dpi.DpiScaleX,(position.Y-bounds.Y)/dpi.DpiScaleY);
        var hit=ZoneEditor.EdgeAt(new Rect(0,0,bounds.Width/dpi.DpiScaleX,bounds.Height/dpi.DpiScaleY),local);
        if(hit==ZoneEditor.Edge.Move && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && TextAt(e.OriginalSource,local))return;
        if(!CaptureMouse())return;
        start=lastPointer=position;
        dragBounds=bounds;dragDpi=dpi;edge=hit;altClick=canClose;
        e.Handled=true;
    }
    bool WithinClick(System.Drawing.Point p)=>
        Math.Abs(p.X-start.X)<SystemParameters.MinimumHorizontalDragDistance*dragDpi.DpiScaleX &&
        Math.Abs(p.Y-start.Y)<SystemParameters.MinimumVerticalDragDistance*dragDpi.DpiScaleY;
    internal static WindowPlacement Adjust(WindowPlacement r,ZoneEditor.Edge edge,int dx,int dy,int minW,int minH)
    {
        if(edge==ZoneEditor.Edge.Move)return r with{X=r.X+dx,Y=r.Y+dy};
        int left=r.X,right=r.X+r.Width,top=r.Y,bottom=r.Y+r.Height;
        if(edge.HasFlag(ZoneEditor.Edge.Left))left=Math.Min(right-minW,left+dx);
        if(edge.HasFlag(ZoneEditor.Edge.Right))right=Math.Max(left+minW,right+dx);
        if(edge.HasFlag(ZoneEditor.Edge.Top))top=Math.Min(bottom-minH,top+dy);
        if(edge.HasFlag(ZoneEditor.Edge.Bottom))bottom=Math.Max(top+minH,bottom+dy);
        return new(left,top,right-left,bottom-top);
    }
    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if(!interactive)return;
        if(dragBounds==null)
        {
            var point=e.GetPosition(this);
            var hit=ZoneEditor.EdgeAt(new Rect(RenderSize),point);
            Cursor=OnScroll(e.OriginalSource)?Cursors.Arrow:hit==ZoneEditor.Edge.Move && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) &&
                TextAt(e.OriginalSource,point)?Cursors.IBeam:ZoneEditor.Pointer(hit);
            return;
        }
        if(Pointer() is not {} p)return;
        // Once the drag starts, returning to the press point must not close the window.
        if(altClick && WithinClick(p)){e.Handled=true;return;}
        altClick=false;
        var dpi=VisualTreeHelper.GetDpi(this);
        // WPF has already applied the new monitor's suggested rectangle. Do not
        // restore the starting monitor's pixel size on the next mouse move.
        if(!dpi.Equals(dragDpi))
        {
            dragDpi=dpi;dragBounds=BoundsNow();start=lastPointer;
        }
        lastPointer=p;
        MoveTo(Adjust(dragBounds,edge,p.X-start.X,p.Y-start.Y,(int)(120*dpi.DpiScaleX),(int)(48*dpi.DpiScaleY)));
        e.Handled=true;
    }
    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        if(!IsMouseCaptured)return;
        bool close=dragBounds!=null && altClick && Pointer() is {} p && WithinClick(p);
        if(close)dragBounds=null;
        ReleaseMouseCapture();e.Handled=true;
        if(close)Close();
    }
}

using System.Drawing;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace LingoLayer.Desktop;

// Hit testing cannot report MouseLeave for a click-through window. Sample
// physical coordinates only while this particular result is visible.
internal sealed class PointerLeave
{
    readonly DispatcherTimer timer=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(60)};
    readonly QuickResult window;
    bool enabled=true,inside;
    internal bool Active=>timer.IsEnabled;
    internal PointerLeave(QuickResult window)
    {
        this.window=window;
        timer.Tick+=(_,_)=>Check();
        window.IsVisibleChanged+=(_,_)=>Update();
        window.Closed+=(_,_)=>timer.Stop();
        window.ContextMenu.Opened+=(_,_)=>inside=false;
        window.AddHandler(Mouse.LostMouseCaptureEvent,new MouseEventHandler((_,_)=>{
            inside=false;
            if(window.IsVisible)Check();
        }),true);
    }
    internal void Enable(bool value)
    {
        if(enabled==value)return;
        enabled=value;Update();
    }
    void Update()
    {
        inside=false;
        timer.IsEnabled=enabled && window.IsVisible;
    }
    internal bool Busy=>window.Editing || window.InMenu || Mouse.Captured!=null ||
        ComponentDispatcher.IsThreadModal || window.OwnedWindows.Cast<System.Windows.Window>().Any(w=>w.IsVisible);
    internal void Check()
    {
        if(!Active)return;
        if(Busy){inside=false;return;}
        if(window.Pointer() is not {} point)return;
        if(Observe(window.BoundsNow(),point))window.Close();
    }
    // Re-arm only after an actual entry. Opening a menu or finishing a drag
    // or text selection outside the frame is not an instruction to dismiss.
    internal bool Observe(WindowPlacement bounds,Point point)
    {
        bool wasInside=inside;
        inside=point.X>=bounds.X && point.X<bounds.X+bounds.Width &&
               point.Y>=bounds.Y && point.Y<bounds.Y+bounds.Height;
        return wasInside && !inside;
    }
}

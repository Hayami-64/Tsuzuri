using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace LingoLayer.Desktop;

public partial class MainWindow
{
    [DllImport("user32")] static extern bool SetForegroundWindow(nint hwnd);
    Window? desktopWindow;
    void UpdateFrameInput()
    {
        if(desktopWindow is not {Content:Canvas canvas} window)return;
        // Drawing temporarily takes input without changing the saved lock state.
        bool drawing=zones.Count==0 || desktopEditor?.Drawing==true;
        canvas.Background=drawing?ZoneEditor.HitArea:Brushes.Transparent;
        var handle=new WindowInteropHelper(window).Handle;
        if(handle==0)return;
        const int GwlExStyle=-20,WsExTransparent=0x20;
        int style=Native.GetWindowLongW(handle,GwlExStyle);
        int next=OverlayLocked && !drawing?style|WsExTransparent:style&~WsExTransparent;
        if(next!=style)Native.SetWindowLongW(handle,GwlExStyle,next);
    }
    void FrameVisibilityClick(object sender,RoutedEventArgs e)=>ToggleFrames();
    void AddFrame()
    {
        if(selectingScreen || checking!=null)return;
        if(keyTarget==null)InputSource.SelectedIndex=1;
        if(keyTarget is {Available:false}){RestoreMain();Status.Text="请先恢复目标窗口，或切换到屏幕截图";return;}
        if(desktopWindow==null)ToggleDesktop(adding:true);
        else
        {
            desktopWindow.Activate();
            desktopEditor?.Begin();
        }
    }
    void ToggleFrames()
    {
        if(selectingScreen || checking!=null)return;
        if(desktopWindow==null && (zones.Count==0 || keyTarget==null || offlineImage))return;
        ToggleDesktop();
    }
    internal void ToggleDesktop(bool adding=false)
    {
        if(desktopWindow!=null){desktopWindow.Close();return;}
        if(keyTarget is not Target t)return;
        bool Bounds(out Native.Bounds r)
        {
            r=default;
            if(t.IsScreen)
            {
                var screen=ScreenPick.DesktopBounds;
                r=new(){Left=screen.X,Top=screen.Y,Right=screen.X+screen.Width,Bottom=screen.Y+screen.Height};
                return keyTarget==t;
            }
            return keyTarget==t && Native.Process(t.Handle)==t.Pid && Native.IsWindowVisible(t.Handle) && !Native.IsIconic(t.Handle) &&
                Native.DwmGetWindowAttribute(t.Handle,9,out r,16)==0 && r.Right>r.Left && r.Bottom>r.Top;
        }
        if(!Bounds(out var bounds)){Status.Text="请先恢复所选的游戏窗口";return;}
        if(offlineImage)Clear(this,new());
        EditSubtitles.IsChecked=false;FinishPick();HideSubtitles();previewRevision++;
        var restore=t.IsScreen?Native.GetForegroundWindow():t.Handle;
        if(t.IsScreen && IsActive){WindowState=WindowState.Minimized;restore=0;}
        if(!t.Active)SetForegroundWindow(t.Handle);
        // Alpha zero passes through the layered HWND. Only the frames (or a new draw)
        // should intercept the game; no full-screen dimming.
        var canvas=new Canvas{ClipToBounds=true};
        var window=desktopWindow=new Window{Content=canvas,Width=1,Height=1,Topmost=true,ShowInTaskbar=false,WindowStyle=WindowStyle.None,
            AllowsTransparency=true,Background=Brushes.Transparent,ResizeMode=ResizeMode.NoResize};
        desktopEditor=MakeEditor(canvas,()=>new Rect(canvas.RenderSize),UpdateFrameInput,window.Close,window);
        window.SourceInitialized+=(_,_)=>UpdateFrameInput();
        canvas.AddHandler(UIElement.MouseLeftButtonUpEvent,new System.Windows.Input.MouseButtonEventHandler((_,_)=>{
            // The first zone is committed after the editor's Cancel callback.
            UpdateFrameInput();
            if(restore!=0 && zones.Count>0 && desktopEditor?.Busy==false)SetForegroundWindow(restore);
        }),true);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(120)};
        timer.Tick+=(_,_)=>{
            if(!Bounds(out var next) || !next.Equals(bounds) || (!window.IsActive && !t.Active && Native.Process(Native.GetForegroundWindow())!=Environment.ProcessId))window.Close();
        };
        window.Closed+=(_,_)=>{
            timer.Stop();desktopWindow=null;desktopEditor=null;UpdateFrameButton();
        };

        if(t.IsScreen)window.SourceInitialized+=(_,_)=>ApplyVisibility(window);
        window.Show();
        if(!Native.SetWindowPos(new WindowInteropHelper(window).Handle,-1,bounds.Left,bounds.Top,bounds.Right-bounds.Left,bounds.Bottom-bounds.Top,0))
        {window.Close();Status.Text="无法定位，请用预览框选";return;}
        window.Activate();canvas.Focus();timer.Start();UpdateFrameButton();
        if(adding && zones.Count>0)desktopEditor.Begin();
        else if(restore!=0 && zones.Count>0)SetForegroundWindow(restore);
    }
}

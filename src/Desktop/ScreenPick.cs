using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace LingoLayer.Desktop;

// Freeze once before showing the frame. Map DIPs against the actual bitmap, not
// the primary monitor's DPI. The virtual desktop origin may be negative.
internal sealed class ScreenPick : Window
{
    [DllImport("user32")] static extern int GetSystemMetrics(int metric);
    [DllImport("user32")] static extern nint GetDC(nint hwnd);
    [DllImport("user32")] static extern int ReleaseDC(nint hwnd,nint dc);
    [DllImport("gdi32")] static extern nint CreateCompatibleDC(nint source);
    [DllImport("gdi32")] static extern nint CreateCompatibleBitmap(nint source,int width,int height);
    [DllImport("gdi32")] static extern nint SelectObject(nint dc,nint bitmap);
    [DllImport("gdi32")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] static extern bool DeleteObject(nint bitmap);
    [DllImport("gdi32")] static extern bool BitBlt(nint dest,int x,int y,int w,int h,nint src,int sx,int sy,uint op);
    [DllImport("dwmapi")] static extern int DwmFlush();

    internal static Int32Rect DesktopBounds=>new(GetSystemMetrics(76),GetSystemMetrics(77),GetSystemMetrics(78),GetSystemMetrics(79));
    internal static Pixels CaptureDesktop(Int32Rect b)
    {
        var frame=Freeze(b);
        var pixels=new byte[checked(b.Width*b.Height*4)];
        frame.CopyPixels(pixels,b.Width*4,0);
        return new(pixels,b.Width,b.Height);
    }
    static BitmapSource Freeze(Int32Rect screen)
    {
        nint source=GetDC(0),dc=CreateCompatibleDC(source),bitmap=CreateCompatibleBitmap(source,screen.Width,screen.Height);
        nint old=SelectObject(dc,bitmap);
        try
        {
            if(source==0 || dc==0 || bitmap==0 || old==0 || !BitBlt(dc,0,0,screen.Width,screen.Height,source,screen.X,screen.Y,0x40CC0020))
                throw new InvalidOperationException("无法截取屏幕");
            SelectObject(dc,old);
            return new FormatConvertedBitmap(Imaging.CreateBitmapSourceFromHBitmap(bitmap,0,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions()),PixelFormats.Bgr32,null,0);
        }
        finally {DeleteDC(dc);DeleteObject(bitmap);ReleaseDC(0,source);}
    }
    internal static Int32Rect Map(Rect box,Size view,int width,int height)
    {
        int x=Math.Clamp((int)Math.Floor(box.Left*width/view.Width),0,width);
        int y=Math.Clamp((int)Math.Floor(box.Top*height/view.Height),0,height);
        int x2=Math.Clamp((int)Math.Ceiling(box.Right*width/view.Width),x,width);
        int y2=Math.Clamp((int)Math.Ceiling(box.Bottom*height/view.Height),y,height);
        return new(x,y,x2-x,y2-y);
    }
    Int32Rect area;
    internal void Finish(Rect box)
    {
        var board=(Canvas)Content;
        var frozen=(BitmapSource)((ImageBrush)board.Background).ImageSource;
        area=Map(box,board.RenderSize,frozen.PixelWidth,frozen.PixelHeight);
        if(area.Width>=10 && area.Height>=8)DialogResult=true;
    }
    internal Pixels? Pick()
    {
        DwmFlush();
        var screen=DesktopBounds;
        var frozen=Freeze(screen);
        var board=new Canvas{Background=new ImageBrush(frozen){Stretch=Stretch.Fill},Cursor=Cursors.Cross};
        var frame=new Rectangle{Stroke=Brushes.Aquamarine,StrokeThickness=2};
        board.Children.Add(frame);
        Content=board;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
        Topmost=true;ShowInTaskbar=false;Width=Height=1;
        SourceInitialized+=(_,_)=>Native.SetWindowPos(new WindowInteropHelper(this).Handle,-1,screen.X,screen.Y,screen.Width,screen.Height,0);
        Point start=default;
        board.MouseLeftButtonDown+=(_,e)=>{start=e.GetPosition(board);board.CaptureMouse();};
        board.MouseMove+=(_,e)=>{
            if(!board.IsMouseCaptured)return;
            var box=new Rect(start,e.GetPosition(board));
            Canvas.SetLeft(frame,box.Left);Canvas.SetTop(frame,box.Top);frame.Width=box.Width;frame.Height=box.Height;
        };
        board.MouseLeftButtonUp+=(_,e)=>{
            if(!board.IsMouseCaptured)return;
            board.ReleaseMouseCapture();
            Finish(new(start,e.GetPosition(board)));
        };
        MouseRightButtonDown+=(_,_)=>Close();
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape)Close();};
        Deactivated+=(_,_)=>Dispatcher.BeginInvoke(()=>{if(IsVisible && !IsActive)Close();});
        try
        {
            if(ShowDialog()!=true)return null;
            var bytes=new byte[checked(area.Width*area.Height*4)];
            frozen.CopyPixels(area,bytes,area.Width*4,0);
            return new(bytes,area.Width,area.Height);
        }
        finally
        {
            // The selected crop is all the caller needs; detach the frozen desktop.
            board.Background=null;
            Content=null;
        }
    }
}

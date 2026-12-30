using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LingoLayer.Desktop;

internal sealed class StartupShortcut(string folder,string executable)
{
    const string Description="Tsuzuri · 登录后启动到托盘";
    readonly string file=Path.Combine(folder,"Tsuzuri.lnk");
    dynamic Shortcut()
    {
        if(!Path.IsPathFullyQualified(file))throw new DirectoryNotFoundException();
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
        return shell.CreateShortcut(file);
    }
    internal bool Enabled
    {
        get
        {
            if(!File.Exists(file))return false;
            var link=Shortcut();
            return link.Description==Description && link.Arguments=="--tray" &&
                string.Equals((string)link.TargetPath,executable,StringComparison.OrdinalIgnoreCase);
        }
    }
    internal void Set(bool enabled)
    {
        if(Enabled==enabled)return;
        if(!enabled){File.Delete(file);return;}
        var link=Shortcut();
        if(File.Exists(file) && (link.Description!=Description || link.Arguments!="--tray"))
            throw new IOException("同名启动快捷方式已存在。");
        link.TargetPath=executable;
        link.WorkingDirectory=Path.GetDirectoryName(executable);
        link.Arguments="--tray";
        link.Description=Description;
        link.Save();
        if(!Enabled)throw new IOException("启动快捷方式未保存。");
    }
}

// Use the existing WPF HWND. Keep the hotkey hook independent: changing the
// capture source or recording a new key must not remove the tray callback.
internal sealed class TrayIcon : IDisposable
{
    const int Callback=0x8000+73;
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct IconData
    {
        public int Size;
        public nint Window;
        public uint Id,Flags,Message;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Tip;
        public uint State,Mask;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }
    [DllImport("shell32",CharSet=CharSet.Unicode)] static extern bool Shell_NotifyIcon(uint command,ref IconData data);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
    [DllImport("user32")] static extern nint CreateIcon(nint instance,int width,int height,byte planes,byte bits,byte[] andMask,byte[] xorMask);
    [DllImport("user32")] static extern bool DestroyIcon(nint icon);
    [DllImport("user32")] static extern nint CreatePopupMenu();
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern bool AppendMenu(nint menu,uint flags,nuint id,string? text);
    [DllImport("user32")] static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("user32")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] static extern int TrackPopupMenu(nint menu,uint flags,int x,int y,int reserved,nint hwnd,nint rect);
    [DllImport("user32")] static extern bool DestroyMenu(nint menu);
    [DllImport("user32")] static extern bool PostMessage(nint hwnd,uint msg,nint w,nint l);

    readonly HwndSource source;
    readonly int taskbarCreated=RegisterWindowMessage("TaskbarCreated");
    readonly Action restore,tools,exit;
    IconData data;
    public bool Ready {get;private set;}
    public TrayIcon(Window owner,Action restore,Action tools,Action exit)
    {
        this.restore=restore;this.tools=tools;this.exit=exit;
        source=HwndSource.FromHwnd(new WindowInteropHelper(owner).Handle);
        data=new(){Size=Marshal.SizeOf<IconData>(),Window=source.Handle,Id=1,Flags=7,Message=Callback,
            Icon=MakeIcon(owner.Icon),Tip="Tsuzuri · 单击打开，右键退出",Title="",Info=""};
        source.AddHook(Message);
        Add();
    }
    static nint MakeIcon(ImageSource icon)
    {
        var visual=new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual,BitmapScalingMode.NearestNeighbor);
        using(var dc=visual.RenderOpen())dc.DrawImage(icon,new Rect(0,0,32,32));
        var bitmap=new RenderTargetBitmap(32,32,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);
        byte[] pixels=new byte[4096];bitmap.CopyPixels(pixels,128,0);
        return CreateIcon(0,32,32,1,32,new byte[128],pixels);
    }
    void Add()=>Ready=data.Icon!=0 && Shell_NotifyIcon(0,ref data);
    nint Message(nint hwnd,int message,nint w,nint l,ref bool handled)
    {
        if(taskbarCreated!=0 && message==taskbarCreated)
        {
            Add();
            if(!Ready)source.Dispatcher.BeginInvoke(restore);
        }
        if(message!=Callback || w!=1)return 0;
        handled=true;
        if(l==0x202)source.Dispatcher.BeginInvoke(restore); // WM_LBUTTONUP
        if(l==0x205)source.Dispatcher.BeginInvoke(ShowMenu);
        return 0;
    }
    void ShowMenu()
    {
        if(!Ready || !GetCursorPos(out var p))return;
        var menu=CreatePopupMenu();if(menu==0)return;
        int selected;
        try
        {
            AppendMenu(menu,0,1,"打开主窗口");AppendMenu(menu,0,2,"显示桌面工具箱");
            AppendMenu(menu,0x800,0,null);AppendMenu(menu,0,3,"退出 Tsuzuri");
            SetForegroundWindow(data.Window);
            selected=TrackPopupMenu(menu,0x102,p.X,p.Y,0,data.Window,0);
            PostMessage(data.Window,0,0,0);
        }
        finally {DestroyMenu(menu);}
        if(selected==1)restore();
        if(selected==2)tools();
        if(selected==3)exit();
    }
    public void Dispose()
    {
        if(!source.IsDisposed)source.RemoveHook(Message);
        if(Ready)Shell_NotifyIcon(2,ref data);
        Ready=false;
        if(data.Icon!=0){DestroyIcon(data.Icon);data.Icon=0;}
    }
}

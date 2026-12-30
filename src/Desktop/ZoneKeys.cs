using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace LingoLayer.Desktop;

internal readonly record struct Shortcut(Key Key,ModifierKeys Mods)
{
    internal const int ScreenshotIndex=8,Count=ScreenshotIndex+1;
    public static Shortcut[] Defaults()=>[new(Key.Q,ModifierKeys.Alt),new(Key.G,ModifierKeys.Alt),new(Key.T,ModifierKeys.Alt),new(Key.E,ModifierKeys.Alt),new(Key.H,ModifierKeys.Alt),new(Key.F5,ModifierKeys.Alt),new(Key.F6,ModifierKeys.Alt),new(Key.F7,ModifierKeys.Alt),new(Key.F8,ModifierKeys.Alt)];
    public bool Valid=>(Mods&~(ModifierKeys.Alt|ModifierKeys.Shift))==0 &&
        (Key is >=Key.F1 and <=Key.F24 || Mods!=0 && Key is >=Key.D0 and <=Key.Z);
    public static bool ValidSet(Shortcut[] keys)=>keys is {Length:Count} && keys.All(k=>k==default || k.Valid) &&
        keys.Where(k=>k!=default).Distinct().Count()==keys.Count(k=>k!=default);
    public override string ToString()=>Key==Key.None?"未设置":(Mods.HasFlag(ModifierKeys.Alt)?"Alt+":"")+
        (Mods.HasFlag(ModifierKeys.Shift)?"Shift+":"")+(Key is >=Key.D0 and <=Key.D9?Key.ToString()[1..]:Key.ToString());
}

public partial class MainWindow
{
    [DllImport("user32")] static extern bool RegisterHotKey(nint hwnd,int id,uint mods,uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(nint hwnd,int id);
    HwndSource? keySource;
    Target? keyTarget;
    string keyWarning="";
    readonly HashSet<int> registeredKeys=[];
    static readonly string[] Actions=["一次框译","新增桌面框","显示 / 隐藏译文","预览译文位置","显示 / 隐藏框","截帧翻译","清空上下文","关闭临时译文框","截图"];
    void RegisterKeys()
    {
        UnregisterKeys();keyWarning="";
        keySource=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        keySource.AddHook(OnKey);
        string Label(int id)
        {
            var key=settings.Keys[id];
            if(key==default)return "";
            if(!RegisterHotKey(keySource.Handle,id+1,0x4000|(uint)key.Mods,(uint)KeyInterop.VirtualKeyFromKey(key.Key)))
            {
                keyWarning+=$"  ·  {key} 已占用";
                return "  键已占用";
            }
            registeredKeys.Add(id+1);
            return "  "+key;
        }
        Quick.Content="一次框译"+Label(0);
        addKey=Label(1);
        frameKey=Label(4);
        Cover.ToolTip="显示或隐藏译文，等待时可取消一次框译"+Label(2);
        EditSubtitles.ToolTip="预览译文位置：预览并摆放译文，右键可独立设置"+Label(3);
        Label(5);SyncTiming();
        ShowHistory.ToolTip="隐藏或关闭不会清空记录。右键设置样式，按区域清空上下文"+Label(6);
        Quick.ToolTip="一次框译 · 每次框一处，按顺序汇总。Alt + 左键单击临时框关闭，或按"+Label(7);
        ScreenshotButton.ToolTip="框选屏幕并复制到剪贴板"+Label(Shortcut.ScreenshotIndex);
        RefreshTools();
        if(ManualCapture && running!=null)CaptureNotice("手动模式："+CaptureInstruction);
    }
    void UnregisterKeys()
    {
        desktopWindow?.Close();
        if(keySource is {IsDisposed:false})
        {
            foreach(int key in registeredKeys)UnregisterHotKey(keySource.Handle,key);
            keySource.RemoveHook(OnKey);
        }
        registeredKeys.Clear();keySource=null;
    }
    nint OnKey(nint hwnd,int message,nint id,nint lParam,ref bool handled)
    {
        // WM_MOUSEACTIVATE arrives before the press. Do not steal focus from
        // the game when the user presses the capture button in an inactive window.
        if(message==0x21 && !IsActive && IsEnabled && RefreshTranslation.IsEnabled &&
            RefreshTranslation.IsVisible && !ServiceOverlay.IsVisible &&
            new Rect(RefreshTranslation.RenderSize).Contains(Mouse.GetPosition(RefreshTranslation)))
        {
            handled=true;return 3; // MA_NOACTIVATE; deliver the click normally
        }
        if(message!=0x312 || !registeredKeys.Contains((int)id) || !IsEnabled || ServiceOverlay.IsVisible || exiting)return 0;
        handled=true;
        if(selectingScreen){if(id==6)CaptureNotice("正在框选，完成后重试："+CaptureInstruction);return 0;}
        if(id==1){QuickClick(this,new());return 0;}
        if(id==2)AddFrame();
        if(id==5)ToggleFrames();
        if(id==3)ToggleText();
        if(id==4)ToggleWindows();
        if(id==6)RefreshLive(this,new());
        if(id==7)ChooseHistoryToClear();
        if(id==8 && (collectionWindow!=null || collection.Busy))CloseCollection();
        if(id==Shortcut.ScreenshotIndex+1)ScreenshotClick(this,new());
        return 0;
    }

    void EditKeys(object sender,RoutedEventArgs e)
    {
        var draft=settings.Keys.ToArray();
        var panel=new StackPanel{Margin=new Thickness(16,0,16,12)};
        var footer=new WrapPanel();
        var hint=new TextBlock{Text="点击右侧按键，再按新组合。支持 Alt、Shift 搭配字母或数字，也可单按功能键。退格键停用。",
            Margin=new Thickness(16,14,16,4),TextWrapping=TextWrapping.Wrap,Foreground=Brushes.DarkSlateGray};
        var dialog=EditorDialog(this,"快捷键",402,panel,footer,hint);
        double keyWidth=Math.Clamp(dialog.Width-190,144,180);
        Button[] buttons=new Button[Actions.Length];
        void Row(int i)
        {
            var row=new DockPanel{Margin=new Thickness(0,8,0,0)};
            var button=buttons[i]=new Button{Width=keyWidth,Content=draft[i].ToString(),Padding=new Thickness(8,4,8,4)};
            button.Click+=(_,_)=>{button.Focus();button.Content="请按下快捷键…";};
            button.LostKeyboardFocus+=(_,_)=>button.Content=draft[i].ToString();
            button.PreviewKeyDown+=(_,args)=>{
                var key=args.Key==Key.System?args.SystemKey:args.Key;
                if(key is Key.Escape or Key.Tab)return;
                args.Handled=true;
                if(key is Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift)return;
                var next=key==Key.Back?default:new Shortcut(key,Keyboard.Modifiers);
                if(next!=default && !next.Valid){button.Content="请换一个组合";return;}
                draft[i]=next;button.Content=next.ToString();
            };
            DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);
            row.Children.Add(new TextBlock{Text=Actions[i],VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(0,0,8,0),TextWrapping=TextWrapping.Wrap});panel.Children.Add(row);
        }
        for(int i=0;i<Actions.Length;i++)Row(i);
        var reset=new Button{Content="恢复默认"};
        reset.Click+=(_,_)=>{draft=Shortcut.Defaults();for(int i=0;i<Actions.Length;i++)buttons[i].Content=draft[i].ToString();};
        var cancel=new Button{Content="取消",MinWidth=84,IsCancel=true};
        var save=new Button{Content="保存",MinWidth=84,Margin=new Thickness(8,0,8,0),Background=Start.Background,Foreground=Start.Foreground};
        save.Click+=(_,_)=>{
            if(!Shortcut.ValidSet(draft)){hint.Text="快捷键不能重复，请修改后再保存。";return;}
            dialog.DialogResult=true;
        };
        footer.Children.Add(reset);footer.Children.Add(save);footer.Children.Add(cancel);
        UnregisterKeys();
        bool apply=dialog.ShowDialog()==true;
        if(apply)settings.Keys=draft;
        RegisterKeys();
        if(apply && SaveSettings())Status.Text="已保存快捷键"+keyWarning;
    }
}

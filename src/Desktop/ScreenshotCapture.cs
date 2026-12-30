using System.Windows;

namespace LingoLayer.Desktop;

public partial class MainWindow
{
    ScreenshotClipboard? screenshotClipboard;
    ScreenPick? screenshotPicker;

    void DisposeScreenshot()
    {
        if(screenshotPicker is {IsVisible:true} picker)picker.Close();
        screenshotClipboard?.Dispose();
        screenshotClipboard=null;
    }

    async void ScreenshotClick(object sender,RoutedEventArgs e)
    {
        if(exiting || !IsEnabled || ServiceOverlay.IsVisible || selectingScreen || checking!=null ||
            picking || desktopEditor?.Busy==true)return;

        selectingScreen=true;
        var foreground=Native.GetForegroundWindow();
        var priorState=WindowState;
        bool minimize=IsActive && IsVisible && WindowState!=WindowState.Minimized;
        var tools=toolbox is {IsVisible:true}?toolbox:null;
        string? feedback=null;
        bool copied=false;
        try
        {
            tools?.Hide();
            notification?.Close();
            if(minimize)
            {
                WindowState=WindowState.Minimized;
                await Task.Delay(180); // Let the minimize transition finish before freezing the screen.
            }
            if(exiting || !IsEnabled || ServiceOverlay.IsVisible)return;
            var picker=screenshotPicker=new ScreenPick();
            var crop=picker.Pick();
            if(exiting || crop==null)return;
            copied=(screenshotClipboard??=new()).Copy(crop,TimeSpan.FromSeconds(settings.ScreenshotSeconds));
            feedback=copied?$"截图已复制 · Ctrl+V 粘贴 · {settings.ScreenshotSeconds} 秒后过期":"无法复制截图，剪贴板可能正被占用";
        }
        catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {feedback="无法完成截图，请检查桌面或剪贴板状态";}
        finally
        {
            screenshotPicker=null;
            selectingScreen=false;
            if(!exiting)
            {
                if(!copied && minimize && WindowState==WindowState.Minimized)WindowState=priorState;
                if(!minimize && foreground!=0)SetForegroundWindow(foreground);
                if(tools!=null && toolbox==tools)tools.Show();
            }
        }
        if(feedback!=null && !exiting){Status.Text=feedback;Notify(feedback);}
    }
}

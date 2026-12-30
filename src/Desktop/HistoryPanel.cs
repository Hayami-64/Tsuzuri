using System.Windows;
using System.Windows.Controls;

namespace LingoLayer.Desktop;

public partial class MainWindow
{
    const string HistoryKey="history";
    readonly TranslationHistory translatedHistory=new();
    HistoryWindow? historyWindow;
    string HistoryZoneName(int id)=>id==0?"全窗口":zones.FirstOrDefault(z=>z.Id==id)?.ShortLabel??$"区域 {id}";
    void RefreshHistoryWindow()
    {
        if(exiting || historyWindow==null)return;
        historyWindow.Update(translatedHistory,HistoryZoneName,OverlayLocked,StyleFor(historyWindow));
    }
    void HistoryVisibilityChanged(object sender,RoutedEventArgs e)
    {
        if(exiting)return;
        if(ShowHistory.IsChecked!=true)historyWindow?.Hide();
        else
        {
            if(historyWindow==null)
            {
                var window=historyWindow=new HistoryWindow();
                AttachWindow(window,HistoryKey);
                window.ClearRequested+=ChooseHistoryToClear;
                window.Closed+=(_,_)=>{
                    historyWindow=null;
                    if(!exiting)ShowHistory.IsChecked=false;
                };
            }
            RefreshHistoryWindow();
            if(!historyWindow.IsVisible)historyWindow.Show();
        }
        RefreshTools();
    }
    void ChooseHistoryToClear()
    {
        if(exiting || !IsEnabled)return;
        var regions=Snapshot();
        int source=generation,version=zoneVersion;
        var panel=new StackPanel{Margin=new Thickness(16)};
        var dialog=new Window{Owner=historyWindow is {IsVisible:true}?historyWindow:this,Title="清空上下文",
            WindowStartupLocation=WindowStartupLocation.CenterScreen,ShowInTaskbar=false,Topmost=true,
            Resources=Resources,FontFamily=FontFamily,FontSize=14,Background=Background,Width=380,
            ResizeMode=ResizeMode.NoResize,SizeToContent=SizeToContent.Height,Content=panel};
        panel.Children.Add(new TextBlock{Text="勾选要清空的区域。将同时清除历史译文和翻译上下文，保留当前译文。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)});
        var list=new StackPanel();
        var confirm=new Button{Content="清空所选",IsEnabled=false,IsDefault=true};
        var all=new CheckBox{Content="全选",Margin=new Thickness(0,0,0,4)};
        var choices=new Dictionary<int,CheckBox>();
        void SelectionChanged(object sender,RoutedEventArgs e)
        {
            confirm.IsEnabled=choices.Values.Any(box=>box.IsChecked==true);
            all.IsChecked=choices.Values.All(box=>box.IsChecked==true);
        }
        foreach(var region in regions)
        {
            string name=region.Name==null?region.ShortLabel:$"{region.ShortLabel}（{region.DefaultLabel}）";
            var box=new CheckBox{Content=new TextBlock{Text=name,MaxWidth=276,TextWrapping=TextWrapping.Wrap},Margin=new Thickness(6,2,6,2)};
            box.Checked+=SelectionChanged;box.Unchecked+=SelectionChanged;
            choices.Add(region.Id,box);list.Children.Add(box);
        }
        all.Click+=(_,_)=>{
            bool check=all.IsChecked==true;
            foreach(var box in choices.Values)box.IsChecked=check;
        };
        if(choices.Count>1)panel.Children.Add(all);
        panel.Children.Add(new ScrollViewer{Content=list,MaxHeight=240,Background=System.Windows.Media.Brushes.White,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        panel.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
            Margin=new Thickness(0,14,0,0),Children={confirm,new Button{Content="取消",IsCancel=true,Margin=new Thickness(8,0,0,0)}}});
        confirm.Click+=(_,_)=>dialog.DialogResult=true;
        if(dialog.ShowDialog()!=true || exiting || generation!=source || zoneVersion!=version)return;
        var selected=choices.Where(pair=>pair.Value.IsChecked==true).Select(pair=>pair.Key).ToHashSet();
        if(selected.Count==0)return;
        clearLiveHistory?.Invoke(selected);
        foreach(int id in selected)translatedHistory.Clear(id);
        RefreshHistoryWindow();UpdateHistory();
        Notify(selected.Count==1?$"已清空{HistoryZoneName(selected.Single())}的上下文":$"已清空 {selected.Count} 个区域的上下文");
    }
    void ClearTranslatedHistory()
    {
        translatedHistory.Clear();RefreshHistoryWindow();UpdateHistory();
    }
}

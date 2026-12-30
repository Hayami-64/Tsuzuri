using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LingoLayer.Desktop;

public partial class MainWindow
{
    void EditAiQuality()
    {
        var initial=settings.Ai is {Valid:true} value?value:new AiOptions();
        var dialog=new Window{SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize};
        var root=QualityDialog.Frame(dialog,this,"自定义 API · 翻译质量",640);
        var footer=new DockPanel{Margin=new Thickness(0,10,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var save=new Button{Content="保存",IsDefault=true,MinWidth=84};
        var cancel=new Button{Content="取消",IsCancel=true,MinWidth=84,Margin=new Thickness(8,0,0,0)};
        var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,
            HorizontalAlignment=HorizontalAlignment.Right,Children={save,cancel}};
        DockPanel.SetDock(actions,dialog.Width<460?Dock.Bottom:Dock.Right);footer.Children.Add(actions);
        var error=new TextBlock{Foreground=Brushes.DarkRed,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
        footer.Children.Add(error);
        const double rowGap=6,notesHeight=60;
        var panel=new StackPanel();
        root.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        void Hint(string text)=>panel.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,
            FontSize=13,Foreground=Brushes.Navy,Margin=new Thickness(0,3,0,2)});
        DockPanel Row(string title,UIElement field)
        {
            var row=new DockPanel{Margin=new Thickness(0,rowGap,0,0)};
            var label=new Label{Content=title,Target=field,Padding=new Thickness(0,2,6,3),VerticalAlignment=VerticalAlignment.Center};
            if(dialog.Width<390)DockPanel.SetDock(label,Dock.Top);
            else label.Width=112;
            row.Children.Add(label);
            row.Children.Add(field);panel.Children.Add(row);return row;
        }
        TextBox Notes(string text,int limit)=>new(){Text=text,MaxLength=limit,Height=notesHeight,AcceptsReturn=true,
            TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        CheckBox Keep(string title,bool on)=>new(){Content=title,IsChecked=on,Margin=new Thickness(0,0,14,0)};
        Hint("以下设置仅用于自定义 API。翻译时会把启用的文风、补充资料和选定的历史发给服务商，可能增加用量。请勿填写真名、密钥等隐私信息。预览不联网，测试连接不发送这些资料。");
        string destination="";
        try {destination=Provider.Endpoint(Mode.SelectedIndex==1?Endpoint.Text:settings.Address).AbsoluteUri;}
        catch(ArgumentException) { /* The editor can still save built-in styles. */ }
        Hint(destination.Length==0?"未配置接口。填写自定义资料前请先配置地址。":
            "保存后允许将资料发送至："+destination+"。更换地址后须重新确认。");
        var style=new ComboBox{ItemsSource=new[]{"剧情","视觉小说","口语","直译","菜单","聊天","自定义"},SelectedIndex=(int)initial.Style};
        Row("翻译风格",style);
        var custom=Notes(initial.CustomStyle,AiOptions.MaxStyleLength);
        var customRow=Row($"文风 ≤{custom.MaxLength} 字",custom);
        var honorifics=Keep("敬称",initial.KeepHonorifics);var names=Keep("角色名",initial.KeepNames);
        var punctuation=Keep("特殊标点",initial.KeepPunctuation);var tone=Keep("角色语气",initial.KeepTone);
        Row("强调保留",new WrapPanel{Children={honorifics,names,punctuation,tone}});
        var world=Notes(initial.World,AiOptions.MaxNotesLength);var characters=Notes(initial.Characters,AiOptions.MaxNotesLength);
        Row($"世界观 ≤{world.MaxLength} 字",world);Row($"角色 ≤{characters.MaxLength} 字",characters);
        var count=new TextBox{Text=initial.RecentCount.ToString(),MaxLength=2,Width=52};
        var length=new TextBox{Text=initial.RecentLength.ToString(),MaxLength=4,Width=70};
        StackPanel Limit(TextBox box,string unit)=>new(){Orientation=Orientation.Horizontal,Children={box,
            new Label{Content=unit,Target=box,VerticalAlignment=VerticalAlignment.Center}}};
        Row("最近上下文",new WrapPanel{Children={Limit(count,"条（0–20）"),Limit(length,"总长度（0–3000）")}});
        Hint("每个选框独立保留最近 20 条原文，退出后不保留。发送时按上限取完整行，每行计正文、说话人长度加 4；任一项为 0 则不发送历史。");
        var previewHeight=Math.Clamp(dialog.MaxHeight-528,88,124);
        var preview=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Height=previewHeight,FontSize=13,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Row("提示词预览",preview);

        AiOptions Draft()=>new()
        {
            Style=(AiStyle)style.SelectedIndex,CustomStyle=custom.Text,World=world.Text,Characters=characters.Text,
            KeepHonorifics=honorifics.IsChecked==true,KeepNames=names.IsChecked==true,
            KeepPunctuation=punctuation.IsChecked==true,KeepTone=tone.IsChecked==true,
            RecentCount=int.TryParse(count.Text,out int n)?n:-1,RecentLength=int.TryParse(length.Text,out int size)?size:-1
        };
        void RefreshDraft(object? sender,RoutedEventArgs e)
        {
            var draft=Draft();
            customRow.Visibility=draft.Style==AiStyle.Custom?Visibility.Visible:Visibility.Collapsed;
            // Reuse the hidden row's space without pushing the footer down on a style change.
            preview.Height=previewHeight+(draft.Style==AiStyle.Custom?0:notesHeight+rowGap);
            save.IsEnabled=draft.Valid;
            error.Text=draft.Valid?"":draft.Style==AiStyle.Custom && string.IsNullOrWhiteSpace(draft.CustomStyle)
                ?"请填写自定义文风。":"请检查上下文范围、资料长度及特殊控制字符。";
            preview.Text=draft.Valid?draft.Preview(Output):"";
        }
        style.SelectionChanged+=RefreshDraft;
        foreach(var box in new[]{custom,world,characters,count,length})box.TextChanged+=RefreshDraft;
        foreach(var option in new[]{honorifics,names,punctuation,tone})option.Click+=RefreshDraft;
        dialog.Loaded+=RefreshDraft;
        save.Click+=(_,_)=>
        {
            var draft=Draft();
            if(!draft.Valid)return;
            if(destination.Length==0 && (draft.Style==AiStyle.Custom || !string.IsNullOrWhiteSpace(draft.World) || !string.IsNullOrWhiteSpace(draft.Characters)))
            {error.Text="请先配置自定义 API 地址。";return;}
            var previous=settings.Ai;
            string previousDestination=settings.ReferenceDestination;
            settings.ReferenceDestination=destination;
            settings.Ai=draft;
            if(!SaveSettings())
            {
                settings.Ai=previous;settings.ReferenceDestination=previousDestination;
                error.Text="未能保存，请检查本机配置及写入权限。";
                return;
            }
            Status.Text="已保存翻译质量设置，下次启动自定义 API 翻译时生效";
            dialog.DialogResult=true;
        };
        dialog.ShowDialog();
    }
}

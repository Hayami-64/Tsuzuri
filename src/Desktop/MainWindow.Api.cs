using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LingoLayer.Desktop;

public partial class MainWindow
{
    CancellationTokenSource? checking;
    string ServiceName=>Mode.SelectedIndex switch {1=>"自定义 API",2=>"谷歌翻译",_=>"本地模式"};

    void ShowService(object sender,RoutedEventArgs e)
    {
        if(!Options.IsEnabled || ServiceOverlay.IsVisible)return;
        ServiceTitle.Text=ServiceName+" · 配置";
        ServiceStatus.Visibility=Visibility.Collapsed;
        ServiceOverlay.Visibility=Visibility.Visible;
        Workspace.IsHitTestVisible=false;
        KeyboardNavigation.SetTabNavigation(Workspace,KeyboardNavigationMode.None);
        ServiceDone.Focus();
    }
    void DismissService(object sender,RoutedEventArgs e)
    {
        if(checking!=null)return;
        ServiceOverlay.Visibility=Visibility.Collapsed;
        Workspace.IsHitTestVisible=true;
        KeyboardNavigation.SetTabNavigation(Workspace,KeyboardNavigationMode.Continue);
        ConfigureService.Focus();
    }
    void ServiceKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape && !ModelList.IsDropDownOpen){DismissService(sender,e);e.Handled=true;}
    }

    bool changingProfile;
    void ChangeMode(object sender,SelectionChangedEventArgs e)
    {
        if(Network==null)return;
        RememberProfile();
        displayedMode=Mode.SelectedIndex;
        bool custom=displayedMode==1;
        // Do not save the model with the previous (or still empty) key mid-switch.
        changingProfile=true;
        try
        {
            Model.Text=custom?settings.CustomModel:"";
            Secret.Password=custom?settings.CustomKey:"";
        }
        finally {changingProfile=false;}
        KeyChanged(sender,e);
        CustomAddress.Visibility=custom?Visibility.Visible:Visibility.Collapsed;
        Online.Visibility=custom?Visibility.Visible:Visibility.Collapsed;
        GoogleHint.Visibility=displayedMode==2?Visibility.Visible:Visibility.Collapsed;
        Network.Visibility=displayedMode>0?Visibility.Visible:Visibility.Collapsed;
        Offline.Visibility=displayedMode>0?Visibility.Collapsed:Visibility.Visible;
        LinkState.Text=ServiceName+(displayedMode>0?" · 启动即联网":"");
    }

    void AddressChanged(object sender,RoutedEventArgs e)
    {
        if(Secret==null) return;
        changingProfile=true;
        try {Secret.Clear();}
        finally {changingProfile=false;}
        KeyChanged(sender,e);
    }

    void KeyChanged(object sender,RoutedEventArgs e)
    {
        if(ModelList==null) return;
        ModelList.ItemsSource=null;
        ModelList.Visibility=Visibility.Collapsed;
    }

    void SelectModel(object sender,SelectionChangedEventArgs e)
    {
        if(ModelList.SelectedItem is string model) Model.Text=model;
    }

    internal Func<System.Net.Http.HttpMessageHandler>? CreateHandler { get; init; }
    Translator? ReadApi(bool discovery=false,bool probe=false)
    {
        if(Mode.SelectedIndex==2)return Translator.Google(CreateHandler?.Invoke()??Translator.GoogleHandler(settings.GoogleProxy),Output);
        string key=Secret.Password.Trim(), model=Model.Text.Trim();
        if(!discovery && !Provider.ValidModel(model))
        { Status.Text="请输入有效模型名称，或先获取模型列表"; return null; }
        if(Mode.SelectedIndex!=1)return null;
        try
        {
            if(!probe && !settings.CanSendReferences(Endpoint.Text))
            {
                Status.Text="接口地址已更改，请在「质量 → AI 翻译风格与上下文」确认资料后重新保存";
                Notify(Status.Text);return null;
            }
            return new Translator(key,model,Endpoint.Text,Output,CreateHandler?.Invoke(),StreamOutput.IsChecked==true,ai:probe?null:settings.Ai);
        }
        catch(ArgumentException) { Status.Text="请检查 API 地址与密钥。仅本机可用 HTTP 或留空密钥；地址不能含凭证、查询参数或锚点。"; }
        catch(Exception ex) { Status.Text=Translator.Error(ex); }
        return null;
    }

    async void DiscoverModels(object sender,RoutedEventArgs e)=>await CheckApi(true);
    async void TestConnection(object sender,RoutedEventArgs e)=>await CheckApi(false);

    async Task CheckApi(bool discovery)
    {
        if(checking!=null || running!=null || Mode.SelectedIndex!=1) return;
        ServiceStatus.Visibility=Visibility.Visible;
        using var api=ReadApi(discovery,probe:true);
        if(api==null) return;
        var host=(discovery?api.ModelsDestination:api.Destination).Authority;
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        checking=stop;
        Options.IsEnabled=Import.IsEnabled=Try.IsEnabled=Start.IsEnabled=false;
        Status.Text=discovery?$"正在从 {host} 获取模型…":$"正在测试 {host}，可能计费…";
        try
        {
            if(discovery)
            {
                var models=await api.Models(stop.Token);
                Status.Text=models.Length==0?"未找到模型，请手动填写":$"获取到 {models.Length} 个模型，可从列表选择或手动填写";
                ModelList.ItemsSource=models;
                ModelList.Visibility=models.Length>0?Visibility.Visible:Visibility.Collapsed;
                if(models.Length>0)
                {
                    int match=Array.IndexOf(models,Model.Text.Trim());
                    ModelList.SelectedIndex=Math.Max(0,match);
                }
            }
            else
            {
                await api.Probe(stop.Token);
                Status.Text="连接成功，模型已响应";
            }
        }
        catch(Exception ex){log?.Write(discovery?"models.error":"probe.error",DiagnosticLog.Failure(ex));Status.Text=Translator.Error(ex)+(discovery?"；也可手动填写模型":"");}
        finally
        {
            checking=null;
            Options.IsEnabled=Import.IsEnabled=Try.IsEnabled=Start.IsEnabled=true;
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LingoLayer.Desktop;

public partial class MainWindow
{
    CancellationTokenSource? checking;
    internal sealed record ServiceOption(int Id,string Name,string Hint="")
    {
        public override string ToString()=>Name;
    }
    // Persisted ID 1 is retired; never assign it to another destination.
    internal static readonly ServiceOption[] Services=[
        new(0,"本地短语词典"),
        new(2,"自定义 API","兼容 OpenAI Chat Completions，支持本地模型与云端服务。"),
        new(3,"谷歌翻译 · 免密钥"),
        new(9,"Edge 翻译 · 免密钥","直连微软 Edge 翻译服务，无需填写密钥。非正式接口，可能限流或不可用。")
    ];
    ServiceOption SelectedService=>Mode.SelectedItem as ServiceOption??Services[0];
    string ServiceName=>SelectedService.Name;
    Window? serviceDialog;

    void InitializeService()
    {
        ((Panel)ServicePanel.Parent).Children.Remove(ServicePanel);
        ServiceStatus.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Text"){Source=Status});
        Mode.ItemsSource=Services;
    }

    void ShowService(object sender,RoutedEventArgs e)
    {
        if(!Options.IsEnabled || serviceDialog!=null || running!=null || checking!=null)return;
        var dialog=new Window{SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize};
        var content=QualityDialog.Frame(dialog,this,"翻译服务",520);
        serviceDialog=dialog;
        ServiceStatus.Visibility=loadFailed?Visibility.Visible:Visibility.Collapsed;
        UpdateServiceHint();
        content.Children.Add(ServicePanel);
        dialog.Loaded+=(_,_)=>{ServiceScroll.ScrollToTop();Mode.Focus();};
        dialog.Closing+=(_,args)=>{if(checking!=null && !exiting){args.Cancel=true;checking.Cancel();}};
        try {dialog.ShowDialog();}
        finally
        {
            content.Children.Remove(ServicePanel);
            serviceDialog=null;
            ConfigureService.Focus();
        }
    }
    void DismissService(object sender,RoutedEventArgs e)=>serviceDialog?.Close();
    void ServiceKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape && !Mode.IsDropDownOpen && !ModelList.IsDropDownOpen){DismissService(sender,e);e.Handled=true;}
    }

    void UpdateServiceHint()
    {
        PlatformHint.Text=SelectedService.Hint;
        PlatformHint.Visibility=PlatformHint.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
    }

    bool changingProfile;
    void ChangeMode(object sender,SelectionChangedEventArgs e)
    {
        if(Network==null)return;
        RememberProfile();
        displayedService=SelectedService;
        bool custom=displayedService.Id==2,online=displayedService.Id!=0;
        changingProfile=true;
        try
        {
            Model.Text=custom?settings.CustomModel:"";
            Secret.Password=custom?settings.CustomKey:"";
        }
        finally {changingProfile=false;}
        KeyChanged(sender,e);
        CustomAddress.Visibility=ModelFields.Visibility=Online.Visibility=custom?Visibility.Visible:Visibility.Collapsed;
        TestService.Visibility=online?Visibility.Visible:Visibility.Collapsed;
        NetworkNotice.Text=custom?"发送待译文本和相关上下文，不上传图片。测试连接及翻译可能计费。":"仅发送待译文本，不发送截图、历史对话或自定义 API 密钥。失败时不会自动切换平台。";
        GoogleHint.Visibility=displayedService.Id==3?Visibility.Visible:Visibility.Collapsed;
        Network.Visibility=online?Visibility.Visible:Visibility.Collapsed;
        Offline.Visibility=online?Visibility.Collapsed:Visibility.Visible;
        ConfigureService.Content=ServiceName+" · 配置…";
        LinkState.Text=ServiceName+(online?" · 启动即联网":"");
        ServiceStatus.Visibility=loadFailed?Visibility.Visible:Visibility.Collapsed;
        UpdateServiceHint();
        ServiceScroll.ScrollToTop();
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
        if(SelectedService.Id==3)return Translator.Google(CreateHandler?.Invoke()??Translator.GoogleHandler(settings.GoogleProxy),Output);
        if(SelectedService.Id==9)return Translator.Edge(Output,CreateHandler?.Invoke());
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
        if(checking!=null || running!=null || SelectedService.Id==0 || (discovery && SelectedService.Id!=2))return;
        ServiceStatus.Visibility=Visibility.Visible;
        using var api=ReadApi(discovery,probe:true);
        if(api==null) return;
        var host=(discovery?api.ModelsDestination:api.Destination).Authority;
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        checking=stop;
        Options.IsEnabled=ServicePanel.IsEnabled=Import.IsEnabled=Try.IsEnabled=Start.IsEnabled=false;
        Status.Text=discovery?$"正在从 {host} 获取模型…":api.IsMachine?$"正在测试 {api.ServiceName}…":$"正在测试 {host}，可能计费…";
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
                Status.Text=api.IsMachine?"连接成功，翻译服务已响应":"连接成功，模型已响应";
            }
        }
        catch(Exception ex){log?.Write(discovery?"models.error":"probe.error",DiagnosticLog.Failure(ex));Status.Text=Translator.Error(ex)+(discovery?"；也可手动填写模型":"");}
        finally
        {
            checking=null;
            Options.IsEnabled=ServicePanel.IsEnabled=Import.IsEnabled=Try.IsEnabled=Start.IsEnabled=true;
        }
    }
}

using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

namespace LingoLayer.Desktop;

internal sealed class LocalSettings
{
    public string ModelMode {get;set;}="均衡";
    public OcrModelChoice OcrModel {get;set;}
    public OcrOptions Ocr {get;set;}=new();
    public AiOptions Ai {get;set;}=new();
    public string ReferenceDestination {get;set;}="";
    internal bool CanSendReferences(string address)=>
        (Ai.Style!=AiStyle.Custom && string.IsNullOrWhiteSpace(Ai.World) && string.IsNullOrWhiteSpace(Ai.Characters)) ||
        ReferenceDestination==Provider.Endpoint(address).AbsoluteUri;
    public string SourceLanguage {get;set;}=OcrZone.Languages[0];
    public bool ShowTranslation {get;set;}=true;
    public bool ShowHistory {get;set;}
    public bool RemoteVisible {get;set;}
    public bool CollectQuickResults {get;set;}=true;
    public bool QuickCloseOnLeave {get;set;}=true;
    internal const int MinScreenshotSeconds=1,MaxScreenshotSeconds=300;
    public int ScreenshotSeconds {get;set;}=30;
    public bool ManualCapture {get;set;}
    public bool Screen {get;set;}
    public int TextTolerance {get;set;}=10;
    public bool GoogleProxy {get;set;}=true;
    public bool SplitWindows {get;set;}=true;
    public Dictionary<string,WindowOptions> Windows {get;set;}=new();
    // Isolate malformed style fields so Load can restore just that window type.
    sealed class StyleConverter : JsonConverter<PresentationStyle>
    {
        public override PresentationStyle? Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
        {
            using var document=JsonDocument.ParseValue(ref reader);
            try {return document.RootElement.Deserialize<PresentationStyle>(options);}
            catch(JsonException){return null;}
        }
        public override void Write(Utf8JsonWriter writer,PresentationStyle style,JsonSerializerOptions options)=>
            JsonSerializer.Serialize(writer,style,options);
    }
    [JsonConverter(typeof(StyleConverter))]
    public PresentationStyle Style {get;set;}=new();
    [JsonConverter(typeof(StyleConverter))]
    public PresentationStyle HistoryStyle {get;set;}=PresentationStyle.HistoryDefault;
    [JsonConverter(typeof(StyleConverter))]
    public PresentationStyle QuickStyle {get;set;}=PresentationStyle.QuickDefault;
    public string OutputCode {get;set;}=TranslationTarget.Default.Code;
    public int Mode {get;set;}
    // Only a persistent opt-in belongs on disk. Missing values stay statistics-only.
    public bool DetailedLog {get;set;}
    public bool BatchZones {get;set;}=true;
    public bool Streaming {get;set;}=true;
    public string CustomModel {get;set;}="";
    public string CustomKey {get;set;}="";
    public string Address {get;set;}="";
    public string Rpm {get;set;}="60";
    public Shortcut[] Keys {get;set;}=Shortcut.Defaults();

    public static LocalSettings Load(string path)
    {
        if(!File.Exists(path))return new();
        byte[] data=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
        try
        {
            var value=JsonSerializer.Deserialize<LocalSettings>(data)??throw new InvalidDataException();
            // Only append new actions; never steal an existing custom key.
            while(value.Keys is {Length:>=4 and <Shortcut.Count} previous)
            {
                var added=Shortcut.Defaults()[previous.Length];
                value.Keys=[..previous,previous.Contains(added)?default:added];
            }
            value.TextTolerance=Math.Clamp(value.TextTolerance,0,30);
            value.ScreenshotSeconds=Math.Clamp(value.ScreenshotSeconds,MinScreenshotSeconds,MaxScreenshotSeconds);
            if(value.Mode is <0 or >3 || !Shortcut.ValidSet(value.Keys))throw new InvalidDataException();
            if(value.ModelMode is not ("性能优先" or "均衡" or "节能"))value.ModelMode="均衡";
            if(!Enum.IsDefined(value.OcrModel))value.OcrModel=OcrModelChoice.Auto;
            if(value.Ocr?.Valid!=true)value.Ocr=new();
            if(value.Ai?.Valid!=true)value.Ai=new();
            if(value.Style?.Valid!=true)value.Style=new();
            if(value.HistoryStyle?.Valid!=true)value.HistoryStyle=PresentationStyle.HistoryDefault;
            if(value.QuickStyle?.Valid!=true)value.QuickStyle=PresentationStyle.QuickDefault;
            value.Windows??=new();
            foreach(var (key,options) in value.Windows.ToArray())
                if(options?.Bounds==null)value.Windows.Remove(key);
            return value;
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }
    public void Save(string path)
    {
        var data=JsonSerializer.SerializeToUtf8Bytes(this);
        byte[] encrypted;
        try { encrypted=ProtectedData.Protect(data,null,DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(data); }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllBytes(temp,encrypted);File.Move(temp,path,true); }
        finally { File.Delete(temp); }
    }
}

public partial class MainWindow
{
    LocalSettings settings=new();
    readonly string? settingsPath;
    int displayedMode;
    bool loadFailed;
    const string LoadWarning="未能读取本机配置，手动保存可替换旧配置";
    void LoadSettings()
    {
        if(settingsPath!=null)
        {
            try {settings=LocalSettings.Load(settingsPath);}
            catch(Exception){loadFailed=true;Status.Text=LoadWarning;}
        }
        Languages.SelectedIndex=Math.Max(0,Array.IndexOf(OcrZone.Languages,settings.SourceLanguage));
        Cover.IsChecked=settings.ShowTranslation;
        ShowHistory.IsChecked=settings.ShowHistory;
        InputSource.SelectedIndex=settings.Screen?1:0;
        RemoteVisible.IsChecked=settings.RemoteVisible;
        SyncMouseMode();
        SyncTiming();
        Endpoint.Text=settings.Address;
        Rpm.Text=settings.Rpm;
        // Persisted IDs are stable: 1 is retired. Never silently change destinations.
        BatchZones.IsChecked=settings.BatchZones;
        StreamOutput.IsChecked=settings.Streaming;
        Mode.SelectedIndex=settings.Mode switch {2=>1,3=>2,_=>0};
    }
    void RememberProfile()
    {
        if(displayedMode==1){settings.CustomModel=Model.Text;settings.CustomKey=Secret.Password;settings.Address=Endpoint.Text;}
    }
    // Subscribe only after all controls (including the service profile) are restored.
    void WatchSettings()
    {
        void Changed(object sender,RoutedEventArgs e)
        {
            if(!exiting && !changingProfile)SaveSettings();
        }
        foreach(var choice in new[]{Languages,OutputLanguage,InputSource,Mode})choice.SelectionChanged+=Changed;
        foreach(var box in new[]{Cover,ShowHistory,BatchZones,StreamOutput})
        {
            box.Checked+=Changed;
            box.Unchecked+=Changed;
        }
        Endpoint.TextChanged+=Changed;
        Model.TextChanged+=Changed;
        Secret.PasswordChanged+=Changed;
        Rpm.TextChanged+=Changed;
    }
    bool SaveSettings(bool manual=false)
    {
        if(settingsPath==null)return false;
        if(loadFailed && !manual){Status.Text=LoadWarning;ServiceStatus.Visibility=Visibility.Visible;return false;}
        settings.SourceLanguage=SelectedLanguage;
        settings.ShowTranslation=Cover.IsChecked==true;
        settings.ShowHistory=ShowHistory.IsChecked==true;
        settings.SplitWindows=LayoutChoice.SelectedIndex==1;
        settings.OutputCode=Output.Code;
        settings.Screen=ScreenMode;RememberProfile();settings.Mode=Mode.SelectedIndex switch {1=>2,2=>3,_=>0};
        settings.BatchZones=BatchZones.IsChecked==true;
        settings.Streaming=StreamOutput.IsChecked==true;settings.Rpm=Rpm.Text;
        try {settings.Save(settingsPath);loadFailed=false;return true;}
        catch(Exception){Status.Text="保存失败，请检查本机账户和目录写入权限";ServiceStatus.Visibility=Visibility.Visible;return false;}
    }
    void SaveApi(object sender,RoutedEventArgs e)
    {
        ServiceStatus.Visibility=Visibility.Visible;
        if(SaveSettings(true))Status.Text="配置已加密保存，仅当前 Windows 账户可读取";
    }
    void ForgetKey(object sender,RoutedEventArgs e)
    {
        Secret.Clear();
        ServiceStatus.Visibility=Visibility.Visible;
        if(SaveSettings(true))Status.Text="已清除当前服务保存的密钥";
    }
}

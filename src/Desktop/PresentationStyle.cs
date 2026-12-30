using System.Text.Json.Serialization;
using System.Windows.Media;

namespace LingoLayer.Desktop;

internal sealed record PresentationStyle(bool Original=false,bool Translation=true,string Font="Microsoft YaHei UI",int Size=28,
    string Ink="#FFFFFF",string Background="#111723",int Opacity=0,System.Windows.TextAlignment Alignment=System.Windows.TextAlignment.Center,bool PassThrough=false)
{
    internal static readonly PresentationStyle HistoryDefault=new(Font:"Tahoma",Size:17,Ink:"#000000",Background:"#FFFFFF",
        Opacity:100,Alignment:System.Windows.TextAlignment.Left);
    internal static readonly PresentationStyle QuickDefault=new(Original:true,Size:22,Opacity:90,Alignment:System.Windows.TextAlignment.Left);
    public static bool Hex(string? s)=>s is {Length:7} && s[0]=='#' && s.Skip(1).All(char.IsAsciiHexDigit);
    [JsonIgnore] public bool Valid=>(Original||Translation) && Font is {Length:>0 and <=180} && Size is >=12 and <=72 && Hex(Ink) && Hex(Background) && Opacity is >=0 and <=100 && Alignment is System.Windows.TextAlignment.Left or System.Windows.TextAlignment.Right or System.Windows.TextAlignment.Center;
    [JsonIgnore] public FontFamily Family=>new(Font+", Microsoft YaHei UI, Yu Gothic UI, Segoe UI");
    [JsonIgnore] public Color Color=>(Color)ColorConverter.ConvertFromString(Ink);
    [JsonIgnore] public Color Stroke=>(Color.R*299+Color.G*587+Color.B*114)>145000?Colors.Black:Colors.White;
    [JsonIgnore] public SolidColorBrush Backdrop=>new((Color)ColorConverter.ConvertFromString(Background)){Opacity=Opacity/100.0};
    public string Compose(string source,string? translated)
    {
        source=Tracker.DisplayText(source);
        if(translated!=null)translated=Tracker.DisplayText(translated);
        if(!Translation || (Original && (string.IsNullOrWhiteSpace(translated)||translated==source)))return source;
        return Original?source+"\n"+translated:translated??"";
    }
}

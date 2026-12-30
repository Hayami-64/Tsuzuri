using System.Text.RegularExpressions;

namespace LingoLayer;

public readonly record struct ScanArea(double Left,double Top,double Right,double Bottom)
{
    public bool Contains(Detection d,int width,int height) => d.X >= Left*width && d.Y >= Top*height
        && d.X+d.Width <= Right*width && d.Y+d.Height <= Bottom*height;
}

public static class GameText
{
    static readonly Dictionary<string,string> Buttons = new(StringComparer.OrdinalIgnoreCase) {
        ["SAVE"]="保存",["LOAD"]="读取",["QSAVE"]="快存",["QLOAD"]="快读",["AUTO"]="自动",
        ["SKIP"]="跳过",["CONFIG"]="设置",["HIDEW"]="隐藏",["HIDE"]="隐藏",["BACKLOG"]="回看",
        ["START"]="开始",["SETTINGS"]="设置",["EXIT"]="退出",["CONTINUE"]="继续",["LOG"]="记录",
        ["TITLE"]="标题",["SYSTEM"]="系统",["OPTION"]="选项",["OPTIONS"]="选项",["NEWGAME"]="新游戏",
        ["はじめから"]="开始游戏",["つづきから"]="继续游戏",["環境設定"]="环境设置",["ゲーム終了"]="退出游戏",
        ["セーブ"]="保存",["ロード"]="读取",["オート"]="自动",["スキップ"]="跳过",["設定"]="设置"
    };
    static readonly Dictionary<string,string> Phrases = new(StringComparer.OrdinalIgnoreCase) {
        ["Reach ⟦0⟧"]="前往 ⟦0⟧",["wait"]="等等",["go"]="走",["rush B"]="快攻 B",["behind"]="小心背后",
        ["今日はいい天気ですね。"]="今天天气真不错。",["待って"]="等一下",["行く"]="去",["行かない"]="不去"
    };
    static string Compact(string text) => Regex.Replace(text.Trim(), @"[.\s▶▷►⚙⛭]+", "");
    public static bool IsButton(string text) => Buttons.ContainsKey(Compact(text)) || Buttons.ContainsValue(text.Trim());
    public static string? Local(string text) => Buttons.GetValueOrDefault(Compact(text)) ?? Phrases.GetValueOrDefault(text);
    public static string[] Toolbar(string text)
    {
        var body=Compact(text).ToUpperInvariant();
        var matches=Regex.Matches(body,"QSAVE|QLOAD|SAVE|LOAD|SKIP|CONFIG|AUTO|HIDEW|BACKLOG");
        return matches.Count>1 && matches.Sum(x=>x.Length)==body.Length ? matches.Select(x=>x.Value).ToArray() : [];
    }
    public static Tracked[] Select(Tracked[] rows,int mode) => mode switch {
        1=>rows.Where(r=>r.Line.Kind is "dialogue" or "choice" or "subtitle").ToArray(),
        2=>rows.Where(r=>r.Line.Kind=="chat").ToArray(),
        _=>rows
    };
}

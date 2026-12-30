using System.Text.RegularExpressions;

namespace LingoLayer;

public sealed record Detection(string Text,int X,int Y,int Width,int Height,double Confidence)
{
    public string Speaker {get;init;}="";
}
public sealed record Tracked(Line Line, Detection Box);

public sealed class Tracker
{
    static readonly Regex Chat = new(@"^(?:\[(?<channel>[^\]]{1,15})\]\s*)?(?<name>[\p{L}\p{M}\d_.-]{1,25})\s*[:：]\s*(?<body>.+)$");
    static readonly Regex Distance = new(@"\d+(?:\.\d+)?\s*(?:km|m|米)(?![a-z])",RegexOptions.IgnoreCase);
    List<Tracked> last = [];
    int next;

    public static string MaskChatNames(string[] lines,out bool chat)
    {
        var names=lines.Select(s=>Chat.Match(s)).Where(m=>m.Success)
            .Select(m=>m.Groups["name"].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        chat=names.Length!=0;
        return string.Join('\n',lines.Select(s=>LanguageRouter.Redact(s,names)));
    }

    static readonly Regex Significant=new(@"\d+(?:[.,]\d+)?\s*(?:[a-zA-Z]+|[%米秒分時個])?|\[[^\]\n]+\]|\{[^}\n]+\}|⟦[^⟧]+⟧|[不没無无非未勿別别否禁]|ない|ません|ぬ|ず|(?<![a-z])(?:no|not|never)(?![a-z])|(?<!\p{L})[a-z](?!\p{L})|n't",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex CjkSpace=new(@"(?<=[ぁ-ヿ㐀-鿿、。！？，：；「」『』]) +(?=[ぁ-ヿ㐀-鿿、。！？，：；「」『』!?])|(?<=[!?]) +(?=[ぁ-ヿ㐀-鿿])");
    static readonly Regex LongSound=new(@"(?<=[ァ-ヴ])一(?=[ァ-ヴ])");
    public static string DisplayText(string text)=>CjkSpace.Replace(text,"");
    public static string ComparisonKey(string text)
    {
        string compact=DisplayText(text);
        return LongSound.Replace(compact,"ー").Replace('！','!').Replace('？','?').Replace('，',',')
            .Replace('：',':').Replace('；',';').Replace('（','(').Replace('）',')').Replace('｡','。').Replace('､','、');
    }
    public static bool SignificantChange(string a,string b)=>!Significant.Matches(a).Select(m=>m.Value)
        .SequenceEqual(Significant.Matches(b).Select(m=>m.Value));

    // Compare against the accepted text, not a moving chain of nearly equal frames.
    // Trim common ends before computing the edit distance; bound work for huge OCR blobs.
    public static bool Similar(string prior,string text,int percent,bool allowSuffix=false)=>
        Similar(prior,text,percent,out _,allowSuffix);
    public static bool Similar(string prior,string text,int percent,out double? similarity,bool allowSuffix=false)
    {
        similarity=null;
        if(percent<=0)return prior==text;
        prior=ComparisonKey(prior);text=ComparisonKey(text);
        if(prior==text){similarity=1;return true;}
        int length=Math.Max(prior.Length,text.Length);
        int limit=length*percent/100;
        if(limit==0 || length>512 || Math.Abs(prior.Length-text.Length)>limit)return false;
        if(SignificantChange(prior,text) && !allowSuffix)return false;
        if(!prior.Where(char.IsDigit).SequenceEqual(text.Where(char.IsDigit)))return false;
        var a=prior.AsSpan();var b=text.AsSpan();
        while(!a.IsEmpty && !b.IsEmpty && a[0]==b[0]){a=a[1..];b=b[1..];}
        // A typewriter animation can finish with a single meaningful character.
        if(a.IsEmpty || b.IsEmpty)
        {
            if(allowSuffix)return true;
            foreach(char c in a.IsEmpty?b:a)if(char.IsLetterOrDigit(c))return false;
            return true;
        }
        while(!a.IsEmpty && !b.IsEmpty && a[^1]==b[^1]){a=a[..^1];b=b[..^1];}
        Span<int> costs=stackalloc int[b.Length+1];
        for(int j=0;j<=b.Length;j++)costs[j]=j;
        for(int i=1;i<=a.Length;i++)
        {
            int diagonal=costs[0],best=costs[0]=i;
            for(int j=1;j<=b.Length;j++)
            {
                int old=costs[j];
                costs[j]=Math.Min(Math.Min(old,costs[j-1])+1,diagonal+(a[i-1]==b[j-1]?0:1));
                diagonal=old;best=Math.Min(best,costs[j]);
            }
            if(best>limit)return false;
        }
        similarity=Math.Round(1-(double)costs[^1]/length,3);
        return costs[^1]<=limit;
    }

    public Tracked[] Push(Detection[] rows,int height,int tolerance=0,bool force=false)
    {
        List<Tracked> current = [], confirmed = [];
        foreach(var d in rows.Where(x=>x.Confidence>=.62 && x.Text.Trim().Length>0))
        {
            var box = d;
            string text = d.Text.Trim(), who = "", scope = "ui", kind = "unknown";
            if(!text.Any(char.IsLetterOrDigit)) continue;
            var m = Chat.Match(text);
            if(d.Speaker.Length>0){kind="dialogue";scope="story";who=d.Speaker;}
            else if (GameText.IsButton(text)) kind = "button";
            else if (GameText.Toolbar(text).Length>1) kind = "toolbar";
            else if (m.Success)
            {
                kind = "chat"; scope = "chat:"+m.Groups["channel"].Value;
                who = m.Groups["name"].Value;
                text = m.Groups["body"].Value;
                int offset = d.Width * m.Groups["body"].Index / m.Length;
                box = d with {X=d.X+offset,Width=d.Width-offset,Text=text};
            }
            else if(Distance.IsMatch(text)) { kind = "task"; scope = "hud"; }
            else if(d.Y >= height*.6) { kind = "dialogue"; scope = "story"; }

            string Template(string input) => kind=="task" ? Distance.Replace(input,"#") : input;
            var hit = last.Where(x=>x.Line.Kind==kind && x.Line.Scope==scope && x.Line.Speaker==who &&
                        Template(x.Line.Text)==Template(text) && Math.Abs(x.Box.X-box.X)<Math.Max(box.Width,50) &&
                        (kind=="chat" || Math.Abs(x.Box.Y-box.Y)<=box.Height))
                .OrderBy(x=>Math.Abs(x.Box.Y-box.Y)).FirstOrDefault();
            if(!force && hit==null && tolerance>0 && kind is "dialogue" or "unknown")
            {
                hit=last.Where(x=>x.Line.Kind==kind && x.Line.Speaker==who &&
                        Math.Abs(x.Box.Y-box.Y)<=box.Height*.45 && Math.Abs(x.Box.X-box.X)<=box.Height*1.5 &&
                        Similar(x.Line.Text,text,tolerance))
                    .OrderBy(x=>Math.Abs(x.Box.Y-box.Y)+Math.Abs(x.Box.X-box.X)).FirstOrDefault();
                if(hit!=null)text=hit.Line.Text;
            }
            if(hit!=null) last.Remove(hit);
            string id = hit?.Line.Id ?? (++next).ToString();
            var row = new Tracked(new Line(id,1,scope,kind,who,text),box);
            current.Add(row);
            if(force || hit!=null || kind is "chat" or "task") confirmed.Add(row);
        }
        last = current;
        return confirmed.ToArray();
    }
}

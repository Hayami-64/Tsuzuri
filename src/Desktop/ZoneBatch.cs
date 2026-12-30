using System.Text.RegularExpressions;

namespace LingoLayer.Desktop;

// A snapshot for OnDecision. Never expose an OCR string, speaker, or matched token.
internal readonly record struct BatchComparison(string Gate,int? Edits=null,int? Limit=null,
    long CandidateMs=0,int Samples=0,int? DeltaX=null,int? DeltaY=null,bool Forced=false);

// Only keys are normalized. The winning frame still supplies every original OCR line.
internal sealed partial class ZoneBatch
{
    const int SettleMs=180,DropoutMs=420,CorrectionMs=700;
    readonly HashSet<string> intermittent=new(StringComparer.Ordinal);
    bool pendingNear,hinted,validating;
    string accepted="",acceptedSpelling="",pending="";
    long since,revision;
    int samples;
    Detection? anchor,candidate;
    Tracked[] output=[];
    public bool Waiting=>samples!=0;
    public bool Hold {get;private set;}
    public int Suppressed {get;private set;}
    public int IgnoredMarks {get;private set;}
    public string Reason {get;private set;}="";
    public long Revision=>revision;
    public double? Similarity {get;private set;}
    public bool SimilarityHint {get;private set;}
    public BatchComparison Comparison {get;private set;}

    // Supplement Tracker.SignificantChange for dialogue containing counters, named keys,
    // handles or placeholders. Compare ordered tokens, not a set of protected words.
    static readonly Regex Protected=new(@"[+＋−－-](?=\s*\d)|[@＠][\p{L}\p{M}\p{N}_.-]+|%[sdif]|<[^<>\n]+>|【[^】\n]+】|"+
        @"\d+\s*(?:時間|分钟|小時|小时|メートル|キロ|[日月年週天分秒時点回枚円元人本個件歳名階度折％])|"+
        @"[a-zＡ-Ｚ](?=キー|键|鍵|ボタン)|(?<![a-z])(?:enter|esc|space|shift|ctrl|alt|tab|left|right|up|down|without|cannot)(?![a-z])|[←↑→↓]|なかった|なくて",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex Choice=new(@"^(?:[▶▷►▼◆◇●○□■•①-⑳]|(?:\d+|[A-Za-z])[.)、]\s*|\[[^\]]+\]\s)");
    static bool SemanticChange(string a,string b)=>Tracker.SignificantChange(a,b) ||
        !Protected.Matches(a).Select(m=>m.Value).SequenceEqual(Protected.Matches(b).Select(m=>m.Value));
    static string Body(string key,Detection? row)=>row?.Speaker.Length>0?key[(key.IndexOf('\n')+1)..]:key;

    internal static bool Decoration(string s)=>s is "十" or "x" or "X" or "×" or "+" or "✕" or "✚" or "Ｘ" or "ｘ";
    static bool Nearby(Detection? a,Detection? b)=>a==null || b==null ||
        Math.Abs(a.Y-b.Y)<=a.Height*.55 && Math.Abs(a.X-b.X)<=a.Height*1.5;
    static string LineText(Detection d)=>(d.Speaker.Length>0?d.Speaker+"\n":"")+d.Text.Trim();
    string Key(Detection[] rows,int tolerance,out string spelling)
    {
        if(tolerance==0)return spelling=string.Join('\n',rows.Select(LineText));
        var parts=new List<string>();
        Detection? prior=null;
        foreach(var d in rows)
        {
            string value=LineText(d);
            // A detached, oversized glyph below the body can oscillate between 十 and x.
            // Never treat a standalone key or a normal-sized choice as decoration.
            if(prior!=null && d.Y>=prior.Y+prior.Height && d.Width>1.35*d.Height && Decoration(value))
            {IgnoredMarks++;continue;}
            if(prior!=null && d.Speaker.Length==0 && Math.Abs(d.Y-prior.Y)<d.Height*.4 &&
                Math.Abs(d.X-prior.X-prior.Width)<d.Height*.5 && !Decoration(value))parts[^1]+=value;
            else parts.Add(value);
            prior=d;
        }
        spelling=string.Join('\n',parts);
        return Tracker.ComparisonKey(spelling);
    }
    // Compare Japanese dialogue only. Never rewrite the OCR payload or decide the reading here.
    static string? JapaneseVariant(string a,string b,Detection? before,Detection? current)
    {
        if(before==null || current==null || before.Speaker!=current.Speaker || a.Length==0 || b.Length==0 ||
            a.Contains('\n') || b.Contains('\n') || a.Contains(':') || b.Contains(':') ||
            Math.Abs(a.Length-b.Length)>1 || a.Count(char.IsLetter)<3 ||
            !a.Any(c=>c is >= 'ぁ' and <= 'ヿ' or >= 'ｦ' and <= 'ﾟ'))return null;
        if(a.Length!=b.Length)
        {
            var longer=a.Length>b.Length?a:b;
            var shorter=a.Length>b.Length?b:a;
            int i=0;
            while(i<shorter.Length && longer[i]==shorter[i])i++;
            if(i>=longer.Length || longer[i]!='…')
            {
                // A kana error may precede the missing ellipsis.
                i=longer.LastIndexOf('…');
                if(i<0)return null;
            }
            if(a.Length>b.Length)a=a.Remove(i,1);else b=b.Remove(i,1);
        }
        if(a==b)return "ellipsis";
        // The same baseline can be cropped to very different heights. Compare centers
        // using the larger height, not the top edge of the most recent crop.
        int h=Math.Max(before.Height,current.Height);
        int edge=Math.Min(Math.Abs(before.X-current.X),Math.Abs(before.X+before.Width-current.X-current.Width));
        if(edge>h*1.5 || Math.Abs(2*(before.Y-current.Y)+before.Height-current.Height)>h)return null;
        int tsu=0,companion=0;
        for(int i=0;i<a.Length;i++)
        {
            if(a[i]==b[i])continue;
            switch(a[i],b[i])
            {
                case ('っ','つ') or ('つ','っ') or ('ッ','ツ') or ('ツ','ッ') or ('ｯ','ﾂ') or ('ﾂ','ｯ'):tsu++;break;
                case ('う','つ') or ('つ','う'):companion++;break;
                default:return null;
            }
        }
        // う and つ are NOT interchangeable on their own.
        return tsu>0 && tsu+companion<=2?"kana_variant":null;
    }
    static bool Near(string a,string b,int tolerance)
    {
        if(tolerance==0 || a.Length==0 || b.Length==0)return false;
        var left=a.Split('\n');var right=b.Split('\n');
        return left.Length==right.Length && left.Zip(right).All(pair=>pair.First==pair.Second ||
            !pair.First.Contains(':') && !pair.Second.Contains(':') && Tracker.Similar(pair.First,pair.Second,tolerance));
    }
    // Tracker.Similar returns a rounded score and can stop as soon as its threshold
    // fails. Here we also need the number of edits for rejected, bounded OCR lines.
    static int Distance(ReadOnlySpan<char> a,ReadOnlySpan<char> b)
    {
        while(!a.IsEmpty && !b.IsEmpty && a[0]==b[0]){a=a[1..];b=b[1..];}
        while(!a.IsEmpty && !b.IsEmpty && a[^1]==b[^1]){a=a[..^1];b=b[..^1];}
        if(a.IsEmpty || b.IsEmpty)return a.Length+b.Length;
        Span<int> row=stackalloc int[b.Length+1];
        for(int j=0;j<row.Length;j++)row[j]=j;
        foreach(char c in a)
        {
            int diagonal=row[0]++;
            for(int j=1;j<row.Length;j++)
            {
                int old=row[j];
                row[j]=Math.Min(Math.Min(old,row[j-1])+1,diagonal+(c==b[j-1]?0:1));
                diagonal=old;
            }
        }
        return row[^1];
    }
    static bool Suffix(string a,string b)
    {
        if(a.Length>b.Length)(a,b)=(b,a);
        return a.Length<b.Length && b.StartsWith(a,StringComparison.Ordinal);
    }
    BatchComparison Compare(string key,string spelling,Detection? first,int tolerance)
    {
        Similarity=null;
        if(accepted.Length==0)return new(key.Length==0?"empty":"initial");
        if(key.Length==0)return new("missing");
        if(anchor?.Speaker!=first?.Speaker)return new("speaker");
        if(tolerance==0 && acceptedSpelling!=spelling)
            return new("disabled",Math.Max(acceptedSpelling.Length,spelling.Length)<=512?Distance(acceptedSpelling,spelling):null,0);
        if(accepted==key || tolerance==0)
        {
            Similarity=1;
            // ComparisonKey also folds katakana 一/ー: unlike spaces or punctuation,
            // that is a change of spelling even though the normalized keys match.
            if(spelling!=acceptedSpelling && !acceptedSpelling.Where(char.IsLetterOrDigit).SequenceEqual(spelling.Where(char.IsLetterOrDigit)))
                return new("kana_variant",spelling.Length<=512 && acceptedSpelling.Length<=512?Distance(acceptedSpelling,spelling):null);
            return new("exact",0);
        }
        string a=Body(accepted,anchor),b=Body(key,first);
        int length=Math.Max(a.Length,b.Length);
        if(length>512)return new("too_long");
        int edits=Distance(a,b),limit=Math.Min(3,length*tolerance/100);
        Similarity=Math.Round(1-(double)edits/length,3);
        if(a.Contains(':') || b.Contains(':'))return new("chat",edits,limit);
        if(SemanticChange(a,b))return new("semantic",edits,limit);
        if(Choice.IsMatch(a) || Choice.IsMatch(b))return new("choice",edits,limit);
        if(a.Contains('\n') || b.Contains('\n'))
            return new(Nearby(anchor,first) && Near(a,b,tolerance)?"correction":"layout",edits,limit);
        // Kana has its own crop check: one edge may move when the height changes.
        var variant=JapaneseVariant(a,b,anchor,first);
        if(variant=="kana_variant")return new(variant,edits,limit);
        if(!Nearby(anchor,first))return new("position",edits,limit);
        if(variant!=null)return new(variant,edits,limit);
        if(a.Count(char.IsLetterOrDigit)<16 || b.Count(char.IsLetterOrDigit)<16)
            return new(Near(a,b,tolerance)?"correction":"short",edits,limit);
        // A closing quote or full stop can already be present during typewriter reveal.
        string left=new(a.Where(char.IsLetterOrDigit).ToArray()),right=new(b.Where(char.IsLetterOrDigit).ToArray());
        if(Suffix(left,right))return new("suffix",edits,limit);
        if(edits>limit)return new("limit",edits,limit);
        if(!a.Where(c=>c is '?' or '!').SequenceEqual(b.Where(c=>c is '?' or '!')))
            return new("punctuation",edits,limit);
        return new(left==right?"layout_only":"similar",edits,limit);
    }
    public Tracked[] Update(Detection[] boxes,OcrZone zone,string prefix,long now,int tolerance,bool force,bool revalidate,Detection[]? stable=null)
    {
        Suppressed=IgnoredMarks=0;
        static Detection[] Valid(Detection[] data)=>data.Where(d=>d.Confidence>=.62 && !string.IsNullOrWhiteSpace(d.Text)).ToArray();
        var raw=Valid(boxes);var basis=force || stable==null || raw.Length==0?raw:Valid(stable);
        string key=Key(basis,tolerance,out string spelling);
        if(!key.Any(char.IsLetterOrDigit))key="";
        var first=basis.FirstOrDefault();
        SimilarityHint=false;
        Comparison=Compare(key,spelling,first,tolerance) with {Forced=force,DeltaX=first?.X-anchor?.X,DeltaY=first?.Y-anchor?.Y};
        string gate=Comparison.Gate;
        bool same=gate is "exact" or "empty" or "ellipsis" or "layout_only" or "kana_variant" or "similar";
        bool near=gate=="correction";
        if(samples>0 && pendingNear && key!=pending && intermittent.Count<16)intermittent.Add(pending);
        if(!force && same)
        {
            // On refocus, a non-exact match needs a second observation before releasing
            // queued work. Keep comparing to the accepted frame, never to this variant.
            if((revalidate || validating) && gate is not ("exact" or "empty"))
            {
                if(revalidate){since=now;samples=0;validating=true;pendingNear=false;}
                Comparison=Comparison with {CandidateMs=now-since,Samples=++samples};
                if(now-since<SettleMs)
                {
                    Hold=true;Suppressed=output.Length;Reason="revalidating";return output;
                }
            }
            samples=0;Hold=validating=false;Suppressed=output.Length;
            Reason=gate=="exact"?(IgnoredMarks>0?"decoration":"reuse"):gate;
            SimilarityHint=!hinted && gate is "similar" or "kana_variant";
            hinted|=SimilarityHint;
            return output;
        }
        if(!force)
        {
            // A near correction must repeat exactly. A clearly different new sentence
            // can itself jitter while settling; compare it to its first candidate only.
            bool consistent=false;
            if(samples!=0 && !revalidate && !validating && pendingNear==near && candidate?.Speaker==first?.Speaker)
            {
                if(pending==key)consistent=Nearby(candidate,first);
                else if(!near && tolerance>0 && !SemanticChange(pending,key))
                    consistent=Nearby(candidate,first) && Near(pending,key,tolerance) ||
                        basis.Length==1 && JapaneseVariant(pending,key,candidate,first)!=null;
            }
            if(!consistent){pending=key;candidate=first;since=now;samples=0;}
            validating=false;pendingNear=near;
            samples++;
            Comparison=Comparison with {CandidateMs=now-since,Samples=samples};
            Hold=revalidate || Hold || !near;
            bool noisy=near && (intermittent.Contains(key) || key.Length!=accepted.Length && key.Length>=16);
            int delay=key.Length==0?DropoutMs:noisy?2400:near?CorrectionMs:SettleMs;
            if(now-since<delay || samples<(near?3:2))
            {
                Reason=key.Length==0?"dropout":near?"correction":"settling";
                Suppressed=output.Length;return output;
            }
        }
        samples=0;Hold=validating=false;intermittent.Clear();
        if(key.Length==0){Reason="disappeared";accepted=acceptedSpelling="";anchor=null;hinted=false;return output=[];}
        Reason=force?"forced":"confirmed";
        // A manual correction replaces the comparison anchor; Session.Begin(force)
        // owns the new ticket. Preserve both history identity and the one-shot hint.
        if(!force || !(same || near)){revision++;hinted=false;}
        accepted=key;acceptedSpelling=spelling;anchor=first;
        var speakers=raw.Select(r=>r.Speaker).Where(s=>s.Length>0).Distinct().Take(2).ToArray();
        return Publish(zone,prefix,raw[0],raw.Select(LineText).ToArray(),speakers.Length==1?speakers[0]:null);
    }

    Tracked[] Publish(OcrZone zone,string prefix,Detection box,string[] lines,string? speaker)
    {
        var hint=zone.SourceHint(string.Join('\n',lines));
        var text=Tracker.MaskChatNames(lines,out bool chat);
        var kind=chat?"chat":"subtitle";
        var line=new Line(prefix+"block",revision,prefix+kind,kind,"",text,hint)
            {GlossarySpeaker=!chat?speaker:null};
        return output=[new Tracked(line,box with {Text=text})];
    }
}

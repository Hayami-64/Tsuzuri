namespace LingoLayer.Desktop;

// Live, fixed-zone batches. Only actual OCR observations reach this path.
// Keep an immutable display/translation anchor while collecting a replacement.
internal sealed partial class ZoneBatch
{
    const int EvidenceCount=7,Required=5,PlateauMs=400,FastMs=150,FallbackMs=1200;
    sealed record Observation(long At,string Text,double Confidence,string? Speaker,bool Dialogue);
    readonly List<Observation> observations=new(EvidenceCount);
    string lastBody="",peak="",votingBody="";
    long votingSince;
    long? lastGrowth,emptySince;

    static string Letters(string text)=>new(text.Where(char.IsLetterOrDigit).ToArray());

    void ResetEvidence()
    {
        observations.Clear();samples=0;emptySince=lastGrowth=null;
        lastBody=peak=votingBody="";votingSince=0;
    }

    // Use the longest observed prefix, not just the last length: a missed
    // character followed by its return is not another typewriter step.
    void ObserveGrowth(string body,long now)
    {
        if(body.Length==0)return;
        if(lastBody.Length>0 && body.Length>lastBody.Length && body.StartsWith(lastBody,StringComparison.Ordinal))
        {
            if(body.Length>peak.Length || !peak.StartsWith(body,StringComparison.Ordinal) && !CloseText(peak,body,2))
            {
                lastGrowth=now;peak=body;
                observations.Clear(); // Never let five old prefix votes win on the plateau.
            }
        }
        else if(peak.Length>0 && !peak.StartsWith(body,StringComparison.Ordinal) && !body.StartsWith(peak,StringComparison.Ordinal))
        {
            // A completely unrelated caption need not wait for the old one.
            if(!CloseText(peak,body,2)){lastGrowth=null;peak="";}
        }
        lastBody=body;
    }

    static bool CloseText(string a,string b,int edits)=>a==b || Math.Abs(a.Length-b.Length)<=edits &&
        Math.Max(a.Length,b.Length)<=512 && Distance(a,b)<=edits;

    bool Reuse(string key,string body,int tolerance)
    {
        if(accepted.Length==0)return false;
        if(accepted==key)return true;
        var previous=Letters(accepted);
        if(previous==body)return true;
        // A long sentence can gain a whole clause within the percentage budget.
        // Let that extension reach a vote even at 30%, unlike a stray 1–2 glyphs.
        if(body.Length>previous.Length+2 && body.StartsWith(previous,StringComparison.Ordinal))return false;
        return CloseText(accepted,key,Math.Max(accepted.Length,key.Length)*tolerance/100);
    }

    // Keep numbers, chat, choices, placeholders and tiny fragments on the five-vote path.
    static bool Dialogue(Detection[] rows,string text)=>rows.Length<=2 && text.Length<=240 &&
        !text.Any(char.IsDigit) && text.IndexOfAny([':', '：', '[', '【', '<', '{', '⟦', '⟧', '@', '＠'])<0 &&
        rows.All(r=>!Choice.IsMatch(r.Text.TrimStart())) &&
        rows.Sum(r=>r.Text.Count(char.IsLetter))>=4;

    static bool OpenQuote(string text)=>text.LastIndexOf('「')>text.LastIndexOf('」') ||
        text.LastIndexOf('『')>text.LastIndexOf('』') || text.LastIndexOf('（')>text.LastIndexOf('）');

    // A few pixels of vertical jitter can permute boxes on the same horizontal
    // line. Keep line boundaries and the detector's order for other scripts.
    static void OrderHorizontal(Detection[] rows)
    {
        for(int start=0,end;start<rows.Length;start=end)
        {
            var first=rows[start];
            end=start+1;
            while(end<rows.Length && Math.Abs(rows[end].Y-first.Y)*3<=Math.Min(first.Height,rows[end].Height))end++;
            if(end-start>1)Array.Sort(rows,start,end-start,ByX);
        }
    }
    static readonly IComparer<Detection> ByX=Comparer<Detection>.Create((a,b)=>a.X.CompareTo(b.X));

    bool Fast(Observation current)
    {
        if(!current.Dialogue || OpenQuote(current.Text))return false;
        for(int i=observations.Count-1;i>=0;i--)
        {
            var frame=observations[i];
            if(!frame.Dialogue || frame.Confidence<.90 || frame.Text!=current.Text || frame.Speaker!=current.Speaker)break;
            if(observations.Count-i>=3 && current.At-frame.At>=FastMs)return true;
        }
        // A horizontal line may flicker between one box and two. Require
        // matching content, not just similar lengths, across those splits.
        if(observations.Count<Required || current.Text.Contains('\n') || current.Confidence<.90 ||
            current.At-observations[^Required].At<PlateauMs)return false;
        int exact=0,matching=0;
        for(int i=observations.Count-Required;i<observations.Count;i++)
        {
            var frame=observations[i];
            if(!frame.Dialogue || frame.Confidence<.90 || frame.Speaker!=current.Speaker)return false;
            var flat=frame.Text.Replace("\n","");
            if(!CloseText(flat,current.Text,1) || SemanticChange(flat,current.Text))return false;
            if(flat==current.Text)matching++;
            if(frame.Text==current.Text)exact++;
        }
        return exact>=2 && matching>=3 && matching>exact;
    }

    // Only the episode clock outlives the window. A deadline is not evidence:
    // insist on a recent cluster and an actual, repeated single-line spelling.
    string? RepeatedFrame(long now)
    {
        if(now-votingSince<FallbackMs)return null;
        var recent=observations.Where(x=>x.At>=votingSince).ToArray();
        var body=Letters(recent[0].Text);
        if(recent.Length<Required || recent.Any(x=>!x.Dialogue || x.Text.Contains('\n') ||
            x.Text.Count(char.IsLetter)<8 || Letters(x.Text)!=body || SemanticChange(recent[0].Text,x.Text)))return null;
        var strong=recent.Where(x=>x.Confidence>=.85).ToArray();
        if(strong.Length<Required)return null;
        return strong.GroupBy(x=>x.Text).Where(g=>g.Count()>=2 && !OpenQuote(g.Key))
            .OrderByDescending(g=>"。！？!?…」』.”".Contains(g.Key[^1]))
            .ThenByDescending(g=>char.IsLetter(g.Key[0]) || "「『“".Contains(g.Key[0]))
            .ThenByDescending(g=>g.Count()).ThenByDescending(g=>g.Average(x=>x.Confidence))
            .ThenByDescending(g=>g.Last().At).Select(g=>g.Key).FirstOrDefault();
    }

    Tracked[] Keep(string reason,bool wait,bool hold)
    {
        Reason=reason;Hold=hold;Suppressed=output.Length;
        samples=wait?Math.Max(1,observations.Count):0;
        return output;
    }

    internal Tracked[] Observe(Detection[] rows,OcrZone zone,string prefix,long now,int tolerance,bool force,bool revalidate)
    {
        if(revalidate || force)ResetEvidence();
        if(force)return Update(rows,zone,prefix,now,tolerance,true,true);
        Suppressed=IgnoredMarks=0;Similarity=null;SimilarityHint=false;
        if(rows.Length>1 && zone.Language is "基础" or "日语" or "英语" && rows.All(r=>r.Width>=r.Height && r.Speaker.Length==0))
            OrderHorizontal(rows);
        string text=string.Join('\n',rows.Select(LineText));
        if(!text.Any(char.IsLetterOrDigit))text="";
        if(text.Length==0)
        {
            observations.Clear();Comparison=new("missing");
            if(output.Length==0){ResetEvidence();return Keep("empty",false,false);}
            if(now-(emptySince??=now)<DropoutMs)return Keep("dropout",true,true);
            ResetEvidence();accepted=acceptedSpelling="";anchor=null;hinted=false;output=[];
            return Keep("disappeared",false,false);
        }
        emptySince=null;
        var key=Tracker.ComparisonKey(text);
        string body=Letters(key);
        ObserveGrowth(body,now);
        var speakers=rows.Select(r=>r.Speaker).Where(s=>s.Length!=0).Distinct().Take(2).ToArray();
        var current=new Observation(now,text,rows.Min(r=>r.Confidence),speakers.Length==1?speakers[0]:null,
            speakers.Length<=1 && Dialogue(rows,text));
        // A fixed first body prevents a sequence of small edits from moving the
        // deadline to a different sentence. Evicting frame eight does not reset it.
        if(observations.Count!=0 && current.Speaker!=observations[^1].Speaker)observations.Clear();
        if(observations.Count==0 || !CloseText(votingBody,body,2))
        {
            // Restart only the timeout. One bad split must not erase otherwise
            // valid support for the ordinary five-out-of-seven vote.
            votingBody=body;votingSince=now;
        }
        if(observations.Count==EvidenceCount)observations.RemoveAt(0);
        observations.Add(current);
        Comparison=new("voting",CandidateMs:now-votingSince,Samples:observations.Count);
        bool growing=lastGrowth is long at && now-at<PlateauMs;
        // No position, digit or semantic override for tiny automatic changes.
        // Manual capture above is the explicit escape hatch for real edits.
        int allowed=Math.Max(accepted.Length,key.Length)*tolerance/100;
        bool close=Reuse(key,body,tolerance);
        if(close && !growing)
        {
            bool exact=accepted==key;
            if(!exact){SimilarityHint=!hinted;hinted=true;}
            Comparison=Comparison with {Gate=exact?"exact":"similar",Limit=allowed};
            // A single noisy frame may land just inside the old tolerance.
            // Keep the rolling votes; it must not erase support for a new line.
            votingSince=now;
            return Keep(exact?"reuse":"similar",false,false);
        }
        if(growing)
        {
            Comparison=Comparison with {Gate="growth",CandidateMs=now-lastGrowth!.Value};
            return Keep("growing",true,true);
        }
        string? voted=null;
        if(Fast(current))voted=text;
        else if(observations.Count>=Required && now-observations[0].At>=SettleMs)
            voted=TextVotes.Consensus(observations.Select(x=>x.Text).ToArray(),acceptedSpelling);
        voted??=RepeatedFrame(now);
        if(string.IsNullOrWhiteSpace(voted) || !voted.Any(char.IsLetterOrDigit))return Keep("voting",true,true);
        var votedKey=Tracker.ComparisonKey(voted);
        // The trailing window may still vote for yesterday's sentence on the
        // first frame of the next one. Do not publish it or release old work.
        if(!CloseText(votedKey,key,2) && Letters(votedKey)!=body)return Keep("voting",true,true);
        if(Reuse(votedKey,Letters(votedKey),tolerance))return Keep("voting",true,true);
        var candidates=observations.Where(x=>x.Text==voted).OrderByDescending(x=>x.Confidence).ToArray();
        string? speaker=candidates.FirstOrDefault()?.Speaker;
        // Never manufacture a chat identity, protected placeholder or speaker
        // by combining snippets of different versions.
        if(candidates.Length==0 && (voted.IndexOfAny([':', '：', '⟦','⟧'])>=0 || observations.Any(x=>x.Speaker!=null)))
            return Keep("voting",true,true);
        revision++;hinted=false;accepted=votedKey;acceptedSpelling=voted;anchor=rows[0];
        Reason="confirmed";Hold=false;
        ResetEvidence();lastBody=Letters(accepted);
        return Publish(zone,prefix,rows[0],voted.Split('\n'),speaker);
    }
}

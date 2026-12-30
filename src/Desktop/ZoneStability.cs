namespace LingoLayer.Desktop;

// A per-crop OCR filter. Compare with the last accepted layout, not the last noisy frame.
internal sealed class ZoneStability
{
    Detection[] anchor=[],candidate=[];
    long since;
    long? missingSince;
    int samples;
    public bool Waiting=>samples!=0;
    bool drifting;
    public bool StableCandidate=>ObservingGlyph && !drifting && candidate.Any(d=>d.Width<=1.35*d.Height || !ZoneBatch.Decoration(d.Text.Trim()));
    public bool ObservingGlyph {get;private set;}
    public bool HoldingLines=>missingSince!=null;

    static bool Tiny(Detection d)=>d.Text.Trim().Length<=2 && d.Speaker.Length==0 &&
        (!d.Text.Any(char.IsDigit) || d.Text.Length==1 && d.Width>d.Height) && !GameText.IsButton(d.Text);
    static string Body(Detection[] rows)=>Tracker.ComparisonKey(string.Concat(rows.Select(d=>d.Text.Trim())));
    // The same moving patch can decode alternately as a letter and a digit.
    // Compare an isolated wide digit as a glyph, never mask numbers inside a line.
    static string ComparisonText(Detection[] rows)=>string.Concat(rows.Select(d=>
        Tiny(d) && d.Text.Any(char.IsDigit)?"#":d.Text.Trim()));
    static bool Fixed(Detection a,Detection b)
    {
        int tolerance=Math.Max(2,Math.Min(a.Height,b.Height)/12);
        return Math.Abs(2*(a.X-b.X)+a.Width-b.Width)<=2*tolerance &&
               Math.Abs(2*(a.Y-b.Y)+a.Height-b.Height)<=2*tolerance &&
               Math.Abs(a.Width-b.Width)<=2*tolerance && Math.Abs(a.Height-b.Height)<=2*tolerance;
    }
    Detection[] Accept(Detection[] rows)
    {
        anchor=rows;candidate=[];samples=0;return rows;
    }
    // Batch has its own dropout clock. Keep confirmed lines through a short
    // gap without feeding the tracker invented confirmations or releasing work.
    public bool HoldLines(Detection[] rows,bool canHold,long now)
    {
        if(canHold && !rows.Any(d=>d.Text.Any(char.IsLetterOrDigit)) && now-(missingSince??=now)<420)return true;
        missingSince=null;
        return false;
    }
    public Detection[] Filter(Detection[] rows,int percent,long now,bool force,bool revalidate=false,Detection? visible=null)
    {
        // A refocus must not count time away towards a pending observation.
        if(revalidate){samples=0;candidate=[];}
        bool observing=ObservingGlyph && samples!=0;
        ObservingGlyph=false;
        if(!observing)drifting=false;
        if(force || rows.Length==0 || rows.Length>16 || rows.Any(d=>d.Text.Contains(':') || d.Text.Contains('：')))
            return Accept(rows);
        // Evidence about a box, not fuzzy text matching. At 0% the text
        // still has to match exactly, and the same geometry checks apply.
        var body=rows.Length>1?rows.FirstOrDefault(d=>d.Text.Length>=8):null;
        bool Suspect(Detection d)
        {
            var text=d.Text.Trim();
            if(text.Length!=1 || d.Speaker.Length!=0 || !char.IsLetterOrDigit(text[0]))return false;
            if(rows.Length>1 && (body==null || d.Y<body.Y+body.Height))return false;
            // A confirmed glyph returning during dropout must not wait again.
            if(visible!=null && visible.Text==d.Text && Fixed(visible,d) || anchor.Any(a=>a.Text==d.Text && Fixed(a,d)))return false;
            if(d.Confidence<.82)return true;
            // Compare against the first location, not a chain of small movements.
            if((observing?candidate:anchor).Any(a=>a.Text==d.Text))return true;
            if(body!=null)return d.Width>1.35*d.Height || d.Height>1.2*body.Height;
            // Isolated hotkeys often include the keycap in their box.
            return !char.IsAsciiLetterOrDigit(text[0]) && d.Width>1.35*d.Height;
        }
        var suspect=rows.Where(Suspect).ToArray();
        if(suspect.Length!=0)
        {
            if(!observing || candidate.Length!=suspect.Length || !candidate.Zip(suspect).All(p=>p.First.Text==p.Second.Text && Fixed(p.First,p.Second)))
            {drifting|=observing;candidate=suspect;since=now;samples=0;}
            if(++samples>=3 && now-since>=(body==null?400:1400))return Accept(rows);
            ObservingGlyph=true;
            return anchor=rows.Where(d=>!suspect.Contains(d)).ToArray();
        }
        if(observing){samples=0;candidate=[];}
        if(percent==0)return Accept(rows);
        var main=rows.Where(d=>!Tiny(d)).ToArray();
        if(main.Length==0 || !main.Any(d=>d.Text.Length>=8))return Accept(rows);
        var prior=anchor.Where(d=>!Tiny(d)).ToArray();
        if(prior.Length==0){prior=main;anchor=main;}
        // A shifted subtitle or a different speaker must establish a new anchor.
        var first=main[0];var before=prior[0];
        if(Math.Abs(first.Y-before.Y)>first.Height*.45 || Math.Abs(first.X-before.X)>first.Height*1.5 ||
            !main.Select(d=>d.Speaker).Where(s=>s.Length>0).SequenceEqual(prior.Select(d=>d.Speaker).Where(s=>s.Length>0)))
            return Accept(rows);
        string previous=Body(prior),current=Body(main);
        // Never swallow a typewriter suffix as a spurious independent box.
        if(previous!=current && !Tracker.Similar(previous,current,percent))return Accept(rows);
        var basis=anchor;
        string oldText=ComparisonText(basis),newText=ComparisonText(rows);
        if(oldText!=newText && !Tracker.Similar(oldText,newText,percent,allowSuffix:true))return Accept(rows);
        var oldSmall=basis.Where(Tiny).ToArray();var small=rows.Where(Tiny).ToArray();
        if(oldSmall.Length==0 && small.Length==0)
        {
            // A single sentence can be split into different numbers of boxes between frames.
            if(main.Length!=prior.Length || main.Zip(prior).All(p=>p.First.Text==p.Second.Text ||
                Tracker.Similar(p.Second.Text,p.First.Text,percent)))return Accept(basis);
            // A real short line changing next to a long one still needs to get through.
        }
        else if(oldSmall.Length==small.Length && oldSmall.Zip(small).All(p=>p.First.Text==p.Second.Text && Fixed(p.First,p.Second)))
            return Accept(basis);
        // For small additions/removals require stable geometry and text across time.
        if(samples==0 || rows.Length!=candidate.Length || !rows.Zip(candidate).All(p=>p.First.Text==p.Second.Text && (!Tiny(p.First) || Fixed(p.First,p.Second))))
        {
            candidate=rows;since=now;samples=1;
        }
        else if(++samples>=3 && now-since>=400)return Accept(rows);
        anchor=basis;
        return anchor;
    }
}

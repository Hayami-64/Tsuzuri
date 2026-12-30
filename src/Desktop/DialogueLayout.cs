namespace LingoLayer.Desktop;

// Work in crop coordinates. Keep chat, separate speakers, menu options and
// independent text blocks out of the visual-novel paragraph heuristic.
internal static class DialogueLayout
{
    const string Markers="▼▽▾▿▶▷►◀◁◢◣◆◇√";
    static bool Kana(char c)=>c is >= 'ぁ' and <= 'ヿ' or >= 'ｦ' and <= 'ﾟ';
    static bool Japanese(string text)=>text.Any(Kana) && !text.Contains(':') && !text.Contains('：') && !GameText.IsButton(text);
    static bool Ruby(Detection d,Detection line)=>d.Text.Length<=16 && d.Text.All(Kana) &&
        d.Height<=line.Height*.57 && d.X>=line.X-line.Height*.2 && d.X+d.Width<=line.X+line.Width+line.Height*.2 &&
        d.Y<line.Y && Math.Abs(d.Y+d.Height-line.Y)<=line.Height*.38 && line.Text.Any(c=>c is >= '一' and <= '鿿');

    // Detector boxes on the same baseline often differ by a few pixels in Y.
    // Re-read close fragments together so punctuation in the gap isn't lost.
    internal static Detection[] RejoinLine(OpenCvSharp.Mat image,Detection[] input,Func<OpenCvSharp.Mat,(string Text,double Score)> recognize)
    {
        if(input.Length<2 || !input.Any(d=>Japanese(d.Text)))return input;
        var rows=input.OrderBy(d=>d.X).ToList();
        for(int i=0;i<rows.Count;i++)
        {
            var left=rows[i];
            if(!Japanese(left.Text) || left.Text.EndsWith('」') || left.Text.EndsWith('』'))continue;
            for(int j=i+1;j<rows.Count;j++)
            {
                var right=rows[j];
                int em=Math.Min(left.Height,right.Height),gap=right.X-left.X-left.Width;
                if(gap>em)break;
                if(gap< -em*.15 || !Japanese(right.Text) || right.Text.StartsWith('「') || right.Text.StartsWith('『') ||
                   Math.Max(left.Height,right.Height)>em*1.35 || Math.Abs(left.Y+left.Height*.5-right.Y-right.Height*.5)>em*.25 ||
                   Math.Max(left.Width,right.Width)<em*6)continue;
                int top=Math.Min(left.Y,right.Y),bottom=Math.Max(left.Y+left.Height,right.Y+right.Height);
                var box=new OpenCvSharp.Rect(left.X,top,right.X+right.Width-left.X,bottom-top);
                if(box.Width>box.Height*60)continue;
                using var crop=new OpenCvSharp.Mat(image,box);
                var (text,score)=recognize(crop);
                if(score<.87 || !text.StartsWith(left.Text,StringComparison.Ordinal) || !text.EndsWith(right.Text,StringComparison.Ordinal) ||
                   text.Length<left.Text.Length+right.Text.Length || text.Length>left.Text.Length+right.Text.Length+2)continue;
                rows[i]=new(text,box.X,box.Y,box.Width,box.Height,score);
                rows.RemoveAt(j);i--;break;
            }
        }
        return rows.OrderBy(d=>d.Y).ThenBy(d=>d.X).ToArray();
    }

    // Read quoted speech in visual order, independent of the detector's line breaks.
    static Detection[] Speech(Detection[] input)
    {
        var sorted=input.OrderBy(d=>d.Y+d.Height*.5).ToList();
        var ordered=new List<Detection>();
        while(sorted.Count>0)
        {
            var first=sorted[0];
            var band=sorted.Where(d=>Math.Abs(d.Y+d.Height*.5-first.Y-first.Height*.5)<=Math.Min(d.Height,first.Height)*.45).OrderBy(d=>d.X).ToList();
            ordered.AddRange(band);foreach(var d in band)sorted.Remove(d);
        }
        List<Detection> output=[];
        for(int i=0;i<ordered.Count;i++)
        {
            var start=ordered[i];var text=start.Text.Trim();
            if(text.Length==0 || text[0] is not ('「' or '『')){output.Add(start);continue;}
            char end=text[0]=='「'?'」':'』';
            var last=start;var merged=start;int j=i;
            while(!text.Contains(end) && j+1<ordered.Count)
            {
                var d=ordered[j+1];string next=d.Text.Trim();
                if(next.Length==0 || next[0] is '「' or '『' || next.Contains(':') || next.Contains('：') || GameText.IsButton(next) ||
                   d.Height<start.Height*.63 || d.Height>start.Height*1.48)break;
                double dy=d.Y+d.Height*.5-last.Y-last.Height*.5;
                int gap=d.X-last.X-last.Width;
                if(dy<start.Height*.55 ? gap< -start.Height*.5 || gap>start.Height*3 :
                    dy>start.Height*1.95 || d.X<start.X-1.6*start.Height || d.X>merged.X+merged.Width+start.Height)break;
                text+=next;int x=Math.Min(d.X,merged.X),y=Math.Min(d.Y,merged.Y);
                merged=merged with {Text=text,X=x,Y=y,Width=Math.Max(merged.X+merged.Width,d.X+d.Width)-x,
                    Height=Math.Max(merged.Y+merged.Height,d.Y+d.Height)-y,Confidence=Math.Min(merged.Confidence,d.Confidence)};
                last=d;j++;
            }
            if(!text.Contains(end) || !Japanese(text)){output.Add(start);continue;}
            if(output.LastOrDefault() is {} name && name.Text.Length is >0 and <=10 && name.Text.All(c=>Kana(c) || c is >= '一' and <= '鿿' or '・') &&
               !GameText.IsButton(name.Text) && name.Height<=start.Height*1.15 && name.Width<=start.Height*7 &&
               Math.Abs(name.X-start.X)<=start.Height*2 && name.Y<start.Y && start.Y-name.Y<=start.Height*2.3 && name.Y+name.Height<=start.Y+start.Height*.25)
            {
                output.RemoveAt(output.Count-1);merged=merged with{Speaker=name.Text};
            }
            output.Add(merged);i=j;
        }
        return output.ToArray();
    }

    public static Detection[] Join(Detection[] input)
    {
        if(input.Length>1 && input.Any(d=>Japanese(d.Text)))
        {
            var main=input.Where(d=>Japanese(d.Text) && d.Width>d.Height*3).ToArray();
            input=input.Where(d=>!((d.Text.Trim().Length==1 && "▼▽▾▿√-".Contains(d.Text.Trim())) && main.Any(row=>
                d.X>=row.X+row.Width && d.X<=row.X+row.Width+2*row.Height && d.Y>=row.Y-row.Height*.25 && d.Y<=row.Y+row.Height && d.Height<=row.Height))).ToArray();
        }
        if(!input.Any(d=>Japanese(d.Text))) return input;
        List<Detection> output=[];
        Detection? last=null;
        var body=input.Where(d=>!input.Any(line=>Ruby(d,line))).ToArray();
        if(body.Any(d=>d.Text.TrimStart().StartsWith('「') || d.Text.TrimStart().StartsWith('『')))body=Speech(body);
        foreach(var d in body.OrderBy(d=>d.Y).ThenBy(d=>d.X))
        {
            string text=d.Text.Trim();
            if(text.Length==0 || text.All(Markers.Contains))continue;
            if(last!=null && Japanese(last.Text) && d.Height<last.Height*.48 && d.Width<last.Height*.55 &&
                Math.Abs(d.X-last.X-last.Width)<last.Height*.45 && d.Y>last.Y+last.Height*.45 &&
                d.Y<last.Y+last.Height && text is "O" or "o" or "〇" or "。")
            {
                if(!output[^1].Text.EndsWith('。')) output[^1]=output[^1] with {Text=output[^1].Text+"。"};
                continue;
            }
            if(Japanese(text)) text=text.TrimEnd(Markers.ToCharArray()).TrimEnd();
            var row=d with {Text=text};
            if(last!=null && Japanese(last.Text) && Japanese(text) && last.Text.Length>=8 &&
                !"。！？!?」』…".Contains(last.Text[^1]) && !"「『【".Contains(text[0]) &&
                Math.Abs(d.X-last.X)<=last.Height*1.2 && d.Height>=last.Height*.7 && d.Height<=last.Height*1.35 &&
                d.Y-last.Y>=last.Height*.75 && d.Y-last.Y<=last.Height*1.75)
            {
                var prev=output[^1];int x=Math.Min(prev.X,row.X);
                output[^1]=prev with {Text=prev.Text+text,X=x,Width=Math.Max(prev.X+prev.Width,row.X+row.Width)-x,
                    Height=row.Y+row.Height-prev.Y,Confidence=Math.Min(prev.Confidence,row.Confidence)};
            }
            else output.Add(row);
            last=row;
        }
        return output.ToArray();
    }

    // A bright down arrow can be boxed as a separate glyph before we have a prior frame.
    // Check its silhouette, not the OCR guess (which can be a real letter or digit).
    internal static bool CursorBox(OpenCvSharp.Mat image,OpenCvSharp.Rect box)
    {
        int pad=Math.Max(4,box.Height/4);
        var rect=new OpenCvSharp.Rect(box.X-pad,box.Y-pad,box.Width+2*pad,box.Height+2*pad)
            & new OpenCvSharp.Rect(0,0,image.Width,image.Height);
        using var crop=new OpenCvSharp.Mat(image,rect);
        using var gray=crop.CvtColor(OpenCvSharp.ColorConversionCodes.BGR2GRAY);
        using var mask=gray.Threshold(210,255,OpenCvSharp.ThresholdTypes.Binary);
        foreach(var contour in mask.FindContoursAsArray(OpenCvSharp.RetrievalModes.External,OpenCvSharp.ContourApproximationModes.ApproxSimple))
        {
            var b=OpenCvSharp.Cv2.BoundingRect(contour);
            if(b.Width<Math.Max(7,box.Width*.65) || b.Height<Math.Max(5,box.Height*.4) || b.Width<b.Height*.85 || b.Width>b.Height*2.1)continue;
            var triangle=OpenCvSharp.Cv2.ApproxPolyDP(contour,b.Width*.085,true);
            if(triangle.Length!=3 || OpenCvSharp.Cv2.ContourArea(contour)<b.Width*b.Height*.34)continue;
            var points=triangle.OrderBy(p=>p.Y).ToArray();
            if(points[1].Y-points[0].Y<=b.Height*.2 && Math.Abs(points[1].X-points[0].X)>b.Width*.75 &&
               Math.Abs(points[2].X-b.X-b.Width*.5)<b.Width*.22)return true;
        }
        return false;
    }

    // Only ignore a compact, solid, tapering triangle at the last line's tail.
    // A new letter, punctuation or a wider edit must still trigger recognition.
    public static bool OnlyTriangle(Pixels frame,Pixels old,int x,int y,Detection tail)
    {
        int w=old.Width,h=old.Height,em=tail.Height;
        int l=w,r=-1,t=h,b=-1;
        int end=tail.X+tail.Width,top=tail.Y;
        for(int j=0;j<h;j++)
        {
            var a=frame.Bgra.AsSpan(((y+j)*frame.Width+x)*4,w*4);
            var prev=old.Bgra.AsSpan(j*w*4,w*4);
            if(a.SequenceEqual(prev)) continue;
            if(j<top-em/4 || j>top+em+em/4)return false;
            for(int k=0;k<w;k++)
            {
                int i=k*4;
                if(a[i]==prev[i] && a[i+1]==prev[i+1] && a[i+2]==prev[i+2])continue;
                if(k<end-em*1.2 || k>end+em*2) return false;
                l=Math.Min(l,k);r=Math.Max(r,k);t=Math.Min(t,j);b=j;
            }
        }
        int dw=r-l+1,dh=b-t+1;
        if(dw<5 || dh<5 || dh>em || dw>em*1.2 || dw<dh*.6 || dw>dh*2)return false;
        int area=0,upper=0,lower=0;
        for(int j=t;j<=b;j++)
        {
            int count=0;
            for(int k=l;k<=r;k++)
                if(Math.Abs(frame.Bgra[((y+j)*frame.Width+x+k)*4+1]-old.Bgra[(j*w+k)*4+1])>48)count++;
            area+=count;
            if(j-t<dh/3)upper+=count;
            if(b-j<dh/3)lower+=count;
        }
        if(area>dw*dh*.27 && area<dw*dh*.72 && upper>lower*2)
        {
            if(l>=end-em/4)return true;
            if(r<end-em/4)return false;
            using var source=OpenCvSharp.Mat.FromPixelData(h,w,OpenCvSharp.MatType.CV_8UC4,old.Bgra);
            return CursorBox(source,new(l,t,dw,dh));
        }
        // When a white arrow jumps between two positions, the difference is
        // two overlapping triangles. Require both silhouettes, not just a small edit.
        if(dh<em*.3 || dw<em*.25 || dw>em || r<end-em/4)return false;
        var box=new OpenCvSharp.Rect(l,t,dw,dh);
        using var before=OpenCvSharp.Mat.FromPixelData(h,w,OpenCvSharp.MatType.CV_8UC4,old.Bgra);
        using var after=OpenCvSharp.Mat.FromPixelData(frame.Height,frame.Width,OpenCvSharp.MatType.CV_8UC4,frame.Bgra);
        return CursorBox(before,box) && CursorBox(after,new(x+l,y+t,dw,dh));
    }
}

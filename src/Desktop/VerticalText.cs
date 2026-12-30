using OpenCvSharp;

namespace LingoLayer.Desktop;

// Vertical CJK has upright glyphs: rotate neither the image nor the letters.
// Split on low-ink gutters and reflow a column into a normal recognizer strip.
internal static class VerticalText
{
    internal const string Japanese="日语 · 竖排",Chinese="中文 · 竖排";
    static List<(int Start,int End)> Runs(int[] counts,int threshold,int gap)
    {
        var ranges=new List<(int Start,int End)>();
        int start=-1,last=-1;
        for(int i=0;i<counts.Length;i++)
        {
            if(counts[i]<threshold)continue;
            if(start>=0 && i-last>gap+1){ranges.Add((start,last+1));start=-1;}
            if(start<0)start=i;
            last=i;
        }
        if(start>=0)ranges.Add((start,last+1));
        return ranges;
    }
    // Estimate a repeated baseline from ink density instead of mistaking tiny gaps
    // inside kanji for character boundaries. The pitch can be fractional after zooming.
    static List<(int Start,int End)>? Grid(int[] ink,int width,int top,int bottom)
    {
        int length=bottom-top;
        if(length<width*4 || width>120 || length>6000)return null;
        double best=0,pitch=0,phase=0;
        double total=ink.Sum();
        for(double step=width*.91;step<=width*1.56;step+=Math.Max(.035,width*.003))
        {
            double c=0,s=0;
            for(int i=top;i<bottom;i++)
            {
                (double sin,double cos)=Math.SinCos(i*Math.Tau/step);
                c+=ink[i]*cos;s+=ink[i]*sin;
            }
            double strength=Math.Sqrt(c*c+s*s)/total;
            if(strength>best){best=strength;pitch=step;phase=(Math.Atan2(s,c)/Math.Tau+.5)*step;}
        }
        if(best<.14)return null;
        var cells=new List<(int,int)>();
        for(double cut=phase-pitch;cut<bottom;cut+=pitch)
        {
            int a=Math.Max(0,(int)Math.Round(cut)),b=Math.Min(ink.Length,(int)Math.Round(cut+pitch));
            if(b-a<pitch*.58 || b<=top || a>=bottom)continue;
            if(ink.AsSpan(a,b-a).IndexOfAnyExcept(0)>=0)cells.Add((a,b));
        }
        return cells.Count>=4?cells:null;
    }
    public static Detection[] Read(Mat image,Func<Mat,(string Text,double Score)> recognize,bool forced)
    {
        int w=image.Width,h=image.Height;
        if(w<8 || h<16)return [];
        using var gray=image.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var binary=new Mat();
        Cv2.Threshold(gray,binary,0,255,ThresholdTypes.Otsu|ThresholdTypes.Binary);
        if(Cv2.CountNonZero(binary)>w*h/2){Cv2.BitwiseNot(binary,binary);}
        else Cv2.BitwiseNot(gray,gray);
        binary.GetArray(out byte[] mask);
        var counts=new int[w];
        for(int i=0;i<mask.Length;i++)if(mask[i]!=0)counts[i%w]++;
        var columns=Runs(counts,Math.Max(1,h/100),Math.Clamp(w/100,2,4)).Where(c=>c.End-c.Start>=6).Reverse().ToArray();
        if(columns.Length is 0 or >32)return [];
        int typical=columns.Select(c=>c.End-c.Start).Order().ElementAt(columns.Length/2);
        bool page=columns.Length>=2 && typical*3<h && columns.Count(c=>Math.Abs(c.End-c.Start-typical)<=typical*.4)>=columns.Length*.6;
        if(!forced && !page && h<w*1.6)return [];
        // A badge or marginal note touching two otherwise regularly spaced columns
        // must not turn them into one column. Recover their gutter from nearby peaks.
        if(page && columns.Length>=4)
        {
            var narrow=columns.Where(c=>Math.Abs(c.End-c.Start-typical)<=typical*.35).ToArray();
            if(narrow.Length>=3)
            {
                var steps=narrow.Zip(narrow.Skip(1),(a,b)=>a.Start-b.Start).Order().ToArray();
                int stride=steps[steps.Length/2];
                if(stride>typical && stride<typical*3)
                {
                    var recovered=new List<(int Start,int End)>();
                    foreach(var c in columns)
                    {
                        int span=c.End-c.Start;
                        if(Math.Abs(span-stride-typical)<=typical*.35)
                        {
                            recovered.Add((c.End-typical,c.End));
                            recovered.Add((c.Start,c.Start+typical));
                        }
                        else recovered.Add(c);
                    }
                    columns=recovered.ToArray();
                }
            }
        }
        if(!forced && page)
        {
            int horizontalGaps=0;
            for(int i=0;i<h;i++)if(mask.AsSpan(i*w,w).IndexOfAnyExcept((byte)0)<0)horizontalGaps++;
            if(horizontalGaps>h*.45 && w>h)return [];
        }
        var result=new List<Detection>();
        foreach(var (x,end) in columns)
        {
            int width=end-x;
            var lines=new int[h];
            for(int y=0;y<h;y++)for(int j=x;j<end;j++)if(mask[y*w+j]!=0)lines[y]++;
            var parts=Runs(lines,Math.Max(1,width/24),Math.Max(1,width/12));
            if(parts.Count==0)continue;
            int top=parts[0].Start,bottom=parts[^1].End;
            if(!forced && bottom-top<width*2.1)continue;
            // Join detached radicals; split touching characters near the local projection minimum.
            var cells=new List<(int Start,int End)>();
            foreach(var (begin,stop) in parts)
            {
                int start=begin;
                if(cells.Count>0 && stop-cells[^1].Start<=width*1.08 && start-cells[^1].End<=width*.28)
                {start=cells[^1].Start;cells.RemoveAt(cells.Count-1);}
                while(stop-start>width*1.55)
                {
                    int lo=start+(int)(width*.75),hi=Math.Min(stop-1,start+(int)(width*1.34));
                    int cut=Enumerable.Range(lo,hi-lo+1).MinBy(y=>lines[y]+Math.Abs(y-start-width)*.25);
                    cells.Add((start,cut));start=cut;
                }
                cells.Add((start,stop));
            }
            var grid=Grid(lines,width,top,bottom);
            if(grid!=null)cells=grid;
            if(cells.Count is <2 or >160 || !forced && cells.Count<3)continue;
            string content="";double confidence=0;
            foreach(var chunk in cells.Chunk(42))
            {
                using var strip=new Mat(48,44*chunk.Length+8,MatType.CV_8UC3,Scalar.White);
                int left=4;
                foreach(var (start,stop) in chunk)
                {
                    double zoom=40.0/Math.Max(width,stop-start);
                    int cw=Math.Max(1,(int)Math.Round(width*zoom)),ch=Math.Max(1,(int)Math.Round((stop-start)*zoom));
                    using var glyph=new Mat(gray,new Rect(x,start,width,stop-start));
                    using var scaled=glyph.Resize(new Size(cw,ch),0,0,InterpolationFlags.Cubic);
                    if(width<=24)scaled.ConvertTo(scaled,MatType.CV_8UC1,1.6,-149);
                    using var slot=new Mat(strip,new Rect(left+(44-cw)/2,(48-ch)/2,cw,ch));
                    Cv2.CvtColor(scaled,slot,ColorConversionCodes.GRAY2BGR);
                    left+=44;
                }
                var read=recognize(strip);
                content+=read.Text;confidence+=read.Score*chunk.Length;
            }
            confidence/=cells.Count;
            if(confidence>=((forced || page) ? .62 : .82) && content.Any(c=>c is >= 'ぁ' and <= 'ヿ' or >= '㐀' and <= '鿿'))
                result.Add(new(content.Normalize(),x,top,width,bottom-top,confidence));
        }
        if(!forced && page && result.Count<Math.Max(2,columns.Length/2))return [];
        if(result.Count<2)return result.ToArray();
        int minX=result.Min(r=>r.X),minY=result.Min(r=>r.Y);
        return [new(string.Concat(result.Select(r=>r.Text)),minX,minY,result.Max(r=>r.X+r.Width)-minX,result.Max(r=>r.Y+r.Height)-minY,result.Average(r=>r.Confidence))];
    }
}

using OpenCvSharp;
using Sdcb.PaddleOCR;

namespace LingoLayer.Desktop;

// Cheap alternative to full page detection for aligned, well separated dialogue.
// Return null on ambiguous layout so menus and chat keep the normal detector.
internal static class DialogueBands
{
    public static Detection[]? TryRead(Mat image,Func<Mat,(string Text,double Score)> recognize)
    {
        if(TryBands(image,recognize,83) is { } clear)return clear;
        return TryBands(image,recognize,50);
    }
    static Detection[]? TryBands(Mat image,Func<Mat,(string Text,double Score)> recognize,int threshold)
    {
        using var gray=image.CvtColor(ColorConversionCodes.BGR2GRAY);
        gray.GetArray(out byte[] data);
        int w=image.Width,h=image.Height;
        List<(int Top,int Bottom)> bands=[];
        for(int y=0;y<h;y++)
        {
            int hits=0;
            for(int i=y*w+2;i<(y+1)*w-2;i++)
                if(Math.Abs(data[i-1]-data[i+1])>threshold)hits++;
            if(hits<Math.Max(5,w/100))continue;
            if(bands.Count==0 || y-bands[^1].Bottom>2)bands.Add((y,y));
            else bands[^1]=(bands[^1].Top,y);
        }
        if(bands.Count is <2 or >8)return null;
        int em=bands.Max(b=>b.Bottom-b.Top+1);
        if(em is <14 or >80)return null;
        List<Rect> lines=[];
        foreach(var (top,bottom) in bands)
        {
            int height=bottom-top+1;
            if(height<em*.48)continue; // furigana above larger text
            if(height<em*.78)return null;
            int left=w,right=-1;
            for(int x=2;x<w-2;x++)
            {
                int hits=0;
                for(int i=top*w+x;i<=bottom*w+x;i+=w)
                    if(Math.Abs(data[i-1]-data[i+1])>threshold)hits++;
                if(hits<2)continue;
                if(right>=0 && x-right>2*em)return null;
                left=Math.Min(left,x);right=x;
            }
            if(right-left<2*em)return null;
            if(lines.Count>0 && (Math.Abs(left-lines[0].X)>em || top-lines[^1].Y>em*1.9))return null;
            lines.Add(new(left,top,right-left+1,height));
        }
        if(lines.Count is <2 or >4 || lines[0].Width<em*8)return null;
        var result=new List<Detection>();
        foreach(var line in lines)
        {
            int pad=Math.Max(3,em/7);
            var box=new Rect(line.X-pad,line.Y-pad,line.Width+2*pad,line.Height+2*pad) & new Rect(0,0,w,h);
            using var crop=new Mat(image,box);
            var match=recognize(crop);
            if(match.Score<.88 || string.IsNullOrWhiteSpace(match.Text) || !match.Text.Any(c=>c is >= 'ぁ' and <= 'ヿ'))return null;
            result.Add(new(match.Text.Normalize(),box.X,box.Y,box.Width,box.Height,match.Score));
        }
        return DialogueLayout.Join(result.ToArray()).Length==1?result.ToArray():null;
    }
}

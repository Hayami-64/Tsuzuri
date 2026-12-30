using OpenCvSharp;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;

namespace LingoLayer.Desktop;

// Repair is a sparse, transparent overlay; never modify the captured frame itself.
internal sealed record GlyphPatch(int X,int Y,BitmapSource Repair,Int32Rect Bounds,byte[] Mask,
    Color Ink,Color Edge,double Outline)
{
    public static GlyphPatch? Analyze(Pixels frame,Tracked row)
    {
        var d=row.Box;
        bool button=row.Line.Kind=="button";
        if(d.Height is <5 or >256 || d.Width is <3 or >8192 || d.X<0 || d.Y<0 ||
            d.X+d.Width>frame.Width || d.Y+d.Height>frame.Height) return null;
        int pad=Math.Max(5,d.Height/2),x0=Math.Max(0,d.X-pad),y0=Math.Max(0,d.Y-pad);
        int w=Math.Min(frame.Width,d.X+d.Width+pad)-x0,h=Math.Min(frame.Height,d.Y+d.Height+pad)-y0;
        int left=d.X-x0,top=d.Y-y0,right=left+d.Width,bottom=top+d.Height;
        using var src=Mat.FromPixelData(frame.Height,frame.Width,MatType.CV_8UC4,frame.Bgra);
        using var crop=new Mat(src,new OpenCvSharp.Rect(x0,y0,w,h));
        using var gray=crop.CvtColor(ColorConversionCodes.BGRA2GRAY);
        gray.GetArray(out byte[] lum);
        int[] hist=new int[256];
        for(int y=top;y<bottom;y++) for(int x=left;x<right;x++) hist[lum[y*w+x]]++;
        int Level(double fraction)
        {
            int n=(int)(fraction*d.Width*d.Height);
            for(int j=0;j<256;j++) if((n-=hist[j])<0) return j;
            return 255;
        }
        int mid=Level(.5),dark=Level(.045),light=Level(.955);
        // With heavy strokes the interior median may be ink. Use the horizontal
        // margins as a second vote only when the histogram is strongly bimodal.
        if(light-dark>70 && Math.Min(mid-dark,light-mid)<12)
        {
            var margins=new byte[d.Width*2];
            Array.Copy(lum,top*w+left,margins,0,d.Width);
            Array.Copy(lum,(bottom-1)*w+left,margins,d.Width,d.Width);
            Array.Sort(margins);
            mid=margins[d.Width];
        }
        bool inverse=light-mid>mid-dark;
        int ink=inverse?light:dark;
        if(Math.Abs(mid-ink)<38) return null;
        using var binary=gray.Threshold((mid+ink)*.5,255,inverse?ThresholdTypes.Binary:ThresholdTypes.BinaryInv);
        using var labels=new Mat();using var stats=new Mat();using var centers=new Mat();
        int n=Cv2.ConnectedComponentsWithStats(binary,labels,stats,centers);
        labels.GetArray(out int[] ids);
        bool[] keep=new bool[n];
        // Drop rails, neighboring lines and solid objects. A connected final letter
        // can extend beyond the OCR box (common after splitting a merged toolbar).
        for(int id=1;id<n;id++)
        {
            int x=stats.At<int>(id,0),y=stats.At<int>(id,1),cw=stats.At<int>(id,2),ch=stats.At<int>(id,3);
            if(stats.At<int>(id,4)<2 || ch>d.Height*1.12 || y<top-d.Height*.1 || y+ch>bottom+d.Height*.1 ||
                cw>d.Height*3 || x+cw<=left || x>=right+(button?d.Height*.25:0) || x+cw>right+pad || x<left-(button?d.Height*.25:row.Line.Kind=="chat"?d.Height*.2:1)) continue;
            keep[id]=true;
        }
        var core=new byte[w*h];
        for(int i=0;i<core.Length;i++) if(keep[ids[i]]) core[i]=255;
        // The chat prefix was estimated by character count, not glyph advances.
        // Admit a connected stroke straddling that boundary, not the preceding name.
        int tolerance=row.Line.Kind=="chat" ? d.Height/5 : 0;
        int start=button?ButtonStart(core,w,h,d.Height):Math.Max(0,left-tolerance);
        int l=w,r=-1,t=h,b=-1,count=0;
        for(int y=0;y<h;y++) for(int x=0;x<w;x++)
        {
            if(x<start) core[y*w+x]=0;
            if(core[y*w+x]==0) continue;
            l=Math.Min(l,x);r=Math.Max(r,x);t=Math.Min(t,y);b=Math.Max(b,y);count++;
        }
        int tw=r-l+1,th=b-t+1;
        if(tw<d.Width*.23 || th<d.Height*.25 || count<Math.Max(5,d.Width*d.Height*.012) || count>tw*th*.84) return null;
        var tight=new byte[tw*th];
        for(int j=0;j<th;j++) Array.Copy(core,(j+t)*w+l,tight,j*tw,tw);
        Color Average(Func<int,bool> take,Color fallback)
        {
            long red=0,green=0,blue=0,total=0;
            for(int j=0;j<core.Length;j++) if(take(j))
            {
                int i=((j/w+y0)*frame.Width+x0+j%w)*4;
                red+=frame.Bgra[i+2];green+=frame.Bgra[i+1];blue+=frame.Bgra[i];total++;
            }
            return total==0?fallback:Color.FromRgb((byte)(red/total),(byte)(green/total),(byte)(blue/total));
        }
        Color foreground=Average(i=>core[i]!=0 && Math.Abs(lum[i]-ink)<=14,inverse?Colors.White:Colors.Black);
        // Sample the opposite-contrast halo independently of the ink. Bright
        // background alone must not be mistaken for a white outline.
        using var mask=Mat.FromPixelData(h,w,MatType.CV_8UC1,core);
        using var kernel=Cv2.GetStructuringElement(MorphShapes.Ellipse,new OpenCvSharp.Size(5,5));
        using var ring=mask.Dilate(kernel);
        ring.GetArray(out byte[] halo);
        int edgeCount=0,band=0;
        bool EdgeAt(int i)=>halo[i]!=0 && core[i]==0 && (inverse?mid-lum[i]:lum[i]-mid)>25;
        for(int i=0;i<core.Length;i++) if(halo[i]!=0 && core[i]==0) {band++;if(EdgeAt(i)) edgeCount++;}
        double outline=edgeCount>band*.17 ? Math.Clamp(2.8*edgeCount/band,.7,2) : 0;
        var edge=outline>0?Average(EdgeAt,inverse?Colors.Black:Colors.White):Colors.Transparent;
        int radius=outline>0 ? (int)Math.Ceiling(outline)+1 : 1;
        using var brush=Cv2.GetStructuringElement(MorphShapes.Ellipse,new OpenCvSharp.Size(radius*2+1,radius*2+1));
        using var erase=mask.Dilate(brush);
        erase.GetArray(out byte[] alpha);
        // Keep both the icon and the speaker prefix outside the repair mask.
        if(button || row.Line.Kind=="chat")
            for(int y=0;y<h;y++) Array.Clear(alpha,y*w,Math.Max(0,start-1));
        using var constrained=Mat.FromPixelData(h,w,MatType.CV_8UC1,alpha);
        using var bgr=crop.CvtColor(ColorConversionCodes.BGRA2BGR);
        using var restored=new Mat();
        Cv2.Inpaint(bgr,constrained,restored,Math.Clamp(th/8,2,5),InpaintMethod.NS);
        using var rgba=restored.CvtColor(ColorConversionCodes.BGR2BGRA);
        rgba.GetArray(out Vec4b[] result);
        for(int i=0;i<alpha.Length;i++) if(alpha[i]==0) result[i]=default;
        var data=System.Runtime.InteropServices.MemoryMarshal.AsBytes(result.AsSpan()).ToArray();
        var repair=BitmapSource.Create(w,h,96,96,PixelFormats.Pbgra32,null,data,w*4);repair.Freeze();
        return new(x0,y0,repair,new(l+x0,t+y0,tw,th),tight,foreground,edge,outline);
    }

    static int ButtonStart(byte[] mask,int w,int h,int height)
    {
        // Locate a separate leading pictogram by projection, not the translated
        // label's character count. Paired small arrows can form a single icon.
        List<(int X,int Right,int Height)> runs=[];
        for(int x=0;x<w;x++)
        {
            int top=h,bottom=-1;
            for(int y=0;y<h;y++) if(mask[y*w+x]!=0) {top=Math.Min(top,y);bottom=y;}
            if(bottom<0) continue;
            if(runs.Count==0 || x>runs[^1].Right+1) runs.Add((x,x+1,bottom-top+1));
            else runs[^1]=(runs[^1].X,x+1,Math.Max(runs[^1].Height,bottom-top+1));
        }
        if(runs.Count<2) return 0;
        var first=runs[0];
        for(int i=1;i<Math.Min(3,runs.Count);i++)
        {
            int span=runs[i-1].Right-first.X,gap=runs[i].X-runs[i-1].Right;
            if(span>height*1.08) break;
            if(span>=height*.55 && (first.Height>=height*.63 || gap>=height*.19) && runs[^1].Right-runs[i].X>=height*.85)
                return runs[i].X;
        }
        return first.X;
    }
}

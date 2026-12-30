using System.Text.Json.Serialization;
using OpenCvSharp;

namespace LingoLayer.Desktop;

internal enum OcrFilter { Off, Auto, Contrast, Light, Dark, Color }

internal sealed record OcrOptions
{
    public OcrFilter Filter {get;init;}
    public bool Upscale {get;init;}
    public int Threshold {get;init;}=128;
    public int Rgb {get;init;}=0xffffff;
    public int Tolerance {get;init;}=40;
    [JsonIgnore]
    public bool Valid=>Enum.IsDefined(Filter) && Threshold is >=0 and <=255 &&
        Rgb is >=0 and <=0xffffff && Tolerance is >=0 and <=255;
}

internal static class OcrEnhance
{
    // Bound added BGRA storage to 32 MiB (plus a small input-sized buffer for zoom).
    internal static bool Fits(int width,int height)=>width is >0 and <=8192 && height is >0 and <=8192 &&
        (long)width*height<=8_388_608;

    internal static bool Readable(Pixels p)=>p.Width>0 && p.Height>0 && p.Bgra!=null &&
        (long)p.Width*p.Height<=p.Bgra.Length/4;

    public static Detection[] Scan(Vision v,Pixels input,string language,OcrOptions options)
    {
        if(!Readable(input))return [];
        var prepared=Prepare(input,options);
        var rows=v.Scan(prepared,language);
        return prepared.Width==input.Width?rows:Restore(rows,input.Width,input.Height);
    }

    // Map half-open edges, not widths. Leave the crop origin and column order to RegionScanner/Vision.
    internal static Detection[] Restore(Detection[] rows,int width,int height)
    {
        var result=new List<Detection>(rows.Length);
        foreach(var d in rows)
        {
            if(d.Width<=0 || d.Height<=0)continue;
            int x=Math.Clamp(d.X/2,0,width),y=Math.Clamp(d.Y/2,0,height);
            int right=(int)Math.Clamp(((long)d.X+d.Width+1)/2,0,width);
            int bottom=(int)Math.Clamp(((long)d.Y+d.Height+1)/2,0,height);
            if(right>x && bottom>y)result.Add(d with {X=x,Y=y,Width=right-x,Height=bottom-y});
        }
        return result.ToArray();
    }

    internal static Pixels Prepare(Pixels input,OcrOptions options)
    {
        int w=input.Width,h=input.Height;
        if(options is not {Valid:true} || !Fits(w,h) || !Readable(input))return input;
        // Apply the same limits to tall vertical strips as to horizontal dialogue boxes.
        bool zoom=options.Upscale && Math.Min(w,h)<=384 && Math.Max(w,h)<=2048 && w*h<=524288;
        var image=options.Filter==OcrFilter.Off?input:Filter(input,options);
        if(!zoom)return image;
        var output=new byte[w*h*16];
        using var src=Mat.FromPixelData(h,w,MatType.CV_8UC4,image.Bgra);
        using var dst=Mat.FromPixelData(h*2,w*2,MatType.CV_8UC4,output);
        Cv2.Resize(src,dst,new Size(w*2,h*2),0,0,InterpolationFlags.Linear);
        return new(output,w*2,h*2);
    }

    static int Luma(byte[] data,int i)=>(29*data[i]+150*data[i+1]+77*data[i+2]+128)>>8;

    static Pixels Filter(Pixels input,OcrOptions options)
    {
        var data=input.Bgra;
        int count=input.Width*input.Height;
        Span<byte> levels=stackalloc byte[256];
        if(options.Filter is OcrFilter.Auto or OcrFilter.Contrast)
        {
            // Trim sparse highlights/shadows but retain antialiased edges. Auto leaves
            // flat or already high-contrast crops alone, including their original colors.
            Span<int> bins=stackalloc int[256];
            bins.Clear();
            for(int i=0;i<count*4;i+=4)bins[Luma(data,i)]++;
            int low=0,high=255,trim=count/200;
            while(trim>=bins[low])trim-=bins[low++];
            trim=count/200;
            while(trim>=bins[high])trim-=bins[high--];
            int span=high-low;
            if(span==0 || (options.Filter==OcrFilter.Auto && (span<12 || span>=180)))return input;
            double gain=options.Filter==OcrFilter.Auto?Math.Min(3,255.0/span):Math.Min(8,420.0/span);
            for(int n=0;n<256;n++)levels[n]=(byte)Math.Clamp((n-(high+low)*.5)*gain+128,0,255);
        }
        int r=options.Rgb>>16,g=(options.Rgb>>8)&255,b=options.Rgb&255,t=options.Tolerance;
        var output=new byte[count*4];
        for(int i=0;i<output.Length;i+=4)
        {
            int value=options.Filter switch {
                OcrFilter.Light=>Luma(data,i)>=options.Threshold?0:255,
                OcrFilter.Dark=>Luma(data,i)<=options.Threshold?0:255,
                OcrFilter.Color=>Math.Abs(data[i]-b)<=t && Math.Abs(data[i+1]-g)<=t && Math.Abs(data[i+2]-r)<=t?0:255,
                _=>levels[Luma(data,i)]
            };
            output[i]=output[i+1]=output[i+2]=(byte)value;
            output[i+3]=255;
        }
        return new(output,input.Width,input.Height);
    }
}

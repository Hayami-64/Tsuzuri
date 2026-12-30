using LingoLayer;
using LingoLayer.Desktop;
using System.Windows.Media.Imaging;
using System.IO;

class Program
{
    [STAThread] static int Main(string[] args)
    {
        var pixels=Vision.Sample(args[0]);
        using var vision=new Vision();
        var boxes=vision.Scan(pixels,"基础");
        var tracker=new Tracker(); tracker.Push(boxes,pixels.Height);
        var rows=tracker.Push(boxes,pixels.Height);
        var translations=new Dictionary<string,string>();
        foreach(var r in rows)
        {
            Console.WriteLine($"{r.Line.Kind} {r.Box}");
            var value=r.Line.Kind=="dialogue" ? "「果然，美女就该配上香烟、天台和……" : GameText.Local(r.Line.Text);
            if(value!=null) translations[r.Line.Id]=value;
        }
        if(translations.Count!=7) throw new Exception($"expected seven patches, got {translations.Count}");
        var rendered=(BitmapSource)Overlay.Preview(pixels,rows,translations,new LayerStyle("",1));
        using(var stream=File.Create(args[1])) {var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(rendered));png.Save(stream);}
        var output=new byte[pixels.Bgra.Length]; rendered.CopyPixels(output,pixels.Width*4,0);
        var box=rows.Single(r=>r.Line.Kind=="dialogue").Box;
        int preserved=0,total=0;
        for(int y=box.Y;y<box.Y+box.Height;y++) for(int x=box.X;x<box.X+box.Width;x++)
        {
            int i=4*(y*pixels.Width+x);
            if(pixels.Bgra[i+1]<130) continue;
            total++;
            if(pixels.Bgra.AsSpan(i,3).SequenceEqual(output.AsSpan(i,3))) preserved++;
        }
        Console.WriteLine($"Unchanged light pixels inside dialogue: {preserved*100.0/total:F1}%");
        int changedIcons=0;
        foreach(var (x0,x1) in new[]{(530,551),(647,668),(773,789),(895,914),(1001,1018),(1121,1138)})
            for(int y=909;y<=932;y++) for(int x=x0;x<=x1;x++)
            {
                int i=4*(y*pixels.Width+x);
                if(!pixels.Bgra.AsSpan(i,3).SequenceEqual(output.AsSpan(i,3))) changedIcons++;
            }
        Console.WriteLine($"Icon pixels changed: {changedIcons}");
        var erased=(byte[])pixels.Bgra.Clone();
        foreach(var row in rows.Where(r=>translations.ContainsKey(r.Line.Id)))
        {
            var p=GlyphPatch.Analyze(pixels,row) ?? throw new Exception("No glyphs: "+row.Line.Text);
            var font=GlyphMatcher.Match(row.Line.Text,p);
            Console.WriteLine($"{row.Line.Text}: {font} {p.Bounds} ink={p.Ink} outline={p.Outline:F1}");
            if(row.Line.Kind=="dialogue" && (p.Outline<.5 || p.Ink.G>60)) throw new Exception("Missing dark ink or pale stroke");
            int newInk=0;
            for(int y=p.Bounds.Y;y<p.Bounds.Y+p.Bounds.Height;y++) for(int x=p.Bounds.X;x<p.Bounds.X+p.Bounds.Width;x++)
            {
                int i=4*(y*pixels.Width+x);
                if(output[i+1]<75 && pixels.Bgra[i+1]>=100) newInk++;
            }
            if(newInk<15) throw new Exception("Missing replacement for "+row.Line.Text);
            var data=new byte[p.Repair.PixelWidth*p.Repair.PixelHeight*4];
            p.Repair.CopyPixels(data,p.Repair.PixelWidth*4,0);
            for(int j=0;j<data.Length;j+=4) if(data[j+3]!=0)
            {
                int i=4*((p.Y+j/4/p.Repair.PixelWidth)*pixels.Width+p.X+j/4%p.Repair.PixelWidth);
                data.AsSpan(j,4).CopyTo(erased.AsSpan(i));
            }
        }
        if(args.Length>2)
        {
            using var stream=File.Create(args[2]);var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(pixels.Width,pixels.Height,96,96,System.Windows.Media.PixelFormats.Bgra32,null,erased,pixels.Width*4)));png.Save(stream);
        }
        int residual=0,dark=0;
        foreach(var (left,right,top,bottom) in new[]{(198,855,706,739),(554,623,913,930),(671,742,913,930),(793,850,913,930),(918,965,913,930),(1021,1093,913,930),(1143,1211,913,930)})
            for(int y=top;y<bottom;y++) for(int x=left;x<right;x++)
            {
                int i=4*(y*pixels.Width+x);
                if(pixels.Bgra[i+1]>=75) continue;
                dark++; if(erased[i+1]<75) residual++;
            }
        Console.WriteLine($"Dark strokes left after erasure: {residual}/{dark}");
        FontChecks.Run();
        var sample=Vision.Sample();
        var chat=new Tracker().Push(vision.Scan(sample,"基础"),sample.Height).Single(r=>r.Line.Kind=="chat");
        var body=GlyphPatch.Analyze(sample,chat);
        Console.WriteLine($"Chat: {chat.Box}, mask: {body?.Bounds}");
        if(body==null || body.Bounds.X is <240 or >246 || body.Bounds.X+body.Bounds.Width<306)
            throw new Exception("Missing chat body or touching speaker");
        return preserved<total*.38 || changedIcons!=0 || residual!=0 ? 1 : 0;
    }
}

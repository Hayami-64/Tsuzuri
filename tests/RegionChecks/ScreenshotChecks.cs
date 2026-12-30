using System.Buffers.Binary;
using System.Windows;
using LingoLayer.Desktop;

static class ScreenshotChecks
{
    internal static void Run()
    {
        QuickCollectionChecks.RunSettings();
        Geometry();
        DibHeader();
        Console.WriteLine("Screenshot crop mapping and DIB header PASS");
        // Native clipboard tests must run in a private window station; this
        // test mode does not modify the clipboard of the interactive session.
    }

    static void DibHeader()
    {
        const int width=3,height=2;
        var pixels=new Pixels(new byte[width*height*4],width,height);
        var header=ScreenshotClipboard.CreateDibHeader(pixels)??throw new Exception("valid screenshot DIB rejected");
        if(header.Length!=40 || Read32(0)!=40 || Read32(4)!=width || Read32(8)!=-height ||
            Read16(12)!=1 || Read16(14)!=32 || Read32(16)!=0 || Read32(20)!=pixels.Bgra.Length)
            throw new Exception("screenshot DIB must use a top-down 32-bit BI_RGB BITMAPINFOHEADER");

        foreach(var invalid in new Pixels[]{new([],0,height),new([],width,-1),new(new byte[23],width,height),
            new(new byte[25],width,height),new([],1<<30,4)})
            if(ScreenshotClipboard.CreateDibHeader(invalid)!=null)
                throw new Exception($"invalid screenshot DIB accepted: {invalid.Width}x{invalid.Height}, {invalid.Bgra.Length} bytes");

        int Read32(int offset)=>BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(offset));
        ushort Read16(int offset)=>BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(offset));
    }

    static void Geometry()
    {
        var view=new Size(10,10);
        Check(new Rect(1.25,2.125,3,2),new(1,5,6,6),"nonuniform DPI and outward rounding");
        Check(new Rect(new Point(12,11),new Point(-1,8.125)),new(0,20,15,5),"reverse drag clipped at desktop edges");
        Check(new Rect(12,2,1,2),new(15,5,0,5),"selection entirely outside the desktop");

        void Check(Rect box,Int32Rect expected,string name)
        {
            var actual=ScreenPick.Map(box,view,15,25);
            if(actual!=expected)throw new Exception($"Screenshot {name}: expected {expected}, got {actual}");
        }
    }
}

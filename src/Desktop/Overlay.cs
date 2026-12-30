using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace LingoLayer.Desktop;

internal record LayerStyle(string Font, double Scale);
internal sealed class Overlay : Window
{
    readonly Canvas stage = new();
    readonly nint handle;
    public Overlay()
    {
        WindowStyle=WindowStyle.None; AllowsTransparency=true; Background=Brushes.Transparent;
        ShowInTaskbar=false; ShowActivated=false; Topmost=true; ResizeMode=ResizeMode.NoResize;
        IsHitTestVisible=false; Width=100; Height=100;
        Content = new Viewbox { Stretch=Stretch.Fill,Child=stage };
        handle = new WindowInteropHelper(this).EnsureHandle();
        Native.SetWindowLongW(handle,-20,Native.GetWindowLongW(handle,-20)|0x20|0x08000000|0x80);
    }

    public void Follow(Target target)
    {
        if(!target.Active || Native.DwmGetWindowAttribute(target.Handle,9,out var b,16)!=0) {Hide(); return;}
        if(stage.Children.Count==0){ Hide(); return; }
        if(!IsVisible) Show();
        Native.SetWindowPos(handle,-1,b.Left,b.Top,b.Right-b.Left,b.Bottom-b.Top,0x10);
    }

    public void Render(Pixels frame,Tracked[] rows,IReadOnlyDictionary<string,string> translations,LayerStyle style)
    {
        Paint(stage,frame,rows,translations,style);
    }

    public static ImageSource Preview(Pixels frame,Tracked[] rows,IReadOnlyDictionary<string,string> translations,LayerStyle style)
    {
        var bitmap=System.Windows.Media.Imaging.BitmapSource.Create(frame.Width,frame.Height,96,96,PixelFormats.Bgra32,null,frame.Bgra,frame.Width*4);
        var canvas=new Canvas {Background=new ImageBrush(bitmap)};
        Paint(canvas,frame,rows,translations,style);
        var size=new Size(frame.Width,frame.Height);
        canvas.Measure(size); canvas.Arrange(new Rect(size)); canvas.UpdateLayout();
        var result=new System.Windows.Media.Imaging.RenderTargetBitmap(frame.Width,frame.Height,96,96,PixelFormats.Pbgra32);
        result.Render(canvas);
        return result;
    }

    // Preview and click-through overlay consume the same immutable frame. Never
    // reuse its inpainted pixels on another frame, even for identical OCR text.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Pixels,Dictionary<Tracked,GlyphPatch?>> patches=new();
    static void Paint(Canvas stage,Pixels frame,Tracked[] rows,IReadOnlyDictionary<string,string> translations,LayerStyle style)
    {
        stage.Width=frame.Width; stage.Height=frame.Height; stage.Children.Clear();
        var cache=patches.GetOrCreateValue(frame);
        foreach(var row in rows)
        {
            if(!translations.TryGetValue(row.Line.Id,out var text) || string.IsNullOrWhiteSpace(text) || text==row.Line.Text) continue;
            if(!cache.TryGetValue(row,out var p)) cache[row]=p=GlyphPatch.Analyze(frame,row);
            if(p==null) continue;
            var match=GlyphMatcher.Match(row.Line.Text,p);
            var face=new Typeface(new FontFamily(style.Font.Length==0?match.Family:style.Font),FontStyles.Normal,match.Weight,FontStretches.Normal);
            var ink=new SolidColorBrush(p.Ink);
            var formatted=new FormattedText(text.ReplaceLineEndings(" "),System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),
                FlowDirection.LeftToRight,face,48,ink,1);
            var geometry=formatted.BuildGeometry(new Point());
            var g=geometry.Bounds;
            if(g.IsEmpty || g.Width<=0 || g.Height<=0) continue;
            var box=p.Bounds;
            bool center=row.Line.Kind=="button";
            // Tiny Latin capitals need a little more room for dense Chinese strokes.
            double targetHeight=center ? Math.Max(box.Height,row.Box.Height*.66) : box.Height;
            double height=Math.Min(row.Box.Height-p.Outline*2,targetHeight*style.Scale);
            double scale=Math.Min(box.Width/g.Width,height/g.Height);
            // Never erase a line for an unreadably small replacement.
            if(scale*g.Height<Math.Max(5,box.Height*.48)) continue;
            double x=box.X+(center?(box.Width-g.Width*scale)/2:0),y=box.Y+(box.Height-g.Height*scale)/2;
            geometry.Transform=new MatrixTransform(scale,0,0,scale,x-g.Left*scale,y-g.Top*scale);
            var repair=new Image{Source=p.Repair,Stretch=Stretch.None};
            Canvas.SetLeft(repair,p.X);Canvas.SetTop(repair,p.Y);stage.Children.Add(repair);
            if(p.Outline>0) stage.Children.Add(new System.Windows.Shapes.Path{Data=geometry,Stroke=new SolidColorBrush(p.Edge),
                StrokeThickness=p.Outline*2,StrokeLineJoin=PenLineJoin.Round});
            stage.Children.Add(new System.Windows.Shapes.Path{Data=geometry,Fill=ink});
        }
    }
}

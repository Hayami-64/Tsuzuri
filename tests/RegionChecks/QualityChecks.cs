using System.Diagnostics;
using System.IO;
using LingoLayer.Desktop;

static class QualityChecks
{
    public static void Run(string dir)
    {
        using var vision=new Vision();
        var root=Path.GetFullPath(Path.Combine(dir,"../../.."));
        string Normalize(string s)=>System.Text.RegularExpressions.Regex.Replace(s.Normalize(),@"\s+"," ").Trim();
        foreach(var group in new[]{"ja","en","on","off"})
        {
            var times=new List<double>(); int exact=0,gpu=0;
            foreach(string path in Directory.GetFiles(dir,group+"*.png").Order())
            {
                var expected=File.Exists(Path.ChangeExtension(path,".txt"))?File.ReadAllText(Path.ChangeExtension(path,".txt")):"街の喧噪の中に立っている時とは打って変わって、ここはとても静かだ……。";
                var frame=Vision.Sample(path);string lang=group=="en"?"英语":"日语";
                var sw=Stopwatch.StartNew();var lines=DialogueLayout.Join(vision.Scan(frame,lang));times.Add(sw.Elapsed.TotalMilliseconds);
                if(vision.Backend.Contains("GPU"))gpu++;
                string actual=string.Join(" ",lines.Select(x=>x.Text));
                if(Normalize(actual)==Normalize(expected))exact++;
                else Console.WriteLine($"{Path.GetFileName(path)} {vision.Backend}: {expected} → {actual}");
            }
            Console.WriteLine($"{group} {exact}/{times.Count} exact (whitespace collapsed), {gpu} GPU; median {times.Order().ElementAt(times.Count/2):F1}ms {vision.GpuError}");
            if(exact!=times.Count || gpu==0)throw new Exception($"GPU OCR regression in {group}");
        }
        foreach(var file in new[]{".tools/glyph-input.png","tools/Ocr/mixed.png"})
        {
            var p=Vision.Sample(Path.Combine(root,file));
            var sw=Stopwatch.StartNew();var raw=vision.Scan(p,"基础");Console.WriteLine($"{file} {vision.Backend} cold {sw.ElapsedMilliseconds} {vision.GpuError}");
            sw.Restart();raw=vision.Scan(p,"基础");Console.WriteLine($"warm {sw.ElapsedMilliseconds} {string.Join(" | ",raw.Select(d=>d.Text))}");
        }
    }
}

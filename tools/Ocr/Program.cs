using System.Diagnostics;
using OpenCvSharp;
using Sdcb.PaddleInference;
using Sdcb.PaddleOCR;
using Sdcb.PaddleOCR.Models.Local;
using LingoLayer;

if (args.Length == 0 || !File.Exists(args[0])) return 2;
Console.OutputEncoding = System.Text.Encoding.UTF8;
using var image = Cv2.ImDecode(File.ReadAllBytes(args[0]),ImreadModes.Color);
if (image.Empty()) return 2;
var timer = Stopwatch.StartNew();
using var engine = new PaddleOcrAll(LocalFullModels.ChineseV5,PaddleDevice.Mkldnn())
    { Enable180Classification = false, AllowRotateDetection = false };
var result = engine.Run(image);
var rows = result.Regions.OrderBy(r=>r.Rect.Center.Y).ToArray();
foreach (var region in rows)
{
    var box = region.Rect.BoundingRect();
    var line = new Line("ocr",1,"image","unknown","",region.Text);
    var item = LanguageRouter.Prepare(line,[]);
    Console.WriteLine($"{box.X},{box.Y} {box.Width}x{box.Height} {region.Score:F2} {(item==null?"keep":"translate")} {line.Text}");
}
Console.WriteLine($"{rows.Length} lines, {timer.ElapsedMilliseconds} ms (cold)");
if (args.Contains("--check"))
{
    var actual = string.Concat(rows.Select(r=>r.Text)).Replace(" ", "");
    if (!new[]{"Reach120m","Alex","wait","设置","今日はいい天気ですね"}.All(actual.Contains)) return 1;
}
return 0;

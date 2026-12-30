using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LingoLayer.Desktop;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        bool baseline = args.Contains("--baseline");
        var project = new DirectoryInfo(AppContext.BaseDirectory);
        while (project.Name != "Multilingual")
            project = project.Parent ?? throw new DirectoryNotFoundException("Run from the Multilingual build tree.");
        string samples = project.CreateSubdirectory("bin/samples").FullName;
        Console.WriteLine($"{(baseline ? "Baseline" : "Current")} | PNGs: {samples}");

        void Sample(string locale, string extra, string font, string truth)
        {
            string file = Path.Combine(samples, locale + ".png");
            Render(file, locale, font, truth);
            try
            {
                Benchmark(locale, Vision.Sample(file), extra, truth);
            }
            catch (Exception error)
            {
                // A missing language model must not suppress the other cases or the crop comparison.
                Console.WriteLine($"FAILED {locale}: {error.GetBaseException().Message}");
                Environment.ExitCode = 1;
            }
        }

        Sample("ar-SA", "阿拉伯文", "Arial", "هل أنت مستعد لبدء المغامرة؟");
        Sample("vi-VN", baseline ? "拉丁字母" : "越南语", "Segoe UI", "Hãy tìm chìa khóa để mở cánh cửa!");
        Sample("th-TH", "泰语", "Tahoma", "คุณพร้อมออกเดินทางหรือยัง");
        if (!baseline) Sample("my-MM", "缅甸语", "Myanmar Text", "ခရီးစဖို့ အဆင်သင့်ဖြစ်ပြီလား။");

        var full = Vision.Sample(Path.Combine(project.Parent!.Parent!.FullName, ".tools", "glyph-input.png"));
        var crop = Crop(full, 155, 670, 730, 110);
        double fullMs = Benchmark("glyph full", full, "基础");
        double cropMs = Benchmark("glyph dialogue", crop, "基础");
        Console.WriteLine($"Full / dialogue (warm median): {fullMs / cropMs:F2}x");
    }

    static void Render(string file, string locale, string font, string truth)
    {
        const int width = 900, height = 144;
        var culture = CultureInfo.GetCultureInfo(locale);
        bool rtl = culture.TextInfo.IsRightToLeft;
        var text = new FormattedText(truth, culture, rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            new Typeface(font), 44, Brushes.White, 1.0);
        if (text.Width > width - 80 || text.Height > height - 20)
            throw new InvalidOperationException($"Dialogue does not fit: {locale}");
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var panel = new LinearGradientBrush(Color.FromRgb(35, 46, 72), Color.FromRgb(12, 16, 32), 90);
            dc.DrawRectangle(panel, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(Brushes.LightSteelBlue, null, new Rect(0, 0, width, 2));
            dc.DrawText(text, new Point(rtl ? width - 40 : 40, (height - text.Height) / 2));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(file);
        png.Save(stream);
    }

    static Pixels Crop(Pixels source, int x, int y, int width, int height)
    {
        if (x + width > source.Width || y + height > source.Height)
            throw new InvalidDataException("Dialogue crop exceeds glyph-input.png bounds.");
        int stride = width * 4;
        byte[] data = new byte[stride * height];
        for (int row = 0; row < height; row++)
            Buffer.BlockCopy(source.Bgra, ((y + row) * source.Width + x) * 4, data, row * stride, stride);
        return new Pixels(data, width, height);
    }

    static double Benchmark(string name, Pixels image, string extra, string? truth = null)
    {
        Console.WriteLine($"\n{name} {image.Width}x{image.Height} [{extra}]");
        if (truth != null) Console.WriteLine($"Truth: {truth}");
        using var vision = new Vision();
        double[] warm = new double[5];
        string? last = null;
        for (int i = 0; i <= warm.Length; i++)
        {
            // Also force inference when comparing to a legacy build with a BGRA cache.
            var frame = new Pixels((byte[])image.Bgra.Clone(), image.Width, image.Height);
            frame.Bgra[3] ^= (byte)i;
            long start = Stopwatch.GetTimestamp();
            var rows = vision.Scan(frame, extra);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (i == 0) Console.WriteLine($"Cold (first Scan, new Vision): {ms:F1} ms");
            else warm[i - 1] = ms;
            string actual = string.Join("\n", rows.Select(row => row.Text));
            if (actual != last)
            {
                Console.WriteLine($"OCR #{i}: {(actual.Length == 0 ? "<empty>" : actual)}");
                if (truth != null) Console.WriteLine($"CER: {Cer(truth, actual):P2}");
                last = actual;
            }
        }
        double median = warm.Order().ElementAt(warm.Length / 2);
        Console.WriteLine($"Warm ms: {string.Join(", ", warm.Select(t => t.ToString("F1")))} | median {median:F1}");
        return median;
    }

    // Levenshtein over NFC Unicode scalars; retain case, spaces, marks and punctuation.
    static double Cer(string truth, string actual)
    {
        var expected = truth.Normalize().EnumerateRunes().ToArray();
        var costs = Enumerable.Range(0, expected.Length + 1).ToArray();
        foreach (var rune in actual.Normalize().EnumerateRunes())
        {
            int diagonal = costs[0]++;
            for (int j = 1; j <= expected.Length; j++)
            {
                int above = costs[j];
                costs[j] = Math.Min(1 + Math.Min(above, costs[j - 1]),
                    diagonal + (expected[j - 1] == rune ? 0 : 1));
                diagonal = above;
            }
        }
        return (double)costs[^1] / expected.Length;
    }
}

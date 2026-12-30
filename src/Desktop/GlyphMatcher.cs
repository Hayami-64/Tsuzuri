using System.Buffers;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LingoLayer.Desktop;

internal sealed record GlyphFace(string Family, FontWeight Weight);

internal static class GlyphMatcher
{
    const string Sans = "Microsoft YaHei UI", Serif = "SimSun";
    static readonly GlyphFace Default = new(Sans, FontWeights.Normal);
    static readonly OrderedDictionary<(int Text, int Mask, int Width, int Height), GlyphFace> Cache = new();

    public static GlyphFace Match(string text, GlyphPatch patch)
    {
        int w = patch.Bounds.Width, h = patch.Bounds.Height;
        if (string.IsNullOrWhiteSpace(text) || w < 1 || h < 1 || (long)w*h != patch.Mask.Length)
            return Default;

        // A moving overlay can reuse a match. Never keep the OCR string or the image in the cache.
        var hash = new HashCode();
        hash.AddBytes(patch.Mask);
        var key = (text.GetHashCode(StringComparison.Ordinal), hash.ToHashCode(), w, h);
        lock (Cache) if (Cache.TryGetValue(key, out var hit)) return hit;

        var face = Compare(text.ReplaceLineEndings(" ").Trim(), patch.Mask, w, h);
        lock (Cache)
        {
            if (Cache.Count >= 128) Cache.RemoveAt(0);
            Cache[key] = face;
        }
        return face;
    }

    // Probe the original script, but use a corresponding Chinese face for the translation.
    static IEnumerable<(string Probe, string Output)> Families(bool kana, bool latin)
    {
        yield return (Sans, Sans);
        yield return (Serif, Serif);
        if (latin)
        {
            yield return ("Segoe UI", Sans);
            yield return ("Arial", Sans);
            yield return ("Times New Roman", Serif);
            yield return ("Georgia", Serif);
            yield break;
        }
        if (kana)
        {
            yield return ("Yu Gothic", Sans);
            yield return ("Meiryo", Sans);
            yield return ("MS Gothic", Sans);
            yield return ("Yu Mincho", Serif);
            yield return ("MS Mincho", Serif);
        }
        foreach (var name in new[] { "SimHei", "KaiTi", "FangSong", "DengXian", "Noto Sans SC", "Noto Serif SC" })
            yield return (name, name);
    }

    static GlyphFace Compare(string text, byte[] mask, int w, int h)
    {
        var ink = Crop(mask, w, h, 1);
        if (ink.IsEmpty) return Default;
        bool kana = text.Any(c => c is >= '\u3040' and <= '\u30ff' or >= '\uff66' and <= '\uff9f');
        bool latin = !kana && !text.Any(c => c >= '\u2e80' && char.IsLetter(c));
        var culture = CultureInfo.GetCultureInfo(kana ? "ja-JP" : latin ? "en-US" : "zh-CN");

        // One bounded raster pass for all candidates. Leave space for bearings and descenders.
        const int em = 36, row = em*2;
        var faces = new List<GlyphFace>();
        var visual = new DrawingVisual();
        int width = 0;
        using (var dc = visual.RenderOpen())
        {
            foreach (var (probe, output) in Families(kana, latin))
            foreach (var weight in new[] { FontWeights.Normal, FontWeights.Bold })
            {
                var type = new Typeface(new FontFamily(probe), FontStyles.Normal, weight, FontStretches.Normal);
                if (!type.TryGetGlyphTypeface(out var glyphs) || !glyphs.FamilyNames.Values.Contains(probe)) continue;
                var line = new FormattedText(text, culture, FlowDirection.LeftToRight, type, em, Brushes.White, 1);
                if (line.Width <= 0) continue;
                // Match the source em where possible: small hinted glyphs can be noticeably heavier.
                double span = line.Width - line.OverhangLeading - line.OverhangTrailing;
                double size = Math.Clamp(Math.Round(em*ink.Width/Math.Max(span, 1)), 12, em);
                line.SetFontSize(Math.Min(size, em*1536.0/line.Width));
                width = Math.Max(width, (int)Math.Ceiling(line.Width) + em);
                dc.DrawText(line, new Point(em/2, faces.Count*row + 4));
                faces.Add(new GlyphFace(output, weight));
            }
        }
        if (faces.Count == 0) return Default;
        var bitmap = new RenderTargetBitmap(width, row*faces.Count, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        int cols = Math.Min(768, ink.Width), rows = Math.Min(24, ink.Height);
        var source = new float[cols*rows];
        var sample = new float[source.Length];
        Normalize(mask, w, 1, ink, cols, rows, source);
        var best = Default;
        double bestScore = 0;
        var pixels = ArrayPool<byte>.Shared.Rent(width*row*4);
        try
        {
            for (int i = 0; i < faces.Count; i++)
            {
                bitmap.CopyPixels(new Int32Rect(0, i*row, width, row), pixels, width*4, 0);
                var alpha = pixels.AsSpan(3);
                var bounds = Crop(alpha, width, row, 4);
                if (bounds.IsEmpty) continue;
                Array.Clear(sample);
                Normalize(alpha, width, 4, bounds, cols, rows, sample);
                double score = Similarity(source, sample);
                if (score > bestScore) (best, bestScore) = (faces[i], score);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(pixels, clearArray: true); }
        return best;
    }

    // Ignore isolated speckles when aligning, without discarding narrow strokes or punctuation.
    static Int32Rect Crop(ReadOnlySpan<byte> pixels, int w, int h, int step)
    {
        int left = w, top = h, right = -1, bottom = -1;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int p = (y*w+x)*step;
            if (pixels[p] < 96) continue;
            int neighbors = 0;
            if (x > 0 && pixels[p-step] >= 96) neighbors++;
            if (x+1 < w && pixels[p+step] >= 96) neighbors++;
            if (y > 0 && pixels[p-w*step] >= 96) neighbors++;
            if (y+1 < h && pixels[p+w*step] >= 96) neighbors++;
            if (neighbors < 2) continue;
            left = Math.Min(left, x); right = Math.Max(right, x);
            top = Math.Min(top, y); bottom = y;
        }
        return right < left ? Int32Rect.Empty : new Int32Rect(left, top, right-left+1, bottom-top+1);
    }

    // Distribute each ink pixel over adjacent cells. This preserves stroke coverage while
    // tolerating subpixel shifts, antialiasing and different source/candidate sizes.
    static void Normalize(ReadOnlySpan<byte> pixels, int width, int step, Int32Rect box,
        int cols, int rows, float[] grid)
    {
        float sx = (float)cols/box.Width, sy = (float)rows/box.Height;
        for (int y = 0; y < box.Height; y++)
        {
            float v = Math.Max(0, (y+.5f)*sy-.5f);
            int a = (int)v*cols, b = Math.Min(a+cols, grid.Length-cols);
            float dy = v-(int)v;
            for (int x = 0; x < box.Width; x++)
            {
                byte alpha = pixels[((y+box.Y)*width + x+box.X)*step];
                if (alpha == 0) continue;
                float u = Math.Max(0, (x+.5f)*sx-.5f);
                int l = (int)u, r = Math.Min(l+1, cols-1);
                float dx = u-l, mass = alpha*sx*sy;
                grid[a+l] += mass*(1-dx)*(1-dy);
                grid[a+r] += mass*dx*(1-dy);
                grid[b+l] += mass*(1-dx)*dy;
                grid[b+r] += mass*dx*dy;
            }
        }
    }

    static double Similarity(float[] a, float[] b)
    {
        double overlap = 0, energy = 0, inkA = 0, inkB = 0;
        for (int i = 0; i < a.Length; i++)
        {
            overlap += a[i]*b[i];
            energy += a[i]*a[i] + b[i]*b[i];
            inkA += a[i]; inkB += b[i];
        }
        // Soft Dice for shape plus a coverage term so heavier weights don't win by accident.
        return 2*overlap/energy - .35*Math.Abs(inkA-inkB)/(inkA+inkB);
    }
}

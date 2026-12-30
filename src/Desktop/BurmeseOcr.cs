using System.IO;
using System.Runtime.InteropServices;

namespace LingoLayer.Desktop;

internal sealed class BurmeseOcr : IDisposable
{
    const string Library = "tesseract55.dll";
    const int LstmOnly = 1, SingleBlock = 6, TextLine = 2;
    static readonly string Root = Path.Combine(AppContext.BaseDirectory, "Burmese");
    readonly Lock gate = new();
    nint api;
    byte[] gray = [];

    static BurmeseOcr()
    {
        // Keep the P/Invoke module loaded for the process. Resolve dependencies next to
        // it, not via the working directory or a machine-wide Tesseract installation.
        NativeLibrary.Load(Path.Combine(Root, "win-x64", Library), typeof(BurmeseOcr).Assembly,
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
    }

    public BurmeseOcr() : this("mya") { }

    public BurmeseOcr(string language)
    {
        if (language is not ("mya" or "vie")) throw new ArgumentOutOfRangeException(nameof(language));
        // Init5 reads the model from memory, including when installed under a non-ASCII path.
        byte[] model = File.ReadAllBytes(Path.Combine(Root, language + ".traineddata"));
        api = TessBaseAPICreate();
        if (api == 0) throw new InvalidOperationException("Tesseract initialization failed.");
        try
        {
            if (model.Length == 0 || TessBaseAPIInit5(api, model, model.Length, language, LstmOnly, 0, 0, 0, 0, 0, 0) != 0)
                throw new InvalidDataException($"Cannot load Tesseract model: {language}");
            // Sparse segmentation can split stacked Burmese diacritics into separate lines.
            TessBaseAPISetPageSegMode(api, SingleBlock);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    static bool HasOneBand(byte[] gray,int width,int height)
    {
        int first=-1,last=-1;
        for(int y=0;y<height;y++)
        {
            int count=0;
            for(int p=y*width+1;p<(y+1)*width-1;p++)
                if(Math.Abs(gray[p-1]-gray[p+1])>=70) count++;
            if(count<Math.Max(4,width/125))continue;
            if(first<0) first=y;
            if(last>=0 && y-last>Math.Max(6,height/15))return false;
            last=y;
        }
        return last-first>=9 && last-first<height*.9;
    }

    public Detection[] Scan(Pixels pixels)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(api == 0, this);
            int width = pixels.Width, height = pixels.Height;
            if (width <= 0 || height <= 0) return [];
            if ((long)width * height > pixels.Bgra.Length / 4)
                throw new ArgumentException("Incomplete BGRA image.", nameof(pixels));
            int count = width * height;
            if (gray.Length < count) gray = GC.AllocateUninitializedArray<byte>(count);
            // The raw 4-channel Tesseract API expects RGBA, not Windows BGRA.
            var bgra = pixels.Bgra;
            for (int i = 0, j = 0; i < count; i++, j += 4)
                gray[i] = (byte)((29 * bgra[j] + 150 * bgra[j + 1] + 77 * bgra[j + 2] + 128) >> 8);

            // A single text band can have detached vowels above/below its base.
            // Block layout sometimes treats those marks as a separate line.
            bool oneLine=height<=180 && width>=height*3 && HasOneBand(gray,width,height);
            TessBaseAPISetPageSegMode(api,oneLine?7:SingleBlock);
            TessBaseAPISetImage(api, gray, width, height, 1, width);
            nint iterator = 0;
            try
            {
                TessBaseAPISetSourceResolution(api, 96);
                if (TessBaseAPIRecognize(api, 0) != 0) throw new InvalidOperationException("Tesseract recognition failed.");
                iterator = TessBaseAPIGetIterator(api);
                if (iterator == 0) return [];
                nint page = TessResultIteratorGetPageIterator(iterator);
                List<Detection> lines = [];
                do
                {
                    if (TessPageIteratorBoundingBox(page, TextLine, out int x, out int y, out int right, out int bottom) == 0)
                        continue;
                    nint text = TessResultIteratorGetUTF8Text(iterator, TextLine);
                    if (text == 0) continue;
                    try
                    {
                        string? line = Marshal.PtrToStringUTF8(text)?.Trim();
                        if (string.IsNullOrEmpty(line)) continue;
                        double score = TessResultIteratorConfidence(iterator, TextLine) / 100.0;
                        lines.Add(new(line, x, y, right - x, bottom - y, Math.Clamp(score, 0, 1)));
                    }
                    finally { TessDeleteText(text); }
                } while (TessResultIteratorNext(iterator, TextLine) != 0);
                // Some stacked marks are also reported as a short line inside the full line.
                if (lines.Count < 2) return lines.ToArray();
                return lines.Where(mark => !lines.Any(row => row.Height >= 2 * mark.Height &&
                    row.Confidence > mark.Confidence && row.X <= mark.X && row.Y <= mark.Y &&
                    row.X + row.Width >= mark.X + mark.Width && row.Y + row.Height >= mark.Y + mark.Height)).ToArray();
            }
            finally
            {
                if (iterator != 0) TessResultIteratorDelete(iterator);
                TessBaseAPIClear(api);
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (api == 0) return;
            TessBaseAPIDelete(api);
            api = 0;
            gray = [];
        }
    }

    // Tesseract C API (Windows x64); BOOL and enum arguments use 32-bit integers.
    [DllImport(Library)] static extern nint TessBaseAPICreate();
    [DllImport(Library)] static extern void TessBaseAPIDelete(nint api);
    [DllImport(Library)] static extern int TessBaseAPIInit5(nint api, byte[] data, int size,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string language, int mode, nint configs, int configCount,
        nint names, nint values, nuint variableCount, int nonDebugOnly);
    [DllImport(Library)] static extern void TessBaseAPISetPageSegMode(nint api, int mode);
    [DllImport(Library)] static extern void TessBaseAPISetImage(nint api, byte[] data, int width, int height, int bytesPerPixel, int stride);
    [DllImport(Library)] static extern void TessBaseAPISetSourceResolution(nint api, int ppi);
    [DllImport(Library)] static extern int TessBaseAPIRecognize(nint api, nint monitor);
    [DllImport(Library)] static extern nint TessBaseAPIGetIterator(nint api);
    [DllImport(Library)] static extern nint TessResultIteratorGetPageIterator(nint iterator);
    [DllImport(Library)] static extern int TessPageIteratorBoundingBox(nint page, int level, out int left, out int top, out int right, out int bottom);
    [DllImport(Library)] static extern nint TessResultIteratorGetUTF8Text(nint iterator, int level);
    [DllImport(Library)] static extern float TessResultIteratorConfidence(nint iterator, int level);
    [DllImport(Library)] static extern int TessResultIteratorNext(nint iterator, int level);
    [DllImport(Library)] static extern void TessDeleteText(nint text);
    [DllImport(Library)] static extern void TessResultIteratorDelete(nint iterator);
    [DllImport(Library)] static extern void TessBaseAPIClear(nint api);
}

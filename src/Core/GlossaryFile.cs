using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LingoLayer;

// Scope is supplied by the editor, never by an imported document.
public sealed record GlossaryEntry(string Source, string Target, string Speaker = "")
{
    internal bool Valid => Safe(Source,128) && Safe(Target,256) && (Speaker == "" || Safe(Speaker,64));

    static bool Safe(string? value,int limit)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > limit || value != value.Trim()) return false;
        foreach (var rune in value.EnumerateRunes())
            if (rune.Value is '=' or '⟦' or '⟧' or 0xfffd || Rune.GetUnicodeCategory(rune) is
                UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return false;
        return true;
    }

    internal static GlossaryEntry[] Validate(IEnumerable<GlossaryEntry> entries)
    {
        var rows = new List<GlossaryEntry>();
        var keys = new HashSet<(string,string)>();
        foreach (var row in entries)
        {
            if (rows.Count >= 10000) throw new InvalidDataException("一次最多处理 10000 条术语，请分批操作。");
            if (row == null || !row.Valid) throw new InvalidDataException($"第 {rows.Count+1} 条无效。原文、译文必填，上限分别为 128、256 字，说话人上限 64 字。请去掉首尾空格、换行、控制符、等号和占位标记。");
            if (!keys.Add((row.Source,row.Speaker))) throw new InvalidDataException($"第 {rows.Count+1} 条的原文和说话人重复，请先合并。");
            rows.Add(row);
        }
        return rows.ToArray();
    }
}

public static class GlossaryFile
{
    const int MaxBytes = 4 * 1024 * 1024;
    const string TooLarge = "文件不能超过 4 MB，请分批处理。";
    static readonly UTF8Encoding Utf8 = new(false,true);
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, MaxDepth = 4
    };

    static bool Csv(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".csv" => true, ".json" => false,
        _ => throw new InvalidDataException("请选择 .csv 或 .json 文件。")
    };

    public static GlossaryEntry[] Read(string path)
    {
        bool csv = Csv(path);
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw new InvalidDataException(TooLarge);
        byte[] bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        try
        {
            int offset = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
            var text = Utf8.GetString(bytes,offset,bytes.Length-offset);
            var rows = GlossaryEntry.Validate(csv ? ReadCsv(text) : JsonSerializer.Deserialize<GlossaryEntry[]>(text,Json) ?? []);
            if (rows.Length == 0) throw new InvalidDataException("文件中没有术语。请检查内容。");
            return rows;
        }
        catch (DecoderFallbackException) { throw new InvalidDataException("请以 UTF-8 编码保存文件。"); }
        catch (JsonException) { throw new InvalidDataException("JSON 应为数组，每条包含 source、target 和可选的 speaker 字符串。"); }
    }

    public static void Write(string path,IEnumerable<GlossaryEntry> entries)
    {
        bool csv = Csv(path);
        var rows = GlossaryEntry.Validate(entries);
        if (rows.Length == 0) throw new InvalidDataException("没有可导出的术语。");
        string text = csv ? "\uFEFFsource,target,speaker\r\n" + string.Concat(rows.Select(r =>
            $"{Cell(r.Source)},{Cell(r.Target)},{Cell(r.Speaker)}\r\n")) : JsonSerializer.Serialize(rows,Json);
        if (Utf8.GetByteCount(text) > MaxBytes) throw new InvalidDataException(TooLarge);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp,text,Utf8);
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }

    static string Cell(string value)
    {
        // Quoting alone does not stop a spreadsheet from evaluating a formula.
        if (value.Length > 0 && "=+-@＝＋－＠".Contains(value[0]))
            throw new InvalidDataException("有字段可能被表格软件当作公式，请改用 JSON 导出。");
        return "\"" + value.Replace("\"","\"\"") + "\"";
    }

    static IEnumerable<GlossaryEntry> ReadCsv(string text)
    {
        using var input = new StringReader(text);
        var header = input.ReadLine()?.ToLowerInvariant();
        if (header is not ("source,target" or "source,target,speaker" or "speaker,source,target"))
            throw new InvalidDataException("CSV 首行应为 source,target,speaker，可省略 speaker 列。");
        int lineNumber = 1;
        while (input.ReadLine() is string line)
        {
            lineNumber++;
            if (line.Length == 0) continue;
            InvalidDataException Error() => new($"CSV 第 {lineNumber} 行格式错误，请检查列数、引号和换行。");
            if (line.Length > 1024) throw Error();
            var cells = new List<string>(3);
            var cell = new StringBuilder();
            int i = 0;
            while (true)
            {
                if (cells.Count == 3) throw Error();
                cell.Clear();
                bool quoted = i < line.Length && line[i] == '"';
                if (quoted) i++;
                while (i < line.Length)
                {
                    if (!quoted && line[i] == ',') break;
                    char c = line[i++];
                    if (c != '"') { cell.Append(c); continue; }
                    if (!quoted) throw Error();
                    if (i < line.Length && line[i] == '"') { cell.Append('"'); i++; continue; }
                    quoted = false;
                    break;
                }
                if (quoted) throw Error();
                cells.Add(cell.ToString());
                if (i == line.Length) break;
                if (line[i++] != ',') throw Error();
            }
            yield return (header,cells.Count) switch
            {
                ("source,target",2) => new(cells[0],cells[1]),
                ("source,target,speaker",3) => new(cells[0],cells[1],cells[2]),
                ("speaker,source,target",3) => new(cells[1],cells[2],cells[0]),
                _ => throw Error()
            };
        }
    }
}

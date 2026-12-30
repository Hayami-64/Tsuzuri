using System.Text;
using System.Text.RegularExpressions;

namespace LingoLayer;

public static class LanguageRouter
{
    private const string Fixed = @"https?://\S+|[@＠][\p{L}\p{M}\p{N}_.-]+|\[[A-Z0-9]{1,4}\]|\{[\w:]+\}|\d+(?:[.,]\d+)?(?:ms|km|m|s|%)?";
    private static readonly Regex Marker = new(@"⟦[0-9]+⟧");
    private static readonly Regex Kana = new(@"[ぁ-ヿｦ-ﾟ]");

    private static string AliasPattern(string[] aliases)
    {
        var names = aliases.Where(a=>!string.IsNullOrWhiteSpace(a)).Distinct()
            .OrderByDescending(a=>a.Length).Select(Regex.Escape).ToArray();
        // Latin handles often touch Han characters without whitespace.
        return names.Length == 0 ? "(?!)" : $@"(?<![A-Za-z\d_])(?:{string.Join('|',names)})(?![A-Za-z\d_])";
    }

    internal static string Redact(string text, string[] aliases) => Regex.Replace(text,
        AliasPattern(aliases), "[player]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static Prepared? Prepare(Line line, string[] aliases, bool confirmedTerm = false, string target = "zh-Hans")
    {
        if (line.Text.IndexOfAny(['⟦','⟧']) >= 0) return null;
        var pattern = $@"{Fixed}|{AliasPattern(aliases)}";
        var unprotected = Regex.Replace(line.Text,pattern,"",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        bool japanese = line.Hint?.Split('-')[0] == "ja" || Kana.IsMatch(unprotected);
        if (!japanese && !confirmedTerm && target is "zh-Hans" or "zh-CN") pattern += @"|[㐀-䶿一-鿿]+";
        var values = new List<string>();
        string body = Regex.Replace(line.Text, pattern, match =>
        {
            values.Add(match.Value);
            return $"⟦{values.Count-1}⟧";
        }, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var languages = new HashSet<string>();
        foreach (var rune in body.EnumerateRunes().Where(Rune.IsLetter))
        {
            languages.Add(rune.Value switch
            {
                >= 0x3040 and <= 0x9fff when japanese => "ja",
                >= 0x3400 and <= 0x9fff => "zh",
                >= 0xac00 and <= 0xd7af => "ko",
                >= 0x400 and <= 0x52f => "und-Cyrl",
                >= 0x600 and <= 0x6ff => "und-Arab",
                >= 0x900 and <= 0x97f => "und-Deva",
                >= 0xe00 and <= 0xe7f => "th",
                >= 0x1000 and <= 0x109f or >= 0xa9e0 and <= 0xa9ff or >= 0xaa60 and <= 0xaa7f => "my",
                <= 0x024f or >= 0x1e00 and <= 0x1eff => "und-Latn",
                _ => "und"
            });
        }
        if (languages.Count == 0) return null;
        if (!string.IsNullOrEmpty(line.Hint)) languages.Add(line.Hint);
        return new(line.Id, languages.Order(StringComparer.Ordinal).ToArray(), body, values.ToArray());
    }

    public static string? Restore(Prepared item, string output)=>Restore(item,output,out _);
    public static string? Restore(Prepared item,string output,out bool invalidMarkers)
    {
        invalidMarkers=false;
        if (string.IsNullOrWhiteSpace(output)) return null;
        int index = 0;
        bool valid = true;
        var result = Marker.Replace(output, m =>
        {
            if (index < item.Protected.Length && m.Value == $"⟦{index}⟧") return item.Protected[index++];
            valid = false;
            return "";
        });
        invalidMarkers=!valid || index!=item.Protected.Length || result.IndexOfAny(['⟦','⟧'])>=0;
        return !invalidMarkers && Marker.Replace(output, "").EnumerateRunes().Any(Rune.IsLetter)?result:null;
    }
}

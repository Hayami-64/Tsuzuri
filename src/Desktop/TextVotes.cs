using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace LingoLayer.Desktop;

internal static class TextVotes
{
    const int Required = 5, Window = 7, MaxLength = 240;

    internal static string? Consensus(IReadOnlyList<string> samples, string anchor)
    {
        var texts = new List<string>(Window);
        for (int i = Math.Max(0, samples.Count - Window); i < samples.Count; i++)
            if (!string.IsNullOrWhiteSpace(samples[i])) texts.Add(samples[i]);
        if (texts.Count < Required) return null;

        // Exact votes also cover arbitrarily large frames without tokenizing them.
        foreach (var text in texts)
            if (texts.Count(s => s == text) >= Required) return text;
        texts.RemoveAll(s => s.Length > MaxLength);
        if (texts.Count < Required) return null;

        var frames = texts.Select(Elements).ToArray();
        var cost = new byte[MaxLength + 1, MaxLength + 1];
        for (int i = 0; i <= MaxLength; i++) cost[i, 0] = cost[0, i] = (byte)i;

        // A noisy reference can hide a gap. Try each distinct real frame, never
        // counting the reference itself as an additional observation.
        foreach (var text in texts.Distinct(StringComparer.Ordinal))
        {
            var rows = Align(frames[texts.IndexOf(text)], frames, cost);
            var candidate = Vote(rows, null);
            if (candidate == null || candidate.Length > MaxLength) continue;
            if (candidate == text)
            {
                if (Supported(candidate, rows, observed: true)) return candidate;
                continue;
            }
            if (texts.Contains(candidate)) continue; // checked as its own reference

            // Recheck all letters AND boundaries in the proposed coordinate system.
            var check = Align(Elements(candidate), frames, cost);
            if (Vote(check, null) == candidate && Supported(candidate, check, observed: false)) return candidate;
        }

        // Only an already confirmed, nearby body may fill unresolved columns.
        if (string.IsNullOrWhiteSpace(anchor) || anchor.Length > MaxLength) return null;
        var baseline = Elements(anchor);
        var nearby = Align(baseline, frames, cost);
        nearby.RemoveAll(row => row.Edits * 2 > Math.Max(baseline.Length, row.Frame.Length));
        var update = Vote(nearby, baseline);
        if (update == null || update.Length > MaxLength) return null;
        if (update == anchor) return anchor;
        return Supported(update, Align(Elements(update), frames, cost), texts.Contains(update)) ? update : null;
    }

    static string[] Elements(string text)
    {
        var elements = new List<string>();
        var it = StringInfo.GetTextElementEnumerator(text);
        while (it.MoveNext()) elements.Add(it.GetTextElement());
        return elements.ToArray();
    }

    // Gap ties can slide a digit (e.g. 9234 vs 1934), even making an observed
    // minority frame win. Require five matching numeric fields on every path.
    // Only isolated errors in simple text can justify an unobserved body.
    static bool Supported(string candidate, List<Row> rows, bool observed)
    {
        if (!observed && candidate.IndexOfAny(['\r', '\n', ':', '：', '[', '【', '<', '「', '『']) >= 0) return false;
        static IEnumerable<string> Numbers(string s) => Regex.Matches(s, @"\p{Nd}+").Select(m => m.Value);
        var numbers = Numbers(candidate).ToArray();
        return rows.Count(row => (observed || row.Edits == 1) &&
            (numbers.Length == 0 || Numbers(string.Concat(row.Frame)).SequenceEqual(numbers))) >= Required;
    }

    // Odd columns are reference characters (null = deleted). Even columns are
    // insertions before/between/after them (null = no insertion). One cell per frame.
    readonly record struct Row(string[] Frame, int Edits, string?[] Columns);

    static string? Vote(List<Row> rows, string[]? fallback)
    {
        if (rows.Count < Required) return null;
        var result = new string?[rows[0].Columns.Length];
        for (int col = 0; col < result.Length; col++)
        {
            bool resolved = false;
            for (int i = 0; i <= rows.Count - Required; i++)
            {
                string? value = rows[i].Columns[col];
                int votes = 1;
                for (int j = i + 1; j < rows.Count; j++)
                    if (rows[j].Columns[col] == value) votes++;
                if (votes < Required) continue;
                result[col] = value;
                resolved = true;
                break;
            }
            if (resolved) continue;
            if (fallback == null) return null;
            if (col % 2 != 0) result[col] = fallback[col / 2];
        }
        var text = string.Concat(result);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    static List<Row> Align(string[] reference, string[][] frames, byte[,] cost)
    {
        var rows = new List<Row>(Window);
        int n = reference.Length;
        foreach (var frame in frames)
        {
            int m = frame.Length;
            if (Math.Abs(n - m) > 2) continue;
            for (int i = 1; i <= n; i++)
                for (int j = 1; j <= m; j++)
                {
                    int change = reference[i - 1] == frame[j - 1] ? 0 : 1;
                    cost[i, j] = (byte)Math.Min(cost[i - 1, j - 1] + change,
                        1 + Math.Min(cost[i - 1, j], cost[i, j - 1]));
                }
            int edits = cost[n, m];
            if (edits > 2) continue;

            var columns = new string?[2 * n + 1];
            int x = n, y = m;
            while (x > 0 || y > 0)
            {
                // On a tie, keep exact matches and prefer a pair of gaps to
                // two substitutions (e.g. BC vs AB in two different omissions).
                if (x > 0 && y > 0 && reference[x - 1] == frame[y - 1])
                    columns[2 * --x + 1] = frame[--y];
                else if (x > 0 && cost[x, y] == cost[x - 1, y] + 1)
                    x--;
                else if (y > 0 && cost[x, y] == cost[x, y - 1] + 1)
                    columns[2 * x] = frame[--y] + columns[2 * x];
                else
                    columns[2 * --x + 1] = frame[--y];
            }
            rows.Add(new(frame, edits, columns));
        }
        return rows;
    }
}

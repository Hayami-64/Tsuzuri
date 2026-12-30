using System;
using System.Linq;
using LingoLayer.Desktop;

static class TextVotesChecks
{
    static void Expect(string name, string? expected, string anchor, params string[] frames)
    {
        if (TextVotes.Consensus(frames, anchor) != expected)
            throw new InvalidOperationException("TextVotes: " + name);
    }

    public static void Run()
    {
        const string body = "春風A7，海辺の散歩。";
        Expect("empty window", null, "");
        Expect("anchor is not a vote", null, body, body, body, body, body, "", "", "");
        Expect("missing frames", null, body, "", "", "", "", "", body, body);
        Expect("no quorum", null, "", body, body, body, body, body + "!", body + "!", body + "!");
        Expect("oldest outside window", null, "", body, body, body, body, body, "", "", "");
        Expect("no stable body", null, body, "山茶花", "天気予報", "紅葉狩り", "楽しい夏", "秋祭り", body, body);
        Expect("intermittent jitter", body, body, body, "春雷A7，海辺の散歩。", body,
            "冬風A7，海辺の散歩！", body, "冬風A7，海辺の散歩！", "冬風A7，海辺の散歩！");

        foreach (string changed in new[]
        {
            "★" + body, body.Insert(5, "9"), body + "？", body[1..], body.Remove(3, 1), body[..^1],
            "冬" + body[1..], body.Replace('7', '8'), body[..^1] + "！", body.Replace("A7", "B3"),
            body.Insert(5, "\n"), body.Insert(5, "\U00020000"), body.Replace("辺", "e\u0301")
        })
        {
            // No exact five-frame majority: the fifth new vote has a second, unrelated edit.
            string noisy = changed.Replace('散', '遊');
            Expect("four votes", body, body, changed, body, changed, body, changed, body, noisy);
            Expect("five votes", changed, body, changed, body, changed, body, changed, changed, noisy);
            Expect("cold five votes", changed, "", changed, body, changed, body, changed, changed, noisy);
        }

        const string old = "明日の予定を確認する";
        Expect("fresh sentence", body, old, old, old, body, body, body, body, body);
        Expect("fresh noisy sentence", body, old, old, "!" + body, body, body, body, body, body + "!");
        Expect("new scene still split", null, old, old, old, old, body, body, body, body);
        string[] inserted = Enumerable.Range(0, 7).Select(i => body.Insert(i, "※")).ToArray();
        Expect("no clean observation", body, "", inserted);
        Expect("old scene cannot bias new text", body, old, inserted);
        Expect("isolated omissions", body, "", Enumerable.Range(0, 7).Select(i => body.Remove(i, 1)).ToArray());
        Expect("mixed errors", body, "", "?" + body, body.Remove(1, 1), body.Replace('A', 'Z'),
            body.Insert(5, "小"), body.Replace('辺', '外'), body.Remove(7, 1), body + "!");
        Expect("no five votes for either whole scalar", null, "", "船\U00020000へ", "船\U00020000へ", "船\U00020000へ",
            "船\U00020001へ", "船\U00020001へ", "船\U00020400へ", "船\U00020400へ");

        const string chat = "甲：北門で会う\n乙：了解";
        Expect("whole multiline frame", chat, "", "", chat, chat, "", chat, chat, chat);
        Expect("do not splice lines", null, "", "丙：北門で会う\n乙：了解", "丙：北門で会う\n乙：了解",
            "甲：南門で会う\n乙：了解", "甲：南門で会う\n乙：了解", "甲：北門で会う\n丁：了解",
            "甲：北門で会う\n丁：了解", "甲：北門で会う\n乙：理解");
        Expect("do not splice speakers", null, "", "B:go!", "B:go!", "A:no!", "A:no!", "A:go?", "A:go?", "A:ga!");
        Expect("do not synthesize numbers", null, "", "得点9234", "得点9234", "得点1934", "得点1934",
            "得点1294", "得点1294", "得点1239");

        string large = new('界', 100_000);
        Expect("long exact", large, "", large, large, large, large, large);
        Expect("long split", null, large, large, large, large, large, large + "!", large + "!", large + "!");
    }
}

namespace LingoLayer;

public sealed class ContextWindow(int rounds, int budget, Func<Line,int> cost)
{
    readonly Dictionary<string, List<Line>> history = [];

    // Scanner scopes are <zone>:<generation>:<kind>. A drawn zone has one
    // history even when OCR alternates between dialogue, subtitle and chat.
    internal static string? ZoneKey(string scope)
    {
        int first=scope.IndexOf(':');
        if(first<1 || !int.TryParse(scope.AsSpan(0,first),out int zone) || zone<=0)return null;
        int second=scope.IndexOf(':',first+1);
        if(second<=first+1 || !int.TryParse(scope.AsSpan(first+1,second-first-1),out int serial) || serial<=0)return null;
        return scope[..(second+1)];
    }

    internal bool PerZone {get;init;}
    string Bucket(string scope)=>PerZone?ZoneKey(scope)??scope:scope;

    public Line[] Related(Line current, Line[] frame) => frame.Where(other =>
        other.Scope == current.Scope && other.Id != current.Id && current.Kind switch
        {
            "dialogue" or "choice" => other.Kind is "name" or "dialogue" or "choice",
            "menu" => other.Kind == "menu",
            "task" => other.Kind == "task",
            _ => false
        }).ToArray();

    public Line[] Recent(string scope) => history.TryGetValue(Bucket(scope),out var rows) ? rows.ToArray() : [];

    // Within a scope, only the producer can identify a correction. Equal text in
    // another revision (including A -> B -> A) is a separate occurrence.
    bool SameSegment(Line row, Line current) =>
        (PerZone || row.Kind==current.Kind) && row.Id == current.Id && row.Revision == current.Revision;

    public Line[] Before(Line current) => history.TryGetValue(Bucket(current.Scope),out var rows)
        ? rows.Where(row=>!SameSegment(row,current)).ToArray() : [];

    public void Remember(Line confirmed)
    {
        if (rounds <= 0 || budget <= 0 || !PerZone && confirmed.Kind is not ("dialogue" or "subtitle" or "chat")) return;
        var key=Bucket(confirmed.Scope);
        if (!history.TryGetValue(key, out var rows)) history[key] = rows = [];
        int index = rows.FindIndex(row => SameSegment(row,confirmed));
        if (index < 0) rows.Add(confirmed);
        else rows[index] = confirmed; // Keep first-dispatch order, including on manual refresh.
        while (rows.Count > rounds || rows.Sum(cost) > budget) rows.RemoveAt(0);
        if (rows.Count == 0) history.Remove(key);
    }

    internal void RetireScopes(Func<string,bool> retired)
    {
        foreach (var key in history.Where(pair=>retired(pair.Key) || PerZone && pair.Value.Any(row=>retired(row.Scope)))
            .Select(pair=>pair.Key).ToArray()) history.Remove(key);
    }

    public int Count=>history.Values.Sum(rows=>rows.Count);
    public void Reset() => history.Clear();
}

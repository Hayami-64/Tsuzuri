namespace LingoLayer;

// The live session owns the restoration data for confirmed sentences even after
// their screen slot changes. Other UI text is only useful while visible.
public sealed class TranslationQueue(Session? session = null)
{
    public const int MaxConcurrent = 4;
    readonly SortedDictionary<long,Request> sentences = [];
    readonly Dictionary<string,Request> waiting = [];
    public int Count => sentences.Count + waiting.Count;
    public IReadOnlySet<string>? HeldIds {get;set;}

    static bool IsSentence(Request request) => request.SafeLine.Kind is "chat" or "dialogue" or "subtitle";

    public void Update(IEnumerable<Request> incoming, IEnumerable<string> visibleIds)
    {
        var visible = visibleIds.ToHashSet(StringComparer.Ordinal);
        foreach (string id in waiting.Keys.Where(id => !visible.Contains(id)).ToArray())
            waiting.Remove(id);
        if (session != null)
        {
            foreach (long epoch in sentences.Keys.Where(epoch => !session.IsQueued(epoch)).ToArray())
                sentences.Remove(epoch);
        }
        foreach (var request in incoming)
        {
            var line = request.SafeLine;
            if (!visible.Contains(line.Id)) continue;
            if (session != null && IsSentence(request))
            {
                session.QueueSentence(request);
                if (session.IsQueued(request.Epoch)) sentences[request.Epoch] = request;
            }
            else waiting[line.Id] = request;
        }
    }

    public Request[] Take(int active, int budget = int.MaxValue)
    {
        int available = Math.Min(MaxConcurrent - active,budget);
        if (available <= 0 || Count == 0) return [];
        var current = waiting.Values.OrderByDescending(IsSentence).ThenBy(r => r.Epoch);
        var work = sentences.Values.Concat(current).Where(r => HeldIds?.Contains(r.SafeLine.Id) != true)
            .Take(available).ToArray();
        foreach (var request in work)
            if (!sentences.Remove(request.Epoch)) waiting.Remove(request.SafeLine.Id);
        return work;
    }

    public void CancelWaiting(Session owner)
    {
        foreach (var request in waiting.Values) owner.Withdraw(request.Epoch);
        Clear();
    }

    public Request[] RemoveZone(int zone)
    {
        string prefix = zone + ":";
        var removed = sentences.Values.Concat(waiting.Values)
            .Where(r => r.SafeLine.Scope.StartsWith(prefix,StringComparison.Ordinal)).ToArray();
        foreach (var request in removed)
        {
            if (sentences.Remove(request.Epoch)) session!.Withdraw(request.Epoch);
            else waiting.Remove(request.SafeLine.Id);
        }
        return removed;
    }

    public void Clear()
    {
        foreach (long epoch in sentences.Keys) session!.Withdraw(epoch);
        sentences.Clear();
        waiting.Clear();
    }
}

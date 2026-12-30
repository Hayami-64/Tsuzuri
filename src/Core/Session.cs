using System.Text.Json;

namespace LingoLayer;

public sealed record Request(long Epoch, Line SafeLine, Line[] Related, Line[] Recent, string[] Terms, string[] Languages);

// The capture coordinator serializes Begin, Accept and Reset. Frames are complete snapshots.
public sealed class Session(TermStore db, string target = "zh-Hans", string profile = "default")
{
    private sealed record Slot(Line Source, Prepared Item, string Key, long Ticket, string? Output,bool Cleared=false);
    private sealed record Ticket(Line SafeLine, bool Dispatched = false, Prepared? QueuedSource = null);
    readonly Dictionary<string,Slot> slots = [];
    readonly Dictionary<long,Ticket> pending = [];
    readonly Dictionary<string,string> visible = [];
    readonly Dictionary<string,string> players = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,ContextWindow> windows = new()
    {
        ["dialogue"] = new(20,3000,Cost), ["subtitle"] = new(10,1500,Cost),
        ["chat"] = new(5,500,Cost), ["static"] = new(0,0,Cost),
        ["zone"] = new(AiOptions.MaxRecentCount,int.MaxValue,Cost){PerZone=true}
    };
    ContextWindow WindowFor(Line line)=>ContextWindow.ZoneKey(line.Scope)!=null?windows["zone"]:
        windows.GetValueOrDefault(line.Kind,windows["static"]);
    long serial, clearedThrough;
    long version = db.Version;
    public IReadOnlyDictionary<string,string> Visible => visible;
    static int Cost(Line l) => l.Text.Length + l.Speaker.Length + 4;

    public Request[] Begin(Line[] frame,bool force=false)
    {
        if (db.Version != version) Reset();
        // Manual refresh supersedes pending translations, but preserves context and aliases.
        if(force){slots.Clear();pending.Clear();}
        visible.Clear();
        foreach (var l in frame.Where(x => x.Kind == "chat" && x.Speaker.Length > 0))
            players.TryAdd(l.Speaker,$"P{players.Count+1}");
        var aliases = players.Keys.ToArray();
        var work = new List<(Line source,Prepared item,Line safe)>();
        foreach (var line in frame)
        {
            string who = line.Kind == "chat" ? players.GetValueOrDefault(line.Speaker,"") : line.Speaker;
            var names = line.Kind == "chat" ? aliases : [];
            var prepared = LanguageRouter.Prepare(line,names,target:target);
            if (prepared == null && db.Lookup(who,line.Text) is { } term && term != line.Text)
                prepared = LanguageRouter.Prepare(line,names,confirmedTerm:true,target:target);
            if (prepared == null) continue;
            work.Add((line,prepared,line with {Text=prepared.Body,Speaker=who}));
        }
        var safeFrame = work.Select(x=>x.safe).ToArray();
        var seen = safeFrame.Select(l=>l.Id).ToHashSet();
        foreach(var id in slots.Keys.Where(id=>!seen.Contains(id)).ToArray()) slots.Remove(id);
        var requests = new List<Request>();
        foreach(var (source,item,safe) in work)
        {
            slots.TryGetValue(source.Id,out var old);
            // A changed neighbour must not requeue cleared or failed work. A newly
            // known alias can change a chat mask, but only queued work needs resending.
            if (old != null && old.Source == source && KeepUnchanged(old))
            {
                if (old.Output != null && LanguageRouter.Restore(old.Item,old.Output) is string shown) visible[source.Id] = shown;
                continue;
            }
            var window = WindowFor(safe);
            var related = window.Related(safe,safeFrame);
            var context = related.Select(r=>new {r.Kind,r.Speaker,r.Text,r.Hint});
            var key = JsonSerializer.Serialize(new {target,profile,version,safe.Kind,safe.Speaker,item.Languages,item.Body,context});
            if (old != null && old.Key == key && old.Source.Revision == source.Revision
                && old.Source.Scope == source.Scope && (source.Kind == "task" || old.Source.Text == source.Text))
            {
                slots[source.Id] = old with {Item=item,Source=source};
                if (old.Output != null && LanguageRouter.Restore(item,old.Output) is string display) visible[source.Id] = display;
                continue;
            }
            var cached = !force && TermStore.IsFixed(source.Kind) ? db.Get(key) : null;
            var shared = TermStore.IsFixed(source.Kind) ? slots.Values.FirstOrDefault(x=>x.Key==key &&
                x.Source.Scope==source.Scope && x.Ticket!=old?.Ticket && pending.TryGetValue(x.Ticket,out var owner) &&
                owner.SafeLine.Id!=source.Id && (old==null || x.Ticket>old.Ticket)) : null;
            if (shared != null)
            {
                slots[source.Id] = new Slot(source,item,key,shared.Ticket,null);
                continue;
            }
            var slot = new Slot(source,item,key,++serial,cached);
            slots[source.Id] = slot;
            if (cached != null && LanguageRouter.Restore(item,cached) is string hit)
            {
                visible[source.Id] = hit;
                continue;
            }
            var terms = target=="zh-Hans" ? db.Matches(safe.GlossarySpeaker??safe.Speaker,safe.Text) : [];
            pending[slot.Ticket] = new(safe);
            requests.Add(new(slot.Ticket,safe,related,Recent(window,safe,aliases),terms,item.Languages));
        }
        PruneTickets();
        return requests.ToArray();
    }

    public string? LocalTranslation(Request request)
    {
        var line=request.SafeLine;
        if(target!="zh-Hans")return null;
        return db.Lookup(line.GlossarySpeaker??line.Speaker,line.Text)??GameText.Local(line.Text);
    }

    bool KeepUnchanged(Slot slot)
    {
        if (slot.Cleared || slot.Ticket <= clearedThrough) return true;
        if (!pending.TryGetValue(slot.Ticket,out var ticket))
            return slot.Output == null || slot.Source.Kind == "chat";
        return slot.Source.Kind == "chat" && ticket.Dispatched;
    }

    // Keep the original placeholders locally until a confirmed sentence can be sent.
    internal void QueueSentence(Request request)
    {
        if (pending.TryGetValue(request.Epoch,out var ticket) && !ticket.Dispatched &&
            ticket.SafeLine == request.SafeLine && slots.TryGetValue(ticket.SafeLine.Id,out var slot) &&
            slot.Ticket == request.Epoch)
            pending[request.Epoch] = ticket with { QueuedSource = slot.Item };
    }

    internal bool IsQueued(long epoch) => pending.TryGetValue(epoch,out var ticket) &&
        !ticket.Dispatched && ticket.QueuedSource != null;

    void PruneTickets()
    {
        var active = slots.Values.Select(s=>s.Ticket).ToHashSet();
        foreach(var (epoch,ticket) in pending)
        {
            if (active.Contains(epoch)) continue;
            // A replacement of the same revision (e.g. a newly masked name) wins.
            if (IsQueued(epoch) && (!slots.TryGetValue(ticket.SafeLine.Id,out var slot) ||
                slot.Source.Revision != ticket.SafeLine.Revision)) continue;
            pending.Remove(epoch);
        }
    }

    static Line[] Recent(ContextWindow window, Line safe, string[] aliases)
    {
        var recent = window.Before(safe);
        if ((!window.PerZone && safe.Kind != "chat") || aliases.Length == 0) return recent;
        return recent.Select(row=>row with {Text=LanguageRouter.Redact(row.Text,aliases)}).ToArray();
    }

    // Called on the dispatcher only when the pace limiter has actually released a ticket.
    public Request? Dispatch(Request request,bool includeContext=true)
    {
        if (!pending.TryGetValue(request.Epoch,out var ticket) || ticket.Dispatched ||
            ticket.SafeLine != request.SafeLine || db.Version != version) return null;
        var safe = ticket.SafeLine;
        // A queued chat may have left the screen before a name became known.
        if (safe.Kind=="chat" && ticket.QueuedSource is { } original && players.Count>0 &&
            (!slots.TryGetValue(safe.Id,out var live) || live.Ticket!=request.Epoch))
        {
            var text=LanguageRouter.Restore(original,original.Body);
            var masked=text==null ? null : LanguageRouter.Prepare(safe with {Text=text},players.Keys.ToArray(),target:target);
            if (masked==null)
            {
                Withdraw(request.Epoch);
                return null;
            }
            if (masked.Body!=safe.Text)
            {
                safe=safe with {Text=masked.Body};
                ticket=ticket with {SafeLine=safe,QueuedSource=masked};
                request=request with {SafeLine=safe,Languages=masked.Languages,Terms=[]};
            }
        }
        pending[request.Epoch] = ticket with {Dispatched=true};
        if (!includeContext) return request with {Recent=[]};
        var window = WindowFor(safe);
        var recent = Recent(window,safe,window.PerZone || safe.Kind == "chat" ? players.Keys.ToArray() : []);
        window.Remember(safe);
        return request with {Recent=recent};
    }

    public void End(long epoch)=>pending.Remove(epoch);

    // A subsequent frame may retire this slot before a valid response arrives.
    // Snapshot only its restoration rules; never rebind an old live ticket.
    public Prepared? PrepareHistory(Request request)
    {
        if (!pending.TryGetValue(request.Epoch,out var ticket) || ticket.SafeLine!=request.SafeLine) return null;
        if (ticket.QueuedSource!=null) return ticket.QueuedSource;
        return slots.TryGetValue(request.SafeLine.Id,out var slot) && slot.Ticket==request.Epoch ? slot.Item : null;
    }

    // Never commit a partial response to the term store or conversation history.
    public string? Preview(Request request,string output)
    {
        var id=request.SafeLine.Id;
        return pending.TryGetValue(request.Epoch,out var ticket) && ticket.Dispatched && ticket.SafeLine == request.SafeLine
            && slots.TryGetValue(id,out var slot) && slot.Ticket==request.Epoch
            ? LanguageRouter.Restore(slot.Item,output) : null;
    }

    public string? Accept(long epoch,string id,long revision,string output)=>Accept(epoch,id,revision,output,out _);
    public string? Accept(long epoch,string id,long revision,string output,out string outcome)
    {
        outcome="superseded";
        // Local and Google results bypass Dispatch and never add history.
        if (!pending.TryGetValue(epoch, out var ticket) || ticket.SafeLine.Id != id ||
            ticket.SafeLine.Revision != revision || db.Version != version) return null;
        pending.Remove(epoch);
        // The original button can disappear while another instance still needs this template.
        bool stored = false;
        string? original = null;
        foreach (var slot in slots.Values.Where(x => x.Ticket == epoch).ToArray())
        {
            var display = LanguageRouter.Restore(slot.Item,output,out bool invalidMarkers);
            if(slot.Source.Id==id && slot.Source.Revision==revision)
                outcome=display!=null?"accepted":invalidMarkers?"invalid_markers":"invalid_response";
            if (display == null) continue;
            if (!stored) stored = db.Put(slot.Source, slot.Key, output);
            slots[slot.Source.Id] = slot with {Output=output};
            visible[slot.Source.Id] = display;
            if (slot.Source.Id == id && slot.Source.Revision == revision) original = display;
        }
        return original;
    }

    // Only the queue owns unissued work; never withdraw a dispatched ticket.
    internal void Withdraw(long epoch)
    {
        if(!pending.TryGetValue(epoch,out var ticket) || ticket.Dispatched)return;
        foreach(var id in slots.Where(p=>p.Value.Ticket==epoch && p.Value.Output==null).Select(p=>p.Key).ToArray())
            slots.Remove(id);
        pending.Remove(epoch);
    }

    public int HistoryCount=>windows.Values.Sum(w=>w.Count);

    // Called for retired scanner generations only. A blank frame is not a
    // lifecycle signal: later lines in that region still need its history.
    public void RetireScopes(Func<string,bool> retired)
    {
        foreach (var window in windows.Values) window.RetireScopes(retired);
        foreach (var (epoch,ticket) in pending)
            if (retired(ticket.SafeLine.Scope)) pending.Remove(epoch);
        foreach (var slot in slots.Values.Where(s=>retired(s.Source.Scope)).ToArray())
        {
            slots.Remove(slot.Source.Id);
            visible.Remove(slot.Source.Id);
        }
        PruneTickets();
    }

    // Keep the displayed frame and alias masks. Invalidating outstanding tickets
    // prevents a late stream from the old context from reappearing after a clear.
    public int ClearZoneHistory(int zone)
    {
        if(zone<=0)throw new ArgumentOutOfRangeException(nameof(zone));
        string prefix=zone+":";
        bool Match(string scope)=>scope.StartsWith(prefix,StringComparison.Ordinal);
        int before=HistoryCount;
        windows["zone"].RetireScopes(Match);
        foreach(var slot in slots.Values.Where(s=>Match(s.Source.Scope)).ToArray())
            slots[slot.Source.Id]=slot with {Cleared=true};
        foreach(var epoch in pending.Where(p=>Match(p.Value.SafeLine.Scope)).Select(p=>p.Key).ToArray())
            pending.Remove(epoch);
        return before-HistoryCount;
    }

    public void ClearHistory()
    {
        foreach(var window in windows.Values)window.Reset();
        pending.Clear();
        clearedThrough = serial;
    }

    public void Reset()
    {
        ClearHistory();
        players.Clear(); slots.Clear(); visible.Clear();
        version = db.Version;
    }
}

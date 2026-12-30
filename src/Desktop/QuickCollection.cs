namespace LingoLayer.Desktop;

internal sealed class QuickEntry(long id)
{
    public long Id {get;}=id;
    public string Source {get;set;}="";
    public string? Translation {get;set;}
    public string? Error {get;set;}
}

// Dispatcher-owned. Reserve in selection order, not in response order. The
// job's using scope, not the collection, owns its cancellation source.
internal sealed class QuickCollection
{
    const int Limit=20;
    long serial;
    readonly List<QuickEntry> rows=[];
    readonly Dictionary<CancellationTokenSource,QuickEntry> pending=[];
    internal IReadOnlyList<QuickEntry> Entries=>rows;
    internal bool Busy=>pending.Count!=0;
    internal bool CanAdd=>pending.Count<8;
    internal bool Contains(CancellationTokenSource job)=>pending.ContainsKey(job);
    internal void Begin(CancellationTokenSource job)
    {
        if(!CanAdd)throw new InvalidOperationException();
        if(rows.Count==Limit)rows.RemoveAt(rows.FindIndex(r=>r.Translation!=null || r.Error!=null));
        var entry=new QuickEntry(++serial);
        pending.Add(job,entry);rows.Add(entry);
    }
    internal void Source(CancellationTokenSource job,string text)
    {
        if(pending.TryGetValue(job,out var entry))entry.Source=text;
    }
    internal bool Finish(CancellationTokenSource job,string? translation,string? error)
    {
        if(!pending.Remove(job,out var entry))return false;
        entry.Translation=translation;
        entry.Error=translation==null?error??"未收到有效译文":null;
        return true;
    }
    internal void Clear()
    {
        var jobs=pending.Keys.ToArray();pending.Clear();rows.Clear();serial=0;
        foreach(var job in jobs)job.Cancel();
    }
}

public partial class MainWindow
{
    readonly QuickCollection collection=new();
    readonly SemaphoreSlim quickRequests=new(2,2);
    QuickCollectionWindow? collectionWindow;
    bool collectionHidden;
    bool QuickBusy=>quickJob!=null || collection.Busy;
    void CloseCollection()
    {
        collection.Clear();collectionHidden=false;
        collectionWindow?.Close();
        if(!exiting)RefreshTools();
    }
    void RefreshCollection()
    {
        if(exiting || selectingScreen || collectionHidden || collection.Entries.Count==0)return;
        if(collectionWindow==null)
        {
            var window=collectionWindow=new QuickCollectionWindow();
            AttachWindow(window,"quick-collection");
            window.Closed+=(_,_)=>{
                if(collectionWindow!=window)return;
                collectionWindow=null;collection.Clear();collectionHidden=false;
                if(!exiting)RefreshTools();
            };
            window.IsVisibleChanged+=(_,_)=>{if(!exiting)RefreshTools();};
        }
        collectionWindow.Update(collection.Entries,StyleFor(collectionWindow));
        if(!collectionWindow.IsVisible)collectionWindow.Show();
    }
}

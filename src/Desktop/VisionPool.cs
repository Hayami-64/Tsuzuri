namespace LingoLayer.Desktop;

// The gate covers one scan OR native maintenance, never a whole live session.
// The short state lock never waits for the gate, inference or native teardown.
internal sealed class VisionPool : IDisposable
{
    readonly object sync=new();
    readonly SemaphoreSlim gate=new(1,1);
    readonly CancellationTokenSource shutdown=new();
    readonly TimeSpan idleTime;
    readonly Action<Vision> warm;
    Timer? idle;
    Vision? current;
    string mode="均衡";
    OcrModelChoice choice;
    int pins;
    bool disposed,warmPending;

    public VisionPool() : this(TimeSpan.FromMinutes(2),static v=>v.WarmUp()) { }
    internal VisionPool(TimeSpan idleTime,Action<Vision> warm)
    {
        this.idleTime=idleTime;
        this.warm=warm;
    }

    public void Configure(string? mode,OcrModelChoice choice=OcrModelChoice.Auto)
    {
        string next=mode is "节能" or "性能优先" ? mode : "均衡";
        lock(sync)
        {
            if(disposed || (this.mode==next && this.choice==choice))return;
            this.choice=choice;
            this.mode=next;
            warmPending=next=="性能优先";
            StopIdle();
            if(gate.Wait(0))ReturnLocked(); // Otherwise the current owner applies the change.
        }
    }

    // A pin only defers energy-saving eviction. It neither loads nor locks a model.
    public IDisposable Pin()
    {
        lock(sync)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            pins++;
            return new Session(this);
        }
    }

    sealed class Session(VisionPool owner) : IDisposable
    {
        VisionPool? pool=owner;
        public void Dispose()=>Interlocked.Exchange(ref pool,null)?.Unpin();
    }

    void Unpin()
    {
        lock(sync)
        {
            if(--pins!=0 || disposed || mode=="性能优先" || !gate.Wait(0))return;
            // A stopped live session no longer needs its primary OCR session.
            // Release it immediately in the memory-oriented modes instead of
            // waiting for the balanced idle timer.
            RetireLocked();
        }
    }

    public async Task<Lease> AcquireAsync(CancellationToken token=default)
    {
        using var wait=CancellationTokenSource.CreateLinkedTokenSource(token,shutdown.Token);
        try { await gate.WaitAsync(wait.Token).ConfigureAwait(false); }
        catch(OperationCanceledException) when(shutdown.IsCancellationRequested && !token.IsCancellationRequested)
        { throw new ObjectDisposedException(nameof(VisionPool)); }
        lock(sync)
        {
            StopIdle();
            try
            {
                ObjectDisposedException.ThrowIf(disposed,this);
                token.ThrowIfCancellationRequested();
                return new Lease(this,current??=new Vision{Choice=choice});
            }
            catch { ReturnLocked();throw; }
        }
    }

    internal sealed class Lease(VisionPool owner,Vision vision) : IDisposable
    {
        VisionPool? pool=owner;
        public Vision Vision=>pool!=null ? vision : throw new ObjectDisposedException(nameof(Lease));
        public void Dispose()=>Interlocked.Exchange(ref pool,null)?.Return();
    }

    void Return() { lock(sync)ReturnLocked(); }

    // Called with both locks. Background jobs inherit the gate and return it in finally.
    void ReturnLocked(long? wholeExpiry=null)
    {
        if(current!=null && (disposed || current.Choice!=choice || (mode=="节能" && pins==0)))
        {
            RetireLocked();
            return;
        }
        if(warmPending)
        {
            _=Task.Run(Warm);
            return;
        }
        if(!disposed && current!=null && mode!="性能优先")
        {
            long now=Environment.TickCount64;
            long whole=mode=="均衡" ? wholeExpiry??(now+(long)idleTime.TotalMilliseconds) : long.MaxValue;
            if(now>=whole)
            {
                RetireLocked();
                return;
            }
            bool energy=mode=="节能";
            var vision=current;
            long due=Math.Min(whole,vision.NextExpiry(energy));
            if(due<=now)
            {
                // A busy capture loop may keep cancelling the timer. Check on
                // each lease return too, and keep teardown off the UI thread.
                _=Task.Run(()=>
                {
                    try { vision.TrimIdle(now,energy); }
                    finally
                    {
                        lock(sync)ReturnLocked(!energy && mode=="均衡" ? whole : null);
                    }
                });
                return;
            }
            if(due!=long.MaxValue)ScheduleIdle(due-now,whole);
        }
        gate.Release();
    }

    void ScheduleIdle(long delay,long whole)
    {
        Timer? ticket=null;
        idle=ticket=new Timer(_=>
        {
            lock(sync)
            {
                if(idle!=ticket)return; // A disposed timer may still have a queued callback.
                StopIdle();
                if(gate.Wait(0))ReturnLocked(whole);
            }
        },null,delay,Timeout.Infinite);
    }

    void StopIdle()
    {
        idle?.Dispose();
        idle=null;
    }

    void Warm()
    {
        try
        {
            Vision vision;
            lock(sync)
            {
                if(!warmPending)return;
                warmPending=false;
                vision=current??=new Vision{Choice=choice};
            }
            warm(vision);
        }
        catch(Exception)
        {
            // Failed speculative initialization must not poison the first real scan.
            var failed=current;
            current=null;
            Release(failed);
        }
        finally { Return(); }
    }

    void RetireLocked()
    {
        var previous=current;
        current=null;
        _=Task.Run(()=>
        {
            try { Release(previous); }
            finally { Return(); }
        });
    }

    static void Release(Vision? vision)
    {
        try { vision?.Dispose(); }
        catch(Exception) { /* Detached native sessions cannot be reused. */ }
    }

    public void Dispose()
    {
        lock(sync)
        {
            if(disposed)return;
            disposed=true;
            warmPending=false;
            StopIdle();
            if(gate.Wait(0))ReturnLocked();
        }
        shutdown.Cancel();
    }
}

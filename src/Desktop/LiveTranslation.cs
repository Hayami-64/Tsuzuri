using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace LingoLayer.Desktop;

internal static class PollCadence
{
    internal static int Delay(bool screen,int inferences,long? nextDue,long now)
    {
        // Keep draining window frames after inference. Otherwise wake by the
        // earliest active deadline, yielding even if another zone is overdue.
        if(!screen && inferences>0)return 1;
        int cap=screen?150:28;
        return nextDue is long due?(int)Math.Clamp(due-now,1,cap):cap;
    }
}

// Each live window loop owns its pair. Readback may become obsolete while the
// dispatcher handles an edit or a lock. Keep the last accepted frame untouched
// for polls without a new sample. Preview copies synchronously and the loop
// awaits the scanner before either buffer can be used for another readback.
internal sealed class WindowFrames
{
    internal Pixels? Current {get;private set;}
    internal Pixels? Spare {get;private set;}

    int? revision;
    internal void Prepare(int version)
    {
        if(revision==version)return;
        Clear(); // Outside the new selection even the previous preview must be blank.
        revision=version;
    }
    internal void Accept(Pixels next)
    {
        Spare=Current?.Width==next.Width && Current.Height==next.Height ? Current : null;
        Current=next;
    }
    internal void Clear()=>Current=Spare=null;
}

public partial class MainWindow
{
    readonly Dictionary<int,SubtitleWindow> subtitles=[];
    int imageRevision;
    readonly SemaphoreSlim imageWorker=new(1);

    // --check must not create or migrate the installed user's dictionary.
    sealed class OfflineScratch : IDisposable
    {
        public string Root {get;}=System.IO.Directory.CreateTempSubdirectory("lingo-check-").FullName;
        public void Dispose()=>System.IO.Directory.Delete(Root,true);
    }
    async Task RescanImage()
    {
        if(!offlineImage || currentFrame is not Pixels frame) return;
        var version=++imageRevision;
        var specs=ScanSpecs();
        bool Obsolete()=>version!=imageRevision || !offlineImage || frame!=currentFrame || running!=null;
        await imageWorker.WaitAsync();
        try
        {
            if(Obsolete())return;
            Status.Text="正在本地识别选区…";
            var run=NextTrace("image");
            var options=settings.Ocr;
            var (result,backend)=await Task.Run(async ()=>{
                using var lease=await Models.AcquireAsync();
                var vision=lease.Vision;
                var scanner=LoggedScanner((p,l)=>OcrEnhance.Scan(vision,p,l,options),false,run);
                scanner.Next(frame,specs,0,revalidate:true);
                return (scanner.Next(frame,specs,700),vision.Backend);
            });
            if(Obsolete())return;
            using var temp=settingsPath==null?new OfflineScratch():null;
            using var db=new TermStore(temp?.Root??AppContext.BaseDirectory,"sample");
            var session=new Session(db,Output.SessionKey);
            lastRows=result.Rows;
            foreach(var r in session.Begin(lastRows.Select(x=>x.Line).ToArray()))
                if(session.LocalTranslation(r) is string value) session.Accept(r.Epoch,r.SafeLine.Id,r.SafeLine.Revision,value);
            onlineFrame=false;lastTranslations=new(session.Visible);Redraw();
            LogRows(run,lastRows,lastTranslations);
            Status.Text=result.Error??$"本地图片  ·  {backend}  ·  识别 {lastRows.Length} 行，词典命中 {session.Visible.Count} 行  ·  未联网";
        }
        catch(Exception e){if(!Obsolete())Status.Text="图片识别失败："+e.GetType().Name;}
        finally {imageWorker.Release();}
    }

    RegionScanner LoggedScanner(Func<Pixels,string,Detection[]> scan,bool batch,string run,LiveLatency? latency=null)=>new(scan,batch,consensus:batch && latency!=null){
        OnSample=latency==null?null:latency.Observed,
        OnDecision=(zone,ms,decision)=>log?.Write("ocr.decision",new{run,zone,ms,decision.Revision,decision.Reason,decision.Similarity,decision.Suppressed,decision.IgnoredMarks,decision.Hold,decision.Comparison}),
        OnRecognition=(zone,ms,boxes)=>{
            if(log?.Detailed==true)log.Text("ocr.raw",new{run,zone,ms,boxes});
        }
    };
    void LogRows(string run,Tracked[] rows,Dictionary<string,string> translations)
    {
        if(log?.Detailed==true)log.Text("ocr.result",new{run,rows=rows.Select(r=>new{source=r.Line,translation=translations.GetValueOrDefault(r.Line.Id)})});
    }

    Action<HashSet<int>>? clearLiveHistory;
    void UpdateHistory()=>HistoryLabel.Text=$"历史译文：{translatedHistory.Entries.Count} 条";

    Action<TimeSpan>? lockLive;
    Action? changeTiming;
    void CaptureModeChanged()=>changeTiming?.Invoke();
    void RefreshLive(object sender,RoutedEventArgs e)
    {
        var at=FrameLease.Now;
        if(running?.IsCancellationRequested!=false || lockLive==null)
        {CaptureNotice("请先开始识别，再"+CaptureInstruction);return;}
        lockLive(at);
    }

    async Task Loop(Target target,Translator? api,TranslationPace? pace,CancellationToken token)
    {
        var session=current!;
        bool batch=api is {IsMachine:false} && BatchZones.IsChecked==true;
        var run=NextTrace("live");
        var latency=liveLatency=new LiveLatency(log,run);
        var options=settings.Ocr;
        string backend="待命";
        bool gpuFallback=false;
        Vision? activeModel=null;
        var scanner=LoggedScanner((p,l)=>OcrEnhance.Scan(activeModel!,p,l,options),batch,run,latency);
        var clock=Stopwatch.StartNew();
        int errors=0,scans=0;
        long lastOcr=0,lastApi=0;
        string notice="";
        int suppressed=0,marks=0,detections=0,updates=0;
        double confidence=0;
        long nextStats=15000;
        bool ocrFailed=false;
        log?.Write("live.start",new{run,mode=Mode.SelectedIndex,screen=target.IsScreen,batch,stream=api is {IsMachine:false} && StreamOutput.IsChecked==true,zones=zones.Count,settings.TextTolerance});
        void Report(string name)=>log?.Write(name,new{ms=clock.ElapsedMilliseconds,scans,lastOcr,gpu=backend.Contains("GPU"),gpuFallback,
            detections,meanConfidence=detections==0?0:Math.Round(confidence/detections,3),suppressed,marks,updates,sent=pace?.Sent??0,errors,settings.TextTolerance,memory=DiagnosticLog.Memory()});
        var inflight=new List<Task>();
        var queue=new TranslationQueue(session);
        HashSet<string> priorPrefixes=[];
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        int currentVersion=-1,currentGeneration=generation,lockVersion=-1;
        bool validated=false;
        var timing=new CaptureTiming(ManualCapture);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};
        var screenBounds=ScreenPick.DesktopBounds;
        bool Editing()=>picking || selectingScreen || desktopEditor?.Busy==true;
        // Screen mode also pauses when a text float takes focus for copying.
        bool Focused()=>!SubtitleTextFocused && quickResult?.HasTextFocus!=true && collectionWindow?.HasTextFocus!=true && historyWindow?.HasTextFocus!=true && target.Active &&
            (!target.IsScreen || (!IsActive && IsEnabled));
        bool Active()=>!token.IsCancellationRequested && keyTarget==target && !Editing() && Focused() &&
            (!target.IsScreen || zones.Count!=0);
        bool Current()=>validated && currentGeneration==generation && currentVersion==zoneVersion;
        var previews=new Dictionary<long,(Request Request,string Text)>();
        var liveCalls=new Dictionary<CancellationTokenSource,Request>();
        Exception? pumpError=null;
        Capture? windowSource=null;
        ScreenCapture? screenSource=null;
        // Only completed, restored translations enter the review window. Remember
        // the current frame separately so clearing history cannot re-add it during
        // a repaint or a streaming update from a different zone.
        var recorded=new Dictionary<string,(long Revision,string Text)>();
        int contextVersion=0;
        void Retry(string reason)=>CaptureNotice(reason+"，请准备好后再试："+CaptureInstruction);
        void Interrupt(string reason)
        {
            if(!timing.HasLock)return;
            if(timing.ScanningLock)timing.Cancel();
            else timing.Scanned(0); // already dispatched tickets may finish
            queue.CancelWaiting(session);Retry(reason);
        }
        void Standby()=>CaptureNotice("手动模式："+CaptureInstruction);
        changeTiming=()=>{
            timing.Change(ManualCapture);
            if(timing.Manual)Standby();
            else if(!timing.HasLock){validated=false;HideSubtitles();}
        };
        lockLive=at=>{
            if(Editing()){Retry("正在编辑选区");return;}
            if(keyTarget!=target || !target.Available || currentGeneration!=generation || pumpError!=null){Retry("目标不可用");return;}
            if(!Focused()){Retry("请先切回目标画面");return;}
            if(target.IsScreen && zones.Count==0){Retry("请先框选屏幕区域");return;}
            var specs=ScanSpecs();
            if(specs.All(z=>z.Paused)){Retry("所有选区均已暂停");return;}
            int version=zoneVersion;
            try
            {
                if(!timing.Trigger(target,version,specs,at,t=>target.IsScreen?screenSource?.Lock(version,t):windowSource?.Lock(t,specs)))
                {Retry("暂无有效画面");return;}
            }
            catch(Exception e){log?.Write("capture.error",DiagnosticLog.Failure(e));Retry("截帧失败");return;}
            lockVersion=version;
            validated=false;queue.CancelWaiting(session);previews.Clear();
            foreach(var call in liveCalls.Keys.ToArray())call.Cancel();
            if(streamingIds.Count!=0)Present();
            HideSubtitles();CaptureNotice("已截帧，正在识别…");
        };
        clearLiveHistory=selected=>{
            if(token.IsCancellationRequested)return;
            bool all=Snapshot().All(z=>selected.Contains(z.Id));
            if(all)
            {
                contextVersion++;timing.Cancel();
                session.ClearHistory();queue.Clear();previews.Clear();latency.Clear();
                foreach(var call in liveCalls.Keys.ToArray())call.Cancel();
                if(streamingIds.Count>0)HideSubtitles();
            }
            else foreach(int id in selected)
            {
                string prefix=id+":";
                session.ClearZoneHistory(id);
                foreach(var r in queue.RemoveZone(id))
                {
                    timing.Sent();
                    latency.Drop(r);
                }
                foreach(var (call,r) in liveCalls.Where(kv=>kv.Value.SafeLine.Scope.StartsWith(prefix,StringComparison.Ordinal)).ToArray())
                {
                    previews.Remove(r.Epoch);latency.Drop(r);liveCalls.Remove(call);call.Cancel();
                }
            }
            Present();
            log?.Write("context.clear",new{run,zones=selected});
        };
        UpdateHistory();
        void Present()
        {
            bool added=false;
            foreach(var id in recorded.Keys.Except(session.Visible.Keys).ToArray())recorded.Remove(id);
            foreach(var row in lastRows)
            {
                var line=row.Line;
                if(!session.Visible.TryGetValue(line.Id,out var final) || string.IsNullOrWhiteSpace(final))continue;
                var value=(line.Revision,final);
                if(recorded.TryGetValue(line.Id,out var prev) && prev==value)continue;
                recorded[line.Id]=value;
                added|=translatedHistory.Record(line,final);
            }
            if(added){RefreshHistoryWindow();UpdateHistory();}
            lastTranslations=new(session.Visible);
            streamingIds.Clear();
            foreach(var (request,partial) in previews.Values)
                if(session.Preview(request,partial) is string text)
                {
                    streamingIds.Add(request.SafeLine.Id);
                    lastTranslations[request.SafeLine.Id]=text;
                }
            onlineFrame=api!=null;Redraw();
            if(Current() && Active())ShowSubtitles(target);
        }
        async Task Translate(Request r,int ticket)
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            int context=contextVersion;liveCalls.Add(timeout,r);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            long start=clock.ElapsedMilliseconds,first=-1;
            var outcome="cancelled";
            string? response=null,display=null;
            var zone=r.SafeLine.Id.Split(':')[0];
            int sentVersion=currentVersion;
            var sentZone=ScanSpecs().FirstOrDefault(z=>z.Id.ToString()==zone);
            var restoreHistory=session.PrepareHistory(r);
            bool historyFinished=false;
            translatedHistory.Reserve(r.SafeLine,r.Epoch,restoreHistory);
            RefreshHistoryWindow();UpdateHistory();
            latency.Sent(r);
            log?.Write("api.send",new{run,zone,r.Epoch,r.SafeLine.Revision,sentVersion,ticket,chars=r.SafeLine.Text.Length,lines=1+r.SafeLine.Text.Count(c=>c=='\n'),history=r.Recent.Length,related=r.Related.Length,terms=r.Terms.Length});
            try
            {
                api!.LogRequest(log,run,r);
                response=await api.Translate(r,timeout.Token,partial=>{
                    if(first<0){first=clock.ElapsedMilliseconds-start;latency.Chunk(r);}
                    if(timeout.IsCancellationRequested || timing.Ticket!=ticket || !Current() || !Active())return;
                    long restoring=LiveLatency.Tick;
                    if(session.Preview(r,partial) is not string restored)return;
                    latency.Ready(r,restoring,false);
                    if(lastTranslations.GetValueOrDefault(r.SafeLine.Id)==restored)return;
                    previews[r.Epoch]=(r,partial);Present();
                });
                lastApi=clock.ElapsedMilliseconds-start;
                if(timeout.IsCancellationRequested)return;
                if(timing.Ticket!=ticket || generation!=currentGeneration || keyTarget!=target || !target.Exists){outcome="superseded";return;}
                // Unrelated zone edits do not invalidate a still-current ticket.
                if(sentVersion!=zoneVersion && (sentZone==null || !ScanSpecs().Contains(sentZone)))
                {outcome="superseded";return;}
                long restoreStart=LiveLatency.Tick;
                display=session.Accept(r.Epoch,r.SafeLine.Id,r.SafeLine.Revision,response,out outcome);
                // A video frame can advance while the service is replying. Restore
                // against the original ticket, never the current subtitle's tokens.
                string? review=display;
                if(review==null && outcome=="superseded" && restoreHistory!=null)
                    review=LanguageRouter.Restore(restoreHistory,response);
                historyFinished=true;
                if(translatedHistory.Complete(r.Epoch,review)){RefreshHistoryWindow();UpdateHistory();}
                if(display!=null)
                {
                    recorded[r.SafeLine.Id]=(r.SafeLine.Revision,display);
                    latency.Ready(r,restoreStart,true);
                    outcome="accepted";
                    previews.Remove(r.Epoch);
                    if(currentVersion==zoneVersion)Present();
                }
                else if(outcome is "invalid_markers" or "invalid_response")
                {
                    if(notice.Length!=0)return;
                    notice="  ·  未收到有效译文";
                    Notify("未收到有效译文，请检查翻译服务");
                }
            }
            catch(Exception) when(context!=contextVersion || timing.Ticket!=ticket || timeout.IsCancellationRequested && !liveCalls.ContainsKey(timeout)){outcome="cancelled";}
            catch(Exception ex) when(!lifetime.IsCancellationRequested)
            {
                outcome="failed";
                errors++;
                log?.Write("api.error",new{run,r.Epoch,failure=DiagnosticLog.Failure(ex),paused=errors>=3});
                var message=Translator.Error(ex)+(errors>=3?"，本次已暂停请求":"");
                notice="  ·  "+message;
                if(errors is 1 or 3)Notify(message);
            }
            catch(Exception) when(lifetime.IsCancellationRequested) { }
            finally
            {
                if(log?.Detailed==true)log.Text("translation.result",new{run,r.Epoch,r.SafeLine.Id,r.SafeLine.Revision,outcome,response,translation=display});
                if(!historyFinished && translatedHistory.Complete(r.Epoch,null)){RefreshHistoryWindow();UpdateHistory();}
                liveCalls.Remove(timeout);session.End(r.Epoch);
                if(outcome!="accepted")latency.Drop(r);
                long? currentRevision=lastRows.FirstOrDefault(row=>row.Line.Id==r.SafeLine.Id)?.Line.Revision;
                log?.Write("api.end",new{run,zone,r.Epoch,r.SafeLine.Revision,currentRevision,sentVersion,zoneVersion,ticket,generation,outcome,ms=clock.ElapsedMilliseconds-start,firstChunkMs=first});
                if(previews.Remove(r.Epoch) && !lifetime.IsCancellationRequested && timing.Ticket==ticket && Current())Present();
            }
        }
        void SendDue()
        {
            inflight.RemoveAll(t=>t.IsCompleted);
            if(!Current() || api==null || !timing.CanSend || !Active())return;
            if(errors>=3)
            {
                if(queue.Count!=0)queue.CancelWaiting(session);
                if(timing.Waiting!=0){timing.Scanned(0);CaptureNotice("联网请求已暂停，请停止后重新开始");}
                return;
            }
            // Leave confirmed sentences queued until both limits allow dispatch.
            if(queue.Count>0 && api.Burst.Available && pace!.Take(queue,inflight.Count,clock.Elapsed) is { } queued)
            {
                timing.Sent();
                log?.Write("queue.leave",new{run,queued.Epoch});
                var next=session.Dispatch(queued,includeContext:!api.IsMachine);
                if(next==null)return;
                UpdateHistory();inflight.Add(Translate(next,timing.Ticket));
            }
        }
        void CheckState()
        {
            if(token.IsCancellationRequested || keyTarget!=target || currentGeneration!=generation)
            {timing.Cancel();validated=false;return;}
            if(!Active())
            {
                Interrupt(Editing()?"选区正在编辑，已取消截帧":"目标失焦，已取消截帧");
                timing.InvalidateAutomatic();
                if(!timing.Manual)validated=false;
            }
            else if(lockVersion!=zoneVersion)Interrupt("选区已变更，已取消截帧");
        }
        timer.Tick+=(_,_)=>{
            CheckState();
            if(!Active() || !Current())HideSubtitles(keepFocusedText:CanKeepSubtitleSelection());
            else {ShowSubtitles(target);SendDue();}
            if(!Active() || pumpError!=null)return;
            try {windowSource?.Pump();screenSource?.Pump();}
            catch(Exception e){pumpError=e;}
        };
        timer.Start();
        try
        {
            if(timing.Manual)Standby();
            while(!token.IsCancellationRequested && target.Exists && keyTarget==target)
            {
                if(!Active())
                {
                    Status.Text=timing.Manual?"手动待命："+CaptureInstruction:target.IsScreen?(zones.Count==0?"请重新框选屏幕区域":"切回其他应用继续识别屏幕选区"):"等待游戏处于前台  ·  切回游戏开始识别";
                    await Task.Delay(100,token);continue;
                }
                using var capture=windowSource=target.IsScreen?null:new Capture(target.Handle);
                using var screen=screenSource=target.IsScreen?new ScreenCapture(screenBounds):null;
                var windowFrames=capture==null?null:new WindowFrames();
                long shown=-1000,received=clock.ElapsedMilliseconds;
                while(Active())
                {
                    if(pumpError!=null)throw pumpError;
                    if(currentGeneration!=generation)
                    {
                        timing.Cancel();scanner.Reset();queue.Clear();previews.Clear();
                        currentGeneration=generation;lastRows=[];validated=false;
                    }
                    CheckState();
                    var specs=ScanSpecs();int version=zoneVersion;
                    // Automatic intervals run from capture start, not OCR completion.
                    long pollStarted=clock.ElapsedMilliseconds;
                    screen?.Prepare(specs,version);
                    var locked=timing.Take();bool force=locked!=null;
                    int ticket=timing.Ticket,automatic=timing.AutomaticVersion;
                    bool Obsolete()=>!Active() || currentGeneration!=generation || version!=zoneVersion || timing.Ticket!=ticket ||
                        (!force && (!timing.CanScan || automatic!=timing.AutomaticVersion));
                    latency.Start=locked==null?LiveLatency.Tick:(long)(locked.At.TotalSeconds*Stopwatch.Frequency);
                    Pixels input;
                    if(locked!=null)
                    {
                        using var lease=locked.Lease;
                        if(locked.Version!=version || locked.Source!=target){Interrupt("图源或选区已变化");continue;}
                        specs=locked.Zones;
                        log?.Write("capture.lock",new{run,ticket,version,screen=target.IsScreen,at=locked.At.Ticks,
                            sources=lease.Times.Select(t=>t.Ticks).ToArray(),agesMs=lease.Times.Select(t=>(locked.At-t).TotalMilliseconds).ToArray()});
                        try {input=await lease.Copy();}
                        catch(Exception e)
                        {
                            log?.Write("capture.error",DiagnosticLog.Failure(e));
                            if(timing.Ticket==ticket)Interrupt("截帧读取失败");
                            continue;
                        }
                        windowFrames?.Clear();received=clock.ElapsedMilliseconds;
                    }
                    else
                    {
                        if(!timing.CanScan)
                        {
                            Status.Text=(timing.Waiting>0?"已截帧，等待请求额度或空闲连接":$"手动待命：{CaptureInstruction}")+notice+keyWarning;
                            windowFrames?.Clear();received=clock.ElapsedMilliseconds;
                            await Task.Delay(40,token);continue;
                        }
                        windowFrames?.Prepare(version);
                        var next=screen!=null ? await screen.Read(specs,version)
                            : await capture!.Read(windowFrames!.Spare,specs,version);
                        if(Obsolete())continue;
                        if(screen!=null && next==null)
                        {
                            if(clock.ElapsedMilliseconds-received>5000)throw new TimeoutException("等待屏幕捕获超时");
                            await Task.Delay(16,token);continue;
                        }
                        if(next!=null)
                        {
                            windowFrames?.Accept(next);
                            received=clock.ElapsedMilliseconds;
                        }
                        if(clock.ElapsedMilliseconds-received>2500){HideSubtitles();lastTranslations.Clear();break;}
                        var frame=next??windowFrames?.Current;
                        if(frame==null){await Task.Delay(16,token);continue;}
                        input=frame;
                    }
                    if(Obsolete())continue;
                    latency.Acquired=LiveLatency.Tick;
                    bool changed=currentVersion!=version || timing.NeedsValidation;
                    if(changed)validated=false;
                    var now=clock.ElapsedMilliseconds;
                    if(IsVisible && WindowState!=WindowState.Minimized && (force || changed || Preview.Source==null || now-shown>=850 || input.Width!=sourceWidth || input.Height!=sourceHeight))
                    {Reference(input);shown=now;}
                    int tolerance=settings.TextTolerance;
                    var result=await Task.Run(async ()=>{
                        using var lease=await Models.AcquireAsync(token);
                        activeModel=lease.Vision;
                        try
                        {
                            var sample=scanner.Next(input,specs,force?now:pollStarted,revalidate:changed && scans!=0,tolerance:tolerance,force:force);
                            if(sample.Inferences>0){backend=activeModel.Backend;gpuFallback=activeModel.GpuError!=null;}
                            return sample;
                        }
                        finally {activeModel=null;}
                    },token);
                    if(Obsolete())continue;
                    var activePrefixes=scanner.ActivePrefixes();
                    if(!priorPrefixes.IsSubsetOf(activePrefixes))
                    {
                        priorPrefixes.ExceptWith(activePrefixes);
                        bool Retired(string scope)=>priorPrefixes.Any(p=>scope.StartsWith(p,StringComparison.Ordinal));
                        session.RetireScopes(Retired);
                        translatedHistory.Retire(Retired);RefreshHistoryWindow();
                        foreach(var epoch in previews.Where(p=>Retired(p.Value.Request.SafeLine.Scope)).Select(p=>p.Key).ToArray())previews.Remove(epoch);
                        UpdateHistory();changed=true;
                    }
                    priorPrefixes=activePrefixes;
                    queue.HeldIds=force?null:scanner.HeldIds;
                    if(!force)timing.Validated();
                    currentVersion=version;validated=true;
                    if(result.Inferences!=0){lastOcr=clock.ElapsedMilliseconds-now;scans+=result.Inferences;}
                    detections+=result.Detections;confidence+=result.ConfidenceSum;suppressed+=result.Suppressed;marks+=result.Marks;
                    if(result.Error!=null && !ocrFailed)log?.Write("ocr.error",new{scans,gpu=backend.Contains("GPU")});
                    ocrFailed=result.Error!=null;
                    if(now>=nextStats){Report("live.stats");nextStats=now+15000;}
                    var rows=result.Rows;
                    if(force || changed || !lastRows.Select(r=>r.Line).SequenceEqual(rows.Select(r=>r.Line)))
                    {
                        if(force)
                        {
                            if(rows.Length==0)CaptureNotice(result.Error??"没有识别到文字");
                            else notice="";
                        }
                        updates++;
                        lastRows=rows;
                        var requests=session.Begin(rows.Select(x=>x.Line).ToArray(),force);
                        List<Request> remote=[];
                        foreach(var r in requests)
                        {
                            var line=r.SafeLine;
                            string? local=null;
                            if(!(batch && zones.Count>0) && Output==TranslationTarget.Default)
                                local=api is {IsMachine:true}?GameText.Local(line.Text):session.LocalTranslation(r);
                            if(local!=null)session.Accept(r.Epoch,line.Id,line.Revision,local);
                            else if(api!=null && errors<3)remote.Add(r);
                        }
                        latency.Prune(rows.Select(r=>r.Line.Id));
                        foreach(var pending in remote)latency.Queue(pending);
                        queue.Update(remote,rows.Select(r=>r.Line.Id).Except(session.Visible.Keys));
                        if(force)timing.Scanned(remote.Count);
                        Present();LogRows(run,rows,lastTranslations);SendDue();
                        if(force && timing.Waiting>0)CaptureNotice("已截帧，等待请求额度或空闲连接");
                    }
                    string backlog=queue.Count>0?$"  ·  待发送 {queue.Count} 条":"";
                    Status.Text=result.Error??$"{(zones.Count==0?"全窗口":zones.Count+" 个选区")}  ·  OCR {backend} {lastOcr} ms / {scans} 次  ·  API {pace?.Sent??0} 次 / {lastApi} ms"+backlog+notice+keyWarning;
                    if(force)continue;
                    await Task.Delay(PollCadence.Delay(target.IsScreen,result.Inferences,scanner.NextDue,clock.ElapsedMilliseconds),token);
                }
                windowSource=null;screenSource=null;
                CheckState();HideSubtitles(keepFocusedText:CanKeepSubtitleSelection());
                timing.InvalidateAutomatic();
                if(!timing.Manual)validated=false;
            }
            Status.Text="目标窗口已关闭或识别已停止";
        }
        finally
        {
            liveLatency=null;timer.Stop();lockLive=null;changeTiming=null;timing.Cancel();
            clearLiveHistory=null;UpdateHistory();lifetime.Cancel();await Task.WhenAll(inflight);Report("live.stop");
        }
    }
}

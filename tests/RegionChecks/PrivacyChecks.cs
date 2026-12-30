using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using LingoLayer.Desktop;

static class PrivacyChecks
{
    const string Marker="PRIVATE_SYNTHETIC_58b1";
    sealed class Clock : TimeProvider
    {
        public long Ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>Ticks;
        public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2032,3,1,12,0,0,TimeSpan.Zero).AddTicks(Ticks);
        public override TimeZoneInfo LocalTimeZone=>TimeZoneInfo.Utc;
    }
    static void Check(bool ok,string reason)
    {
        if(!ok)throw new Exception("privacy: "+reason);
    }
    public static void Run()
    {
        var root=Directory.CreateTempSubdirectory("lingo-privacy-");
        try
        {
            Check(!LocalSettings.Load(Path.Combine(root.FullName,"missing.dat")).DetailedLog,"new settings");
            Check(!JsonSerializer.Deserialize<LocalSettings>("{}")!.DetailedLog,"missing preference");
            foreach(bool enabled in new[]{true,false})
            {
                var saved=JsonSerializer.Serialize(new LocalSettings{DetailedLog=enabled});
                Check(JsonSerializer.Deserialize<LocalSettings>(saved)!.DetailedLog==enabled,"existing preference");
            }
            Statistics(root.CreateSubdirectory(Marker));
            Rotation(root.CreateSubdirectory("rotation"));
            Deletion(root.CreateSubdirectory("purge"));
            Console.WriteLine("Diagnostic consent, expiry, statistics, redaction, rotation and confirmed deletion PASS");
        }
        finally {root.Delete(true);}
    }

    static void Statistics(DirectoryInfo dir)
    {
        string summary;
        using(var log=new DiagnosticLog(dir.FullName,4096,new Clock()))
        {
            log.Text("ocr.raw",new{text=Marker});
            log.Write(Marker,new{address="https://invalid/"+Marker,headers=new{Authorization=Marker},key=Marker});
            log.Write("api.end",new{run=Marker,zone="907631",outcome="accepted",ms=97,firstChunkMs=23,response=Marker});
            log.Write("api.end",new{zone=907631,outcome="accepted",ms=3,firstChunkMs=-1,source=Marker});
            log.Write("api.end",new{zone=Marker,outcome=Marker,ms=Marker,failure=new{category=Marker,type=Marker}});
            log.Write("quick.done",new{run="quick-1",ms=70,translation=Marker,request=Marker});
            log.Write("api.error",new{failure=DiagnosticLog.Failure(new HttpRequestException(Marker,null,HttpStatusCode.TooManyRequests))});
            log.Write("probe.error",DiagnosticLog.Failure(new HttpRequestException(Marker,null,HttpStatusCode.Unauthorized)));
            log.Write("live.error",DiagnosticLog.Failure(new TimeoutException(Marker)));
            log.Write("quick.error",new{failure=DiagnosticLog.Failure(new JsonException(Marker))});
            log.Write("models.error",DiagnosticLog.Failure(new HttpRequestException(Marker)));
            log.Write("live.error",DiagnosticLog.Failure(new Exception(Marker)));
            summary=log.ExportSummary();
        }
        Check(dir.GetFiles("lingo-text-*.jsonl").Length==0,"default created text log");
        var stats=File.ReadAllText(dir.GetFiles("*.jsonl").Single().FullName);
        Check(!stats.Contains(Marker) && stats.Contains("accepted") && stats.Contains("429"),"unsafe or missing statistics");
        var json=File.ReadAllText(summary);
        Check(!json.Contains(Marker) && !json.Contains("907631") && !json.Contains("quick-1") && !json.Contains("pid"),"unsafe summary");
        using var doc=JsonDocument.Parse(json);
        var results=doc.RootElement.GetProperty("results").EnumerateArray().ToDictionary(row=>row.GetProperty("result").GetString()!);
        foreach(var key in new[]{"api.error.rate_limit","probe.error.auth","live.error.timeout","quick.error.response","models.error.network","live.error.other","quick.done"})
            Check(results.ContainsKey(key),"missing "+key);
        var accepted=results["api.accepted"];
        var counts=accepted.GetProperty("counts");
        Check(accepted.GetProperty("zone").GetInt32()==1 && counts.GetProperty("Count").GetInt32()==2 &&
            counts.GetProperty("TotalMs").GetInt32()==100 && counts.GetProperty("FirstChunks").GetInt32()==1 &&
            counts.GetProperty("FirstChunkTotalMs").GetInt32()==23,"anonymous counters");
    }

    static void Rotation(DirectoryInfo dir)
    {
        var clock=new Clock();
        var expired=Path.Combine(dir.FullName,"lingo-text-2032-02-27.1.jsonl");
        var recent=Path.Combine(dir.FullName,"lingo-2032-02-28.jsonl");
        File.WriteAllText(expired,Marker);File.WriteAllText(recent,"keep");
        using(var log=new DiagnosticLog(dir.FullName,512,clock))
        {
            log.StartTemporary();
            clock.Ticks=DiagnosticLog.TemporaryDuration.Ticks-1;
            Check(log.Detailed,"premature expiry");
            for(int i=0;i<16;i++)
            {
                log.Text("translation.result",new{translation=Marker});
                log.Write("api.end",new{outcome="failed",ms=i,response=Marker});
            }
            clock.Ticks++;
            log.Text("ocr.raw",new{text="AFTER_EXPIRY"});
            Check(!log.Detailed,"expiry");
            log.StartTemporary();log.Detailed=false;
            log.Text("ocr.raw",new{text="AFTER_DISABLE"});
            Check(!File.ReadAllText(log.ExportSummary()).Contains(Marker),"detail in summary");
        }
        Check(!File.Exists(expired) && File.Exists(recent),"retention cutoff");
        var traces=dir.GetFiles("lingo-text-*.jsonl");
        var stats=dir.GetFiles("lingo-2032-03-01*.jsonl");
        Check(traces.Length==2 && stats.Length==2,"separate rotation");
        foreach(var trace in traces)
        {
            var text=File.ReadAllText(trace.FullName);
            Check(text.Contains(Marker) && !text.Contains("AFTER_"),"late detail");
        }
        foreach(var file in stats)Check(!File.ReadAllText(file.FullName).Contains(Marker),"rotated statistics");
    }

    static void Deletion(DirectoryInfo dir)
    {
        string PathOf(string name)=>Path.Combine(dir.FullName,name);
        var keep=new[]{"settings.dat","terms.json","summary-test.json","lingo-2032-03-01.jsonl","lingo-text-2032-02-30.jsonl",
            "lingo-text-2032-03-01.2.jsonl","lingo-text-2032-03-01.jsonl.bak","lingo-text-note.jsonl","lingo-text-2001-01-01.1.1.jsonl"};
        foreach(var name in keep)File.WriteAllText(PathOf(name),"keep");
        var nested=Path.Combine(dir.CreateSubdirectory("nested").FullName,"lingo-text-2032-03-01.jsonl");
        File.WriteAllText(nested,"keep");
        var current=PathOf("lingo-text-2032-03-01.jsonl");
        var backup=PathOf("lingo-text-2032-02-29.1.jsonl");
        File.WriteAllText(current,Marker);File.WriteAllText(backup,Marker);
        using(var log=new DiagnosticLog(dir.FullName,512,new Clock()){Detailed=true})
        {
            log.DeleteDetailedLogs(confirmed:false);
            Check(File.Exists(current) && File.Exists(backup),"unconfirmed deletion");
            for(int i=0;i<80;i++)log.Text("ocr.raw",new{text=Marker});
            using(var held=new FileStream(backup,FileMode.Open,FileAccess.Read,FileShare.Read))
                Check(log.DeleteDetailedLogs(confirmed:true).Failed==1,"locked file not reported");
            Check(log.DeleteDetailedLogs(confirmed:true).Failed==0,"retry failed");
            Check(log.Detailed && !File.Exists(current) && !File.Exists(backup),"deletion changed mode or missed files");
            log.Text("ocr.raw",new{text="NEW_DETAIL"});
        }
        Check(File.ReadAllText(current).Contains("NEW_DETAIL"),"new text missing");
        foreach(var file in dir.GetFiles("lingo-text-*"))Check(!File.ReadAllText(file.FullName).Contains(Marker),"queued text resurrected");
        Check(keep.All(name=>File.ReadAllText(PathOf(name))=="keep") && File.ReadAllText(nested)=="keep","unrelated file changed");
    }
}

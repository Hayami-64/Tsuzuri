using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;

namespace LingoLayer.Desktop;

internal sealed class DiagnosticLog : IDisposable
{
    public static string Folder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LingoLayer","logs");
    static readonly JsonSerializerOptions readable=new(){Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    internal static readonly TimeSpan TemporaryDuration=TimeSpan.FromMinutes(10);
    readonly string folder;
    internal string LogFolder=>folder;
    readonly TimeProvider clock;
    readonly DiagnosticSummary summary;
    readonly object modeGate=new(),fileGate=new();
    bool persistent;
    long? temporaryStart;
    int generation;
    readonly record struct Entry(DateTime Day,int? Generation,string Line);
    readonly Channel<Entry> events=Channel.CreateBounded<Entry>(new BoundedChannelOptions(256){SingleReader=true,FullMode=BoundedChannelFullMode.DropOldest});
    readonly Task writer;

    public DiagnosticLog(string folder,long limit=2*1024*1024):this(folder,limit,TimeProvider.System) { }
    internal DiagnosticLog(string folder,long limit,TimeProvider clock)
    {
        this.folder=folder;
        this.clock=clock;
        summary=new(clock.GetLocalNow());
        writer=Task.Run(async ()=>{
            DateTime? day=null;
            await foreach(var entry in events.Reader.ReadAllAsync())
            {
                try
                {
                    lock(fileGate)
                    {
                        // A confirmed purge also invalidates pending and still-serializing text.
                        if(entry.Generation is int id && id!=generation)continue;
                        if(day!=entry.Day)
                        {
                            EnsureFolder();
                            RemoveFiles(expiredBefore:entry.Day.AddDays(-2));
                            day=entry.Day;
                        }
                        Append(entry,limit);
                    }
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){day=null;}
            }
        });
    }

    public bool Detailed
    {
        get
        {
            lock(modeGate)
            {
                if(temporaryStart is long start && clock.GetElapsedTime(start)>=TemporaryDuration)temporaryStart=null;
                return persistent || temporaryStart!=null;
            }
        }
        set {lock(modeGate){persistent=value;temporaryStart=null;}}
    }
    public void StartTemporary()
    {
        lock(modeGate){persistent=false;temporaryStart=clock.GetTimestamp();}
    }

    void EnsureFolder()
    {
        if(Directory.CreateDirectory(folder).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("日志目录不能是链接");
    }
    void Append(Entry entry,long limit)
    {
        var prefix=entry.Generation.HasValue?"lingo-text":"lingo";
        var date=entry.Day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        var path=Path.Combine(folder,$"{prefix}-{date}.jsonl");
        var file=new FileInfo(path);
        if(file.Exists)
        {
            if(file.Attributes.HasFlag(FileAttributes.ReparsePoint))return;
            if(file.Length+Encoding.UTF8.GetByteCount(entry.Line)>limit)
                File.Move(path,Path.ChangeExtension(path,".1.jsonl"),true);
        }
        File.AppendAllText(path,entry.Line);
    }
    // Null cutoff means a manual text-only purge. Never recurse or delete by glob alone.
    (int Deleted,int Failed) RemoveFiles(DateTime? expiredBefore)
    {
        int deleted=0,failed=0;
        foreach(var file in new DirectoryInfo(folder).EnumerateFiles("lingo-*.jsonl",SearchOption.TopDirectoryOnly))
        {
            var name=file.Name;
            var detail=name.StartsWith("lingo-text-",StringComparison.Ordinal);
            if(!detail && (expiredBefore==null || !name.StartsWith("lingo-",StringComparison.Ordinal)))continue;
            var suffix=name.EndsWith(".1.jsonl",StringComparison.Ordinal)?".1.jsonl":".jsonl";
            int offset=detail?"lingo-text-".Length:"lingo-".Length;
            if(name.Length!=offset+10+suffix.Length || !name.EndsWith(suffix,StringComparison.Ordinal) ||
                !DateTime.TryParseExact(name.AsSpan(offset,10),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day) ||
                (expiredBefore is DateTime cutoff && day>=cutoff))continue;
            try
            {
                if(file.Attributes.HasFlag(FileAttributes.ReparsePoint)){failed++;continue;}
                file.Delete();deleted++;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){failed++;}
        }
        return (deleted,failed);
    }
    public (int Deleted,int Failed) DeleteDetailedLogs(bool confirmed)
    {
        if(!confirmed)return (0,0);
        lock(fileGate)
        {
            try
            {
                EnsureFolder();
                return RemoveFiles(expiredBefore:null);
            }
            finally {Interlocked.Increment(ref generation);}
        }
    }
    public string ExportSummary()
    {
        var now=clock.GetLocalNow();
        var data=summary.Snapshot(now);
        EnsureFolder();
        var stamp=now.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture);
        var path=Path.Combine(folder,$"summary-{stamp}-{Guid.NewGuid():N}.json");
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(data);
        return path;
    }

    public void Write(string name,object metrics)
    {
        name=DiagnosticMetrics.Event(name);
        var safe=DiagnosticMetrics.Filter(metrics);
        summary.Record(name,safe);
        Enqueue(name,safe,null);
    }
    public void Layout(int zone,SubtitleLayout layout)=>Write("subtitle.layout",new{zone,layout});
    public void Text(string name,object fields)
    {
        var id=Volatile.Read(ref generation);
        if(Detailed)Enqueue(name,fields,id);
    }
    void Enqueue(string name,object metrics,int? id)
    {
        var now=clock.GetLocalNow();
        string line=JsonSerializer.Serialize(new{time=now,pid=Environment.ProcessId,name,metrics},readable)+"\n";
        events.Writer.TryWrite(new(now.Date,id,line));
    }
    public static object Failure(Exception ex)
    {
        var http=ex is HttpRequestException h?(int?)h.StatusCode:null;
        var category=ex switch
        {
            TimeoutException or OperationCanceledException {InnerException:TimeoutException}=>"timeout",
            OperationCanceledException=>"cancelled",
            HttpRequestException=>http switch
            {
                401 or 403=>"auth",429=>"rate_limit",408 or 504=>"timeout",>=500=>"server",null=>"network",_=>"http"
            },
            JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException=>"response",
            UnauthorizedAccessException=>"permission",
            IOException=>"io",
            _=>"other"
        };
        return new{type=category=="other"?nameof(Exception):ex.GetType().Name,http,category};
    }
    public static object Memory()
    {
        using var p=Process.GetCurrentProcess();
        return new{workingMiB=p.WorkingSet64>>20,privateMiB=p.PrivateMemorySize64>>20,managedMiB=GC.GetTotalMemory(false)>>20};
    }
    public void Dispose(){events.Writer.TryComplete();writer.Wait(TimeSpan.FromSeconds(1));}
}

public partial class MainWindow
{
    readonly DiagnosticLog? log;
    int traceNumber;
    string NextTrace(string mode)=>mode+"-"+(++traceNumber);
    void OpenLogs(object sender,RoutedEventArgs e)
    {
        try
        {
            if(log==null)return;
            Directory.CreateDirectory(log.LogFolder);
            Process.Start(new ProcessStartInfo(log.LogFolder){UseShellExecute=true});
        }
        catch(Exception){Status.Text="无法打开日志目录，请检查目录权限";}
    }
}

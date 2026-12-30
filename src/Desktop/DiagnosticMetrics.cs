using System.Globalization;
using System.Text.Json;

namespace LingoLayer.Desktop;

// Write accepts anonymous objects. Admit only known fields and fixed labels to the
// statistics file; never treat a caller-supplied string as a safe diagnostic label.
internal static class DiagnosticMetrics
{
    public static string Event(string name)=>name switch
    {
        "start" or "exit" or "live.start" or "live.stats" or "live.stop" or "live.error" or
        "context.clear" or "subtitle.layout" or "ocr.decision" or "ocr.error" or "api.send" or
        "api.end" or "api.error" or "quick.ocr" or "quick.done" or "quick.error" or
        "capture.lock" or "capture.error" or "queue.enter" or "queue.leave" or "subtitle.paint" or "probe.error" or "models.error"=>name,
        _=>"other"
    };

    public static Dictionary<string,object?> Filter(object metrics)
    {
        try {return Fields(JsonSerializer.SerializeToElement(metrics));}
        catch(Exception ex) when(ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {return new();}
    }

    static Dictionary<string,object?> Fields(JsonElement data,bool nested=false)
    {
        var result=new Dictionary<string,object?>();
        if(data.ValueKind!=JsonValueKind.Object)return result;
        foreach(var item in data.EnumerateObject())
        {
            var value=item.Value;
            var key=item.Name;
            if(key is "sources" or "agesMs" && value.ValueKind==JsonValueKind.Array)
            {
                result[key]=value.EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.Number).Take(32).ToArray();
                continue;
            }
            if(key is "Comparison" or "failure" or "memory" or "layout")
            {
                if(!nested)result[key]=Fields(value,true);
                continue;
            }
            if(value.ValueKind==JsonValueKind.String)
            {
                var text=value.GetString()!;
                if(key=="zone" && int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out var id))
                    result[key]=id.ToString(CultureInfo.InvariantCulture);
                else if(key=="run" && (text is "quick" or "image" or "live" || ValidRun(text)))result[key]=text;
                else if(key=="outcome" && text is "accepted" or "superseded" or "cancelled" or "failed" or "invalid_markers" or "invalid_response" or "rejected")result[key]=text;
                else if(key=="Gate" && text is "voting" or "growth" or "exact" or "empty" or "initial" or "missing" or "speaker" or "disabled" or "too_long" or "chat" or "semantic" or "choice" or "layout" or "position" or "short" or "suffix" or "limit" or "punctuation" or "layout_only" or "similar" or "kana_variant" or "ellipsis" or "correction")result[key]=text;
                else if(key=="Reason" && text is "voting" or "growing" or "similar" or "revalidating" or "layout_only" or "ellipsis" or "kana_variant" or "empty" or "decoration" or "reuse" or "dropout" or "correction" or "settling" or "disappeared" or "forced" or "confirmed")result[key]=text;
                else if(key=="Mode" && text is "original" or "translation" or "both")result[key]=text;
                else if(key=="category" && text is "auth" or "rate_limit" or "timeout" or "cancelled" or "server" or "http" or "network" or "response" or "permission" or "io" or "other")result[key]=text;
                else if(key=="type" && text is "HttpRequestException" or "TimeoutException" or "OperationCanceledException" or "TaskCanceledException" or "JsonException" or "InvalidDataException" or "InvalidOperationException" or "KeyNotFoundException" or "UnauthorizedAccessException" or "IOException" or "Exception")result[key]=text;
                continue;
            }
            if(value.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                key is "Forced" or "final" or "screen" or "batch" or "stream" or "gpu" or "gpuFallback" or "paused" or "Hold" or "Streaming" or "Suppressed")
                result[key]=value.GetBoolean();
            else if(value.ValueKind is JsonValueKind.Number or JsonValueKind.Null &&
                key is "version" or "at" or "Edits" or "Limit" or "CandidateMs" or "Samples" or "DeltaX" or "DeltaY" or "zone" or "ms" or "mode" or "zones" or "TextTolerance" or "scans" or "lastOcr" or "detections" or
                    "meanConfidence" or "suppressed" or "marks" or "updates" or "sent" or "errors" or "removed" or
                    "epoch" or "captureMs" or "ocrMs" or "confirmMs" or "queueMs" or "chunkMs" or "restoreMs" or "renderMs" or "firstMs" or "finalMs" or
                    "Epoch" or "Revision" or "currentRevision" or "sentVersion" or "zoneVersion" or "ticket" or "generation" or
                    "chars" or "lines" or "history" or "related" or "terms" or "firstChunkMs" or "Similarity" or "Suppressed" or
                    "IgnoredMarks" or "http" or "workingMiB" or "privateMiB" or "managedMiB" or "Breaks" or "Lines" or
                    "Width" or "Height" or "Dpi" or "Size" or "EffectiveSize" or "Pages")
                result[key]=value;
        }
        return result;
    }

    static bool ValidRun(string text)
    {
        var dash=text.IndexOf('-');
        return dash>0 && text[..dash] is "live" or "quick" or "image" &&
            int.TryParse(text.AsSpan(dash+1),NumberStyles.None,CultureInfo.InvariantCulture,out _);
    }
}

// Session-only counters. No file parsing, free-form metadata, run IDs or original zone IDs.
internal sealed class DiagnosticSummary(DateTimeOffset started)
{
    sealed class Counts
    {
        public long Count {get;set;}
        public long Timed {get;set;}
        public long TotalMs {get;set;}
        public long FirstChunks {get;set;}
        public long FirstChunkTotalMs {get;set;}
    }
    readonly Dictionary<int,int> zones=new();
    readonly Dictionary<(int? Zone,string Result),Counts> totals=new();

    public void Record(string name,Dictionary<string,object?> fields)
    {
        var failure=fields.GetValueOrDefault("failure") as Dictionary<string,object?> ?? fields;
        var result=name switch
        {
            "api.end"=>"api."+(fields.GetValueOrDefault("outcome") as string??"unknown"),
            "quick.done" or "quick.ocr" or "ocr.error" or "live.stop"=>name,
            "api.error" or "quick.error" or "live.error" or "models.error" or "probe.error"=>
                name+"."+(failure.GetValueOrDefault("category") as string??"other"),
            _=>null
        };
        if(result==null)return;
        lock(totals)
        {
            int? zone=null;
            if(int.TryParse(fields.GetValueOrDefault("zone")?.ToString(),NumberStyles.None,CultureInfo.InvariantCulture,out var id))
            {
                if(!zones.TryGetValue(id,out var number))zones[id]=number=zones.Count+1;
                zone=number;
            }
            var key=(zone,result);
            if(!totals.TryGetValue(key,out var counts))totals[key]=counts=new();
            counts.Count++;
            if(Duration("ms") is long ms){counts.Timed++;counts.TotalMs+=ms;}
            if(Duration("firstChunkMs") is long first){counts.FirstChunks++;counts.FirstChunkTotalMs+=first;}
        }
        long? Duration(string key)=>fields.GetValueOrDefault(key) is JsonElement {ValueKind:JsonValueKind.Number} n &&
            n.TryGetInt64(out var ms) && ms>=0 ? ms : null;
    }

    public byte[] Snapshot(DateTimeOffset ended)
    {
        lock(totals)
            return JsonSerializer.SerializeToUtf8Bytes(new{
                version=typeof(DiagnosticLog).Assembly.GetName().Version?.ToString(),started,ended,
                results=totals.Select(pair=>new{zone=pair.Key.Zone,result=pair.Key.Result,counts=pair.Value})
            },new JsonSerializerOptions{WriteIndented=true});
    }
}

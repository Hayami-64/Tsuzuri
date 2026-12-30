using System.Text.Json;
using LingoLayer;

if (args.Length != 1) return 2;
var frames = JsonSerializer.Deserialize<Frame[]>(File.ReadAllText(args[0]))!;
// A subtitle or menu need not have a speaker. Normalize omitted JSON fields at the boundary.
foreach (var frame in frames)
    for (int i = 0; i < frame.Lines.Length; i++)
        if (frame.Lines[i].Speaker is null) frame.Lines[i] = frame.Lines[i] with { Speaker = "" };
if (frames.Length == 0) return 2;
var scratch = Path.Combine(AppContext.BaseDirectory,Guid.NewGuid().ToString("N"));
try
{
    using var db = new TermStore(scratch,"replay");
    var session = new Session(db);
    foreach (var group in frames.GroupBy(f=>f.Group))
    {
        session.Reset();
        int count=0;
        foreach(var frame in group)
        {
            var requests = session.Begin(frame.Lines);
            if(requests.Length != frame.Replies.Count) return 1;
            foreach(var request in requests.Reverse())
            {
                var line = request.SafeLine;
                if (!frame.Replies.TryGetValue(line.Id,out var reply) ||
                    session.Accept(request.Epoch,line.Id,line.Revision,reply)==null) return 1;
                count++;
            }
            if (!session.Visible.OrderBy(k=>k.Key).SequenceEqual(frame.Visible.OrderBy(k=>k.Key))) return 1;
        }
        Console.WriteLine($"{group.Key} PASS: {group.Count()} frames, {count} simulated requests");
    }
    return 0;
}
finally
{
    if (Directory.Exists(scratch)) Directory.Delete(scratch,true);
}
record Frame(string Group,Line[] Lines,Dictionary<string,string> Replies,Dictionary<string,string> Visible);

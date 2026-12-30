using Microsoft.Data.Sqlite;

namespace LingoLayer;

public sealed class TermStore : IDisposable
{
    // '*' cannot be a Windows process name. No migration of per-game rows is needed.
    public const string GlobalScope = "*";
    readonly SqliteConnection db;
    readonly string game;

    public TermStore(string root, string game)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(game);
        this.game = game;
        var path = Directory.CreateDirectory(Path.Combine(root,"data"));
        db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = Path.Combine(path.FullName,"terms.db"), Pooling = false
        }.ToString());
        try
        {
            db.Open();
            using var init = Command("""
                CREATE TABLE IF NOT EXISTS versions(game TEXT PRIMARY KEY, n INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS terms(game TEXT, speaker TEXT, source TEXT, target TEXT NOT NULL,
                  PRIMARY KEY(game,speaker,source));
                CREATE TABLE IF NOT EXISTS templates(game TEXT, key TEXT, value TEXT NOT NULL,
                  PRIMARY KEY(game,key));
                INSERT OR IGNORE INTO versions VALUES($game,0);
                """);
            init.ExecuteNonQuery();
        }
        catch { db.Dispose(); throw; }
    }

    SqliteCommand Command(string sql, params (string key,string value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$game",game);
        foreach(var (key,value) in args) cmd.Parameters.AddWithValue(key,value);
        return cmd;
    }

    public long Version
    {
        get
        {
            using var cmd = Command("SELECT n FROM versions WHERE game=$game");
            return (long)cmd.ExecuteScalar()!;
        }
    }

    // Editing and exporting never include inherited terms.
    public GlossaryEntry[] ListTerms()
    {
        using var cmd = Command("""
            SELECT source,target,speaker FROM terms WHERE game=$game ORDER BY source,speaker
            """);
        using var reader = cmd.ExecuteReader();
        var rows = new List<GlossaryEntry>();
        while (reader.Read()) rows.Add(new(reader.GetString(0),reader.GetString(1),reader.GetString(2)));
        return rows.ToArray();
    }

    public void Confirm(string speaker, string source, string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        Merge([new(source,target,speaker)]);
    }

    public int Merge(IEnumerable<GlossaryEntry> entries, long? expectedVersion = null) =>
        Write(GlossaryEntry.Validate(entries),null,expectedVersion);

    // Replace a single row (including its key), or delete it. A rename must not overwrite a neighbour.
    public void Edit(GlossaryEntry original, GlossaryEntry? replacement, long expectedVersion) =>
        Write(replacement == null ? [] : GlossaryEntry.Validate([replacement]),original,expectedVersion);

    int Write(GlossaryEntry[] rows, GlossaryEntry? original, long? expectedVersion)
    {
        using var tx = db.BeginTransaction();
        const string stale = "术语库已更新，请刷新后重试。";
        if (expectedVersion != null)
        {
            using var check = Command("SELECT n FROM versions WHERE game=$game");
            check.Transaction = tx;
            if ((long)check.ExecuteScalar()! != expectedVersion) throw new InvalidOperationException(stale);
        }
        if (original != null)
        {
            if (rows.Length == 1 && original == rows[0]) return 0;
            using var delete = Command("""
                DELETE FROM terms WHERE game=$game AND speaker=$speaker AND source=$source AND target=$target
                """, ("$speaker",original.Speaker),("$source",original.Source),("$target",original.Target));
            delete.Transaction = tx;
            if (delete.ExecuteNonQuery() != 1) throw new InvalidOperationException(stale);
        }
        using var insert = Command(original == null ? """
            INSERT OR REPLACE INTO terms(game,speaker,source,target)
            SELECT $game,$speaker,$source,$target WHERE NOT EXISTS (
              SELECT 1 FROM terms WHERE game=$game AND speaker=$speaker AND source=$source AND target=$target)
            """ : "INSERT OR IGNORE INTO terms(game,speaker,source,target) VALUES($game,$speaker,$source,$target)");
        insert.Transaction = tx;
        var speaker = insert.Parameters.Add("$speaker",SqliteType.Text);
        var source = insert.Parameters.Add("$source",SqliteType.Text);
        var target = insert.Parameters.Add("$target",SqliteType.Text);
        int changed = 0;
        foreach (var row in rows)
        {
            speaker.Value = row.Speaker;
            source.Value = row.Source;
            target.Value = row.Target;
            if (insert.ExecuteNonQuery() == 1) changed++;
            else if (original != null) throw new InvalidOperationException("已有相同原文和说话人，请编辑已有条目。");
        }
        if (original != null || changed > 0)
        {
            using var invalidate = Command(game == GlobalScope
                ? "UPDATE versions SET n=n+1; DELETE FROM templates;"
                : "UPDATE versions SET n=n+1 WHERE game=$game; DELETE FROM templates WHERE game=$game;");
            invalidate.Transaction = tx;
            invalidate.ExecuteNonQuery();
        }
        tx.Commit();
        return changed;
    }

    public string? Lookup(string speaker,string source) =>
        Candidates(speaker,source,true).FirstOrDefault()?.Target;

    public string[] Matches(string speaker, string text)
    {
        // The digits inside a protected marker are not part of the user's text.
        if (text.Contains('⟦')) text = System.Text.RegularExpressions.Regex.Replace(text,@"⟦[0-9]+⟧","⟦⟧");
        return Candidates(speaker,text,false).DistinctBy(t=>t.Source)
            .Select(t=>$"{t.Source}={t.Target}").ToArray();
    }

    IEnumerable<GlossaryEntry> Candidates(string speaker,string text,bool exact)
    {
        string match = exact ? "source=$text" : "instr($text,source)>0";
        using var cmd = Command($"""
            SELECT source,target,speaker FROM terms WHERE game IN ($game,$global) AND speaker IN ('',$speaker)
            AND {match} ORDER BY length(source) DESC, game=$game DESC, speaker=$speaker DESC, source
            """,("$global",GlobalScope),("$speaker",speaker),("$text",text));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var entry = new GlossaryEntry(reader.GetString(0),reader.GetString(1),reader.GetString(2));
            if (entry.Valid) yield return entry;
        }
    }

    public string? Get(string key)
    {
        using var cmd = Command("SELECT value FROM templates WHERE game=$game AND key=$key",("$key",key));
        return cmd.ExecuteScalar() as string;
    }

    public static bool IsFixed(string kind) => kind is "menu" or "button" or "skill" or "equipment";
    public bool Put(Line line,string key,string value)
    {
        if (!IsFixed(line.Kind)) return false;
        using var cmd = Command("INSERT OR REPLACE INTO templates VALUES($game,$key,$value)",
            ("$key",key),("$value",value));
        return cmd.ExecuteNonQuery() == 1;
    }

    public void Dispose() => db.Dispose();
}

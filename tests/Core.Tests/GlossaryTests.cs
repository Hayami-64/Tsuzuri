using LingoLayer;
using Microsoft.Data.Sqlite;

public sealed class GlossaryTests : IDisposable
{
    readonly DirectoryInfo temp=Directory.CreateTempSubdirectory("glossary-");
    TermStore Open(string game="A") => new(temp.FullName,game);
    public void Dispose() => temp.Delete(true);

    [Fact] public void LocalWinsThenSpeakerAndIdentitySurvives()
    {
        using var global=Open(TermStore.GlobalScope);
        global.Merge([new("Star","星"),new("Star","明星","Rin"),new("Star Light","星光")]);
        using var game=Open();
        using var desktop=Open("desktop-screen");
        using var other=Open("B");
        game.Merge([new("Star","星辰"),new("Star","Star","Yuki")]);
        desktop.Confirm("","Star","桌面");
        Assert.Equal("星辰",game.Lookup("Rin","Star"));
        Assert.Equal("桌面",desktop.Lookup("Yuki","Star"));
        Assert.Equal("明星",other.Lookup("Rin","Star"));
        Assert.Equal("星",other.Lookup("Yuki","Star"));
        Assert.Empty(other.ListTerms());
        Assert.Equal(new[]{"Star Light=星光","Star=Star"},game.Matches("Yuki","Star Light"));
        Assert.Equal(new[]{"Star Light=星光","Star=明星"},other.Matches("Rin","Star Light"));
    }

    [Fact] public void MergeBumpsOnceAndGlobalInvalidatesEveryCacheAndInFlightRequest()
    {
        using var a=Open();
        using var b=Open("B");
        using var global=Open(TermStore.GlobalScope);
        var line=new Line("a",1,"ui","menu","","Load");
        a.Put(line,"k","读取"); b.Put(line,"k","读取");
        GlossaryEntry[] rows=[new("Load","读档"),new("Save","存档")];
        Assert.Equal(2,a.Merge(rows));
        Assert.Equal(0,a.Merge(rows));
        Assert.Equal(1L,a.Version);
        Assert.Equal(0L,b.Version);
        Assert.Null(a.Get("k"));
        Assert.Equal("读取",b.Get("k"));
        var session=new Session(b);
        var request=Assert.Single(session.Begin([line]));
        global.Merge(rows);
        Assert.Equal(2L,a.Version);
        Assert.Equal(1L,b.Version);
        Assert.Null(b.Get("k"));
        Assert.Null(session.Accept(request.Epoch,"a",1,"读取"));
        Assert.Equal("Load=读档",Assert.Single(Assert.Single(session.Begin([line])).Terms));
        Assert.Empty(Assert.Single(new Session(b,"en").Begin([line])).Terms);
    }

    [Fact] public void RenameConflictRollsBackAndStaleConfirmationCannotWrite()
    {
        using var db=Open();
        var a=new GlossaryEntry("A","甲");
        var b=new GlossaryEntry("B","乙");
        db.Merge([a,b]);
        long version=db.Version;
        Assert.Throws<InvalidOperationException>(()=>db.Edit(a,b,version));
        Assert.Equal(new[]{a,b},db.ListTerms());
        Assert.Equal(version,db.Version);
        var renamed=new GlossaryEntry("C","丙","Rin");
        db.Edit(a,renamed,version);
        Assert.Null(db.Lookup("","A"));
        Assert.Equal("丙",db.Lookup("Rin","C"));
        Assert.Throws<InvalidOperationException>(()=>db.Merge([a],version));
        db.Edit(renamed,null,db.Version);
        Assert.Equal(b,Assert.Single(db.ListTerms()));
        Assert.Equal(version+2,db.Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("x\ny")]
    [InlineData("⟦0⟧")]
    [InlineData("x\u202ey")]
    [InlineData("a=b")]
    [InlineData("\0")]
    public void InvalidBatchDoesNotPartiallyWrite(string bad)
    {
        using var db=Open();
        Assert.Throws<InvalidDataException>(()=>db.Merge([new("A","甲"),new("B",bad)]));
        Assert.Throws<InvalidDataException>(()=>db.Merge([new("A","甲"),new("A","乙")]));
        Assert.Empty(db.ListTerms());
        Assert.Equal(0L,db.Version);
    }

    [Fact] public void ReadsOldSchemaAndNeverMatchesMarkerIndices()
    {
        var data=temp.CreateSubdirectory("data");
        using (var db=new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource=Path.Combine(data.FullName,"terms.db"),Pooling=false }.ToString()))
        {
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="""
                CREATE TABLE versions(game TEXT PRIMARY KEY, n INTEGER NOT NULL);
                CREATE TABLE terms(game TEXT,speaker TEXT,source TEXT,target TEXT NOT NULL,PRIMARY KEY(game,speaker,source));
                INSERT INTO versions VALUES('A',7);
                INSERT INTO terms VALUES('A','','Lake','湖'),('A','','0','零'),('A','','⟦0⟧','不可用');
                """;
            cmd.ExecuteNonQuery();
        }
        using var old=Open();
        Assert.Equal(7L,old.Version);
        Assert.Equal("Lake=湖",Assert.Single(old.Matches("","Lake ⟦0⟧")));
        old.Confirm("","Lake","湖畔");
        Assert.Equal(8L,old.Version);
    }

    [Theory]
    [InlineData("terms.csv")]
    [InlineData("terms.json")]
    public void RoundTrip(string name)
    {
        var path=Path.Combine(temp.FullName,name);
        GlossaryEntry[] rows=[new("A,\"B\"","甲，乙","Rin"),new("C","C")];
        GlossaryFile.Write(path,rows);
        Assert.Equal(rows,GlossaryFile.Read(path));
    }

    [Fact] public void MalformedAndCrossScopeFilesRejectedAndExportFailurePreservesFile()
    {
        string csv=Path.Combine(temp.FullName,"demo.csv"),json=Path.Combine(temp.FullName,"demo.json");
        const string broken="source,target\r\nA,\"missing quote";
        File.WriteAllText(csv,broken);
        Assert.Throws<InvalidDataException>(()=>GlossaryFile.Read(csv));
        Assert.Throws<InvalidDataException>(()=>GlossaryFile.Write(csv,[new("+SUM(1)","甲")]));
        Assert.Equal(broken,File.ReadAllText(csv));
        File.WriteAllText(json,"""[{"source":"A","target":"甲","game":"*"}]""");
        Assert.Throws<InvalidDataException>(()=>GlossaryFile.Read(json));
        File.WriteAllText(json,"""[{"source":"A","target":"甲"}]""");
        Assert.Equal(new GlossaryEntry("A","甲"),Assert.Single(GlossaryFile.Read(json)));
    }
}

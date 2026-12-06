namespace Hlechyky.Tests.Platform;

/// <summary>
/// «🎲 Рандом» черги радіо: наступну пісню вибирає жереб. Кидаємо його раз на трек і лише тоді, коли в liquidsoap
/// ще нічого не пішло; голосові (присвята, реклама) їдуть разом із треком, що стоїть одразу за ними.
/// </summary>
public class RadioShuffleTests
{
    static QueueItem Song(string id, ItemStatus status = ItemStatus.Ready) =>
        new() { ItemId = id, Track = new TrackInfo("yt-" + id, id, "гурт", 180, null, "", null), RequestedBy = "хтось", Status = status };

    static QueueItem Voice(string id) =>
        new() { ItemId = id, Track = new TrackInfo(VoiceService.Prefix + id, id, "голос", 10, null, "", null), RequestedBy = "хтось", Status = ItemStatus.Ready };

    static string Ids(List<QueueItem> q) => string.Join(",", q.Select(x => x.ItemId));

    [Fact]
    public void Жереб_ставить_обраний_трек_на_голову_і_більше_не_перекидає()
    {
        var q = new List<QueueItem> { Song("a"), Song("b"), Song("c"), Song("d") };
        string? pick = null;
        RadioEngine.ShuffleHead(q, ref pick, new Random(7));
        Assert.Equal(pick, q[0].ItemId);
        var order = Ids(q);
        for (var i = 0; i < 20; i++) Assert.False(RadioEngine.ShuffleHead(q, ref pick, new Random(i)));
        Assert.Equal(order, Ids(q));
    }

    [Fact]
    public void Жереб_рано_чи_пізно_вибирає_кожен_трек()
    {
        var seen = new HashSet<string>();
        var rng = new Random(1);
        for (var i = 0; i < 200; i++)
        {
            var q = new List<QueueItem> { Song("a"), Song("b"), Song("c"), Song("d") };
            string? pick = null;
            RadioEngine.ShuffleHead(q, ref pick, rng);
            seen.Add(q[0].ItemId);
        }
        Assert.Equal(["a", "b", "c", "d"], seen.Order());
    }

    [Fact]
    public void Поки_наступний_уже_в_liquidsoap_жереб_не_кидаємо()
    {
        var q = new List<QueueItem> { Song("a", ItemStatus.Dispatched), Song("b"), Song("c") };
        string? pick = null;
        Assert.False(RadioEngine.ShuffleHead(q, ref pick, new Random(3)));
        Assert.Null(pick);
        Assert.Equal("a,b,c", Ids(q));
    }

    [Fact]
    public void Присвята_їде_на_голову_разом_зі_своїм_треком()
    {
        // присвята «v» стоїть перед «c»; жереб, що впав на «c», забирає обох
        for (var seed = 0; seed < 50; seed++)
        {
            var q = new List<QueueItem> { Song("a"), Song("b"), Voice("v"), Song("c") };
            string? pick = null;
            RadioEngine.ShuffleHead(q, ref pick, new Random(seed));
            if (pick != "c") continue;
            Assert.Equal("v,c,a,b", Ids(q));
            return;
        }
        Assert.Fail("жереб жодного разу не впав на «c»");
    }

    [Fact]
    public void Голосове_на_голові_грає_першим_і_тримає_свій_трек()
    {
        var q = new List<QueueItem> { Voice("v"), Song("a"), Song("b"), Song("c") };
        string? pick = null;
        Assert.False(RadioEngine.ShuffleHead(q, ref pick, new Random(5)));
        Assert.Equal("a", pick);
        Assert.Equal("v,a,b,c", Ids(q));
        // голосове дограло — його трек на голові вже обраний, жереб не перекидає
        q.RemoveAt(0);
        Assert.False(RadioEngine.ShuffleHead(q, ref pick, new Random(6)));
        Assert.Equal("a,b,c", Ids(q));
    }

    [Fact]
    public void Невдалий_трек_жереб_не_вибирає()
    {
        for (var seed = 0; seed < 50; seed++)
        {
            var q = new List<QueueItem> { Song("a"), Song("x", ItemStatus.Failed), Song("b") };
            string? pick = null;
            RadioEngine.ShuffleHead(q, ref pick, new Random(seed));
            Assert.NotEqual("x", pick);
            Assert.NotEqual("x", q[0].ItemId);
        }
    }
}

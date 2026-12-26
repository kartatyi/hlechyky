using System.Text.Json;
using Hlechyky.Padel;
using Hlechyky.Tests.Support;

namespace Hlechyky.Tests.Padel;

/// <summary>
/// ⌚ Обмін годинника з сервером: кожна дія лягає раз, навіть якщо відповідь загубилась; без зв'язку черга доходить потім;
/// чужа зміна рахунку — питання людині, а не зайві очки; пульс по часу й пари раунду на зап'ясті.
/// </summary>
public sealed class PadelWatchSyncTests : IDisposable
{
    readonly PadelPlayTests.Rig _r = new();
    readonly PadelWatches _w;
    readonly PadelPulse _pulse;
    readonly string _key;

    public PadelWatchSyncTests()
    {
        _w = new PadelWatches(_r.Tmp.Db, _r.Players, _r.Clock);
        _pulse = new PadelPulse(_r.Tmp.Db, _r.Matches, _r.Clock);
        _r.Matches.Pulse = _pulse;
        var j = Body(_w.Pair());
        _key = j.GetProperty("key").GetString()!;
        Body(_w.Claim(U("Діма"), j.GetProperty("code").GetString()));
    }

    public void Dispose() => _r.Dispose();

    static JsonElement Body(PadelReply r)
    {
        Assert.True(r.Error is null, r.Error);
        return Views.Json(r.Body);
    }

    static string U(string nick) => PadelPlayTests.Rig.U(nick);

    string NewMatch(PadelRules? rules = null) =>
        Body(_r.Matches.Create(PadelPlayTests.Rig.Who("Діма"), new PadelMatchRequest(
            [[U("Діма"), U("Микола")], [U("Костя"), U("Андрій")]], rules ?? new PadelRules("points", Total: 16), null, null, null)))
        .GetProperty("match").GetProperty("id").GetString()!;

    JsonElement Sync(string? id = null, string? mark = null, string? ops = null, string? p = null, int pa = 0, string? h = null, string? t = null) =>
        Body(_w.Sync(_key, new PadelWatchSync(id, mark, ops, h, p, pa, t), _r.Matches, _pulse, _r.Tours));

    static string J(JsonElement sync) => sync.GetProperty("match").GetProperty("j").GetString()!;
    static string Score(JsonElement sync) =>
        sync.GetProperty("match").GetProperty("p")[0].GetString() + ":" + sync.GetProperty("match").GetProperty("p")[1].GetString();

    void Table(string id, int t) =>
        Body(_r.Matches.Act(id, new PadelWho(U("Костя"), "Костя", false), new PadelActRequest("point", t, null, null)));

    [Fact]
    public void Resent_actions_land_once_even_when_the_answer_was_lost()
    {
        var id = NewMatch();
        var j0 = J(Sync());
        var a = Sync(id, j0, "1p0@0 2p0@0 3p1@0");
        Assert.Equal(3, a.GetProperty("done").GetInt32());
        Assert.Equal("2:1", Score(a));
        // відповідь загубилась: годинник шле те саме від старого рахунку, ще й з новим очком
        var b = Sync(id, j0, "1p0@4 2p0@4 3p1@4 4p1@0");
        Assert.False(b.GetProperty("clash").GetBoolean());
        Assert.Equal(4, b.GetProperty("done").GetInt32());
        Assert.Equal("2:2", Score(b));
        Assert.Equal("2:2", Score(Sync(id, j0, "4p1@9")));
        // рестарт сервера цього не забуває
        _r.Reopen();
        Assert.Equal("2:2", Score(Sync(id, j0, "3p1@30 4p1@30")));
        Assert.Equal("2:1", Score(Sync(id, J(b), "5u@0")));
    }

    [Fact]
    public void Someone_elses_change_asks_instead_of_doubling()
    {
        var id = NewMatch();
        var j0 = J(Sync());
        Table(id, 0);
        var a = Sync(id, j0, "1p0@20");
        Assert.True(a.GetProperty("clash").GetBoolean());
        Assert.Equal(0, a.GetProperty("done").GetInt32());
        Assert.Equal("1:0", Score(a));
        // «Додати» — те саме від свіжого рахунку
        var b = Sync(id, J(a), "1p0@25");
        Assert.False(b.GetProperty("clash").GetBoolean());
        Assert.Equal("2:0", Score(b));
        // «Скільки?» і зміна подавача рахунку не міняють — питати нема про що
        Body(_r.Matches.Act(id, new PadelWho(U("Костя"), "Костя", false), new PadelActRequest("recap", null, null, null)));
        Body(_r.Matches.Act(id, new PadelWho(U("Костя"), "Костя", false), new PadelActRequest("undo", null, null, null)));
        Table(id, 0);
        Assert.False(Sync(id, J(b), "2p1@0").GetProperty("clash").GetBoolean());   // відкотили й повернули — рахунок той самий
    }

    [Fact]
    public void Offline_queue_can_finish_the_match_and_an_extra_point_is_skipped()
    {
        var id = NewMatch(new PadelRules("points", Total: 4));
        var j0 = J(Sync());
        _r.Clock.Advance(120);
        var a = Sync(id, j0, "1p0@90 2p0@60 3p1@40 4p0@10 5p0@5");
        Assert.Equal(5, a.GetProperty("done").GetInt32());
        Assert.Equal("Матч уже скінчено", a.GetProperty("message").GetString());
        Assert.Equal("3:1", Score(a));
        Assert.True(a.GetProperty("match").GetProperty("over").GetBoolean());
        // «скасувати» після кінця — і матч знову живий; пропущене очко вдруге не лізе
        var b = Sync(id, J(a), "5p0@9 6u@0");
        Assert.Equal("2:1", Score(b));
        Assert.False(b.GetProperty("match").GetProperty("over").GetBoolean());
        // очки лежать на часі натиску, а не доставки
        var pts = Views.Json(_r.Matches.Stats(id)!).GetProperty("points").EnumerateArray().Select(x => x.GetProperty("s").GetInt32()).ToArray();
        Assert.Equal([0, 30, 50], pts);
    }

    [Fact]
    public void Watch_gets_raw_state_to_count_on_its_own()
    {
        var id = NewMatch(new PadelRules("match", "star", "3s", 4));
        for (var i = 0; i < 6; i++) Table(id, i % 2);
        var m = Sync().GetProperty("match");
        Assert.Equal("star", m.GetProperty("r").GetProperty("d").GetString());
        Assert.Equal(4, m.GetProperty("r").GetProperty("to").GetInt32());
        Assert.Equal(1, m.GetProperty("x").GetProperty("d").GetInt32());
        Assert.Equal(3, m.GetProperty("x").GetProperty("p")[0].GetInt32());
        Assert.Equal(2, m.GetProperty("u").GetProperty("p")[1].GetInt32());
        Assert.Equal("A0", m.GetProperty("x").GetProperty("o")[0].GetString());
    }

    [Theory]
    [InlineData("1p0@0 1p0@0 2p1@3", 2)]
    [InlineData("3p0@0 2p1@0", 1)]
    [InlineData("p0@0 1x@0 -1p0@0 1p2@0 99999999999p0@0", 0)]
    [InlineData("7r@0 8u@0", 2)]
    [InlineData(null, 0)]
    public void Odd_queue_text_is_skipped(string? text, int n) => Assert.Equal(n, PadelWatches.Ops("w", "j", text).Count);

    [Fact]
    public void Stale_recap_stays_silent()
    {
        var id = NewMatch();
        var j = J(Sync());
        var sent = _r.W.Matches.Count;
        Assert.Equal(1, Sync(id, j, "1r@60").GetProperty("done").GetInt32());
        Assert.Equal(sent, _r.W.Matches.Count);
        Assert.Equal(2, Sync(id, j, "1r@60 2r@1").GetProperty("done").GetInt32());
        Assert.Equal(sent + 1, _r.W.Matches.Count);
    }

    [Fact]
    public void Pulse_makes_a_line_for_the_match_and_the_evening()
    {
        var id = NewMatch();
        var j = J(Sync());
        Assert.Null(_pulse.Evening(U("Діма"), null));
        Sync(p: "100,0,104,300,110");                               // 0 і 300 — не пульс
        Sync(id, j, "1p0@0");
        _r.Clock.Advance(60);
        Sync(p: "120,130,140,150,160,170");
        Sync(p: "120,130,140,150,160,170");                         // те саме вдруге — не подвоїлось
        Sync(id, h: "зіпсоване,,,");
        Sync(id, h: id + ",145,170,33,60");
        var st = Views.Json(_r.Matches.Stats(id)!).GetProperty("hr")[0];
        var line = st.GetProperty("line").GetProperty("v").EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).ToArray();
        Assert.Equal(170, line[^1]);
        Assert.True(line.Length is >= 6 and <= 7, line.Length.ToString());

        var e = Views.Json(_pulse.Evening(U("Діма"), null)!);
        Assert.Equal(170, e.GetProperty("max").GetInt32());
        Assert.Equal(33, e.GetProperty("kcal").GetInt32());
        Assert.Equal(id, e.GetProperty("matches")[0].GetProperty("id").GetString());
        Assert.Equal("1:0", e.GetProperty("matches")[0].GetProperty("score").GetString());
        Assert.Equal(9, e.GetProperty("v").EnumerateArray().Count(x => x.ValueKind == JsonValueKind.Number));
        Assert.Null(_pulse.Evening(U("Костя"), null));              // чужого вечора не видно
        Assert.Equal(0, _pulse.Add(U("Діма"), [120], -1));
        Assert.Equal(0, _pulse.Add(U("Діма"), new int[PadelPulse.MaxBatch + 1], 0));
    }

    [Fact]
    public void Watch_shows_pairs_of_this_round_and_the_next_once()
    {
        Assert.Equal("", Sync().GetProperty("th").GetString());
        var made = Body(_r.Tours.Create(PadelPlayTests.Rig.Who("Діма"), new PadelTourRequest("americano", "Тест",
            [U("Діма"), U("Микола"), U("Костя"), U("Андрій"), U("Оля")], null, null, 1, JsonSerializer.SerializeToElement(16), null, 5, null, null)));
        Assert.NotEqual(JsonValueKind.Undefined, made.ValueKind);
        var a = Sync();
        var tour = a.GetProperty("tour");
        Assert.Equal(5, tour.GetProperty("of").GetInt32());
        var cur = tour.GetProperty("cur");
        Assert.Equal(1, cur.GetProperty("n").GetInt32());
        Assert.Single(cur.GetProperty("sit").EnumerateArray());
        var mine = cur.GetProperty("m")[0];
        Assert.Equal(cur.GetProperty("rest").GetBoolean(), mine.GetProperty("me").GetInt32() < 0);
        Assert.Equal(2, tour.GetProperty("nxt").GetProperty("n").GetInt32());
        // пари ті самі — вдруге не шлемо
        var b = Sync(t: a.GetProperty("th").GetString());
        Assert.Equal(JsonValueKind.Null, b.GetProperty("tour").ValueKind);
        Assert.Equal(a.GetProperty("th").GetString(), b.GetProperty("th").GetString());
    }

    [Fact]
    public void Unbound_watch_gets_nothing() =>
        Assert.Equal(401, _w.Sync("чужий", new PadelWatchSync(null, null, null, null, null, null), _r.Matches, _pulse, _r.Tours).Status);
}

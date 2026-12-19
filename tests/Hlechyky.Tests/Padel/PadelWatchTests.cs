using System.Text.Json;
using Hlechyky.Padel;
using Hlechyky.Tests.Support;

namespace Hlechyky.Tests.Padel;

/// <summary>
/// ⌚ Годинник на корті: прив'язка кодом, ключ у базі лише хешем, який матч бачить годинник, дії від імені власника
/// й пульс за матч. Матчі — та сама тимчасова база, що в <see cref="PadelPlayTests"/>.
/// </summary>
public sealed class PadelWatchTests : IDisposable
{
    readonly PadelPlayTests.Rig _r = new();
    PadelWatches _w;

    public PadelWatchTests() => _w = new PadelWatches(_r.Tmp.Db, _r.Players, _r.Clock);
    public void Dispose() => _r.Dispose();

    static JsonElement Body(PadelReply r)
    {
        Assert.True(r.Error is null, r.Error);
        return Views.Json(r.Body);
    }

    static string U(string nick) => PadelPlayTests.Rig.U(nick);

    (string Code, string Key) Pair()
    {
        var j = Body(_w.Pair());
        return (j.GetProperty("code").GetString()!, j.GetProperty("key").GetString()!);
    }

    string Bind(string nick)
    {
        var (code, key) = Pair();
        Body(_w.Claim(U(nick), code));
        return key;
    }

    string NewMatch(string[][]? teams = null, string by = "Влад") =>
        Body(_r.Matches.Create(PadelPlayTests.Rig.Who(by), new PadelMatchRequest(
            teams ?? [[U("Влад"), U("Микола")], [U("Smaug"), U("Андрій")]], null, null, null, null)))
        .GetProperty("match").GetProperty("id").GetString()!;

    JsonElement? Watch(string nick) => _r.Matches.WatchView(U(nick)) is { } v ? Views.Json(v) : null;

    [Fact]
    public void Code_binds_watch_to_account_and_key_is_stored_only_as_hash()
    {
        var (code, key) = Pair();
        Assert.Matches("^[0-9]{6}$", code);
        Assert.Equal("wait", Views.Json(_w.Me(key)).GetProperty("state").GetString());
        Assert.Null(_w.Who(key));

        Assert.Equal(403, _w.Claim(null, code).Status);
        Assert.Equal(404, _w.Claim(U("Оля"), "000000" == code ? "000001" : "000000").Status);
        var j = Body(_w.Claim(U("Влад"), code[..3] + " " + code[3..]));
        Assert.Equal("Влад", j.GetProperty("name").GetString());
        Assert.Equal(U("Влад"), _w.Who(key));
        Assert.Equal("ok", Views.Json(_w.Me(key)).GetProperty("state").GetString());
        Assert.Equal(404, _w.Claim(U("Оля"), code).Status);   // код одноразовий

        // рестарт сервера: годинник і далі свій, а в базі немає самого ключа
        _w = new PadelWatches(_r.Tmp.Db, _r.Players, _r.Clock);
        Assert.Equal(U("Влад"), _w.Who(key));
        var stored = _r.Tmp.Db.With(c =>
        {
            using var q = c.CreateCommand();
            q.CommandText = "SELECT hash FROM padel_watches";
            return (string)q.ExecuteScalar()!;
        });
        Assert.Equal(PadelWatches.Hash(key), stored);
        Assert.DoesNotContain(key, stored);
    }

    [Fact]
    public void Code_expires_and_wrong_codes_are_limited()
    {
        var (code, key) = Pair();
        _r.Clock.Advance(PadelWatches.CodeLife);
        Assert.Equal("gone", Views.Json(_w.Me(key)).GetProperty("state").GetString());
        Assert.Equal(404, _w.Claim(U("Влад"), code).Status);
        Assert.Equal("gone", Views.Json(_w.Me("чужий")).GetProperty("state").GetString());

        for (var i = 0; i < PadelWatches.MaxMisses; i++) Assert.Equal(404, _w.Claim(U("Оля"), "999999").Status);
        var (fresh, _) = Pair();
        Assert.Equal(429, _w.Claim(U("Оля"), fresh).Status);   // десять хибних — далі не перебирає
        _r.Clock.Advance(PadelWatches.CodeLife);
        var (later, _) = Pair();
        Body(_w.Claim(U("Оля"), later));
    }

    [Fact]
    public void Unlink_removes_only_own_watch()
    {
        var key = Bind("Влад");
        var id = Views.Json(_w.List(U("Влад"))[0]).GetProperty("id").GetString()!;
        Assert.Equal(404, _w.Unlink(U("Оля"), id).Status);
        Assert.Equal(U("Влад"), _w.Who(key));
        Body(_w.Unlink(U("Влад"), id));
        Assert.Null(_w.Who(key));
        Assert.Empty(_w.List(U("Влад")));
        _w = new PadelWatches(_r.Tmp.Db, _r.Players, _r.Clock);
        Assert.Null(_w.Who(key));
    }

    [Fact]
    public void Watch_sees_own_live_match_with_my_team_server_and_hint()
    {
        Assert.Null(Watch("Влад"));
        var id = NewMatch();
        var w = Watch("Smaug")!.Value;
        Assert.Equal(id, w.GetProperty("id").GetString());
        Assert.Equal(1, w.GetProperty("me").GetInt32());
        Assert.Equal("Влад", w.GetProperty("n")[0][0].GetString());
        Assert.Equal("0", w.GetProperty("p")[0].GetString());
        Assert.Equal(0, w.GetProperty("srv").GetInt32());
        Assert.False(w.GetProperty("over").GetBoolean());
        Assert.Equal(0, Watch("Влад")!.Value.GetProperty("me").GetInt32());
        Assert.Null(Watch("Оля"));

        // 5:0 і 40:0 — сет-бол перших
        var who = new PadelWho(U("Smaug"), "Smaug", false);
        for (var i = 0; i < 5 * 4 + 3; i++) Body(_r.Matches.Act(id, who, new PadelActRequest("point", 0, null, null)));
        w = Watch("Smaug")!.Value;
        Assert.Equal("40", w.GetProperty("p")[0].GetString());
        Assert.Equal(5, w.GetProperty("g")[0].GetInt32());
        Assert.False(string.IsNullOrEmpty(w.GetProperty("hint").GetString()));
        Assert.Equal(0, w.GetProperty("ht").GetInt32());
    }

    [Fact]
    public void Watch_prefers_match_i_play_then_one_i_control_and_shows_result_after_end()
    {
        // Оля створила матч чужих — вона керує, але не грає
        var other = NewMatch([[U("Таня"), U("Діма")], [U("Костя"), U("Ірина")]], by: "Оля");
        Assert.Equal(other, Watch("Оля")!.Value.GetProperty("id").GetString());
        Assert.Equal(-1, Watch("Оля")!.Value.GetProperty("me").GetInt32());

        _r.Clock.Advance(60);
        var mine = NewMatch([[U("Оля"), U("Сашко")], [U("Петро"), U("Іра")]], by: "Петро");
        Assert.Equal(mine, Watch("Оля")!.Value.GetProperty("id").GetString());

        // скінчився — ще 10 хвилин видно результат, далі — нічого (а чужий матч, яким керує, і далі живий)
        Body(_r.Matches.Act(mine, new PadelWho(U("Оля"), "Оля", false), new PadelActRequest("finish", null, null, null)));
        Assert.Equal(other, Watch("Оля")!.Value.GetProperty("id").GetString());
        Body(_r.Matches.Act(other, new PadelWho(U("Оля"), "Оля", false), new PadelActRequest("abandon", null, null, null)));
        var w = Watch("Оля")!.Value;
        Assert.Equal(mine, w.GetProperty("id").GetString());
        Assert.True(w.GetProperty("over").GetBoolean());
        _r.Clock.Advance(PadelMatches.WatchAfter);
        Assert.Null(Watch("Оля"));
    }

    [Fact]
    public void Heart_rate_is_kept_per_player_survives_restart_and_shows_in_stats()
    {
        var id = NewMatch();
        Assert.Equal(403, _r.Matches.Heart(id, U("Оля"), 120, 150, 100, 600).Status);
        Assert.Equal(400, _r.Matches.Heart(id, U("Влад"), 300, 310, null, 600).Status);
        Assert.Equal(400, _r.Matches.Heart(id, U("Влад"), 120, 110, null, 600).Status);
        Assert.Equal(404, _r.Matches.Heart("m999", U("Влад"), 120, 150, null, 600).Status);

        var sent = _r.W.Matches.Count;
        Body(_r.Matches.Heart(id, U("Влад"), 120, 150, 80, 600));
        Body(_r.Matches.Heart(id, U("Влад"), 131, 162, 210, 1800));   // новий замір замінює
        Body(_r.Matches.Heart(id, U("Smaug"), 140, 171, null, 1800));
        Assert.Equal(sent + 3, _r.W.Matches.Count);
        Assert.Equal(2, _r.W.Matches[^1].GetProperty("hr").GetInt32());

        _r.Reopen();
        var hr = Views.Json(_r.Matches.Stats(id)!).GetProperty("hr").EnumerateArray().ToList();
        Assert.Equal(2, hr.Count);
        Assert.Equal("Smaug", hr[0].GetProperty("name").GetString());
        Assert.Equal(1, hr[0].GetProperty("team").GetInt32());
        Assert.Equal(131, hr[1].GetProperty("avg").GetInt32());
        Assert.Equal(162, hr[1].GetProperty("max").GetInt32());
        Assert.Equal(210, hr[1].GetProperty("kcal").GetInt32());
    }
}

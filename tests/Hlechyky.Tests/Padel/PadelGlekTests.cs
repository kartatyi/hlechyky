using System.Text.Json;
using Hlechyky.Padel;
using Hlechyky.Tests.Support;

namespace Hlechyky.Tests.Padel;

/// <summary>
/// Глек на корті: що каже після очка (рахунок з боку подавача, гейм і сет з рахунком, по сетах, хто подає, підказки),
/// жарти (камбек, серії, брейк, бублик) і що вони озвучені наперед, «Скільки?», турнір (пари раунду, подавач по черзі,
/// перерва, хто веде, п'єдестал), пари першого раунду руками й «🎲 Інші пари».
/// </summary>
public sealed class PadelGlekTests : IDisposable
{
    static readonly PadelRules Def = new();
    static readonly PadelRules Free = new(Sets: "free");
    static readonly PadelRules Pts16 = new("points", Total: 16);
    static readonly string[] Order = ["A0", "B0", "A1", "B1"];

    static readonly PadelNames N = new(t => t == 0 ? "Влад і Микола" : "Smaug і Андрій", t => t == 0 ? "Влада і Миколи" : "Smaug і Андрія",
        s => s switch { "A0" => "Влад", "A1" => "Микола", "B0" => "Smaug", _ => "Андрій" });

    static List<string> J(string s) => [.. s.Select(c => c.ToString())];

    /// <summary>Що скаже Глек після останнього очка журналу.</summary>
    static List<PadelSay> After(PadelRules r, string journal, int seed = 1)
    {
        var j = J(journal);
        var before = PadelScore.Replay(r, Order, j.Take(j.Count - 1)).State;
        var after = PadelScore.Replay(r, Order, j);
        return PadelGlek.Point(r, before, after, j[^1][0] - '0', N, new Random(seed));
    }

    static List<(string, string)> Facts(List<PadelSay> x) => [.. x.Where(p => p.K != "joke").Select(p => (p.K, p.Text))];
    static PadelSay? Joke(List<PadelSay> x) => x.SingleOrDefault(p => p.K == "joke");
    static string Text(List<PadelSay> x) => Joke(x)!.Text;
    static string Rep(char c, int n) => new(c, n);

    // ============================================================ рахунок

    [Fact]
    public void Point_reads_from_server_side_and_names_who_serves_next()
    {
        Assert.Equal([("pt", "нуль — п’ятнадцять")], Facts(After(Def, "1")));
        Assert.Equal([("pt", "Рівно")], Facts(After(Def, "111000")));
        Assert.Equal([("pt", "Перевага: Smaug і Андрій"), ("hint", "Брейк-пойнт.")], Facts(After(Def, "1110001")));
        var love = After(Def, "1111");
        Assert.Equal([("game", "Гейм — Smaug і Андрій. Ведуть 1 — 0."), ("ends", "Зміна сторін."), ("srv", "Подає Smaug.")], Facts(love));
        Assert.StartsWith(N.Slot("A0") + ": нуль із чотирьох на подачі.", Text(love));   // подавач програв усі чотири
        Assert.StartsWith("Брейк!", Text(After(Def, "01111")));
        Assert.Equal(2, Joke(After(Def, "01111"))!.Lv);   // брейк — дрібниця, лише «На повну»
        Assert.Equal("Гейм — Smaug і Андрій. 2 — 1 на користь Влада і Миколи.", After(Def, "000000001111")[0].Text);
        Assert.Equal("Гейм — Влад і Микола. 1 — 1.", After(Def, "11110000")[0].Text);
        var golden = new PadelRules(Deuce: "golden");
        Assert.Equal([("pt", "Рівно"), ("hint", "Золоте очко.")], Facts(After(golden, "111000")));
        Assert.Equal([("pt", "Рівно"), ("hint", "Вирішальне очко.")], Facts(After(new PadelRules(Deuce: "star"), "111000" + "1010")));
    }

    [Fact]
    public void Sets_say_the_set_score_sets_tally_and_who_starts_the_new_set()
    {
        var s1 = After(Free, Rep('0', 24));
        Assert.Equal([("game", "Сет — Влад і Микола, 6 — 0."), ("srv", "Новий сет. Подає Микола.")], Facts(s1));
        Assert.Equal(1, Joke(s1)!.Lv);   // сет усуху
        Assert.Equal(("game", "Сет — Smaug і Андрій, 6 — 0. По сетах 1 — 1."), Facts(After(Free, Rep('0', 24) + Rep('1', 24)))[0]);
        Assert.Equal(("game", "Сет — Влад і Микола, 6 — 0. Ведуть по сетах 2 — 1."),
            Facts(After(Free, Rep('0', 24) + Rep('1', 24) + Rep('0', 24)))[0]);
        // 6:6 → тайбрейк; матч з одного сету — підсумок сетами з боку переможців
        var tb = Rep('0', 20) + Rep('1', 24) + "0000";
        Assert.Contains(("game", "Тайбрейк до семи!"), Facts(After(Def, tb)));
        Assert.Equal(("match", "Матч! Перемогли Влад і Микола: 7 — 6."), Facts(After(Def, tb + Rep('0', 7)))[0]);
    }

    [Fact]
    public void Points_mode_says_who_serves_every_four_points_last_rally_and_the_end()
    {
        Assert.Equal([("pt", "2 — 2"), ("srv", "Подає Smaug.")], Facts(After(Pts16, "0101")));
        var last = After(Pts16, Rep('0', 15));
        Assert.Equal([("pt", "0 — 15"), ("hint", "Останній розіграш.")], Facts(last));
        Assert.Equal(1, Joke(last)!.Lv);   // 15 поспіль
        var end = After(Pts16, Rep('0', 16));
        Assert.Equal([("match", "Кінець! 16 — 0. Перемогли Влад і Микола.")], Facts(end));
        Assert.Null(Joke(end));
        Assert.Equal("Кінець! Нічия, 8 — 8.", After(Pts16, string.Concat(Enumerable.Repeat("01", 8)))[0].Text);
    }

    // ============================================================ жарти

    [Fact]
    public void Comeback_and_streaks_get_jokes_of_the_right_level()
    {
        var journal = J(Rep('0', 12) + Rep('1', 12));
        Assert.Equal(3, PadelScore.Replay(Def, Order, journal).Flow.LevelFrom);
        var back = Joke(After(Def, Rep('0', 12) + Rep('1', 12)))!;
        Assert.Equal(1, back.Lv);
        Assert.Equal(0, PadelScore.Replay(Def, Order, J(Rep('0', 12) + Rep('1', 8))).Flow.LevelFrom);
        Assert.Equal(1, Joke(After(Pts16, "11" + Rep('0', 5)))!.Lv);
        // Третє й четверте поспіль Глек часом лишає «На повну» — щоб п'яте в «Коментатора» не втрапило в паузу
        foreach (var n in new[] { 3, 4 })
            Assert.Equal([1, 2], Enumerable.Range(1, 30).Select(seed => Joke(After(Pts16, "11" + Rep('0', n), seed))!.Lv).Distinct().Order());
        Assert.Null(Joke(After(Pts16, "1100")));
        // Той самий сід — той самий жарт: саме тому фразу наступного очка можна озвучити наперед
        Assert.Equal(After(Def, "000000001111", 42), After(Def, "000000001111", 42));
    }

    [Fact]
    public void Undo_and_recap()
    {
        var undo = PadelGlek.Undo(Def, PadelScore.Replay(Def, Order, J("01")).State, N, new Random(3));
        Assert.Equal("joke", undo[0].K);
        Assert.Equal(("pt", "п’ятнадцять — п’ятнадцять"), (undo[1].K, undo[1].Text));
        var m = PadelScore.Replay(Free, Order, J(Rep('0', 24) + "0000" + "01")).State;
        Assert.Equal("По сетах 1 — 0 на користь Влада і Миколи. У сеті 1 — 0 на користь Влада і Миколи. У геймі п’ятнадцять — п’ятнадцять. Подає Андрій.",
            Assert.Single(PadelGlek.Recap(Free, m, N)).Text);
        Assert.Equal("Матч! Перемогли Влад і Микола: 6 — 0.", PadelGlek.Recap(Def, PadelScore.Replay(Def, Order, J(Rep('0', 24))).State, N)[0].Text);
        var p = PadelScore.Replay(Pts16, Order, J("0010")).State;
        Assert.Equal("Влад і Микола — 3, Smaug і Андрій — 1. Подає Smaug.", PadelGlek.Recap(Pts16, p, N)[0].Text);
        Assert.Equal("ask", PadelGlek.Recap(Pts16, p, N)[0].K);
    }

    // ============================================================ живий матч

    readonly PadelPlayTests.Rig _r = new();
    public void Dispose() => _r.Dispose();

    static JsonElement Body(PadelReply r)
    {
        Assert.True(r.Error is null, r.Error);
        return Views.Json(r.Body);
    }

    static PadelWho Who(string nick) => PadelPlayTests.Rig.Who(nick);
    static string U(string nick) => PadelPlayTests.Rig.U(nick);
    static string[] Ps(int n) => [.. PadelPlayTests.Rig.Nicks.Take(n).Select(U)];

    static List<(string K, string Text, int Lv, string? V)> Parts(JsonElement m) =>
        [.. m.GetProperty("last").GetProperty("say").GetProperty("parts").EnumerateArray()
            .Select(x => (x.GetProperty("k").GetString()!, x.GetProperty("text").GetString()!, x.GetProperty("lv").GetInt32(), x.GetProperty("v").GetString()))];

    JsonElement Act(string id, string a, int? t = null) => Body(_r.Matches.Act(id, Who("Влад"), new PadelActRequest(a, t, null, null))).GetProperty("match");

    [Fact]
    public void Every_spoken_part_was_voiced_ahead_and_recap_answers()
    {
        string[][] teams = [[U("Влад"), U("Микола")], [U("Smaug"), U("Андрій")]];
        var m = Body(_r.Matches.Create(Who("Влад"), new PadelMatchRequest(teams, Free, "B1", null, null))).GetProperty("match");
        var id = m.GetProperty("id").GetString()!;
        var start = Parts(m);
        Assert.Equal(["match", "joke", "srv"], start.Select(p => p.K));   // посередині — ставка на сметану
        Assert.Equal("Нова гра! Влад і Микола проти Smaug і Андрія.", start[0].Text);
        Assert.Equal("Першим подає Андрій.", start[2].Text);
        var rnd = new Random(7);
        var jokes = 0;
        for (var i = 0; i < 160; i++)
        {
            var ahead = _r.V.WantedNow();
            m = Act(id, "point", rnd.Next(3) == 0 ? 1 : 0);
            foreach (var p in Parts(m)) Assert.Contains(PadelPlayTests.Voice.Key(p.V, p.Text), ahead);
            jokes += Parts(m).Count(p => p.K == "joke");
        }
        Assert.True(jokes > 3, $"жартів: {jokes}");
        var ask = Parts(Act(id, "recap"));
        Assert.Equal("ask", Assert.Single(ask).K);
        Assert.Contains("Подає", ask[0].Text);
        var undo = Parts(Act(id, "undo"));
        Assert.Equal("joke", undo[0].K);
    }

    // ============================================================ турнір

    JsonElement CreateTour(string format, string[] players, int courts, int rounds, string[][]? first = null, string by = "Влад") =>
        Body(_r.Tours.Create(Who(by), new PadelTourRequest(format, null, players, null, null, courts, JsonSerializer.SerializeToElement("16"), null,
            rounds, 2, null, first))).GetProperty("tournament");

    static List<string[][]> Rounds(JsonElement t) => [.. t.GetProperty("rounds").EnumerateArray().Select(r =>
        r.GetProperty("matches").EnumerateArray().Select(m => new[] { m.GetProperty("a"), m.GetProperty("b") }
            .Select(x => x.EnumerateArray().Select(y => y.GetString()!).ToArray()).ToArray()).SelectMany(x => x).ToArray())];

    static int PartnerRepeats(JsonElement t) => Rounds(t).SelectMany(r => r)
        .GroupBy(p => string.Join("|", p.Order(StringComparer.Ordinal))).Sum(g => g.Count() - 1);

    [Fact]
    public void Tour_match_glek_announces_round_rotates_first_server_rests_and_podium()
    {
        var ps = Ps(4);
        var t = CreateTour("americano", ps, 1, 3);
        var tid = t.GetProperty("id").GetString()!;
        var servers = new List<string>();
        for (var round = 1; round <= 3; round++)
        {
            var m = Body(_r.Tours.Live(tid, Who("Влад"), new(round, 1))).GetProperty("match");
            var id = m.GetProperty("id").GetString()!;
            var start = Parts(m);
            Assert.StartsWith($"Раунд {round}. ", start[0].Text);
            Assert.Equal("pairs", start[0].K);
            Assert.Equal("srv", start[^1].K);
            servers.Add(m.GetProperty("server").GetProperty("pid").GetString()!);
            for (var i = 0; i < 16; i++) m = Act(id, "point", i % 3 == 0 ? 1 : 0);
            // Турнір дописує своє (перерва, хто веде) окремою розсилкою того самого seq — відповідь дії її ще не має
            Assert.Equal(m.GetProperty("last").GetProperty("seq").GetInt32(), _r.W.MatchesNow()[^1].GetProperty("last").GetProperty("seq").GetInt32());
            m = Views.Json(_r.Matches.View(id)!);
            var end = Parts(m);
            Assert.Equal("match", end[0].K);
            if (round < 3)
            {
                Assert.Contains(end, p => p.K == "joke" && p.Lv == 1);
                Assert.Contains(end, p => p.K == "table" && p.Text.StartsWith($"Після раунду {round} попереду ", StringComparison.Ordinal));
            }
            else Assert.Contains(end, p => p.K == "match" && p.Text.StartsWith("Усі раунди зіграно! Попереду ", StringComparison.Ordinal));
        }
        Assert.Equal(3, servers.Distinct().Count());   // щоразу починає інший
    }

    [Fact]
    public void First_round_by_hand_keeps_the_rest_without_repeated_partners()
    {
        var p = Ps(8);
        string[][] first = [[p[0], p[1], p[2], p[3]], [p[4], p[5], p[6], p[7]]];
        var t = CreateTour("americano", p, 2, 7, first);
        Assert.Equal([p[0], p[1]], Rounds(t)[0][0]);
        Assert.Equal([p[6], p[7]], Rounds(t)[0][3]);
        Assert.Equal(0, PartnerRepeats(t));
        Assert.Equal("Кортів у раунді — 2", _r.Tours.Create(Who("Влад"), new PadelTourRequest("americano", null, p, null, null, 2, null, null, 7, 2, null,
            [first[0]])).Error);
        Assert.Equal("Хтось стоїть на двох місцях", _r.Tours.Create(Who("Влад"), new PadelTourRequest("americano", null, p, null, null, 2, null, null, 7, 2, null,
            [first[0], [p[0], p[5], p[6], p[7]]])).Error);
        Assert.Equal("Цей гравець не в турнірі", _r.Tours.Create(Who("Влад"), new PadelTourRequest("americano", null, p, null, null, 2, null, null, 7, 2, null,
            [first[0], [U("Петро"), p[5], p[6], p[7]]])).Error);
    }

    [Fact]
    public void Arrange_reshuffles_or_sets_pairs_of_a_round_not_yet_started()
    {
        var p = Ps(8);
        var t = CreateTour("americano", p, 2, 7);
        var tid = t.GetProperty("id").GetString()!;
        Assert.Equal(403, _r.Tours.Arrange(tid, Who("Микола"), new(1, null, true)).Status);
        var before = Rounds(t)[0];
        t = Body(_r.Tours.Arrange(tid, Who("Влад"), new(1, null, true))).GetProperty("tournament");
        Assert.NotEqual(before.Select(x => string.Join("|", x)), Rounds(t)[0].Select(x => string.Join("|", x)));
        Assert.Equal(0, PartnerRepeats(t));
        // Другий раунд руками — нові напарники для всіх; решта перескладається без повторів
        var r1 = Rounds(t)[0];
        string[][] second = [[r1[0][0], r1[1][0], r1[2][0], r1[3][0]], [r1[0][1], r1[1][1], r1[2][1], r1[3][1]]];
        t = Body(_r.Tours.Arrange(tid, Who("Влад"), new(2, second, null))).GetProperty("tournament");
        Assert.Equal([second[0][0], second[0][1]], Rounds(t)[1][0]);
        Assert.Equal(7, Rounds(t).Count);
        Assert.Equal(0, PartnerRepeats(t));
        Body(_r.Tours.Score(tid, Who("Влад"), new PadelScoreRequest(1, 1, 10, 6)));
        Assert.Equal("Цей раунд уже почали — пари не міняються", _r.Tours.Arrange(tid, Who("Влад"), new(1, null, true)).Error);

        var mx = CreateTour("mexicano", p, 2, 4);
        var mid = mx.GetProperty("id").GetString()!;
        Body(_r.Tours.Arrange(mid, Who("Влад"), new(1, [[p[0], p[1], p[2], p[3]], [p[4], p[5], p[6], p[7]]], null)));
        Body(_r.Tours.Score(mid, Who("Влад"), new PadelScoreRequest(1, 1, 10, 6)));
        Body(_r.Tours.Score(mid, Who("Влад"), new PadelScoreRequest(1, 2, 9, 7)));
        Assert.Equal("Далі пари складає таблиця — руками лише перший раунд", _r.Tours.Arrange(mid, Who("Влад"), new(2, null, true)).Error);
    }
}

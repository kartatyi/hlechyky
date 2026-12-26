using System.Text.Json;
using Hlechyky.Padel;
using Hlechyky.Tests.Support;

namespace Hlechyky.Tests.Padel;

/// <summary>
/// Жарти Глека на корті: меми на рахунок, реакції на гру (серія ланцюжком, її кінець, подавач узяв чи програв усі
/// чотири), пам'ять вечора без повторів, ставка на сметану, тиша, пульс із годинника — і «Навчи Глека».
/// </summary>
public sealed class PadelJokesTests : IDisposable
{
    static readonly PadelRules Def = new();
    static readonly PadelRules Pts16 = new("points", Total: 16);
    static readonly PadelRules Pts32 = new("points", Total: 32);
    static readonly string[] Order = ["A0", "B0", "A1", "B1"];

    static readonly PadelNames N = new(t => t == 0 ? "Петро і Іра" : "Ірина і Сашко", t => t == 0 ? "Петра і Іри" : "Ірини і Сашка",
        s => s switch { "A0" => "Петро", "A1" => "Іра", "B0" => "Ірина", _ => "Сашко" });

    static List<PadelSay> After(PadelRules r, string journal, PadelEve? eve = null, int seed = 1)
    {
        List<string> j = [.. journal.Select(c => c.ToString())];
        var before = PadelScore.Replay(r, Order, j.Take(j.Count - 1)).State;
        return PadelGlek.Point(r, before, PadelScore.Replay(r, Order, j), j[^1][0] - '0', N, new Random(seed), eve);
    }

    static List<PadelSay> Jokes(List<PadelSay> x) => [.. x.Where(p => p.K == "joke")];
    static string? Joke(PadelRules r, string journal, PadelEve? eve = null, int seed = 1) => Jokes(After(r, journal, eve, seed)).SingleOrDefault()?.Text;
    static string Rep(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

    // ============================================================ меми на рахунок

    [Fact]
    public void Score_memes_follow_the_number_and_the_loud_three_never_wait()
    {
        var six = Rep("01", 6);
        var seven = Assert.Single(Jokes(After(Pts16, six + "1")));
        Assert.Equal(("Сікс севен!", "s", 1, true), (seven.Text, seven.V, seven.Lv, seven.Must));
        Assert.Equal("Сікс севен!", Joke(Pts16, six + "0"));
        Assert.Equal("Ооу маай!", Joke(Pts16, six + "111"));
        Assert.Equal("Дев’ять чи десять — не чує баба!", Joke(Pts16, Rep("01", 5) + "00000"));
        // Десяте скінчило матч — баба не чує й тут
        var end = After(Pts16, six + "0000");
        Assert.Equal(["Кінець! 10 — 6. Перемогли Петро і Іра.", "Дев’ять чи десять — не чує баба!"], end.Select(p => p.Text));
        // 0:5 і 3:3 — раз за вечір; мем іде одразу за рахунком
        Assert.Equal("Нуль-п’ять! Світлого чи темного?", Joke(Pts16, "11111"));
        var tru = After(Pts16, "010101");
        Assert.Equal(["3 — 3", "Та тру я, тру!"], tru.Select(p => p.Text));
        Assert.Equal(("w", false), (tru[1].V, tru[1].Must));
        var eve = new PadelEve();
        eve.Add(tru[1].Id!, 2, heard: false);
        Assert.Equal("Та тру я, тру!", Joke(Pts16, "010101", eve));   // промовчали через паузу — ще скажуть
        eve.Add(tru[1].Id!, 1, heard: true);
        Assert.Null(Joke(Pts16, "010101", eve));
        Assert.Equal("Сікс севен!", Joke(Pts16, six + "1", Heard(seven.Id!)));   // а ці — щоразу
    }

    static PadelEve Heard(params string[] ids)
    {
        var eve = new PadelEve();
        foreach (var id in ids) eve.Add(id, 0, true);
        return eve;
    }

    [Fact]
    public void Score_memes_hear_games_and_tiebreaks_but_not_fifteen_thirty()
    {
        Assert.Equal(["Гейм — Ірина і Сашко. 3 — 3.", "Та тру я, тру!"], After(Def, Rep("00001111", 3)).Take(2).Select(p => p.Text));
        Assert.DoesNotContain(After(Def, Rep("0", 12) + Rep("1", 12)), p => p.Text.Contains("тру"));   // з 0:3 — це вже камбек
        var tb = Rep("0", 20) + Rep("1", 24) + "0000";
        Assert.Equal("Сікс севен!", Joke(Def, tb + Rep("01", 6) + "1"));
        Assert.Equal(["Матч! Перемогли Петро і Іра: 7 — 6.", "Сікс севен!"], After(Def, tb + "0000000").Select(p => p.Text));
        Assert.DoesNotContain(After(Def, "001"), p => p.K == "joke");
    }

    [Fact]
    public void First_blood_belongs_to_the_first_point_of_the_evening()
    {
        Assert.Equal("Фьорст блад!", Joke(Pts16, "0", new PadelEve { First = true }));
        Assert.Null(Joke(Pts16, "0", new PadelEve { First = false }));
        Assert.Null(Joke(Pts16, "01", new PadelEve { First = true }));
    }

    // ============================================================ реакції на гру

    [Fact]
    public void Streak_keeps_its_own_chain()
    {
        string[] own = ["Третє поспіль. Бог трійцю любить.", "Четверте. А це вже нахабство.", "П’яте! Донт пуш зе хорсес!"];
        string[] dota = ["Тріпл кіл!", "Ультра кіл!", "Рампейдж!"];
        var seen = new HashSet<string>();
        for (var seed = 1; seed <= 20; seed++)
        {
            var eve = new PadelEve();
            PadelSay? last = null;
            var said = new List<string>();
            for (var n = 3; n <= 5; n++)
            {
                if (last is not null) { eve = new PadelEve { Prev = last.Id }; eve.Add(last.Id!, 0, true); }
                last = Assert.Single(Jokes(After(Pts32, "1" + Rep("0", n), eve, seed)));
                said.Add(last.Text);
            }
            Assert.True(said.SequenceEqual(own) || said.SequenceEqual(dota), string.Join(" / ", said));
            seen.Add(said[0]);
        }
        Assert.Equal(2, seen.Count);
        Assert.Equal("Шосте. Ірина і Сашко, ау! Вас хоч хтось бачив?", Joke(Pts32, "1" + Rep("0", 6)));
        Assert.Contains(Joke(Pts32, "11" + Rep("0", 7)), new[] { "Скотиняки!", "Ірина і Сашко, тисніть еф." });
        Assert.Null(Joke(Pts32, "1" + Rep("0", 8)));   // восьме й дев'яте — мовчки, десяте — вже про бабу
        Assert.Contains("15 очок", Joke(Pts32, "11" + Rep("0", 15)));
    }

    [Fact]
    public void Broken_streak_cheers_those_who_finally_scored()
    {
        for (var seed = 1; seed <= 12; seed++)
        {
            var j = Assert.Single(Jokes(After(Pts32, "1" + "00000" + "1", seed: seed)));
            Assert.Equal(("s", 1), (j.V, j.Lv));
            Assert.Contains(j.Text, new[] { "О! Живі! Ірина і Сашко, з поверненням.", "А шо, так можна було?!", "Пакращення вже сьогодні!", "Оце так поворот!" });
        }
        Assert.Null(Joke(Pts32, "1" + "0000" + "1"));   // чотири — ще не серія
    }

    [Fact]
    public void Server_who_took_all_four_or_none()
    {
        Assert.StartsWith("Петро: чотири з чотирьох на подачі.", Joke(Pts16, "0000"));
        Assert.StartsWith("Петро: нуль із чотирьох на подачі.", Joke(Pts16, "1111"));
        Assert.StartsWith("Ірина: нуль із чотирьох на подачі.", Joke(Pts16, "0101" + "0000"));
        Assert.StartsWith("Петро: чотири з чотирьох на подачі.", Joke(Def, "0000"));   // гейм усуху — теж чотири
        Assert.Null(Joke(Pts16, "0001"));
    }

    [Fact]
    public void Phrases_do_not_repeat_until_the_whole_list_is_used()
    {
        var eve = new PadelEve();
        var said = new List<string>();
        for (var k = 0; k < 4; k++)
        {
            var j = Assert.Single(Jokes(After(Pts32, "1000001", eve, seed: 5)));
            Assert.Equal(1, j.Lv);
            said.Add(j.Text);
            eve.Add(j.Id!, 0, true);
        }
        Assert.Equal(4, said.Distinct().Count());
        // Усе вже було, і щойно — тепер лише «На повну», починаючи з найдавнішого
        var again = Assert.Single(Jokes(After(Pts32, "1000001", eve, seed: 5)));
        Assert.Equal((said[0], 2), (again.Text, again.Lv));
    }

    // ============================================================ вечір

    readonly PadelPlayTests.Rig _r = new();
    public void Dispose() => _r.Dispose();

    static JsonElement Body(PadelReply r)
    {
        Assert.True(r.Error is null, r.Error);
        return Views.Json(r.Body);
    }

    static PadelWho Who(string nick, bool admin = false) => PadelPlayTests.Rig.Who(nick, admin);
    static string U(string nick) => PadelPlayTests.Rig.U(nick);

    string Open(PadelRules? rules = null, string[]? nicks = null)
    {
        nicks ??= ["Петро", "Іра", "Ірина", "Сашко"];
        string[][] teams = [[U(nicks[0]), U(nicks[1])], [U(nicks[2]), U(nicks[3])]];
        return Body(_r.Matches.Create(Who(nicks[0]), new PadelMatchRequest(teams, rules ?? Pts16, null, null, null)))
            .GetProperty("match").GetProperty("id").GetString()!;
    }

    void Act(string id, string a, int? t = null) => Body(_r.Matches.Act(id, Who("Петро", admin: true), new PadelActRequest(a, t, null, null)));
    void Play(string id, string points) { foreach (var c in points) Act(id, "point", c - '0'); }
    PadelMatchRec Rec(string id) => _r.Matches.All().Single(m => m.Key == id);
    List<PadelSay> Last(string id) => Rec(id).Last!.All;
    string[] Said(string id) => [.. Jokes(Last(id)).Select(p => p.Text)];

    /// <summary>Матч на 16, який команда <paramref name="w"/> виграє 11:5.</summary>
    string Win(string id, int w)
    {
        Play(id, Rep("01", 5) + Rep(w.ToString(), 6));
        return Assert.Single(Said(id));
    }

    [Fact]
    public void Sour_cream_bet_opens_the_match_and_the_evening_keeps_the_count()
    {
        var id = Open();
        var bet = Rec(id).Bet!.Value;
        var start = Last(id);
        Assert.Equal(["match", "joke", "srv"], start.Select(p => p.K));
        Assert.Contains(bet == 0 ? "Петро і Іра" : "Ірина і Сашко", start[1].Text);
        Assert.True(start[1].Must);
        Assert.Contains("Мінус один глек за вечір.", Win(id, 1 - bet));

        id = Open();
        Assert.Contains("Мінус два глеки за вечір.", Win(id, 1 - Rec(id).Bet!.Value));
        _r.Reopen();   // рестарт — рахунок сметани на місці
        id = Open();
        Assert.Contains("Ще мінус один глек, але я відіграюсь.", Win(id, Rec(id).Bet!.Value));
        id = Open();
        Assert.Contains("За вечір — по нулях.", Win(id, Rec(id).Bet!.Value));

        id = Open();
        Play(id, Rep("01", 8));
        Assert.StartsWith("Нічия. ", Assert.Single(Said(id)));

        // Скасований матч — ні ставки, ні пам'яті; наступного вечора — з нуля
        id = Open();
        Play(id, "0101");
        Act(id, "abandon");
        _r.Clock.Advance(TimeSpan.FromDays(1));
        id = Open();
        Assert.Contains("Плюс один глек за вечір.", Win(id, Rec(id).Bet!.Value));
    }

    [Fact]
    public void Evening_lasts_past_midnight_and_first_blood_is_once()
    {
        _r.Clock.UtcNow = new(2026, 12, 19, 21, 30, 0, TimeSpan.Zero);   // 23:30 за Києвом
        var id = Open();
        Play(id, "0");
        Assert.Equal(["Фьорст блад!"], Said(id));
        Act(id, "undo");
        Play(id, "0");
        Assert.Empty(Said(id));   // скасували й тицьнули знову — кров уже була
        Act(id, "finish");
        _r.Clock.Advance(TimeSpan.FromHours(1));
        _r.Reopen();
        id = Open();
        Play(id, "0");
        Assert.Empty(Said(id));
        Act(id, "finish");
        _r.Clock.Advance(TimeSpan.FromHours(12));
        id = Open();
        Play(id, "0");
        Assert.Equal(["Фьорст блад!"], Said(id));
    }

    [Fact]
    public void Pause_between_jokes_decides_what_counts_as_heard()
    {
        var id = Open(Pts32);
        Play(id, "1" + "0000");   // 1 — кров, 4 — третє поспіль, 5 — четверте
        var jokes = Rec(id).Jokes!.Where(j => j.N > 0).ToList();
        Assert.Equal([1, 4, 5], jokes.Select(j => j.N));
        Assert.True(jokes[0].H);
        Assert.False(jokes[2].H && jokes[1].H);   // двічі поспіль у «Коментатора» не жартують
        Act(id, "undo");
        Assert.All(Rec(id).Jokes!, j => Assert.True(j.N <= 4));
    }

    [Fact]
    public void Whole_evening_on_two_courts_is_voiced_ahead_and_varied()
    {
        var rnd = new Random(11);
        var bets = new List<string>();
        for (var round = 0; round < 5; round++)
        {
            string[] courts = [Open(), Open(null, ["Оля", "Таня", "Діма", "Костя"])];
            bets.AddRange(courts.Select(c => Jokes(Last(c)).Single().Id!));
            while (courts.Any(c => Rec(c).Status == "live"))
            {
                var id = courts[rnd.Next(2)];
                if (Rec(id).Status != "live") continue;
                var ahead = _r.V.WantedNow();
                Play(id, rnd.Next(100) < 62 ? "0" : "1");
                foreach (var p in Last(id)) Assert.Contains(PadelPlayTests.Voice.Key(p.V, p.Text), ahead);
            }
        }
        // Сім ставок у списку (і ще дві про останню сметану й дві про повну хату) — перші сім матчів різні
        Assert.Equal(7, bets.Take(7).Distinct().Count());
        var heard = _r.Matches.All().SelectMany(m => m.Jokes!).Where(j => j.H).ToList();
        Assert.True(heard.Count > 40, $"чути жартів: {heard.Count}");
    }

    // ============================================================ тиша й пульс

    [Fact]
    public void Silence_on_court_is_noticed_once()
    {
        var id = Open();
        var seq = Rec(id).Seq;
        _r.Clock.Advance(TimeSpan.FromMinutes(4));
        _r.Matches.Tick();
        Assert.Equal(3, Last(id).Count);   // ще не подавали — може, п'ють воду
        _r.Clock.Advance(TimeSpan.FromMinutes(1));
        _r.Matches.Tick();
        var hush = Last(id)[^1];
        Assert.Contains(hush.Text, new[] { "Скоро вже буде Паска. А ви ще не подали.", "Поснули, чи шо?", "Абонент поза зоною досяжності. Спробуйте пізніше." });
        Assert.Equal((seq, true), (Rec(id).Seq, hush.Must));   // той самий seq: очко з брелока, що летить, не пропаде
        Assert.Equal(seq, _r.W.MatchesNow()[^1].GetProperty("last").GetProperty("seq").GetInt32());

        Play(id, "0");
        _r.Clock.Advance(TimeSpan.FromSeconds(110));
        _r.Matches.Tick();
        var n = Last(id).Count;
        _r.Clock.Advance(TimeSpan.FromSeconds(15));
        _r.Matches.Tick();
        Assert.Equal(n + 1, Last(id).Count);
        Assert.NotEqual(hush.Text, Last(id)[^1].Text);
        _r.Clock.Advance(TimeSpan.FromMinutes(5));
        _r.Matches.Tick();
        Assert.Equal(n + 1, Last(id).Count);
    }

    [Fact]
    public void Racing_heart_from_the_watch_gets_a_word_once_a_match()
    {
        var id = Open(Pts32);
        Play(id, "01");
        void Beat(string nick, int bpm)
        {
            _r.Pulse.Add(U(nick), [bpm - 4, bpm, bpm - 2], 5);
            Assert.Null(_r.Matches.Heart(id, U(nick), 150, bpm, null, 60).Error);
        }
        Beat("Ірина", 168);
        Play(id, "1");
        Assert.Empty(Said(id));
        Beat("Ірина", 171);
        Beat("Іра", 176);
        Play(id, "0");
        Assert.StartsWith("Іра, пульс 176! ", Assert.Single(Said(id)));
        Assert.Equal("joke", Last(id)[^1].K);   // після «Подає …»: наперед пульс не озвучиш
        Play(id, "01");
        Assert.DoesNotContain(Said(id), x => x.Contains("пульс"));
        // Старий замір — уже не про зараз
        id = Open(Pts32);
        Beat("Іра", 180);
        _r.Clock.Advance(TimeSpan.FromMinutes(2));
        Play(id, "0");
        Assert.DoesNotContain(Said(id), x => x.Contains("пульс"));
    }

    [Fact]
    public void Racing_heart_waits_until_the_pause_is_over()
    {
        var id = Open(Pts32);
        Play(id, "1");   // «Фьорст блад!» щойно чули
        _r.Pulse.Add(U("Іра"), [176, 180, 178], 5);
        Assert.Null(_r.Matches.Heart(id, U("Іра"), 150, 180, null, 60).Error);
        Play(id, "0");
        Assert.Empty(Said(id));
        Play(id, "1");
        Assert.Empty(Said(id));
        Play(id, "0");
        Assert.StartsWith("Іра, пульс 180! ", Assert.Single(Said(id)));
        Play(id, "1");
        Assert.Empty(Said(id));
    }

    // ============================================================ «Навчи Глека»

    JsonElement Teach(string nick, string at, string text, string voice = "glek") =>
        Body(_r.Taught.Add(Who(nick), new PadelTeachRequest(at, voice, text, null))).GetProperty("phrase");

    List<JsonElement> Seen(string nick, bool admin = false) => [.. Views.Json(_r.Taught.List(Who(nick, admin))).GetProperty("list").EnumerateArray()];

    [Fact]
    public void Taught_phrase_waits_for_its_score_and_stays_a_secret_until_then()
    {
        var p = Teach("Оля", " 7 : 6 ", "Оце   так\nсюжет!");
        Assert.Equal(("6:7", "Оце так сюжет!"), (p.GetProperty("at").GetString(), p.GetProperty("text").GetString()));
        Assert.Contains("j|Оце так сюжет!", _r.V.WantedNow());
        Assert.Single(Seen("Оля"));
        Assert.Empty(Seen("Таня"));
        Assert.Single(Seen("Петро", admin: true));

        var id = Open();
        Play(id, Rep("01", 6) + "1");
        Assert.Equal(["Сікс севен!", "Оце так сюжет!"], Said(id));
        var say = Jokes(Last(id))[^1];
        Assert.Equal(("Оля", true, 1), (say.By, say.Must, say.Lv));
        Assert.Equal(1, Assert.Single(Seen("Таня")).GetProperty("heard").GetInt32());   // прозвучала — видно всім

        id = Open();
        Play(id, Rep("01", 6) + "0");
        Assert.Equal(["Сікс севен!"], Said(id));   // раз за вечір
        _r.Clock.Advance(TimeSpan.FromDays(1));
        _r.Reopen();
        id = Open();
        Play(id, Rep("01", 6) + "0");
        Assert.Contains("Оце так сюжет!", Said(id));
        Assert.Equal(2, Assert.Single(Seen("Таня")).GetProperty("heard").GetInt32());
    }

    [Fact]
    public void Taught_score_works_inside_a_game_too()
    {
        Teach("Оля", "0:40", "Сухенько!");
        Teach("Оля", "40:40", "Ще не вечір!");
        var id = Open(Def);
        Play(id, "00");
        Assert.DoesNotContain("Сухенько!", Said(id));
        Play(id, "0");
        Assert.Equal(["Сухенько!"], Said(id));
        Play(id, "11");
        Assert.DoesNotContain("Ще не вечір!", Said(id));
        Play(id, "1");
        Assert.Equal(["Ще не вечір!"], Said(id));
    }

    [Fact]
    public void Phrase_written_anew_is_not_the_one_already_heard()
    {
        var old = Teach("Оля", "0:1", "Ну всьо!").GetProperty("id").GetInt64();
        var id = Open();
        Play(id, "0");
        Assert.Contains("Ну всьо!", Said(id));
        Assert.Null(_r.Taught.Delete(Who("Оля"), old).Error);
        Assert.NotEqual(old, Teach("Оля", "0:1", "Ну все!").GetProperty("id").GetInt64());
        id = Open();
        Play(id, "0");
        Assert.Contains("Ну все!", Said(id));
    }

    [Fact]
    public void Points_that_waited_for_the_net_do_not_waste_jokes()
    {
        Teach("Таня", "2:1", "Оце так!");
        var id = Open();
        // Годинник був без зв'язку: очки дійшли за хвилину, пачкою
        (PadelWatchOp, PadelActRequest) Op(int n, int t, int ago) => (new("w1", n, n == 1 ? Rec(id).Mark : null, ago), new("point", t, null, null));
        Assert.Equal(3, _r.Matches.Sync(id, Who("Петро"), [Op(1, 0, 62), Op(2, 1, 45), Op(3, 0, 30)]).Done);
        Assert.Equal(["2 — 1"], Last(id).Select(p => p.Text));
        Assert.Equal(0, Assert.Single(Seen("Таня")).GetProperty("heard").GetInt32());
        // А це натиснули щойно — нагода знову є
        Act(id, "undo");
        Assert.Equal(4, _r.Matches.Sync(id, Who("Петро"), [(new("w1", 4, Rec(id).Mark, 1), new("point", 0, null, null))]).Done);
        Assert.Equal(["Оце так!"], Said(id));
        // Кінець матчу хоч і запізнився, а чим скінчилась ставка — почують
        Play(id, Rep("01", 6));
        Assert.Equal(5, _r.Matches.Sync(id, Who("Петро"), [(new("w1", 5, Rec(id).Mark, 300), new("point", 0, null, null))]).Done);
        Assert.Contains("за вечір", Said(id)[^1]);
        Assert.Equal("done", Rec(id).Status);
    }

    [Fact]
    public void Taught_events_replace_the_usual_words()
    {
        Teach("Оля", "start", "Ну шо, погнали!", "polina");
        Teach("Оля", "ace", "Подача від бога!");
        Teach("Оля", "undo", "Ой, та ладно!");
        Teach("Оля", "end", "По домівках!");
        var id = Open();
        Assert.Equal(["Ну шо, погнали!"], Said(id));
        Assert.Equal("w", Jokes(Last(id))[0].V);
        Assert.Null(Rec(id).Bet);   // своє слово на початку — без ставки
        Play(id, "0000");
        Assert.Equal(["Подача від бога!"], Said(id));
        Act(id, "undo");
        Assert.Equal(["Ой, та ладно!"], Said(id));
        Act(id, "finish");
        Assert.Equal(["По домівках!"], Said(id));
        // Другої такої самої нагоди за вечір — уже звичайні слова
        id = Open();
        Assert.NotNull(Rec(id).Bet);
        Assert.NotEqual(["Ну шо, погнали!"], Said(id));
    }

    [Fact]
    public async Task Own_recording_is_kept_and_played_as_is()
    {
        var mp3 = Enumerable.Range(0, 16000).Select(i => (byte)i).ToArray();   // 64 кбіт/с → 2 с
        _r.Taught.Convert = (raw, _) => Task.FromResult<byte[]?>(raw.Length > 5000 ? mp3 : null);
        async Task<PadelReply> Rec(string nick, int size) => await _r.Taught.Record(Who(nick), new MemoryStream(new byte[size]), default);
        Assert.Equal(403, (await _r.Taught.Record(new PadelWho(null, "гість", false), new MemoryStream(new byte[9000]), default)).Status);
        Assert.NotNull((await Rec("Оля", 100)).Error);
        Assert.NotNull((await Rec("Оля", 2000)).Error);
        Assert.Equal(413, (await Rec("Оля", PadelTaught.MaxUpload + 1)).Status);
        var r = Body(await Rec("Оля", 9000));
        var rec = r.GetProperty("rec").GetString()!;
        Assert.Equal(2, r.GetProperty("sec").GetDouble());
        Assert.Equal(mp3, _r.Taught.File(rec));

        Assert.NotNull(_r.Taught.Add(Who("Таня"), new PadelTeachRequest("rest", "own", null, rec)).Error);   // чужий запис
        Body(_r.Taught.Add(Who("Оля"), new PadelTeachRequest("5:5", "own", null, rec)));
        _r.Reopen();
        Assert.Equal(mp3, _r.Taught.File(rec));
        Assert.Null(_r.Taught.File("0123456789abcdef"));

        var id = Open();
        Play(id, Rep("01", 5));
        var say = Assert.Single(Jokes(Last(id)));
        Assert.Equal((TtsPadelVoice.Own, rec, "Оля"), (say.V, say.Rec, say.By));
        var part = Views.Json(_r.Matches.View(id)).GetProperty("last").GetProperty("say").GetProperty("parts")[1];
        Assert.Equal($"/api/padel/voice/{rec}.mp3", part.GetProperty("clip").GetString());
    }

    [Fact]
    public void Teaching_has_limits_and_only_the_author_or_admin_takes_it_back()
    {
        PadelReply Add(string? at, string? text, string voice = "glek", string nick = "Оля") => _r.Taught.Add(Who(nick), new PadelTeachRequest(at, voice, text, null));
        Assert.Equal(403, _r.Taught.Add(new PadelWho(null, "гість", false), new PadelTeachRequest("1:2", "glek", "Ой", null)).Status);
        Assert.NotNull(Add("0:0", "Ой").Error);
        Assert.NotNull(Add("колись", "Ой").Error);
        Assert.NotNull(Add("1:2", " … ").Error);
        Assert.NotNull(Add("1:2", new string('о', PadelTaught.MaxText + 1)).Error);
        Assert.NotNull(Add("1:2", "Ой", "baba").Error);
        Assert.NotNull(Add("1:2", "Ой", "own").Error);
        var id = Teach("Оля", "1:2", "Ой").GetProperty("id").GetInt64();
        Assert.Equal("Глек таке вже знає", Add("2:1", "ой").Error);
        Assert.Equal(404, _r.Taught.Delete(Who("Таня"), id).Status);
        Body(_r.Taught.Delete(Who("Оля"), id));
        id = Teach("Оля", "1:2", "Ой").GetProperty("id").GetInt64();
        Body(_r.Taught.Delete(Who("Петро", admin: true), id));
        for (var i = 0; i < PadelTaught.MaxPerPid; i++) Teach("Оля", "1:2", "Ой " + i);
        Assert.NotNull(Add("1:2", "Ще одна").Error);
        Assert.Null(Add("1:2", "Ще одна", nick: "Таня").Error);
    }

    [Fact]
    public void Preview_voices_text_but_not_endlessly()
    {
        PadelReply Try(string text, string voice = "polina") => _r.Taught.Preview(Who("Оля"), new PadelTeachRequest(null, voice, text, null));
        Assert.Equal(JsonValueKind.Null, Body(Try("Привіт")).GetProperty("clip").ValueKind);
        Assert.Contains("w|Привіт", _r.V.WantedNow());
        _r.V.Ready.Add("w|Привіт");
        Assert.StartsWith("/api/padel/voice/", Body(Try(" Привіт ")).GetProperty("clip").GetString());
        for (var i = 1; i < PadelTaught.MaxTries; i++) Body(Try("Проба " + i));
        Assert.Equal(429, Try("Ще одна").Status);
        Body(Try("Привіт"));   // те саме — скільки завгодно
        _r.Clock.Advance(TimeSpan.FromMinutes(11));
        Body(Try("Ще одна"));
    }
}

using Hlechyky.Games;
using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Hlechyky.Padel;

/// <summary>Хто прийшов із запитом: pid акаунта (null — гість сайту, лише дивиться), ім'я для «by», адмін.</summary>
public sealed record PadelWho(string? Pid, string Name, bool Admin)
{
    public static PadelWho Of(HttpContext c) => new(Hlechyky.Padel.Pid.Of(c), Auth.Nick(c), Auth.IsAdmin(c));
}

public sealed record PadelTourRef(string Id, int Round, int Court);

/// <summary>Пульс гравця за матч — з годинника (PadelWatch.cs).</summary>
public sealed record PadelHr(int Avg, int Max, int? Kcal, int Sec);

/// <summary>Докуди дійшов годинник у цьому матчі: N — номер його останньої дії, J — відбиток рахунку одразу після неї.</summary>
public sealed record PadelWatchMark(int N, string J);

/// <summary>
/// Дія з годинника: його короткий id, номер (росте, поки годинник живий), відбиток рахунку, від якого він рахував, і
/// скільки секунд тому натиснули — без зв'язку дія чекає на годиннику.
/// </summary>
public sealed record PadelWatchOp(string Watch, int N, string? Base, int Ago);

/// <summary>
/// Що зробила остання дія: події, напис, що сказав Глек, хто. Parts — частини оголошення (кліпи шукаємо при показі);
/// Say — одна фраза, як писали раніше (старі записи в базі).
/// </summary>
public sealed record PadelLast(int Seq, string[] Events, string Text, string? Say, string By, List<PadelSay>? Parts = null)
{
    [JsonIgnore] public List<PadelSay> All => Parts ?? (Say is null ? [] : [new("pt", Say)]);
}

/// <summary>Живий матч у базі: правила, команди, перший порядок подачі й журнал — стан з них переграється.</summary>
public sealed class PadelMatchRec
{
    public long Id { get; set; }
    public PadelRules Rules { get; set; } = new();
    public string[][] Teams { get; set; } = [];
    public string[] First { get; set; } = PadelScore.Slots;
    /// <summary>"0"/"1" — очко, "s:A1" — подавач, "f" — завершено вручну.</summary>
    public List<string> Journal { get; set; } = [];
    public string Status { get; set; } = "live";
    public string By { get; set; } = "";
    public string ByPid { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public DateTimeOffset? CourtUntil { get; set; }
    public PadelTourRef? Tour { get; set; }
    public string? Gathering { get; set; }
    public int Seq { get; set; }
    public PadelLast? Last { get; set; }
    public bool Clock10 { get; set; }
    public bool Clock0 { get; set; }
    public bool Chatted { get; set; }
    public string? EndedBy { get; set; }
    /// <summary>Пульс із годинника: pid → середній, найвищий, калорії, секунд виміру (старі матчі — null).</summary>
    public Dictionary<string, PadelHr>? Hr { get; set; }
    /// <summary>Коли ліг кожен запис журналу, unix-секунди (для графіка пульсу); старі матчі — null.</summary>
    public List<long>? At { get; set; }
    /// <summary>Годинник → докуди він дійшов: повторно надіслана дія не ляже двічі.</summary>
    public Dictionary<string, PadelWatchMark>? Ops { get; set; }
    /// <summary>На яку команду Глек поставив глек сметани; null — не ставив (старі матчі).</summary>
    public int? Bet { get; set; }
    /// <summary>Жарти, що вже звучали в цьому матчі, — щоб за вечір не повторюватись (старі матчі — null).</summary>
    public List<PadelJoked>? Jokes { get; set; }
    /// <summary>На якому seq Глек уже озвався до тиші на корті.</summary>
    public int? Hush { get; set; }

    [JsonIgnore] public PadelReplay R { get; set; } = null!;
    /// <summary>Хто зараз чекає кліпів останньої фрази: новий чекач гасить старого.</summary>
    [JsonIgnore] public int ClipWait { get; set; }
    [JsonIgnore] public string Key => "m" + Id;

    public void Replay() => R = PadelScore.Replay(Rules, First, Journal);

    /// <summary>Дописати в журнал із часом. Матч, початий ще без часів, так і лишається без них.</summary>
    public void Note(string entry, DateTimeOffset at)
    {
        if (Journal.Count == 0) At = [];
        Journal.Add(entry);
        At?.Add(at.ToUnixTimeSeconds());
    }

    public void Unnote()
    {
        Journal.RemoveAt(Journal.Count - 1);
        if (At is { Count: > 0 }) At.RemoveAt(At.Count - 1);
    }

    /// <summary>Відбиток рахунку: лише очки й «завершено» — зміна подавача чи «Скільки?» його не міняють.</summary>
    [JsonIgnore] public string Mark => PadelScore.VoiceId("m" + Id + ":" + string.Concat(Journal.Where(e => e is "0" or "1" or "f")))[..8];

    /// <summary>Чи це вже гра, а не випадковий тиць: хоч гейм, або ≥8 очок.</summary>
    public bool Counts => R.State.Log.Count >= 8 || R.State.TotalGames > 0 || R.State.Sets.Count > 0;

    public string SlotPid(string slot) => Teams[PadelScore.TeamOf(slot)][slot[1] - '0'];

    /// <summary>Хто подав перше очко: перший у черзі, або кого поставили «s:» до першого очка.</summary>
    public string FirstServerPid()
    {
        var slot = First[0];
        foreach (var e in Journal)
        {
            if (e is "0" or "1") break;
            if (e.StartsWith("s:", StringComparison.Ordinal) && Array.IndexOf(PadelScore.Slots, e[2..]) >= 0) slot = e[2..];
        }
        return SlotPid(slot);
    }
}

/// <summary>Зв'язок із турнірами: хто організатор (права на матч) і «матч скінчився — запиши рахунок».</summary>
public interface IPadelTourLink
{
    string? Organizer(string tourId);
    void Scored(PadelMatchRec m, string by);
    void Dropped(PadelMatchRec m);
    /// <summary>«↶» після кінця: матч знову живий — корт турніру знову зайнятий ним (записаний рахунок лишається).</summary>
    void Reopened(PadelMatchRec m);
}

public sealed record PadelMatchRequest(string[][]? Teams, PadelRules? Rules, string? First, string? Gathering, DateTimeOffset? CourtUntil);
/// <summary>Seq — seq виду, який бачив клієнт: «очко» по застарілому виду (подвійний тиць, два телефони) не ляже двічі.</summary>
public sealed record PadelActRequest(string? A, int? T, string? Slot, DateTimeOffset? Until, int? Seq = null);

/// <summary>
/// Табло: живі матчі (контракт §2.3). Усе в пам'яті під одним замком, кожна дія одразу пишеться в базу (рядок —
/// JSON запису), тож рестарт нічого не губить. Розсилка, тур і балачки — уже після замка.
/// </summary>
public sealed class PadelMatches
{
    const string Schema = """
        CREATE TABLE IF NOT EXISTS padel_matches(
            id INTEGER PRIMARY KEY, status TEXT NOT NULL, tour_id TEXT, created_at TEXT NOT NULL, data TEXT NOT NULL);
        """;
    public static readonly TimeSpan Idle = TimeSpan.FromHours(6);

    readonly Db _db;
    readonly PadelPlayers _players;
    readonly IPadelWire _wire;
    readonly IPadelVoice _voice;
    readonly IPadelAgenda _agenda;
    readonly IClock _clock;
    readonly PadelPing _ping;
    readonly IOptionsMonitor<PadelOptions> _options;
    readonly IOptionsMonitor<SiteOptions> _site;
    readonly object _lock = new();
    readonly Dictionary<long, PadelMatchRec> _all = [];
    long _next = 1;

    public IPadelTourLink? Link { get; set; }
    /// <summary>Пульс із годинників по часу — для графіка в статистиці матчу.</summary>
    public PadelPulse? Pulse { get; set; }
    /// <summary>Чого навчили Глека на сторінці «Я».</summary>
    public PadelTaught? Taught { get; set; }

    public PadelMatches(Db db, PadelPlayers players, IPadelWire wire, IPadelVoice voice, IPadelAgenda agenda, IClock clock,
        PadelPing ping, IOptionsMonitor<PadelOptions> options, IOptionsMonitor<SiteOptions> site)
    {
        (_db, _players, _wire, _voice, _agenda, _clock, _ping, _options, _site) = (db, players, wire, voice, agenda, clock, ping, options, site);
        var rows = _db.With(c =>
        {
            using (var cmd = c.CreateCommand()) { cmd.CommandText = Schema; cmd.ExecuteNonQuery(); }
            using var q = c.CreateCommand();
            q.CommandText = "SELECT data FROM padel_matches ORDER BY id";
            using var r = q.ExecuteReader();
            var list = new List<string>();
            while (r.Read()) list.Add(r.GetString(0));
            return list;
        });
        foreach (var json in rows)
        {
            var m = PadelJson.Read<PadelMatchRec>(json);
            if (m is null) continue;
            m.Replay();
            _all[m.Id] = m;
            _next = Math.Max(_next, m.Id + 1);
        }
    }

    void Save(PadelMatchRec m) => _db.With(c =>
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO padel_matches(id, status, tour_id, created_at, data) VALUES($id, $s, $t, $at, $d)
            ON CONFLICT(id) DO UPDATE SET status = excluded.status, tour_id = excluded.tour_id, data = excluded.data
            """;
        cmd.Parameters.AddWithValue("$id", m.Id);
        cmd.Parameters.AddWithValue("$s", m.Status);
        cmd.Parameters.AddWithValue("$t", (object?)m.Tour?.Id ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$at", m.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$d", PadelJson.Write(m));
        return cmd.ExecuteNonQuery();
    });

    static long? ParseId(string id) =>
        id.StartsWith('m') && long.TryParse(id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    string Team(PadelMatchRec m, int t) => $"{_players.Name(m.Teams[t][0])} і {_players.Name(m.Teams[t][1])}";

    /// <summary>«Smaug і Андрія» — знахідний для акаунтів (як родовий у живих), гостей не відмінюємо.</summary>
    string TeamAcc(PadelMatchRec m, int t) =>
        string.Join(" і ", m.Teams[t].Select(p => Pid.IsUser(p) ? NickCases.Genitive(_players.Name(p)) : _players.Name(p)));

    // ------------------------------------------------------------------ створення

    public PadelReply Create(PadelWho who, PadelMatchRequest b)
    {
        if (who.Pid is null && !who.Admin) return PadelReply.No("Грати можуть лише акаунти — увійди на головній", 403);
        if (b.Teams is not { Length: 2 } teams || teams.Any(t => t is not { Length: 2 }))
            return PadelReply.No("Потрібні дві команди по двоє");
        var flat = teams.SelectMany(t => t).ToArray();
        if (flat.Any(p => !Pid.Valid(p) || !_players.Exists(p))) return PadelReply.No("Нема такого гравця");
        // За Canon: прив'язаний гість — це той самий акаунт (інакше рейтинг мовчки викине матч «сам проти себе»)
        if (flat.Select(_players.Canon).Distinct(StringComparer.Ordinal).Count() != 4) return PadelReply.No("Потрібні четверо різних гравців");
        var rules = PadelRules.From(b.Rules);
        if (rules.Problem() is { } bad) return PadelReply.No(bad);
        if (b.First is not null && Array.IndexOf(PadelScore.Slots, b.First) < 0) return PadelReply.No("Невідомий подавач");
        var gathering = string.IsNullOrWhiteSpace(b.Gathering) ? null : b.Gathering.Trim();
        var agenda = gathering is null ? null : _agenda.Find(gathering);
        if (gathering is not null && agenda is null) return PadelReply.No("Нема такого збору");
        if (b.CourtUntil is { } cu && UntilProblem(cu) is { } badUntil) return PadelReply.No(badUntil);
        var until = b.CourtUntil ?? agenda?.Until;
        var (_, view) = Open(who, [.. teams.Select(t => t.ToArray())], rules, b.First, gathering, until, null);
        return new(new { ok = true, match = view });
    }

    /// <summary>
    /// Живий матч турніру (mode points, total турніру або null для «на час»). <paramref name="first"/> — хто подає першим
    /// (слот), <paramref name="round"/> — «Раунд 3» для Глека, <paramref name="sit"/> — pid тих, хто відпочиває.
    /// </summary>
    public (string Key, object View) OpenForTour(PadelWho who, string[][] teams, int? total, PadelTourRef tour, string? first = null,
        string? round = null, IReadOnlyList<string>? sit = null) =>
        Open(who, teams, new PadelRules("points", Total: total), first, null, null, tour, round ?? $"Раунд {tour.Round}", sit);

    (string Key, object View) Open(PadelWho who, string[][] teams, PadelRules rules, string? first, string? gathering, DateTimeOffset? until,
        PadelTourRef? tour, string? round = null, IReadOnlyList<string>? sit = null)
    {
        object view;
        PadelMatchRec m;
        lock (_lock)
        {
            var now = _clock.UtcNow;
            m = new PadelMatchRec
            {
                Id = _next++, Rules = rules, Teams = teams, First = first is null ? PadelScore.Slots : PadelScore.Fresh(first).Order,
                By = who.Name, ByPid = who.Pid ?? "", CreatedAt = now, LastAt = now, CourtUntil = until, Tour = tour,
                Gathering = gathering, Seq = 1,
            };
            m.Replay();
            _all[m.Id] = m;
            var (eve, rnd) = (Eve(m), Rnd(m, 4));
            if (eve.Learned("start") is null) eve.Bet = m.Bet = rnd.Next(2);
            var start = PadelGlek.Start(m.R.State, Names(m), round, [.. (sit ?? []).Select(_players.Name)], rnd, eve);
            Remember(m, start);
            m.Last = new(1, ["start"], $"Нова гра: {Team(m, 0)} проти {Team(m, 1)}", null, who.Name, start);
            Save(m);
            view = View(m);
        }
        _wire.Match(view);
        _ping.Ping();
        _voice.Want(m.Last.All, urgent: true);
        WaitClip(m);
        WantNext(m);
        return (m.Key, view);
    }

    // ------------------------------------------------------------------ вечір Глека

    /// <summary>Вечір триває до п'ятої ранку: матч після опівночі — ще той самий вечір.</summary>
    static string Evening(PadelMatchRec m) => Days.Of(m.CreatedAt - TimeSpan.FromHours(5));

    /// <summary>
    /// Що Глек пам'ятає перед наступною фразою матчу: жарти всіх матчів вечора (скасовані — не рахуються), скільки сметани
    /// виграв і чого його навчили. Під замком; від того самого стану — те саме, інакше озвучене наперед не збіжеться.
    /// </summary>
    PadelEve Eve(PadelMatchRec m)
    {
        var day = Evening(m);
        var night = _all.Values.Where(x => x == m || (x.Status != "abandoned" && (x.CreatedAt - m.CreatedAt).Duration() < TimeSpan.FromDays(1) && Evening(x) == day))
            .OrderBy(x => x.Id).ToList();
        var eve = new PadelEve
        {
            First = night.All(x => x == m || x.R.State.Log.Count == 0),
            Prev = m.Jokes?.LastOrDefault() is { } j && j.N == m.R.State.Log.Count ? j.Id : null,
            Bet = m.Bet,
            Jars = night.Where(x => x != m && x.Status == "done" && x.Bet is not null && x.R.State.Winner >= 0).Sum(x => x.Bet == x.R.State.Winner ? 1 : -1),
        };
        var mine = night.IndexOf(m);
        for (var i = 0; i < night.Count; i++)
            foreach (var x in night[i].Jokes ?? []) eve.Add(x.Id, Math.Max(0, mine - i), x.H);
        if (Taught is not null) eve.Taught = Taught.Tonight(eve.Said);
        return eve;
    }

    /// <summary>
    /// Записати сказані жарти: котрі, на якому очку і чи чути їх там, де жарти звучать не частіше ніж раз на
    /// <see cref="PadelEve.Gap"/> очки. Під замком, зберігає той, хто кличе.
    /// </summary>
    void Remember(PadelMatchRec m, IEnumerable<PadelSay>? say)
    {
        var n = m.R.State.Log.Count;
        foreach (var p in say ?? [])
        {
            if (p.Id is null) continue;
            var heard = p.Must || (p.Lv <= 1 && Rested(m));
            (m.Jokes ??= []).Add(new(p.Id, n, heard));
            Taught?.Heard(p.Id);
        }
    }

    /// <summary>Від останнього жарту, який чули, минуло досить очок — можна новий.</summary>
    static bool Rested(PadelMatchRec m) =>
        m.Jokes?.LastOrDefault(j => j.H) is not { } last || m.R.State.Log.Count - last.N >= PadelEve.Gap;

    /// <summary>Очко скасували — пауза між жартами рахується від того, що лишилось.</summary>
    static void Rewind(PadelMatchRec m)
    {
        var n = m.R.State.Log.Count;
        if (m.Jokes?.Any(j => j.N > n) == true) m.Jokes = [.. m.Jokes.Select(j => j.N > n ? j with { N = n } : j)];
    }

    /// <summary>З якого пульсу Глек озивається, і за скільки часу дивиться (годинник шле заміри раз на хвилину).</summary>
    const int Hot = 170;
    static readonly TimeSpan HotFor = TimeSpan.FromSeconds(70);

    /// <summary>У кого з годинником на руці серце калатає найдужче — якщо вже зашкалює.</summary>
    PadelSay? Heat(PadelMatchRec m, PadelEve eve)
    {
        if (Pulse is null || m.Hr is null) return null;
        var now = _clock.UtcNow;
        var top = m.Hr.Keys.Select(pid => (Pid: pid, Bpm: Pulse.Line(pid, now - HotFor, now)?.V.Max() ?? 0)).MaxBy(x => x.Bpm);
        return top.Bpm < Hot ? null : PadelJokes.Pulse(_players.Name(top.Pid), top.Bpm, eve, Rnd(m, 5));
    }

    /// <summary>
    /// Скільки тиші Глек терпить: посеред гри — 2 хвилини, а поки не взяли першого очка — 5 (між раундами п'ють воду).
    /// Коли минуло вже багато (сервер стояв, матч покинули) — мовчить.
    /// </summary>
    static readonly TimeSpan QuietGame = TimeSpan.FromMinutes(2), QuietStart = TimeSpan.FromMinutes(5), QuietGone = TimeSpan.FromMinutes(15);

    bool Quiet(PadelMatchRec m, DateTimeOffset now) => m.Hush != m.Seq && !m.R.State.Over
        && now - m.LastAt >= (m.R.State.Log.Count > 0 ? QuietGame : QuietStart) && now - m.LastAt < QuietGone;

    // ------------------------------------------------------------------ дії

    bool CanControl(PadelMatchRec m, PadelWho who)
    {
        if (who.Admin) return true;
        if (who.Pid is null) return false;
        return Ctl(m).Contains(who.Pid);
    }

    List<string> Ctl(PadelMatchRec m)
    {
        var ctl = new List<string>();
        if (m.ByPid.Length > 0) ctl.Add(m.ByPid);
        foreach (var p in m.Teams.SelectMany(t => t))
        {
            var c = _players.Canon(p);
            if (Pid.IsUser(c)) ctl.Add(c);
        }
        if (m.Tour is { } t && Link?.Organizer(t.Id) is { } org) ctl.Add(org);
        return [.. ctl.Distinct(StringComparer.Ordinal)];
    }

    public const string Clash = "На табло вже інший рахунок";
    /// <summary>Дія з годинника чекала зв'язку довше — запізнилась: «Скільки?» вже нікому не цікаве, а жарт — не до речі.</summary>
    const int LateSec = 20;

    public PadelReply Act(string id, PadelWho who, PadelActRequest b, PadelWatchOp? op = null)
    {
        object view;
        PadelMatchRec m;
        bool finished, reopened;
        lock (_lock)
        {
            if (ParseId(id) is not { } n || !_all.TryGetValue(n, out m!)) return PadelReply.No("Нема такого матчу", 404);
            if (who.Pid is null && !who.Admin) return PadelReply.No("Керувати можуть лише акаунти — увійди на головній", 403);
            if (!CanControl(m, who)) return PadelReply.No("Керують гравці цього матчу", 403);
            // Дія по застарілому виду: не кладемо, а віддаємо свіжий — клієнт тихо його покаже
            if (b.Seq is { } seen && seen != m.Seq && b.A is "point" or "undo" or "serve")
                return new(new { ok = false, message = Stale, match = View(m) }, Stale, 409);
            var at = _clock.UtcNow;
            if (op is not null)
            {
                var mark = m.Ops?.GetValueOrDefault(op.Watch);
                if (mark is not null && mark.N >= op.N) return new(new { ok = true, match = (object?)null });   // уже лягло, відповідь загубилась
                // Рахунок змінив хтось інший, поки дія чекала: годинник спершу спитає, чи додавати
                if (b.A != "recap" && op.Base != m.Mark && mark?.J != m.Mark) return PadelReply.No(Clash, 409);
                at -= TimeSpan.FromSeconds(Math.Clamp(op.Ago, 0, 6 * 3600));
                if (b.A == "recap" && op.Ago > LateSec) { Passed(m, op); return new(new { ok = true, match = (object?)null }); }
            }
            var wasDone = m.Status == "done";
            var s = m.R.State;
            string[] events;
            string text;
            List<PadelSay>? say;
            switch (b.A)
            {
                case "point":
                    if (b.T is not (0 or 1)) return PadelReply.No("Кому очко — 0 чи 1?");
                    if (m.Status != "live" || s.Over) return PadelReply.No("Матч уже скінчено");
                    var eve = Eve(m);
                    m.Note(b.T.Value.ToString(CultureInfo.InvariantCulture), at);
                    m.Replay();
                    events = [.. m.R.LastEvents.Select(e => e.K)];
                    text = Describe(m, m.R.LastEvents, b.T.Value);
                    say = PadelGlek.Point(m.Rules, s, m.R, b.T.Value, Names(m), Rnd(m, 1), eve);
                    // Поки пауза, про пульс мовчимо: інакше казали б на кожному очку, аж доки хтось почує
                    if (!m.R.State.Over && Rested(m) && say.All(p => p.Id is null) && Heat(m, eve) is { } hot) say.Add(hot);
                    break;
                case "undo":
                    if (m.Status == "abandoned") return PadelReply.No("Матч скасовано");
                    if (m.Journal.Count == 0) return PadelReply.No("Нема що скасовувати");
                    m.Unnote();
                    m.Replay();
                    Rewind(m);
                    events = ["undo"];
                    text = "↶ Скасовано";
                    say = PadelGlek.Undo(m.Rules, m.R.State, Names(m), Rnd(m, 2), Eve(m));
                    break;
                case "serve":
                    if (m.Status != "live") return PadelReply.No("Матч уже скінчено");
                    if (b.Slot is null || Array.IndexOf(PadelScore.Slots, b.Slot) < 0) return PadelReply.No("Невідомий гравець");
                    if (PadelScore.SetServer(s.Clone(), m.Rules, b.Slot) is { } why) return PadelReply.No(why);
                    if (s.ServerSlot != b.Slot) m.Note("s:" + b.Slot, at);
                    m.Replay();
                    events = ["server"];
                    text = $"Подає {_players.Name(m.SlotPid(b.Slot))}";
                    say = [new("srv", text + ".")];
                    break;
                case "finish":
                    if (m.Status != "live") return PadelReply.No("Матч уже скінчено");
                    if (!s.Over) m.Note("f", at);
                    m.Replay();
                    events = ["match"];
                    text = m.R.State.Winner < 0 ? "🏁 Завершено — нічия" : $"🏁 Завершено — перемогли {Team(m, m.R.State.Winner)}";
                    say = [new("match", PadelGlek.End(m.R.State, m.Rules, Names(m))), .. PadelJokes.End(m.R.State, Names(m), Eve(m), Rnd(m, 1))];
                    break;
                case "recap":
                    if (m.Status == "abandoned") return PadelReply.No("Матч скасовано");
                    events = ["recap"];
                    text = "🗣 Рахунок";
                    say = PadelGlek.Recap(m.Rules, m.R.State, Names(m));
                    break;
                case "abandon":
                    if (m.Status != "live") return PadelReply.No("Матч уже скінчено");
                    m.Status = "abandoned";
                    m.EndedAt = _clock.UtcNow;
                    m.EndedBy = who.Name;
                    events = ["abandon"];
                    text = "Матч скасовано — без результату";
                    say = null;
                    break;
                case "until":
                    if (m.Status != "live") return PadelReply.No("Матч уже скінчено");
                    if (b.Until is { } bu && UntilProblem(bu) is { } why2) return PadelReply.No(why2);
                    m.CourtUntil = b.Until;
                    var left = b.Until - _clock.UtcNow;
                    m.Clock10 = left is { } l1 && l1 <= TimeSpan.FromMinutes(_options.CurrentValue.LastGameMinutes);
                    m.Clock0 = left is { } l0 && l0 <= TimeSpan.Zero;
                    events = ["until"];
                    text = b.Until is { } u ? $"⏳ Оренда до {TimeZoneInfo.ConvertTime(u, Days.Kyiv):HH:mm}" : "Годинник оренди вимкнено";
                    say = null;
                    break;
                default:
                    return PadelReply.No("Невідома дія");
            }
            finished = Settle(m, who.Name);
            reopened = wasDone && m.Status == "live";
            if (op is not null) (m.Ops ??= [])[op.Watch] = new(op.N, m.Mark);
            // Жарт до очка, яке вже давно відіграли, хай дочекається іншої нагоди; кінець матчу — діло інше
            if (op?.Ago > LateSec && !m.R.State.Over) say?.RemoveAll(p => p.Id is not null);
            Remember(m, say);
            Touch(m, events, text, say, who.Name);
            view = View(m);
        }
        After(m, view, finished);
        if (reopened && m.Tour is not null) Link?.Reopened(m);
        return new(new { ok = true, match = view });
    }

    /// <summary>Дія годинника відпрацьована, хоч рахунку й не змінила (матч скінчено, нема що скасовувати) — далі по черзі.</summary>
    void Passed(PadelMatchRec m, PadelWatchOp op)
    {
        (m.Ops ??= [])[op.Watch] = new(op.N, m.Mark);
        Save(m);
    }

    /// <summary>
    /// Черга дій із годинника, по порядку. Кожна — окремий хід (розсилка, голос, турнір), і кожна позначена в матчі тим
    /// самим записом у базу, що й рахунок, — тож скільки разів годинник її не надішле, ляже вона раз.
    /// Clash — рахунок змінив хтось інший: нічого не кладемо, вирішує людина на годиннику.
    /// </summary>
    public (int Done, bool Clash, string? Message) Sync(string id, PadelWho who, IReadOnlyList<(PadelWatchOp Op, PadelActRequest Act)> ops)
    {
        var done = 0;
        string? message = null;
        foreach (var (op, act) in ops)
        {
            var r = Act(id, who, act, op);
            if (r.Error is not null)
            {
                if (r.Status == 409) return (done, true, null);
                message = r.Error;
                lock (_lock)
                    if (ParseId(id) is { } n && _all.TryGetValue(n, out var m) && r.Status == 400) Passed(m, op);
            }
            done = op.N;
        }
        return (done, false, message);
    }

    public const string Stale = "Рахунок уже змінився";

    /// <summary>Годинник оренди: не в минулому (5 хв запасу на «щойно скінчилась») і не далі ніж за 12 годин.</summary>
    string? UntilProblem(DateTimeOffset until)
    {
        var now = _clock.UtcNow;
        if (until < now - TimeSpan.FromMinutes(5)) return "Оренда вже скінчилась — глянь час";
        if (until > now + TimeSpan.FromHours(12)) return "Оренда — не далі ніж на 12 годин наперед";
        return null;
    }

    /// <summary>Статус за станом: скінчився — done (true, якщо щойно), «скасувати» після кінця — знову live.</summary>
    bool Settle(PadelMatchRec m, string by)
    {
        var s = m.R.State;
        if (m.StartedAt is null && s.Log.Count > 0)
            m.StartedAt = m.At is { Count: > 0 } at && at.Count == m.Journal.Count ? DateTimeOffset.FromUnixTimeSeconds(at[m.Journal.FindIndex(e => e is "0" or "1")]) : _clock.UtcNow;
        if (m.Status == "live" && s.Over)
        {
            m.Status = "done";
            m.EndedAt = _clock.UtcNow;
            m.EndedBy = by;
            return true;
        }
        if (m.Status == "done" && !s.Over) { m.Status = "live"; m.EndedAt = null; m.EndedBy = null; }
        return false;
    }

    void Touch(PadelMatchRec m, string[] events, string text, List<PadelSay>? say, string by)
    {
        m.Seq++;
        m.LastAt = _clock.UtcNow;
        m.Last = new(m.Seq, events, text, null, by, say);
        Save(m);
    }

    /// <summary>Жарти сіються з номера матчу й довжини журналу — наперед озвучена фраза збігається з тією, що прозвучить.</summary>
    static Random Rnd(PadelMatchRec m, int salt) => new(PadelGlek.Seed(m.Id, m.Journal.Count, salt));

    PadelNames Names(PadelMatchRec m) => new(t => Team(m, t), t => TeamAcc(m, t), slot => _players.Name(m.SlotPid(slot)));

    /// <summary>
    /// Турнір дописує до кінця матчу своє (хто веде, п'єдестал; <paramref name="rest"/> — далі ще раунд, тож спершу
    /// перерва) — у той самий seq: це продовження тієї самої фрази, а не нова дія (нова зламала б «очко» з брелока, що
    /// летить по старому seq).
    /// </summary>
    public void Append(string matchKey, int seq, IReadOnlyList<PadelSay> parts, bool rest = false)
    {
        if (parts.Count == 0 && !rest) return;
        object view;
        PadelMatchRec m;
        lock (_lock)
        {
            if (ParseId(matchKey) is not { } n || !_all.TryGetValue(n, out m!) || m.Last is not { } l || l.Seq != seq) return;
            if (rest) parts = [PadelJokes.Rest(Eve(m), Rnd(m, 3)), .. parts];
            Extend(m, l, parts);
            view = View(m);
        }
        _voice.Want(parts, urgent: true);
        _wire.Match(view);
        WaitClip(m);
    }

    /// <summary>Дописати до останньої фрази. Під замком.</summary>
    void Extend(PadelMatchRec m, PadelLast l, IReadOnlyList<PadelSay> parts)
    {
        m.Last = l with { Parts = [.. l.All, .. parts] };
        Remember(m, parts);
        Save(m);
    }

    /// <summary>Після замка: розіслати, наперед озвучити, а щойно завершений — у турнір або в балачки.</summary>
    void After(PadelMatchRec m, object view, bool finished)
    {
        _wire.Match(view);
        _ping.Ping();
        if (m.Last is { } last && last.All.Count > 0) _voice.Want(last.All, urgent: true);
        WaitClip(m);
        WantNext(m);
        // На сусідньому корті того самого жарту сьогодні вже не буде — озвучити, що буде натомість
        if (m.Last?.All.Any(p => p.Id is not null) == true) foreach (var x in Beside(m)) WantNext(x);
        if (m.Status == "abandoned" && m.Tour is not null) Link?.Dropped(m);
        if (!finished) return;
        if (m.Tour is not null) Link?.Scored(m, m.EndedBy ?? m.By);
        else Chat(m);
        _wire.Rating();
    }

    /// <summary>Як часто дивитись, чи з'явився кліп останньої фрази (тести ставлять менше).</summary>
    public TimeSpan ClipPoll { get; set; } = TimeSpan.FromMilliseconds(400);
    const int ClipTries = 50;   // ≈20 с: раунд на двох кортах стартує разом, і фрази обох стоять в одній черзі

    /// <summary>
    /// Кліпи частин останньої фрази ще не готові (edge-tts інколи думає довше за тиць): чекаємо до ≈20 с і щоразу, як
    /// готових більшає, розсилаємо той самий seq — табло грає частини по черзі, щойно кліп є. Нове очко за цей час —
    /// чекання саме зникає.
    /// </summary>
    void WaitClip(PadelMatchRec m)
    {
        int seq, ready, token;
        lock (_lock)
        {
            if (!_voice.On || m.Last is not { } last) return;
            var parts = last.All;
            ready = parts.Count(p => _voice.Clip(p) is not null);
            if (ready == parts.Count) return;
            seq = last.Seq;
            token = ++m.ClipWait;
        }
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < ClipTries; i++)
            {
                await Task.Delay(ClipPoll);
                object view;
                bool all;
                lock (_lock)
                {
                    if (m.Seq != seq || m.ClipWait != token || m.Last is not { } now) return;
                    var parts = now.All;
                    var n = parts.Count(p => _voice.Clip(p) is not null);
                    if (n == ready) continue;
                    ready = n;
                    all = n == parts.Count;
                    view = View(m);
                }
                _wire.Match(view);
                if (all) return;
            }
        });
    }

    /// <summary>Фрази обох можливих наступних очок (з тими самими жартами) — щоб Глек не запізнювався.</summary>
    void WantNext(PadelMatchRec m)
    {
        if (!_voice.On) return;
        var parts = new List<PadelSay>();
        lock (_lock)
        {
            if (m.Status != "live" || m.R.State.Over) return;
            var (eve, names) = (Eve(m), Names(m));
            for (var t = 0; t < 2; t++)
            {
                var after = PadelScore.Replay(m.Rules, m.First, [.. m.Journal, t.ToString(CultureInfo.InvariantCulture)]);
                var rnd = new Random(PadelGlek.Seed(m.Id, m.Journal.Count + 1, 1));
                parts.AddRange(PadelGlek.Point(m.Rules, m.R.State, after, t, names, rnd, eve));
            }
        }
        _voice.Want(parts);
    }

    /// <summary>Інші живі матчі того самого вечора — сусідні корти.</summary>
    List<PadelMatchRec> Beside(PadelMatchRec m)
    {
        lock (_lock)
        {
            var day = Evening(m);
            return [.. _all.Values.Where(x => x != m && x.Status == "live" && Evening(x) == day)];
        }
    }

    string Describe(PadelMatchRec m, List<PadelEvent> ev, int t)
    {
        var parts = new List<string>();
        foreach (var e in ev)
        {
            var part = e.K switch
            {
                "match" => e.T < 0 ? "🏁 Нічия" : $"🏆 Матч — {Team(m, e.T)}",
                "set" => $"Сет — {Team(m, e.T)}",
                "game" => (e.Brk ? "Брейк! " : "") + $"Гейм — {Team(m, e.T)}",
                "tb" => "Тайбрейк",
                "stb" => "Супертайбрейк",
                "deuce" => e.Decisive ? (m.Rules.Deuce == "star" ? "Рівно · ⭐ star point" : "Рівно · золоте очко") : "Рівно",
                "ends" => "↔ Зміна сторін",
                "serve" => "Перехід подачі",
                _ => null,
            };
            if (part is not null) parts.Add(part);
        }
        return parts.Count > 0 ? string.Join(" · ", parts) : $"Очко — {Team(m, t)}";
    }

    void Chat(PadelMatchRec m)
    {
        lock (_lock)
        {
            if (m.Chatted || !m.Counts) return;
            m.Chatted = true;
            Save(m);
        }
        var s = m.R.State;
        var score = m.Rules.Points ? $"{s.Pts[0]}:{s.Pts[1]}" : string.Join(" · ", s.Sets.Select(x => $"{x.G[0]}:{x.G[1]}"));
        var text = s.Winner >= 0
            ? $"🍳 Падельня: {Team(m, s.Winner)} перемогли {TeamAcc(m, 1 - s.Winner)} — {score}"
            : $"🍳 Падельня: {Team(m, 0)} та {Team(m, 1)} зіграли внічию — {score}";
        var line = _db.AddChat(_site.CurrentValue.DjName is { Length: > 0 } dj ? dj : "Дядько Глек", text, "padel");   // рядок від Глека, як інші його рядки в балачках
        _wire.Chat(new
        {
            id = line.Id, nick = line.Nick, text = line.Text, at = line.At, kind = line.Kind, roomId = line.RoomId,
            replyTo = line.ReplyTo, replyNick = line.ReplyNick, replyText = line.ReplyText, likes = line.Likes, topic = line.Topic,
        });
    }

    // ------------------------------------------------------------------ фоновий таймер

    /// <summary>Раз на 15 с: годинник оренди (10 хв і 0), тиша на корті й закриття матчів, яких 6 годин ніхто не чіпав.</summary>
    public void Tick()
    {
        var sends = new List<(PadelMatchRec M, object View, bool Finished)>();
        var hushes = new List<(PadelMatchRec M, object View, PadelSay Say)>();
        lock (_lock)
        {
            var now = _clock.UtcNow;
            var lastGame = TimeSpan.FromMinutes(_options.CurrentValue.LastGameMinutes);
            foreach (var m in _all.Values.Where(x => x.Status == "live"))
            {
                if (now - m.LastAt >= Idle)
                {
                    if (m.Counts)
                    {
                        if (!m.R.State.Over) m.Journal.Add("f");
                        m.Replay();
                    }
                    else { m.Status = "abandoned"; m.EndedAt = now; }
                    var fin = Settle(m, "Глек");
                    Touch(m, [m.Status == "done" ? "match" : "abandon"], "Матч закрито — 6 годин без дій", null, "Глек");
                    sends.Add((m, View(m), fin));
                    continue;
                }
                if (m.CourtUntil is { } until)
                {
                    if (!m.Clock10 && now >= until - lastGame)
                    {
                        m.Clock10 = true;
                        if (now < until)
                        {
                            var min = _options.CurrentValue.LastGameMinutes;
                            Touch(m, ["clock10"], $"⏳ {min} хвилин оренди — останній гейм", [new("clock", $"{min} хвилин оренди — останній гейм")], "Глек");
                            sends.Add((m, View(m), false));
                        }
                    }
                    if (!m.Clock0 && now >= until)
                    {
                        m.Clock0 = true;
                        Touch(m, ["clock0"], "⏰ Оренда скінчилась", [new("clock", "Оренда скінчилась")], "Глек");
                        sends.Add((m, View(m), false));
                    }
                }
                // Після годинника: щойно сказав про оренду — уже не тиша
                if (Quiet(m, now) && m.Last is { } l)
                {
                    m.Hush = m.Seq;
                    var hush = PadelJokes.Hush(Eve(m), Rnd(m, 6));
                    Extend(m, l, [hush]);
                    hushes.Add((m, View(m), hush));
                }
            }
        }
        foreach (var (m, view, hush) in hushes)
        {
            _voice.Want([hush], urgent: true);
            _wire.Match(view);
            WaitClip(m);
        }
        foreach (var (m, view, fin) in sends) After(m, view, fin);
    }

    /// <summary>На старті сервера: усі «x — y» і службові фрази.</summary>
    public void Warm()
    {
        var min = _options.CurrentValue.LastGameMinutes;
        _voice.Want([.. PadelGlek.CommonPhrases(), new("clock", $"{min} хвилин оренди — останній гейм"), new("clock", "Оренда скінчилась")]);
    }

    // ------------------------------------------------------------------ вид

    public object? View(string id)
    {
        lock (_lock) return ParseId(id) is { } n && _all.TryGetValue(n, out var m) ? View(m) : null;
    }

    public object? Stats(string id)
    {
        lock (_lock)
        {
            if (ParseId(id) is not { } n || !_all.TryGetValue(n, out var m)) return null;
            var st = m.R.Stats;
            return new
            {
                serve = st.Serve.Select(x => new { won = x.Won, of = x.Of }), recv = st.Recv.Select(x => new { won = x.Won, of = x.Of }),
                streak = st.Streak, breaks = st.Breaks, golden = st.Golden, momentum = st.Momentum,
                hr = (m.Hr ?? []).OrderByDescending(kv => kv.Value.Avg).Select(kv => new
                {
                    pid = kv.Key, name = _players.Name(kv.Key), team = TeamOfPid(m, kv.Key),
                    avg = kv.Value.Avg, max = kv.Value.Max, kcal = kv.Value.Kcal, sec = kv.Value.Sec,
                    line = Line(m, kv.Key),
                }),
                points = Points(m),
            };
        }
    }

    /// <summary>Лінія пульсу від першого очка до кінця: from — секунд від початку, step — крок, v — удари (null — провал зв'язку з рукою).</summary>
    object? Line(PadelMatchRec m, string pid)
    {
        if (Pulse is null || m.StartedAt is not { } a) return null;
        var line = Pulse.Line(pid, a, m.EndedAt ?? _clock.UtcNow);
        return line is null ? null : new { from = (int)(line.From - a).TotalSeconds, step = PadelPulse.Step, v = line.V };
    }

    /// <summary>Очки матчу по часу: s — секунд від початку, t — чиє. Нема часів (старий матч) — null.</summary>
    static object? Points(PadelMatchRec m)
    {
        if (m.At is null || m.At.Count != m.Journal.Count || m.StartedAt is not { } a) return null;
        var t0 = a.ToUnixTimeSeconds();
        return m.Journal.Zip(m.At).Where(x => x.First is "0" or "1")
            .Select(x => new { s = (int)Math.Max(0, x.Second - t0), t = x.First[0] - '0' }).ToArray();
    }

    public IReadOnlyList<object> Live()
    {
        lock (_lock) return [.. _all.Values.Where(m => m.Status == "live").OrderByDescending(m => m.CreatedAt).Select(View)];
    }

    public IReadOnlyList<object> Recent(int n)
    {
        lock (_lock)
            return [.. _all.Values.Where(m => m.Status == "done").OrderByDescending(m => m.EndedAt).Take(Math.Clamp(n, 1, 200)).Select(View)];
    }

    /// <summary>Знімок для історії, лобі й списку гравців (читати, не міняти).</summary>
    public IReadOnlyList<PadelMatchRec> All()
    {
        lock (_lock) return [.. _all.Values];
    }

    /// <summary>Скасувати живий матч турніру (турнір видалено).</summary>
    public void Drop(string matchKey)
    {
        object? view = null;
        lock (_lock)
        {
            if (ParseId(matchKey) is not { } n || !_all.TryGetValue(n, out var m) || m.Status != "live") return;
            m.Status = "abandoned";
            m.EndedAt = _clock.UtcNow;
            Touch(m, ["abandon"], "Турнір скасовано — матч теж", null, "Глек");
            view = View(m);
        }
        _wire.Match(view);
        _ping.Ping();
    }

    object View(PadelMatchRec m)
    {
        var s = m.R.State;
        var r = m.Rules;
        var hint = PadelScore.Hint(s, r);
        var live = m.Status == "live" && !s.Over;
        var slot = s.ServerSlot;
        return new
        {
            id = m.Key,
            status = m.Status,
            rules = new { mode = r.Mode, deuce = r.Deuce, sets = r.Sets, setTo = r.SetTo, total = r.Total },
            teams = m.Teams.Select(t => t.Select(_players.P).ToArray()).ToArray(),
            state = new
            {
                pts = s.Pts, games = s.Games, sets = s.Sets.Select(x => new { g = x.G, tb = x.Tb, stb = x.Stb }).ToArray(),
                won = s.Won, tb = s.Tb, superTb = s.SuperTb, deuces = s.Deuces, order = s.Order, srv = s.Srv, over = s.Over,
                winner = s.Winner,
            },
            label = new[] { PadelScore.Label(s, r, 0), PadelScore.Label(s, r, 1) },
            server = live ? new { slot, pid = m.SlotPid(slot), side = PadelScore.Side(s, r) } : null,
            hint = live && hint is { } h ? new { text = h.Text, team = h.Team } : null,
            score = PadelScore.ScoreText(s, r),
            log = s.Log,
            createdAt = m.CreatedAt,
            startedAt = m.StartedAt,
            endedAt = m.EndedAt,
            courtUntil = m.CourtUntil,
            tour = m.Tour is { } t ? new { id = t.Id, round = t.Round, court = t.Court } : null,
            gathering = m.Gathering,
            by = m.By,
            ctl = Ctl(m),
            hr = m.Hr?.Count ?? 0,
            last = m.Last is { } l
                ? new { seq = l.Seq, events = l.Events, text = l.Text, say = SayView(l), by = l.By }
                : null,
        };
    }

    // ------------------------------------------------------------------ годинник

    /// <summary>Скільки після кінця годинник ще показує результат, поки не з'явиться наступний матч.</summary>
    public static readonly TimeSpan WatchAfter = TimeSpan.FromMinutes(10);

    /// <summary>Команда гравця в матчі (з прив'язаними гостями): 0, 1 чи -1 — не грає.</summary>
    int TeamOfPid(PadelMatchRec m, string pid)
    {
        for (var t = 0; t < 2; t++)
            if (m.Teams[t].Any(p => p == pid || _players.Canon(p) == pid)) return t;
        return -1;
    }

    /// <summary>Матчі гравця, що йшли в цьому проміжку, — за часом; рахунок із його боку.</summary>
    public IReadOnlyList<PadelPlayed> Played(string pid, DateTimeOffset from, DateTimeOffset to)
    {
        lock (_lock)
        {
            var list = new List<PadelPlayed>();
            foreach (var m in _all.Values.Where(x => x.Status is "live" or "done" && x.StartedAt is { } a && a <= to && (x.EndedAt ?? to) >= from))
            {
                var t = TeamOfPid(m, pid);
                if (t < 0) continue;
                var s = m.R.State;
                var score = m.Rules.Points ? $"{s.Pts[t]}:{s.Pts[1 - t]}"
                    : string.Join(" ", s.Sets.Select(x => $"{x.G[t]}:{x.G[1 - t]}").Append(s.Over ? "" : $"{s.Games[t]}:{s.Games[1 - t]}")).Trim();
                list.Add(new(m.Key, m.StartedAt!.Value, m.EndedAt ?? to, score, !s.Over || s.Winner < 0 ? 0 : s.Winner == t ? 1 : -1,
                    m.Hr?.GetValueOrDefault(pid)?.Kcal));
            }
            return [.. list.OrderBy(x => x.From)];
        }
    }

    /// <summary>
    /// Матч для годинника: живий, де ти граєш (найсвіжіший), інакше живий, яким ти керуєш (організатор турніру),
    /// інакше щойно скінчений твій — показати результат, поки турнір не відкриє наступний. Нема — null.
    /// </summary>
    public object? WatchView(string pid)
    {
        lock (_lock)
        {
            var now = _clock.UtcNow;
            var live = _all.Values.Where(x => x.Status == "live").ToList();
            var m = live.Where(x => TeamOfPid(x, pid) >= 0).OrderByDescending(x => x.LastAt).FirstOrDefault()
                ?? live.Where(x => Ctl(x).Contains(pid)).OrderByDescending(x => x.LastAt).FirstOrDefault()
                ?? _all.Values.Where(x => x.Status == "done" && TeamOfPid(x, pid) >= 0 && x.EndedAt is { } e && now - e < WatchAfter)
                    .OrderByDescending(x => x.EndedAt).FirstOrDefault();
            return m is null ? null : WatchView(m, pid);
        }
    }

    /// <summary>Те саме по номеру матчу — відповідь годиннику на його дію.</summary>
    public object? WatchView(string id, string pid)
    {
        lock (_lock) return ParseId(id) is { } n && _all.TryGetValue(n, out var m) ? WatchView(m, pid) : null;
    }

    /// <summary>Ім'я, що влізе на годинник.</summary>
    public static string Short(string n) => n.Length <= 10 ? n : n[..9] + "…";

    /// <summary>Короткий вид для годинника: відповідь іде через телефон, тож лише те, що він малює.</summary>
    object WatchView(PadelMatchRec m, string pid)
    {
        var s = m.R.State;
        var r = m.Rules;
        var live = m.Status == "live" && !s.Over;
        var hint = live ? PadelScore.Hint(s, r) : null;
        return new
        {
            id = m.Key,
            seq = m.Seq,
            status = m.Status,
            me = TeamOfPid(m, pid),
            pts = r.Points,
            n = m.Teams.Select(t => t.Select(p => Short(_players.Name(p))).ToArray()).ToArray(),
            p = new[] { PadelScore.Label(s, r, 0), PadelScore.Label(s, r, 1) },
            g = s.Games,
            s = s.Sets.Select(x => x.G).ToArray(),
            srv = live ? PadelScore.TeamOf(s.ServerSlot) : -1,
            sv = live ? Short(_players.Name(m.SlotPid(s.ServerSlot))) : null,
            hint = hint?.Text,
            ht = hint?.Team ?? -1,
            over = s.Over || m.Status != "live",
            win = s.Winner,
            ev = m.Last?.Events ?? [],
            txt = m.Last?.Text,
            court = m.Tour?.Court,
            j = m.Mark,
            r = new { m = r.Points ? 1 : 0, d = r.Deuce, s = r.Sets, to = r.SetTo, n = r.Total },
            x = Raw(s),
            u = Before(m) is { } b ? Raw(b) : null,
        };
    }

    /// <summary>Сирий стан для рушія на годиннику (watch/padelnia/source/PadelScore.mc) — той рахує далі без зв'язку.</summary>
    static object Raw(PadelState s) => new
    {
        p = s.Pts, g = s.Games, w = s.Won, s = s.Sets.Select(x => x.G).ToArray(), tb = s.Tb, to = s.TbTo, sb = s.SuperTb, d = s.Deuces,
        o = s.Order, v = s.Srv, v0 = s.TbSrv0, over = s.Over, win = s.Winner,
    };

    /// <summary>Стан до останнього запису — щоб «скасувати» на годиннику теж було видно одразу.</summary>
    static PadelState? Before(PadelMatchRec m) =>
        m.Journal.Count == 0 ? null : PadelScore.Replay(m.Rules, m.First, m.Journal.Take(m.Journal.Count - 1)).State;

    /// <summary>Пульс із годинника: лише гравець цього матчу, кожен новий замір замінює попередній.</summary>
    public PadelReply Heart(string id, string pid, int avg, int max, int? kcal, int sec)
    {
        object view;
        lock (_lock)
        {
            if (ParseId(id) is not { } n || !_all.TryGetValue(n, out var m)) return PadelReply.No("Нема такого матчу", 404);
            if (TeamOfPid(m, pid) < 0) return PadelReply.No("Пульс пишуть лише гравці матчу", 403);
            if (avg is < 30 or > 230 || max < avg || max > 240) return PadelReply.No("Дивний пульс");
            if (sec is < 0 or > 6 * 3600 || kcal is < 0 or > 5000) return PadelReply.No("Дивний замір");
            m.Hr ??= [];
            m.Hr[pid] = new(avg, max, kcal, sec);
            Save(m);
            view = View(m);
        }
        _wire.Match(view);
        return new(new { ok = true });
    }

    /// <summary>Що сказав Глек: частини з кліпами (null — ще озвучується); text і clip — першої частини, як було раніше.</summary>
    object? SayView(PadelLast l)
    {
        var parts = l.All.Select(p => new { k = p.K, lv = p.Lv, text = p.Text, clip = _voice.Clip(p), v = p.V, must = p.Must, by = p.By }).ToArray();
        return parts.Length == 0 ? null : new { text = parts[0].text, clip = parts[0].clip, parts };
    }
}

namespace Hlechyky.Padel;

/// <summary>Фраза зі списку: текст із підстановками ({W}, {L}, {S}…) і яким голосом її казати — <see cref="PadelSay.V"/>.</summary>
public sealed record PadelLine(string Text, string V = "j")
{
    /// <summary>Ключ фрази в пам'яті вечора: той самий, поки текст той самий.</summary>
    public string Id { get; } = PadelScore.VoiceId(Text)[..8];
    public static implicit operator PadelLine(string text) => new(text);
}

/// <summary>
/// Жарт, сказаний у матчі: Id — фраза, N — на якому очку. H — його було чути й там, де жарти звучать не частіше ніж раз
/// на 3 очки (<see cref="PadelEve.Gap"/>); решту такий телефон промовчав, тож сказаною за вечір вона не рахується.
/// </summary>
public sealed record PadelJoked(string Id, int N, bool H);

/// <summary>
/// Пам'ять вечора: що Глек уже казав у матчах цього вечора, його ставка на сметану й фрази, яких його навчили. Складає її
/// <see cref="PadelMatches"/> із записів матчів — тож вечір переживає перезапуск сервера, а фраза, озвучена наперед,
/// збігається з тією, що прозвучить.
/// </summary>
public sealed class PadelEve
{
    public static readonly PadelEve None = new();
    /// <summary>Через скільки матчів ту саму реакцію знову можна почути в «Коментатора».</summary>
    public const int Rest = 6;
    /// <summary>Пауза між жартами, з якою говорить «Коментатор»: стільки очок (на телефоні її можна змінити).</summary>
    public const int Gap = 3;

    readonly Dictionary<string, int> _heard = [];   // фраза → скільки матчів тому її чули (0 — у цьому)
    readonly Dictionary<string, int> _said = [];    // фраза → котрою за вечір її казали востаннє
    int _n;

    /// <summary>В інших матчах вечора ще не зіграли жодного очка.</summary>
    public bool First { get; init; }
    /// <summary>Жарт на попередньому очку цього матчу — щоб серія тримала свій ланцюжок.</summary>
    public string? Prev { get; init; }
    /// <summary>На яку команду Глек поставив глек сметани (null — не ставив).</summary>
    public int? Bet { get; set; }
    /// <summary>Сметана за вечір без цього матчу: виграні глеки мінус програні.</summary>
    public int Jars { get; init; }
    /// <summary>Чого навчили й чого сьогодні ще не чули: «6:7» чи подія → фраза.</summary>
    public IReadOnlyDictionary<string, PadelSay> Taught { get; set; } = new Dictionary<string, PadelSay>();

    /// <summary>Додавати в тому порядку, як звучало.</summary>
    public void Add(string id, int ago, bool heard)
    {
        _said[id] = _n++;
        if (heard) _heard[id] = ago;
    }

    public bool Said(string id) => _said.ContainsKey(id);
    /// <summary>За вечір цієї фрази ще не чули.</summary>
    public bool Never(string id) => !_heard.ContainsKey(id);
    /// <summary>Уже чули в цьому матчі.</summary>
    public bool Here(string id) => _heard.TryGetValue(id, out var ago) && ago == 0;
    /// <summary>Не чули останні <see cref="Rest"/> матчі.</summary>
    public bool Fresh(string id) => !_heard.TryGetValue(id, out var ago) || ago >= Rest;
    public PadelSay? Learned(string key) => Taught.GetValueOrDefault(key);

    /// <summary>
    /// Фраза зі списку: спершу та, якої сьогодні ще не було, далі — та, що звучала найдавніше. <paramref name="prefer"/> —
    /// ця, якщо не гірша за інші.
    /// </summary>
    public PadelLine Pick(IReadOnlyList<PadelLine> pool, Random rnd, PadelLine? prefer = null)
    {
        var news = pool.Where(l => !_said.ContainsKey(l.Id)).ToArray();
        if (prefer is not null && (news.Contains(prefer) || (news.Length == 0 && Fresh(prefer.Id)))) return prefer;
        if (news.Length > 0) return news[rnd.Next(news.Length)];
        return pool.OrderBy(l => Fresh(l.Id) ? 0 : 1).ThenBy(l => _said[l.Id]).First();
    }
}

/// <summary>
/// Жарти Глека: меми на рахунок, реакції на саму гру, ставка на сметану, перерва, тиша на корті, пульс. Чисто, як і
/// <see cref="PadelGlek"/>: усе вирішують стан матчу, пам'ять вечора й посіяний <see cref="Random"/>.
/// </summary>
public static class PadelJokes
{
    /// <summary>Серія, яку вже варто перервати.</summary>
    const int Long = 5;

    static PadelLine Savor(string text) => new(text, "s");
    static PadelLine Woman(string text) => new(text, "w");

    static PadelSay Make(PadelLine line, int lv, bool must = false, string? text = null) =>
        new("joke", text ?? line.Text, lv, line.V, must) { Id = line.Id };

    /// <summary>{W} — команда, про яку мова, {L} — інша.</summary>
    static string Fill(string s, PadelNames n, int w) => s
        .Replace("{W}", n.Team(w), StringComparison.Ordinal)
        .Replace("{L}", n.Team(1 - w), StringComparison.Ordinal);

    // ------------------------------------------------------------------ меми на рахунок

    /// <summary>Рахунок, який Глек щойно назвав числами: очки (гра на очки, тайбрейк), гейми після гейму, гейми сету. «Тридцять — сорок» — null.</summary>
    static int[]? Spoken(PadelRules r, PadelReplay after)
    {
        var m = after.State;
        if (r.Points) return m.Pts;
        var last = after.LastEvents;
        if (last.Any(e => e.K is "set" or "match")) return m.Sets.Count > 0 ? m.Sets[^1].G : null;
        if (last.Any(e => e.K == "game")) return m.Games;
        return m.Tb ? m.Pts : null;
    }

    /// <summary>Рахунок посеред гейму, як його пишуть: «30:40». Перевага чи гейм уже скінчився — null.</summary>
    static string? InGame(PadelRules r, PadelReplay after)
    {
        var p = after.State.Pts;
        if (r.Points || after.State.Tb || p.Sum() == 0 || p.Max() > 3 || after.LastEvents.Any(e => e.K is "game" or "set" or "match")) return null;
        static int Tennis(int k) => k == 3 ? 40 : k * 15;
        return $"{Tennis(p.Min())}:{Tennis(p.Max())}";
    }

    /// <summary>
    /// Мем одразу за рахунком. «Сікс севен», «ооу май» і «не чує баба» звучать щоразу, хоч би яка пауза між жартами;
    /// решта — раз за вечір. Чого навчили на цей рахунок — теж одразу.
    /// </summary>
    public static List<PadelSay> Score(PadelRules r, PadelState before, PadelReplay after, int t, PadelEve eve)
    {
        var m = after.State;
        var list = new List<PadelSay>();
        if (m.Log.Count == 1 && eve.First && eve.Never(Blood.Id)) list.Add(Make(Blood, 1, must: true));
        if (Spoken(r, after) is not { } x)
        {
            // Мемів на «тридцять — сорок» нема, а навчити можна й на 30:40
            if (InGame(r, after) is { } g && eve.Learned(g) is { } mine) list.Add(mine);
            return list;
        }
        var (lo, hi) = (Math.Min(x[0], x[1]), Math.Max(x[0], x[1]));
        if (lo == 6 && hi == 7) list.Add(Make(SixSeven, 1, must: true));
        else if (lo == 6 && hi == 9) list.Add(Make(OhMy, 1, must: true));
        else if (x[t] == 10 && before.Pts[t] == 9 && (r.Points || before.Tb)) list.Add(Make(Tenth, 1, must: true));
        if (eve.Learned($"{lo}:{hi}") is { } own) list.Add(own);
        if (list.Count > 0 || m.Over) return list;
        if (lo == 0 && hi == 5 && eve.Never(Beer.Id)) list.Add(Make(Beer, 1, must: true));
        // 3:3 після 0:3 у сеті — це камбек, про нього Глек скаже своє
        else if (lo == 3 && hi == 3 && !Comeback(r, after) && eve.Never(Three.Id)) list.Add(Make(Three, 1));
        return list;
    }

    // ------------------------------------------------------------------ реакції на гру

    /// <summary>Зрівняли з великого відставання: 5 очок у грі на очки, 3 гейми в сеті.</summary>
    static bool Comeback(PadelRules r, PadelReplay after) => after.Flow.LevelFrom >= (r.Points ? Long : 3);

    /// <summary>Скільки очок поспіль взяла команда, що взяла очко <paramref name="end"/>.</summary>
    static int Run(List<int> log, int end)
    {
        var i = end;
        while (i >= 0 && log[i] == log[end]) i--;
        return end - i;
    }

    /// <summary>
    /// Подавач щойно відслужив своє (у грі на очки — чотири, у геймі — якщо стало чотирьох): 1 — взяв усі чотири, -1 —
    /// жодного, 0 — як у людей.
    /// </summary>
    static int Served(PadelRules r, PadelState before, PadelReplay after)
    {
        var log = after.State.Log;
        var whole = r.Points ? log.Count % 4 == 0
            : !before.Tb && before.Pts[0] + before.Pts[1] == 3 && after.LastEvents.Any(e => e.K == "game");
        if (!whole || log.Count < 4) return 0;
        var won = log.Skip(log.Count - 4).Count(x => x == before.ServerTeam);
        return won == 4 ? 1 : won == 0 ? -1 : 0;
    }

    /// <summary>
    /// Щонайбільше одна на очко. Lv 1 звучить і в «Коментатора», 2 — лише «На повну»; фраза, яку чули менш як
    /// <see cref="PadelEve.Rest"/> матчі тому, теж лишається тільки «На повну».
    /// </summary>
    public static PadelSay? Reaction(PadelRules r, PadelState before, PadelReplay after, int t, string? hint, PadelNames n, PadelEve eve, Random rnd)
    {
        var m = after.State;
        var ev = after.LastEvents;
        bool Has(string k) => ev.Any(e => e.K == k);
        PadelSay Say(IReadOnlyList<PadelLine> pool, int lv, int w, int k = 0, PadelLine? prefer = null)
        {
            var line = eve.Pick(pool, rnd, prefer);
            var text = Fill(line.Text, n, w)
                .Replace("{S}", n.Slot(before.ServerSlot), StringComparison.Ordinal)
                .Replace("{Np}", PadelGlek.Points(k), StringComparison.Ordinal)
                .Replace("{Nx}", r.Points ? PadelGlek.Points(k) : $"{k} {PadelGlek.Pl(k, "гейм", "гейми", "геймів")}", StringComparison.Ordinal);
            return Make(line, eve.Fresh(line.Id) ? lv : 2, text: text);
        }

        var run = Run(m.Log, m.Log.Count - 1);
        var broke = m.Log.Count > Long && run == 1 && Run(m.Log, m.Log.Count - 2) >= Long;
        var served = Served(r, before, after);
        if (!m.Over)
        {
            string?[] moments = [broke ? "broken" : null, served > 0 ? "ace" : served < 0 ? "zero" : null,
                run == Long ? "run5" : null, hint == "Останній розіграш" ? "last" : null];
            foreach (var k in moments) if (k is not null && eve.Learned(k) is { } own) return own;
        }

        var setEv = ev.FirstOrDefault(e => e.K is "set" or "match" && e.T >= 0);
        var brk = ev.Any(e => e.K == "game" && e.Brk);
        if (setEv is not null && !r.Points && m.Sets.Count > 0)
        {
            var w = setEv.T;
            var last = m.Sets[^1];
            if (!last.Stb && last.Tb is null && last.G[1 - w] == 0 && last.G[w] >= r.SetTo) return Say(BagelPool, 1, w);
            if (brk) return Say(BreakPool, 1, w);
            if (Has("set") && rnd.Next(2) == 0) return Say(SetPool, 2, w);
            return null;
        }
        if (Has("match")) return null;
        if (Comeback(r, after)) return Say(ComebackPool, 1, t, after.Flow.LevelFrom);
        if (broke) return Say(BrokenPool, 1, t);
        if (served != 0) return Say(served > 0 ? AcePool : ZeroPool, 1, t);
        if (brk) return Say(BreakPool, 2, t);
        if (hint == "Матч-бол" || hint == "Сет-бол")
        {
            var team = PadelScore.Hint(m, r)?.Team ?? t;
            return hint == "Матч-бол" ? Say(MatchBallPool, 1, team) : Say(SetBallPool, 2, team);
        }
        if (ev.FirstOrDefault(e => e.K == "deuce") is { } d)
        {
            if (d.Decisive) return Say(GoldenPool, 2, t);
            if (d.N >= 3) return Say(DeucePool, d.N is 3 or 5 ? 1 : 2, t);
        }
        if (run is >= 3 and <= 7)
        {
            var i = run - 3;
            // Серія тримається свого: почав «Тріпл кіл!» — далі «Ультра кіл!», а не «А це вже нахабство»
            var chain = i is 1 or 2 ? Array.FindIndex(Runs[i - 1], l => l.Id == eve.Prev) : -1;
            var j = Say(Runs[i], 1, t, run, chain is 0 or 1 ? Runs[i][chain] : null);
            // Третє й четверте поспіль Глек у «Коментатора» частіше пропускає: інакше пауза між жартами з'їла б п'яте
            return i < 2 && rnd.Next(5) >= 2 ? j with { Lv = 2 } : j;
        }
        if (run >= 10 && run % 5 == 0) return Say(StreakPool, 1, t, run);
        if (Has("game") && rnd.Next(2) == 0) return Say(GamePool, 2, ev.First(e => e.K == "game").T);
        return null;
    }

    /// <summary>Очко скасували.</summary>
    public static PadelSay Undo(PadelEve eve, Random rnd) =>
        eve.Learned("undo") ?? Make(eve.Pick(UndoPool, rnd), rnd.Next(3) == 0 ? 1 : 2);

    /// <summary>Перерва між раундами турніру.</summary>
    public static PadelSay Rest(PadelEve eve, Random rnd) => eve.Learned("rest") ?? Make(eve.Pick(RestPool, rnd), 1, must: true);

    /// <summary>Давно ніхто не брав очка.</summary>
    public static PadelSay Hush(PadelEve eve, Random rnd) => eve.Learned("hush") ?? Make(eve.Pick(HushPool, rnd), 1, must: true);

    /// <summary>Годинник на руці показує забагато. Раз за матч і не тими самими словами кілька матчів поспіль — інакше null.</summary>
    public static PadelSay? Pulse(string name, int bpm, PadelEve eve, Random rnd)
    {
        var fresh = PulsePool.Where(l => eve.Fresh(l.Id)).ToArray();
        if (fresh.Length == 0 || PulsePool.Any(l => eve.Here(l.Id))) return null;
        var line = eve.Pick(fresh, rnd);
        return Make(line, 1, text: line.Text.Replace("{S}", name, StringComparison.Ordinal).Replace("{B}", bpm.ToString(), StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ глек сметани

    static readonly string[] Count = ["нуль", "один", "два", "три", "чотири", "п’ять", "шість", "сім", "вісім", "дев’ять", "десять"];
    static string Jars(int k) => $"{(k < Count.Length ? Count[k] : k.ToString())} {PadelGlek.Pl(k, "глек", "глеки", "глеків")}";

    /// <summary>Скільки сметани Глек виграв чи програв за вечір.</summary>
    static string Balance(int b, bool won) =>
        b == 0 ? "За вечір — по нулях."
        : b > 0 ? (won ? $"Плюс {Jars(b)} за вечір." : $"Але ще плюс {Jars(b)} за вечір.")
        : won ? $"Ще мінус {Jars(-b)}, але я відіграюсь." : $"Мінус {Jars(-b)} за вечір.";

    /// <summary>Перед матчем: на кого Глек ставить. Коли сметани вже чортма (чи повна хата) — раз за вечір каже й про це.</summary>
    public static PadelSay Bet(int w, PadelNames n, PadelEve eve, Random rnd)
    {
        IReadOnlyList<PadelLine> special = eve.Jars <= -3 ? BetLow : eve.Jars >= 3 ? BetHigh : [];
        var line = special.FirstOrDefault(l => !eve.Said(l.Id)) ?? eve.Pick(BetPool, rnd);
        return Make(line, 1, must: true, text: Fill(line.Text, n, w));
    }

    /// <summary>Після кінця матчу: чого навчили на кінець чи нічию, і чим скінчилась ставка.</summary>
    public static List<PadelSay> End(PadelState m, PadelNames n, PadelEve eve, Random rnd)
    {
        var list = new List<PadelSay>();
        var own = (m.Winner < 0 ? eve.Learned("draw") : null) ?? eve.Learned("end");
        if (own is not null) list.Add(own);
        if (eve.Bet is not { } w) return list;
        if (m.Winner < 0) list.Add(Make(eve.Pick(BetDraw, rnd), 1, must: true));
        else
        {
            var won = m.Winner == w;
            var line = eve.Pick(won ? BetWon : BetLost, rnd);
            var text = Fill(line.Text, n, w).Replace("{J}", Balance(eve.Jars + (won ? 1 : -1), won), StringComparison.Ordinal);
            list.Add(Make(line, 1, must: true, text: text));
        }
        return list;
    }

    // ------------------------------------------------------------------ фрази

    static readonly PadelLine Blood = Savor("Фьорст блад!");
    static readonly PadelLine Beer = "Нуль-п’ять! Світлого чи темного?";
    static readonly PadelLine Three = Woman("Та тру я, тру!");
    static readonly PadelLine SixSeven = Savor("Сікс севен!");
    static readonly PadelLine OhMy = Savor("Ооу маай!");
    static readonly PadelLine Tenth = Savor("Дев’ять чи десять — не чує баба!");

    /// <summary>Третє, четверте… сьоме очко поспіль. Перші дві фрази кожного кроку — ланцюжки: свій і з Доти.</summary>
    static readonly PadelLine[][] Runs =
    [
        ["Третє поспіль. Бог трійцю любить.", Savor("Тріпл кіл!")],
        ["Четверте. А це вже нахабство.", Savor("Ультра кіл!"), "Г’юстон, у нас проблеми!"],
        [Savor("П’яте! Донт пуш зе хорсес!"), Savor("Рампейдж!"), Savor("Астанавітєсь!")],
        ["Шосте. {L}, ау! Вас хоч хтось бачив?"],
        [Savor("Скотиняки!"), "{L}, тисніть еф."],
    ];

    static readonly PadelLine[] BrokenPool =
    [
        Savor("О! Живі! {W}, з поверненням."),
        Savor("А шо, так можна було?!"),
        Savor("Пакращення вже сьогодні!"),
        Savor("Оце так поворот!"),
    ];

    static readonly PadelLine[] AcePool =
    [
        "{S}: чотири з чотирьох на подачі. Двісті балів на НМТ!",
        "{S}: чотири з чотирьох на подачі. Так подавати можуть не тільки лиш усі. Мало хто може це робити!",
    ];

    static readonly PadelLine[] ZeroPool =
    [
        "{S}: нуль із чотирьох на подачі. Сідай, два!",
        Savor("{S}: нуль із чотирьох на подачі. Це фіаско, братан!"),
    ];

    static readonly PadelLine[] HushPool =
    [
        "Скоро вже буде Паска. А ви ще не подали.",
        "Поснули, чи шо?",
        Woman("Абонент поза зоною досяжності. Спробуйте пізніше."),
    ];

    static readonly PadelLine[] PulsePool =
    [
        "{S}, пульс {B}! Дихай.",
        "{S}, пульс {B}! Це падел чи кохання?",
    ];

    static readonly PadelLine[] RestPool =
    [
        "Перерва. Хто програв — по воду. Хто виграв — теж, бо нема чого задаватись.",
        "Рекламна пауза. Не перемикайтесь!",
        Savor("Перерва. А тоді давай по новій, Міша!"),
        "Хвилинка на воду. Хто програв — той несе пляшки.",
        "Перерва! Ковток води — і наступний раунд уже чекає.",
        "Ковтніть води — і далі. Глек розслаблятись не дає.",
        "Перепочиньте трохи. Ракетки на місці? Тоді скоро поїхали.",
        "Водичка, рушничок — і назад на корт.",
    ];

    static readonly PadelLine[] BetPool =
    [
        "Ставлю глек сметани: переможуть {W}.",
        "{W}, я на вас поставив глек сметани. Не підведіть!",
        "Чуйка каже: переможуть {W}. Глек сметани на кону.",
        "Глек сметани на стіл: переможуть {W}.",
        "{W}, на вас моя сметана. Домашня, між іншим!",
        "Я все порахував: переможуть {W}. Ставлю глек сметани.",
        "Не радьте мені нічого: переможуть {W}. Глек сметани!",
    ];

    static readonly PadelLine[] BetLow =
    [
        "Сметани лишилось на денці, та я впертий: переможуть {W}.",
        "Ставлю останню сметану. Ну, майже останню: переможуть {W}.",
    ];

    static readonly PadelLine[] BetHigh =
    [
        "Сметани вже повна хата. Ставлю ще глек: переможуть {W}.",
        "Сьогодні мені везе. Глек сметани: переможуть {W}.",
    ];

    static readonly PadelLine[] BetLost =
    [
        "Плакала моя сметана. {J}",
        "Прощавай, сметано! {J}",
        "{W}, а я ж у вас вірив! {J}",
        "Хто їв мою сметану? {J}",
        "Отак і живемо: ні сметани, ні поваги. {J}",
        "Сметана прокисла просто на очах. {J}",
    ];

    static readonly PadelLine[] BetWon =
    [
        "Шо я казав! {J}",
        "Сметана моя! {J}",
        "{W}, не дарма я у вас вірив. {J}",
        "Чуйка не підвела. {J}",
        "Вгадав! Несіть ложку. {J}",
        "Бачили? Вчіться, поки я живий. {J}",
    ];

    static readonly PadelLine[] BetDraw =
    [
        "Нічия. Сметану ділимо навпіл.",
        "Нічия. Сметана лишається в глеку, а я — при своїх.",
    ];

    static readonly PadelLine[] StreakPool =
    [
        "{Np} поспіль! {W} розігрілись, як пательня.",
        "{W} — {Np} поспіль. Хто їх зупинить?",
        "{W} не зупиняються: {Np} підряд.",
        "{Np} підряд. {W}, ви там не перегрійтесь.",
        "{W} у вогні: {Np} без відповіді.",
    ];

    static readonly PadelLine[] ComebackPool =
    [
        "Оце характер! {W} відіграли {Nx} — і знову рівно.",
        "{W} повернулись! Було мінус {Nx}, а тепер рівно.",
        "Камбек! {W} відіграли {Nx}.",
        "Рано раділи, {L}. {W} відіграли {Nx}.",
        "{W} як ті коти: впали — і знову на всі чотири лапи. Рівно!",
        "Гра починається спочатку! {W} відіграли {Nx}.",
    ];

    static readonly PadelLine[] DeucePool =
    [
        "Знову рівно. Я вже чайник поставив.",
        "Рівно. Цей гейм можна продавати як серіал.",
        "І знову рівно. Глек почав рахувати овець.",
        "Рівно. Хтось, будь ласка, виграйте вже цей гейм.",
        "Рівно! Такими темпами доведеться доплачувати за оренду.",
        "Знову сорок — сорок. Ви там часом не домовились?",
    ];

    static readonly PadelLine[] BreakPool =
    [
        "Брейк! Подача не врятувала.",
        "Брейк! {W} забрали чужу подачу.",
        "Брейк! {L}, подача була ваша — а гейм ні.",
        "Брейк! Хто подає — той не завжди виграє.",
        "Брейк! {W} вкрали гейм і навіть не червоніють.",
    ];

    static readonly PadelLine[] BagelPool =
    [
        "Сет усуху! Бублик — гарячий, з маком.",
        "Бублик! {L}, це вам до чаю.",
        "Сет на нуль! {W}, а ви жорсткі.",
        "Ні одного гейму! {L}, нічого, буває й таке.",
        "Бублик! Глек такого не бачив із минулого четверга.",
    ];

    static readonly PadelLine[] SetPool =
    [
        "{L}, нічого: в наступному сеті відіграєтесь.",
        "{W} забирають сет. Глек аплодує стоячи.",
        "Сет є! {W}, хто вам дозволив так грати?",
    ];

    static readonly PadelLine[] MatchBallPool =
    [
        "Хто нервує — дихайте.",
        "{W}, не розплескайте.",
        "{L}, саме час творити дива.",
        "Глек затамував подих.",
        "Один розіграш до слави.",
    ];

    static readonly PadelLine[] SetBallPool =
    [
        "{W}, не розгубіть.",
        "{L}, тримайтеся.",
        "Найцікавіше починається.",
        "Не поспішайте — м’яч нікуди не втече.",
    ];

    static readonly PadelLine[] GoldenPool =
    [
        "Один розіграш — і все вирішиться.",
        "Приймаючі, обирайте бік з розумом.",
        "Тиша на корті.",
        "На кону цілий гейм.",
        "Зараз хтось стане героєм.",
    ];

    static readonly PadelLine[] UndoPool =
    [
        "Передумали? Повертаю. Я нікому не скажу.",
        "Скасовано. Глек нічого не бачив.",
        "Добре, переграємо. Ніби нічого й не було.",
        "Відмотуємо назад. Хто там помилився — признавайтесь.",
        "Повертаю. Головне — чесність.",
        "Скасовано. Хтось тицьнув не туди, буває.",
    ];

    static readonly PadelLine[] GamePool =
    [
        "{W} складають гейм у кишеню.",
        "{L}, наступний гейм ваш. Мабуть.",
        "{W} працюють, як годинник.",
        "{L}, Глек у вас вірить. Трошки.",
        "Акуратно, без зайвих рухів. {W} задоволені.",
    ];

    /// <summary>Жарти без імен — їх озвучують ще на старті сервера.</summary>
    public static IEnumerable<PadelSay> Common() =>
        new[] { [Blood, Beer, Three, SixSeven, OhMy, Tenth], BrokenPool, HushPool, RestPool, BetDraw, DeucePool, MatchBallPool, SetBallPool, GoldenPool,
                UndoPool, BagelPool, BreakPool, GamePool, SetPool }.Concat(Runs)
            .SelectMany(p => p).Where(l => !l.Text.Contains('{')).Select(l => Make(l, 1));
}

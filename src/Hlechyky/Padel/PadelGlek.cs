namespace Hlechyky.Padel;

/// <summary>
/// Частина оголошення Глека. K — що це: pt (рахунок після очка), srv (хто подає), game (гейм, сет, тайбрейк),
/// ends (зміна сторін), hint (матч-бол, сет-бол, брейк-пойнт, золоте, останній розіграш), match (старт і кінець матчу,
/// п'єдестал), pairs (пари раунду й хто відпочиває), table (хто веде після раунду), clock (оренда), joke (жарт),
/// ask (відповідь на «Скільки?» — звучить завжди). Lv — лише для жартів: 1 — і в «Коментатора», 2 — лише «На повну».
/// Телефон, що говорить, сам пропускає вимкнене в його налаштуваннях.
/// </summary>
public sealed record PadelSay(string K, string Text, int Lv = 0);

/// <summary>Імена для фраз: команда (називний), команда після «проти» / «на користь» (родовий), гравець за слотом.</summary>
public sealed record PadelNames(Func<int, string> Team, Func<int, string> Gen, Func<string, string> Slot);

/// <summary>
/// Що каже Глек на табло — частинами (<see cref="PadelSay"/>). Чисто: жарти обирає переданий <see cref="Random"/>,
/// а матч сіє його з номера матчу й довжини журналу (<see cref="Seed"/>) — тож фразу наступного очка можна скласти
/// й озвучити наперед, і вона збіжеться з тією, що прозвучить.
/// </summary>
public static class PadelGlek
{
    static readonly string[] Words = ["нуль", "п’ятнадцять", "тридцять", "сорок"];

    public const string VoiceTest = "Глек на корті. Рахую, підказую й трохи підколюю.";

    public static int Seed(long matchId, int journal, int salt) => unchecked((int)(matchId * 7919 + journal * 104729 + salt * 1299709));

    // ------------------------------------------------------------------ рахунок

    /// <summary>Рахунок у геймі з боку того, хто подає: «тридцять — п’ятнадцять», «Рівно», «Перевага: …», числа в тайбрейку й на очки.</summary>
    public static string Pt(PadelState m, PadelRules r, PadelNames n)
    {
        var s = m.ServerTeam;
        if (r.Points || m.Tb) return $"{m.Pts[s]} — {m.Pts[1 - s]}";
        if (m.Pts[0] >= 3 && m.Pts[1] >= 3) return m.Pts[0] == m.Pts[1] ? "Рівно" : $"Перевага: {n.Team(m.Pts[0] > m.Pts[1] ? 0 : 1)}";
        return $"{Words[Math.Min(3, m.Pts[s])]} — {Words[Math.Min(3, m.Pts[1 - s])]}";
    }

    /// <summary>«Ведуть 4 — 3.» / «3 — 3.» / «4 — 3 на користь …» — з боку команди <paramref name="w"/>.</summary>
    static string Tally(int[] g, int w, PadelNames n, string lead, string level, string other) =>
        g[0] == g[1] ? string.Format(level, g[0])
            : g[w] > g[1 - w] ? string.Format(lead, g[w], g[1 - w])
                : string.Format(other, g[1 - w], g[w], n.Gen(1 - w));

    static string SetScore(PadelSet s, int w) => $"{s.G[w]} — {s.G[1 - w]}";

    /// <summary>Кінець матчу: «Кінець! 20 — 12. Перемогли …» на очки, «Матч! Перемогли …: 6 — 4, 7 — 5.» у сетах.</summary>
    public static string End(PadelState m, PadelRules r, PadelNames n)
    {
        var w = m.Winner;
        if (r.Points)
            return w < 0 ? $"Кінець! Нічия, {m.Pts[0]} — {m.Pts[1]}." : $"Кінець! {m.Pts[w]} — {m.Pts[1 - w]}. Перемогли {n.Team(w)}.";
        if (w < 0) return "Кінець! Нічия.";
        var sets = m.Sets.Count == 0 ? "" : ": " + string.Join(", ", m.Sets.Select(s => SetScore(s, w)));
        return $"Матч! Перемогли {n.Team(w)}{sets}.";
    }

    static string Names(IReadOnlyList<string> xs) =>
        xs.Count == 1 ? xs[0] : string.Join(", ", xs.Take(xs.Count - 1)) + " і " + xs[^1];

    // ------------------------------------------------------------------ після дій

    /// <summary>
    /// Після очка команді <paramref name="t"/>: головне (рахунок, гейм, сет, матч), підказка, жарт, зміна сторін, хто
    /// подає — у такому порядку: подавач — наостанок, бо по ньому й починають наступний розіграш.
    /// </summary>
    public static List<PadelSay> Point(PadelRules r, PadelState before, PadelReplay after, int t, PadelNames n, Random rnd)
    {
        var m = after.State;
        var ev = after.LastEvents;
        bool Has(string k) => ev.Any(e => e.K == k);
        var list = new List<PadelSay>();
        var tail = new List<PadelSay>();
        if (Has("match")) list.Add(new("match", End(m, r, n)));
        else if (ev.FirstOrDefault(e => e.K == "set") is { } st)
        {
            var w = st.T;
            var text = $"Сет — {n.Team(w)}, {SetScore(m.Sets[^1], w)}.";
            if (m.Won[0] + m.Won[1] >= 2)
                text += " " + Tally(m.Won, w, n, "Ведуть по сетах {0} — {1}.", "По сетах {0} — {0}.", "По сетах {0} — {1} на користь {2}.");
            list.Add(new("game", text));
            if (Has("stb")) list.Add(new("game", "Супертайбрейк до десяти!"));
        }
        else if (ev.FirstOrDefault(e => e.K == "game") is { } g)
        {
            list.Add(new("game", $"Гейм — {n.Team(g.T)}. " + Tally(m.Games, g.T, n, "Ведуть {0} — {1}.", "{0} — {0}.", "{0} — {1} на користь {2}.")));
            if (Has("tb")) list.Add(new("game", "Тайбрейк до семи!"));
        }
        else
        {
            list.Add(new("pt", Pt(m, r, n)));
            if (ev.FirstOrDefault(e => e.K == "deuce") is { Decisive: true })
                list.Add(new("hint", r.Deuce == "star" ? "Вирішальне очко." : "Золоте очко."));
        }
        string? hint = null;
        if (!m.Over && PadelScore.Hint(m, r) is { } h && h.Text is "Матч-бол" or "Сет-бол" or "Брейк-пойнт" or "Останній розіграш"
            && PadelScore.Hint(before, r)?.Text != h.Text)
        {
            hint = h.Text;
            list.Add(new("hint", h.Text + "."));
        }
        if (Joke(r, after, t, hint, n, rnd) is { } j) list.Add(j);
        if (Has("ends")) tail.Add(new("ends", "Зміна сторін."));
        if (!m.Over && m.ServerSlot != before.ServerSlot)
            tail.Add(new("srv", (Has("set") ? "Новий сет. " : "") + $"Подає {n.Slot(m.ServerSlot)}."));
        list.AddRange(tail);
        return list;
    }

    /// <summary>Після «скасувати»: жарт (якщо випав) і рахунок, що тепер.</summary>
    public static List<PadelSay> Undo(PadelRules r, PadelState m, PadelNames n, Random rnd)
    {
        var list = new List<PadelSay> { new("joke", Pick(UndoPool, rnd), rnd.Next(3) == 0 ? 1 : 2) };
        list.Add(m.Over ? new("match", End(m, r, n)) : new("pt", Pt(m, r, n)));
        return list;
    }

    /// <summary>Старт матчу: пари (у турнірі — з раундом і тими, хто відпочиває) і перший подавач.</summary>
    public static List<PadelSay> Start(PadelState m, PadelNames n, string? round, IReadOnlyList<string> sit)
    {
        var list = new List<PadelSay>();
        if (round is null) list.Add(new("match", $"Нова гра! {n.Team(0)} проти {n.Gen(1)}."));
        else
        {
            list.Add(new("pairs", $"{round}. {n.Team(0)} проти {n.Gen(1)}."));
            if (sit.Count > 0) list.Add(new("pairs", (sit.Count == 1 ? "Відпочиває " : "Відпочивають ") + Names(sit) + "."));
        }
        list.Add(new("srv", $"Першим подає {n.Slot(m.ServerSlot)}."));
        return list;
    }

    /// <summary>«Глеку, скільки?» — увесь рахунок одним реченням-двома.</summary>
    public static List<PadelSay> Recap(PadelRules r, PadelState m, PadelNames n)
    {
        if (m.Over) return [new("ask", End(m, r, n))];
        var parts = new List<string>();
        if (r.Points) parts.Add($"{n.Team(0)} — {m.Pts[0]}, {n.Team(1)} — {m.Pts[1]}.");
        else
        {
            if (m.Won[0] + m.Won[1] > 0)
                parts.Add(m.Won[0] == m.Won[1] ? $"По сетах {m.Won[0]} — {m.Won[1]}." : Lead(m.Won, n, "По сетах"));
            if (m.SuperTb) parts.Add($"Супертайбрейк: {m.Pts[m.ServerTeam]} — {m.Pts[1 - m.ServerTeam]}.");
            else
            {
                parts.Add(m.Games[0] == m.Games[1] ? $"У сеті {m.Games[0]} — {m.Games[1]}." : Lead(m.Games, n, "У сеті"));
                if (m.Tb) parts.Add($"Тайбрейк: {m.Pts[m.ServerTeam]} — {m.Pts[1 - m.ServerTeam]}.");
                else if (m.Pts[0] + m.Pts[1] > 0)
                {
                    var pt = Pt(m, r, n);
                    parts.Add(pt == "Рівно" ? "У геймі рівно." : pt.StartsWith("Перевага", StringComparison.Ordinal) ? pt + "." : $"У геймі {pt}.");
                }
            }
        }
        parts.Add($"Подає {n.Slot(m.ServerSlot)}.");
        return [new("ask", string.Join(" ", parts))];
    }

    static string Lead(int[] x, PadelNames n, string what)
    {
        var w = x[0] > x[1] ? 0 : 1;
        return $"{what} {x[w]} — {x[1 - w]} на користь {n.Gen(w)}.";
    }

    // ------------------------------------------------------------------ турнір: після матчу

    /// <summary>Перерва між раундами (жарт, звучить і в «Коментатора»).</summary>
    public static PadelSay Rest(Random rnd) => new("joke", Pick(RestPool, rnd), 1);

    /// <summary>Хто веде після раунду: «Після раунду 3 попереду Влад — 52 очки.»</summary>
    public static PadelSay Leader(int round, string name, string value) => new("table", $"Після раунду {round} попереду {name} — {value}.");

    /// <summary>Усі раунди зіграно — п'єдестал за таблицею (турнір завершує організатор, тож «попереду», а не «переміг»).</summary>
    public static PadelSay Podium(IReadOnlyList<(string Name, string Value)> top)
    {
        var text = "Усі раунди зіграно!";
        if (top.Count > 0) text += $" Попереду {top[0].Name} — {top[0].Value}.";
        if (top.Count > 1) text += $" Друге місце — {top[1].Name}.";
        if (top.Count > 2) text += $" Третє — {top[2].Name}.";
        return new("match", text);
    }

    public static string Points(int k) => $"{k} {Pl(k, "очко", "очки", "очок")}";

    public static string Pl(int k, string one, string few, string many)
    {
        int a = Math.Abs(k) % 100, b = a % 10;
        return a is >= 11 and <= 14 ? many : b == 1 ? one : b is >= 2 and <= 4 ? few : many;
    }

    // ------------------------------------------------------------------ жарти

    /// <summary>
    /// Щонайбільше один жарт на дію. Lv 1 — яскраве (серія з 5, камбек, третє «рівно», брейк на сет, сет усуху,
    /// матч-бол) — звучить і в «Коментатора»; Lv 2 — дрібніше, лише «На повну».
    /// </summary>
    static PadelSay? Joke(PadelRules r, PadelReplay after, int t, string? hint, PadelNames n, Random rnd)
    {
        var m = after.State;
        var ev = after.LastEvents;
        bool Has(string k) => ev.Any(e => e.K == k);
        PadelSay Say(string[] pool, int lv, int w, int k = 0) => new("joke", Fill(Pick(pool, rnd), n, w, k, r.Points), lv);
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
        var from = after.Flow.LevelFrom;
        if (from >= (r.Points ? 5 : 3)) return Say(ComebackPool, 1, t, from);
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
        var run = 0;
        for (var i = m.Log.Count - 1; i >= 0 && m.Log[i] == t; i--) run++;
        switch (run)
        {
            case 3: return Say(StreakPool, 2, t, run);
            case 4: return Say(RegroupPool, 2, t, run);
            case 5 or 7 or 10:
            case > 10 when run % 5 == 0:
                return Say(rnd.Next(2) == 0 ? StreakPool : RegroupPool, 1, t, run);
        }
        if (Has("game") && rnd.Next(2) == 0) return Say(GamePool, 2, ev.First(e => e.K == "game").T);
        return null;
    }

    static string Pick(string[] pool, Random rnd) => pool[rnd.Next(pool.Length)];

    /// <summary>{W} — команда, що відзначилась, {L} — інша; {Np} — «5 очок», {Nx} — «3 гейми» (у грі на очки — очки).</summary>
    static string Fill(string s, PadelNames n, int w, int k, bool points) => s
        .Replace("{W}", n.Team(w), StringComparison.Ordinal)
        .Replace("{L}", n.Team(1 - w), StringComparison.Ordinal)
        .Replace("{Np}", Points(k), StringComparison.Ordinal)
        .Replace("{Nx}", points ? Points(k) : $"{k} {Pl(k, "гейм", "гейми", "геймів")}", StringComparison.Ordinal);

    static readonly string[] StreakPool =
    [
        "{Np} поспіль! {W} розігрілись, як пательня.",
        "{W} — {Np} поспіль. Хто їх зупинить?",
        "{W} не зупиняються: {Np} підряд.",
        "{Np} підряд. {W}, ви там не перегрійтесь.",
        "Оце серія! {W} забирають усе, що летить.",
        "{W} у вогні: {Np} без відповіді.",
    ];

    static readonly string[] RegroupPool =
    [
        "{Np} поспіль віддали. {L}, зберіться!",
        "{L}, зберіться! Ще трохи — і Глек почне вас жаліти.",
        "{L}, ау! Прокидаємось, корт уже не спить.",
        "{L}, вдихнули, видихнули — і зберіться.",
        "Так, {L}: ракетку — в руку, голову — на місце. Зберіться!",
        "{L}, м’яч не кусається. Зберіться.",
    ];

    static readonly string[] ComebackPool =
    [
        "Оце характер! {W} відіграли {Nx} — і знову рівно.",
        "{W} повернулись! Було мінус {Nx}, а тепер рівно.",
        "Камбек! {W} відіграли {Nx}.",
        "Рано раділи, {L}. {W} відіграли {Nx}.",
        "{W} як ті коти: впали — і знову на всі чотири лапи. Рівно!",
        "Гра починається спочатку! {W} відіграли {Nx}.",
    ];

    static readonly string[] DeucePool =
    [
        "Знову рівно. Я вже чайник поставив.",
        "Рівно. Цей гейм можна продавати як серіал.",
        "І знову рівно. Глек почав рахувати овець.",
        "Рівно. Хтось, будь ласка, виграйте вже цей гейм.",
        "Рівно! Такими темпами доведеться доплачувати за оренду.",
        "Знову сорок — сорок. Ви там часом не домовились?",
    ];

    static readonly string[] BreakPool =
    [
        "Брейк! Подача не врятувала.",
        "Брейк! {W} забрали чужу подачу.",
        "Брейк! {L}, подача була ваша — а гейм ні.",
        "Брейк! Хто подає — той не завжди виграє.",
        "Брейк! {W} вкрали гейм і навіть не червоніють.",
    ];

    static readonly string[] BagelPool =
    [
        "Сет усуху! Бублик — гарячий, з маком.",
        "Бублик! {L}, це вам до чаю.",
        "Сет на нуль! {W}, а ви жорсткі.",
        "Ні одного гейму! {L}, нічого, буває й таке.",
        "Бублик! Глек такого не бачив із минулого четверга.",
    ];

    static readonly string[] SetPool =
    [
        "{L}, нічого: в наступному сеті відіграєтесь.",
        "{W} забирають сет. Глек аплодує стоячи.",
        "Сет є! {W}, хто вам дозволив так грати?",
    ];

    static readonly string[] MatchBallPool =
    [
        "Хто нервує — дихайте.",
        "{W}, не розплескайте.",
        "{L}, саме час творити дива.",
        "Глек затамував подих.",
        "Один розіграш до слави.",
    ];

    static readonly string[] SetBallPool =
    [
        "{W}, не розгубіть.",
        "{L}, тримайтеся.",
        "Найцікавіше починається.",
        "Не поспішайте — м’яч нікуди не втече.",
    ];

    static readonly string[] GoldenPool =
    [
        "Один розіграш — і все вирішиться.",
        "Приймаючі, обирайте бік з розумом.",
        "Тиша на корті.",
        "На кону цілий гейм.",
        "Зараз хтось стане героєм.",
    ];

    static readonly string[] UndoPool =
    [
        "Передумали? Повертаю. Я нікому не скажу.",
        "Скасовано. Глек нічого не бачив.",
        "Добре, переграємо. Ніби нічого й не було.",
        "Відмотуємо назад. Хто там помилився — признавайтесь.",
        "Повертаю. Головне — чесність.",
        "Скасовано. Хтось тицьнув не туди, буває.",
    ];

    static readonly string[] RestPool =
    [
        "Хвилинка на воду. Хто програв — той несе пляшки.",
        "Перерва! Ковток води — і наступний раунд уже чекає.",
        "Ковтніть води — і далі. Глек розслаблятись не дає.",
        "Перепочиньте трохи. Ракетки на місці? Тоді скоро поїхали.",
        "Водичка, рушничок — і назад на корт.",
    ];

    static readonly string[] GamePool =
    [
        "{W} складають гейм у кишеню.",
        "{L}, наступний гейм ваш. Мабуть.",
        "{W} працюють, як годинник.",
        "{L}, Глек у вас вірить. Трошки.",
        "Акуратно, без зайвих рухів. {W} задоволені.",
    ];

    /// <summary>Фрази без імен — їх варто озвучити ще на старті сервера: «x — y» гейму, тайбрейку, службові, жарти.</summary>
    public static IEnumerable<string> CommonPhrases()
    {
        foreach (var a in Words) foreach (var b in Words) yield return $"{a} — {b}";
        for (var a = 0; a <= 10; a++) for (var b = 0; b <= 10; b++) yield return $"{a} — {b}";
        yield return "Рівно";
        foreach (var s in new[] { "Золоте очко.", "Вирішальне очко.", "Матч-бол.", "Сет-бол.", "Брейк-пойнт.", "Останній розіграш.",
                     "Зміна сторін.", "Тайбрейк до семи!", "Супертайбрейк до десяти!", "Кінець! Нічия.", VoiceTest })
            yield return s;
        foreach (var pool in new[] { DeucePool, MatchBallPool, SetBallPool, GoldenPool, UndoPool, RestPool, BagelPool, BreakPool, GamePool, SetPool })
            foreach (var s in pool.Where(x => !x.Contains('{')))
                yield return s;
    }
}

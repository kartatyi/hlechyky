using System.Text.Json.Serialization;

namespace Hlechyky.Padel;

/// <summary>
/// Частина оголошення Глека. K — що це: pt (рахунок після очка), srv (хто подає), game (гейм, сет, тайбрейк),
/// ends (зміна сторін), hint (матч-бол, сет-бол, брейк-пойнт, золоте, останній розіграш), match (старт і кінець матчу,
/// п'єдестал), pairs (пари раунду й хто відпочиває), table (хто веде після раунду), clock (оренда), joke (жарт),
/// ask (відповідь на «Скільки?» — звучить завжди). Lv — лише для жартів: 1 — і в «Коментатора», 2 — лише «На повну».
/// Must — жарт, що не чекає паузи між жартами («Сікс севен!», ставка на сметану, чого навчили). V — хто й як каже:
/// null — Глек, як рахунок, j — Глек жартує, s — смакує мем, w — жіночий голос, r — чийсь запис (Rec — який).
/// By — хто навчив цієї фрази. Телефон, що говорить, сам пропускає вимкнене в його налаштуваннях.
/// </summary>
public sealed record PadelSay(string K, string Text, int Lv = 0, string? V = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Must = false, string? By = null, string? Rec = null)
{
    /// <summary>Котра це фраза зі списку жартів — для пам'яті вечора (<see cref="PadelJoked"/>).</summary>
    [JsonIgnore] public string? Id { get; init; }
}

/// <summary>Імена для фраз: команда (називний), команда після «проти» / «на користь» (родовий), гравець за слотом.</summary>
public sealed record PadelNames(Func<int, string> Team, Func<int, string> Gen, Func<string, string> Slot);

/// <summary>
/// Що каже Глек на табло — частинами (<see cref="PadelSay"/>); жарти — у <see cref="PadelJokes"/>. Чисто: жарти обирає
/// переданий <see cref="Random"/>, а матч сіє його з номера матчу й довжини журналу (<see cref="Seed"/>) — тож фразу
/// наступного очка можна скласти й озвучити наперед, і вона збіжеться з тією, що прозвучить.
/// </summary>
public static class PadelGlek
{
    static readonly string[] Words = ["нуль", "п’ятнадцять", "тридцять", "сорок"];

    public const string VoiceTest = "Глек на корті. Рахую, підказую й трохи підколюю.";

    /// <summary>Перемішано: у сусідніх сідів перше число <see cref="Random"/> майже однакове, і ставка ходила б по колу.</summary>
    public static int Seed(long matchId, int journal, int salt)
    {
        var x = unchecked((ulong)matchId * 0x9E3779B97F4A7C15 + (ulong)journal * 0xBF58476D1CE4E5B9 + (ulong)salt * 0x94D049BB133111EB);
        x = unchecked((x ^ (x >> 30)) * 0xBF58476D1CE4E5B9);
        x = unchecked((x ^ (x >> 27)) * 0x94D049BB133111EB);
        return (int)((x ^ (x >> 31)) & int.MaxValue);
    }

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
    /// Після очка команді <paramref name="t"/>: головне (рахунок, гейм, сет, матч), мем на рахунок, підказка, реакція на
    /// гру, зміна сторін, хто подає — у такому порядку: подавач — наостанок, бо по ньому й починають наступний розіграш.
    /// </summary>
    public static List<PadelSay> Point(PadelRules r, PadelState before, PadelReplay after, int t, PadelNames n, Random rnd, PadelEve? eve = null)
    {
        eve ??= PadelEve.None;
        var m = after.State;
        var ev = after.LastEvents;
        bool Has(string k) => ev.Any(e => e.K == k);
        var list = new List<PadelSay>();
        var tail = new List<PadelSay>();
        var memes = PadelJokes.Score(r, before, after, t, eve);
        if (Has("match"))
        {
            list.Add(new("match", End(m, r, n)));
            list.AddRange(memes);
        }
        else if (ev.FirstOrDefault(e => e.K == "set") is { } st)
        {
            var w = st.T;
            var text = $"Сет — {n.Team(w)}, {SetScore(m.Sets[^1], w)}.";
            if (m.Won[0] + m.Won[1] >= 2)
                text += " " + Tally(m.Won, w, n, "Ведуть по сетах {0} — {1}.", "По сетах {0} — {0}.", "По сетах {0} — {1} на користь {2}.");
            list.Add(new("game", text));
            list.AddRange(memes);
            if (Has("stb")) list.Add(new("game", "Супертайбрейк до десяти!"));
        }
        else if (ev.FirstOrDefault(e => e.K == "game") is { } g)
        {
            list.Add(new("game", $"Гейм — {n.Team(g.T)}. " + Tally(m.Games, g.T, n, "Ведуть {0} — {1}.", "{0} — {0}.", "{0} — {1} на користь {2}.")));
            list.AddRange(memes);
            if (Has("tb")) list.Add(new("game", "Тайбрейк до семи!"));
        }
        else
        {
            list.Add(new("pt", Pt(m, r, n)));
            list.AddRange(memes);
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
        if (memes.Count == 0 && PadelJokes.Reaction(r, before, after, t, hint, n, eve, rnd) is { } j) list.Add(j);
        if (m.Over) list.AddRange(PadelJokes.End(m, n, eve, rnd));
        if (Has("ends")) tail.Add(new("ends", "Зміна сторін."));
        if (!m.Over && m.ServerSlot != before.ServerSlot)
            tail.Add(new("srv", (Has("set") ? "Новий сет. " : "") + $"Подає {n.Slot(m.ServerSlot)}."));
        list.AddRange(tail);
        return list;
    }

    /// <summary>Після «скасувати»: жарт і рахунок, що тепер.</summary>
    public static List<PadelSay> Undo(PadelRules r, PadelState m, PadelNames n, Random rnd, PadelEve? eve = null) =>
        [PadelJokes.Undo(eve ?? PadelEve.None, rnd), m.Over ? new("match", End(m, r, n)) : new("pt", Pt(m, r, n))];

    /// <summary>
    /// Старт матчу: пари (у турнірі — з раундом і тими, хто відпочиває), ставка на сметану (чи чого навчили на початок)
    /// і перший подавач.
    /// </summary>
    public static List<PadelSay> Start(PadelState m, PadelNames n, string? round, IReadOnlyList<string> sit, Random rnd, PadelEve? eve = null)
    {
        eve ??= PadelEve.None;
        var list = new List<PadelSay>();
        if (round is null) list.Add(new("match", $"Нова гра! {n.Team(0)} проти {n.Gen(1)}."));
        else
        {
            list.Add(new("pairs", $"{round}. {n.Team(0)} проти {n.Gen(1)}."));
            if (sit.Count > 0) list.Add(new("pairs", (sit.Count == 1 ? "Відпочиває " : "Відпочивають ") + Names(sit) + "."));
        }
        if (eve.Learned("start") is { } own) list.Add(own);
        else if (eve.Bet is { } w) list.Add(PadelJokes.Bet(w, n, eve, rnd));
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

    /// <summary>Фрази без імен — їх варто озвучити ще на старті сервера: «x — y» гейму, тайбрейку, службові, жарти.</summary>
    public static IEnumerable<PadelSay> CommonPhrases() => Service().Select(s => new PadelSay("pt", s)).Concat(PadelJokes.Common());

    static IEnumerable<string> Service()
    {
        foreach (var a in Words) foreach (var b in Words) yield return $"{a} — {b}";
        for (var a = 0; a <= 10; a++) for (var b = 0; b <= 10; b++) yield return $"{a} — {b}";
        yield return "Рівно";
        foreach (var s in new[] { "Золоте очко.", "Вирішальне очко.", "Матч-бол.", "Сет-бол.", "Брейк-пойнт.", "Останній розіграш.",
                     "Зміна сторін.", "Тайбрейк до семи!", "Супертайбрейк до десяти!", "Кінець! Нічия.", VoiceTest })
            yield return s;
    }
}

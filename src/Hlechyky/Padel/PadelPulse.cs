using System.Globalization;
using Hlechyky.Games;

namespace Hlechyky.Padel;

/// <summary>Шматок пульсу: час першого заміру й удари з кроком <see cref="PadelPulse.Step"/> (null — заміру нема).</summary>
public sealed record PadelPulseLine(DateTimeOffset From, int?[] V);

/// <summary>
/// ❤️ Пульс гравця по часу — середнє за кожні 10 секунд, поки на годиннику відкрита Падельня. З нього обидва графіки: за
/// матч (на табло, у статистиці) і за вечір (у вкладці «Я» — його бачить лише сам гравець).
/// </summary>
public sealed class PadelPulse
{
    /// <summary>Крок, секунд: замір — середнє за стільки.</summary>
    public const int Step = 10;
    /// <summary>Скільки замірів за раз: 6 годин без зв'язку.</summary>
    public const int MaxBatch = 2160;
    const string Schema = """
        CREATE TABLE IF NOT EXISTS padel_pulse(
            pid TEXT NOT NULL, t INTEGER NOT NULL, bpm INTEGER NOT NULL, PRIMARY KEY(pid, t)) WITHOUT ROWID;
        """;

    readonly Db _db;
    readonly IClock _clock;
    readonly PadelMatches _matches;

    public PadelPulse(Db db, PadelMatches matches, IClock clock)
    {
        (_db, _matches, _clock) = (db, matches, clock);
        _db.With(c =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = Schema;
            return cmd.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// Заміри з годинника: останній зроблено <paramref name="ago"/> секунд тому, решта — по 10 с раніше; 0 — заміру нема.
    /// Час лягає на сітку по 10 с, тож надіслане вдруге нічого не псує.
    /// </summary>
    public int Add(string pid, IReadOnlyList<int> bpm, int ago)
    {
        if (bpm.Count is 0 or > MaxBatch || ago is < 0 or > 6 * 3600) return 0;
        var last = (_clock.UtcNow.ToUnixTimeSeconds() - ago) / Step;
        var good = bpm.Select((v, i) => (T: (last - (bpm.Count - 1 - i)) * Step, V: v)).Where(x => x.V is >= 30 and <= 240).ToList();
        if (good.Count == 0) return 0;
        _db.With(c =>
        {
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO padel_pulse(pid, t, bpm) VALUES($p, $t, $b) ON CONFLICT(pid, t) DO UPDATE SET bpm = excluded.bpm";
            var t = cmd.Parameters.Add("$t", Microsoft.Data.Sqlite.SqliteType.Integer);
            var b = cmd.Parameters.Add("$b", Microsoft.Data.Sqlite.SqliteType.Integer);
            cmd.Parameters.AddWithValue("$p", pid);
            foreach (var x in good) { t.Value = x.T; b.Value = x.V; cmd.ExecuteNonQuery(); }
            tx.Commit();
            return good.Count;
        });
        return good.Count;
    }

    List<(long T, int V)> Read(string pid, long from, long to) => _db.With(c =>
    {
        using var q = c.CreateCommand();
        q.CommandText = "SELECT t, bpm FROM padel_pulse WHERE pid = $p AND t >= $a AND t <= $b ORDER BY t";
        q.Parameters.AddWithValue("$p", pid);
        q.Parameters.AddWithValue("$a", from);
        q.Parameters.AddWithValue("$b", to);
        using var r = q.ExecuteReader();
        var list = new List<(long, int)>();
        while (r.Read()) list.Add((r.GetInt64(0), r.GetInt32(1)));
        return list;
    });

    static PadelPulseLine? Lay(List<(long T, int V)> rows)
    {
        if (rows.Count < 2) return null;
        var a = rows[0].T;
        var v = new int?[(rows[^1].T - a) / Step + 1];
        foreach (var (t, b) in rows) v[(t - a) / Step] = b;
        return new(DateTimeOffset.FromUnixTimeSeconds(a), v);
    }

    /// <summary>Пульс за проміжок (матч) або null — годинника на руці не було.</summary>
    public PadelPulseLine? Line(string pid, DateTimeOffset from, DateTimeOffset to) =>
        Lay(Read(pid, from.ToUnixTimeSeconds(), to.ToUnixTimeSeconds()));

    /// <summary>
    /// Вечір за графіком: увесь пульс того дня (за Києвом) і матчі гравця поверх нього. Без дня — останній, коли годинник
    /// щось міряв. days — які ще є, найновіші перші.
    /// </summary>
    public object? Evening(string pid, string? day)
    {
        var days = _db.With(c =>
        {
            using var q = c.CreateCommand();
            q.CommandText = "SELECT DISTINCT t / 3600 FROM padel_pulse WHERE pid = $p ORDER BY 1 DESC";
            q.Parameters.AddWithValue("$p", pid);
            using var r = q.ExecuteReader();
            var list = new List<string>();
            while (r.Read())
                if (Days.Of(DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0) * 3600)) is var d && !list.Contains(d)) list.Add(d);
            return list;
        });
        if (days.Count == 0) return null;
        day = day is not null && days.Contains(day) ? day : days[0];
        var date = DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        long Utc(DateTime d) => new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(d, Days.Kyiv), TimeSpan.Zero).ToUnixTimeSeconds();
        var rows = Read(pid, Utc(date), Utc(date.AddDays(1)) - 1);
        if (Lay(rows) is not { } line) return null;
        long a = rows[0].T, b = rows[^1].T;
        var games = _matches.Played(pid, DateTimeOffset.FromUnixTimeSeconds(a), DateTimeOffset.FromUnixTimeSeconds(b + Step));
        return new
        {
            day, days = days.Take(30), start = line.From, step = Step, v = line.V,
            avg = (int)Math.Round(rows.Average(x => x.V)), max = rows.Max(x => x.V),
            kcal = games.Sum(g => g.Kcal ?? 0), sec = games.Sum(g => (int)(g.To - g.From).TotalSeconds),
            matches = games.Select(g => new
            {
                id = g.Id, from = (int)(g.From.ToUnixTimeSeconds() - a), to = (int)(g.To.ToUnixTimeSeconds() - a), score = g.Score, won = g.Won,
            }),
        };
    }
}

/// <summary>Матч на графіку вечора: Won — 1 виграв, -1 програв, 0 — нічия чи ще грають; Score — з боку гравця.</summary>
public sealed record PadelPlayed(string Id, DateTimeOffset From, DateTimeOffset To, string Score, int Won, int? Kcal);

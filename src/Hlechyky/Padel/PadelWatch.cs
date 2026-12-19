using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Hlechyky.Games;

namespace Hlechyky.Padel;

public sealed record PadelWatchClaim(string? Code);
public sealed record PadelWatchUnlink(string? Id);
public sealed record PadelWatchAct(string? Id, string? A, int? T, int? Seq);
public sealed record PadelWatchHr(string? Id, int Avg, int Max, int? Kcal, int Sec);

/// <summary>
/// ⌚ Годинник на корті (Garmin Connect IQ): очко, скасувати, «Скільки?» і пульс за матч — без телефона в руках.
/// Годинник не входить паролем: він просить код (<see cref="Pair"/>), людина вводить його на сайті
/// (<see cref="Claim"/>), і ключ годинника стає ключем цього акаунта. У базі — лише SHA-256 ключа.
/// Годинник ходить через телефон (Garmin Connect), тож відповіді короткі (<see cref="PadelMatches.WatchView(string)"/>).
/// </summary>
public sealed class PadelWatches
{
    const string Schema = """
        CREATE TABLE IF NOT EXISTS padel_watches(
            hash TEXT PRIMARY KEY, pid TEXT NOT NULL, created_at TEXT NOT NULL, last_at TEXT NOT NULL);
        """;
    public const string Header = "X-Watch";
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);
    /// <summary>Скільки кодів може чекати разом — щоб ніхто не засипав сервер запитами на код.</summary>
    public const int MaxWaiting = 50;
    /// <summary>Годинників на акаунт.</summary>
    public const int MaxPerPid = 5;

    sealed record Waiting(string Hash, DateTimeOffset Until);
    sealed record Bound(string Pid, DateTimeOffset CreatedAt, DateTimeOffset LastAt);

    readonly Db _db;
    readonly PadelPlayers _players;
    readonly IClock _clock;
    readonly object _lock = new();
    readonly Dictionary<string, Waiting> _codes = [];       // код → ключ, що на нього чекає
    readonly Dictionary<string, Bound> _bound = new(StringComparer.Ordinal);   // хеш ключа → акаунт
    readonly Dictionary<string, (int N, DateTimeOffset Since)> _misses = [];    // pid → хибні коди, щоб не перебирали
    public const int MaxMisses = 10;

    public PadelWatches(Db db, PadelPlayers players, IClock clock)
    {
        (_db, _players, _clock) = (db, players, clock);
        var rows = _db.With(c =>
        {
            using (var cmd = c.CreateCommand()) { cmd.CommandText = Schema; cmd.ExecuteNonQuery(); }
            using var q = c.CreateCommand();
            q.CommandText = "SELECT hash, pid, created_at, last_at FROM padel_watches";
            using var r = q.ExecuteReader();
            var list = new List<(string, Bound)>();
            while (r.Read())
                list.Add((r.GetString(0), new(r.GetString(1), Time(r.GetString(2)), Time(r.GetString(3)))));
            return list;
        });
        foreach (var (h, b) in rows) _bound[h] = b;
    }

    static DateTimeOffset Time(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture);
    static string At(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);
    public static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    /// <summary>Коротка назва годинника для списку на сайті — початок хешу (сам ключ не показуємо ніде).</summary>
    static string ShortId(string hash) => hash[..8];

    /// <summary>Годинник просить код: новий ключ (лишається на годиннику) і 6 цифр, щоб ввести на сайті.</summary>
    public PadelReply Pair()
    {
        lock (_lock)
        {
            var now = _clock.UtcNow;
            foreach (var k in _codes.Where(kv => kv.Value.Until <= now).Select(kv => kv.Key).ToList()) _codes.Remove(k);
            if (_codes.Count >= MaxWaiting) return PadelReply.No("Забагато годинників чекає — спробуй за хвилину", 429);
            string code;
            do code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
            while (_codes.ContainsKey(code));
            var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_');
            _codes[code] = new(Hash(key), now + CodeLife);
            return new(new { code, key, seconds = (int)CodeLife.TotalSeconds });
        }
    }

    /// <summary>Людина на сайті вводить код із годинника — годинник стає її.</summary>
    public PadelReply Claim(string? pid, string? code)
    {
        if (!Pid.IsUser(pid)) return PadelReply.No("Годинник прив'язують лише акаунти — увійди на головній", 403);
        code = new string((code ?? "").Where(char.IsAsciiDigit).ToArray());
        lock (_lock)
        {
            var now = _clock.UtcNow;
            if (_misses.TryGetValue(pid!, out var miss) && now - miss.Since >= CodeLife) { _misses.Remove(pid!); miss = default; }
            if (miss.N >= MaxMisses) return PadelReply.No("Забагато хибних кодів — спробуй за 10 хвилин", 429);
            if (!_codes.TryGetValue(code, out var w) || w.Until <= now)
            {
                _misses[pid!] = (miss.N + 1, miss.N == 0 ? now : miss.Since);
                return PadelReply.No("Нема такого коду — глянь на годинник ще раз", 404);
            }
            if (_bound.Values.Count(b => b.Pid == pid) >= MaxPerPid) return PadelReply.No($"Уже {MaxPerPid} годинників — відв'яжи старий");
            _codes.Remove(code);
            var b = new Bound(pid!, now, now);
            _bound[w.Hash] = b;
            Store(w.Hash, b);
            return new(new { ok = true, id = ShortId(w.Hash), name = _players.Name(pid!) });
        }
    }

    void Store(string hash, Bound b) => _db.With(c =>
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO padel_watches(hash, pid, created_at, last_at) VALUES($h, $p, $c, $l)
            ON CONFLICT(hash) DO UPDATE SET pid = excluded.pid, last_at = excluded.last_at
            """;
        cmd.Parameters.AddWithValue("$h", hash);
        cmd.Parameters.AddWithValue("$p", b.Pid);
        cmd.Parameters.AddWithValue("$c", At(b.CreatedAt));
        cmd.Parameters.AddWithValue("$l", At(b.LastAt));
        return cmd.ExecuteNonQuery();
    });

    /// <summary>Чий це годинник: pid або null (ще не прив'язаний, відв'язаний чи чужий ключ). «Був на зв'язку» — раз на хвилину.</summary>
    public string? Who(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 100) return null;
        var hash = Hash(key);
        lock (_lock)
        {
            if (!_bound.TryGetValue(hash, out var b)) return null;
            var now = _clock.UtcNow;
            if (now - b.LastAt >= TimeSpan.FromMinutes(1))
            {
                b = b with { LastAt = now };
                _bound[hash] = b;
                Store(hash, b);
            }
            return b.Pid;
        }
    }

    /// <summary>Стан для годинника, що чекає: «wait» — код ще живий, «gone» — минув, «ok» — прив'язано.</summary>
    public object Me(string? key)
    {
        if (Who(key) is { } pid) return new { state = "ok", name = _players.Name(pid) };
        if (string.IsNullOrEmpty(key)) return new { state = "gone" };
        var hash = Hash(key);
        lock (_lock)
        {
            var now = _clock.UtcNow;
            return new { state = _codes.Values.Any(w => w.Hash == hash && w.Until > now) ? "wait" : "gone" };
        }
    }

    /// <summary>Мої годинники — для сайту.</summary>
    public IReadOnlyList<object> List(string pid)
    {
        lock (_lock)
            return [.. _bound.Where(kv => kv.Value.Pid == pid).OrderBy(kv => kv.Value.CreatedAt)
                .Select(kv => (object)new { id = ShortId(kv.Key), createdAt = kv.Value.CreatedAt, lastAt = kv.Value.LastAt })];
    }

    public PadelReply Unlink(string? pid, string? id)
    {
        if (!Pid.IsUser(pid)) return PadelReply.No("Лише акаунти", 403);
        lock (_lock)
        {
            var hash = _bound.Where(kv => kv.Value.Pid == pid && ShortId(kv.Key) == id).Select(kv => kv.Key).FirstOrDefault();
            if (hash is null) return PadelReply.No("Нема такого годинника", 404);
            _bound.Remove(hash);
            _db.With(c =>
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "DELETE FROM padel_watches WHERE hash = $h";
                cmd.Parameters.AddWithValue("$h", hash);
                return cmd.ExecuteNonQuery();
            });
            return new(new { ok = true });
        }
    }

    // ------------------------------------------------------------------ API

    public static void Map(RouteGroupBuilder api)
    {
        static string? Key(HttpContext c) => c.Request.Headers[Header].ToString() is { Length: > 0 } k ? k : null;
        static IResult Nobody() => PadelSetup.Fail("Годинник не прив'язаний", 401);

        // годинник
        api.MapPost("/watch/pair", (PadelWatches w) => w.Pair().Http());
        api.MapGet("/watch/me", (HttpContext c, PadelWatches w) => Results.Json(w.Me(Key(c))));
        api.MapGet("/watch/match", (HttpContext c, PadelWatches w, PadelMatches m, PadelPlayers p) =>
            w.Who(Key(c)) is { } pid ? Results.Json(new { name = p.Name(pid), match = m.WatchView(pid) }) : Nobody());
        api.MapPost("/watch/act", (HttpContext c, PadelWatchAct b, PadelWatches w, PadelMatches m, PadelPlayers p) =>
        {
            if (w.Who(Key(c)) is not { } pid) return Nobody();
            if (b.Id is null || b.A is not ("point" or "undo" or "recap")) return PadelSetup.Fail("Невідома дія", 400);
            var r = m.Act(b.Id, new PadelWho(pid, p.Name(pid), false), new PadelActRequest(b.A, b.T, null, null, b.Seq));
            var view = m.WatchView(b.Id, pid);
            if (r.Error is not null && r.Status != 409) return PadelSetup.Fail(r.Error, r.Status);
            return Results.Json(new { ok = r.Error is null, message = r.Error, match = view }, statusCode: r.Error is null ? 200 : 409);
        });
        api.MapPost("/watch/hr", (HttpContext c, PadelWatchHr b, PadelWatches w, PadelMatches m) =>
            w.Who(Key(c)) is { } pid ? m.Heart(b.Id ?? "", pid, b.Avg, b.Max, b.Kcal, b.Sec).Http() : Nobody());

        // сайт
        api.MapPost("/watch/claim", (HttpContext c, PadelWatchClaim b, PadelWatches w) => w.Claim(Pid.Of(c), b.Code).Http());
        api.MapGet("/watch/list", (HttpContext c, PadelWatches w) =>
            Pid.Of(c) is { } pid ? Results.Json(new { watches = w.List(pid) }) : PadelSetup.Fail("Лише акаунти", 403));
        api.MapPost("/watch/unlink", (HttpContext c, PadelWatchUnlink b, PadelWatches w) => w.Unlink(Pid.Of(c), b.Id).Http());
    }
}

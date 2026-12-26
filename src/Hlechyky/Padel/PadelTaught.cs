using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Hlechyky.Games;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace Hlechyky.Padel;

/// <summary>At — «6:7» чи подія, Voice — glek / polina / own (свій запис: Rec — з /phrases/rec).</summary>
public sealed record PadelTeachRequest(string? At, string? Voice, string? Text, string? Rec);

/// <summary>
/// ✍ «Навчи Глека»: гравці дописують йому свої фрази — на рахунок чи подію, голосом Глека, жіночим або власним записом до
/// <see cref="MaxSec"/> секунд. Кожна звучить раз за вечір, коли випаде її нагода; поки не прозвучала, бачать її лише
/// автор і адмін — щоб на корті була несподіванка.
/// </summary>
public sealed partial class PadelTaught
{
    // AUTOINCREMENT: номер прибраної фрази не вертається — за ним вечір пам'ятає, що вже звучало
    const string Schema = """
        CREATE TABLE IF NOT EXISTS padel_phrases(
            id INTEGER PRIMARY KEY AUTOINCREMENT, pid TEXT NOT NULL, at TEXT NOT NULL, voice TEXT NOT NULL, text TEXT NOT NULL,
            rec TEXT, sec REAL, mp3 BLOB, created_at TEXT NOT NULL, heard_at TEXT, heard INTEGER NOT NULL DEFAULT 0);
        """;
    public const int MaxText = 120, MaxPerPid = 30;
    public const double MaxSec = 5;
    public const int MaxUpload = 2 * 1024 * 1024;
    /// <summary>Скільки фраз можна послухати за <see cref="TryFor"/> — щоб сторінка не стала безплатною озвучкою.</summary>
    public const int MaxTries = 30;
    static readonly TimeSpan TryFor = TimeSpan.FromMinutes(10);
    /// <summary>Скільки свіжий запис чекає, поки натиснуть «Додати».</summary>
    static readonly TimeSpan DraftLife = TimeSpan.FromMinutes(20);

    /// <summary>Нагоди, крім рахунку. Ті самі ключі, що в <see cref="PadelJokes"/>; назви — на сторінці.</summary>
    public static readonly string[] Events = ["start", "run5", "broken", "ace", "zero", "last", "end", "draw", "rest", "hush", "undo"];

    sealed record Phrase(long Id, string Pid, string At, string Voice, string Text, string? Rec, double? Sec, DateTimeOffset CreatedAt,
        DateTimeOffset? HeardAt, int Heard);
    sealed record Draft(string Pid, byte[] Mp3, double Sec, DateTimeOffset At);

    readonly Db _db;
    readonly PadelPlayers _players;
    readonly IPadelVoice _voice;
    readonly IClock _clock;
    readonly ILogger<PadelTaught> _log;
    readonly object _lock = new();
    readonly SortedDictionary<long, Phrase> _all = [];
    readonly Dictionary<string, Draft> _drafts = [];
    readonly Dictionary<string, List<(DateTimeOffset At, string What)>> _tries = [];

    /// <summary>Перегнати запис із браузера в mp3 (тести підставляють своє); null — не вийшло.</summary>
    public Func<byte[], CancellationToken, Task<byte[]?>> Convert { get; set; }

    public PadelTaught(Db db, PadelPlayers players, IPadelVoice voice, IClock clock, IOptionsMonitor<YtDlpOptions> yt, ILogger<PadelTaught> log)
    {
        (_db, _players, _voice, _clock, _log) = (db, players, voice, clock, log);
        Convert = (raw, ct) => Ffmpeg(raw, yt.CurrentValue, log, ct);
        var rows = _db.With(c =>
        {
            using (var cmd = c.CreateCommand()) { cmd.CommandText = Schema; cmd.ExecuteNonQuery(); }
            using var q = c.CreateCommand();
            q.CommandText = "SELECT id, pid, at, voice, text, rec, sec, created_at, heard_at, heard FROM padel_phrases";
            using var r = q.ExecuteReader();
            var list = new List<Phrase>();
            while (r.Read())
                list.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5),
                    r.IsDBNull(6) ? null : r.GetDouble(6), Time(r.GetString(7)), r.IsDBNull(8) ? null : Time(r.GetString(8)), r.GetInt32(9)));
            return list;
        });
        foreach (var p in rows) _all[p.Id] = p;
    }

    static DateTimeOffset Time(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture);
    static string At(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);

    T Run<T>(string sql, Func<SqliteCommand, T> run, params (string Name, object? Value)[] args) => _db.With(c =>
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return run(cmd);
    });
    int Run(string sql, params (string Name, object? Value)[] args) => Run(sql, cmd => cmd.ExecuteNonQuery(), args);

    // ------------------------------------------------------------------ на корті

    const string Mark = "t";   // решта ключів жартів — шістнадцяткові, тож не сплутати
    static string Key(Phrase p) => Mark + p.Id.ToString(CultureInfo.InvariantCulture);

    PadelSay Say(Phrase p) => new("joke", p.Text, 1, p.Voice switch { "polina" => "w", "own" => TtsPadelVoice.Own, _ => "j" }, true, _players.Name(p.Pid), p.Rec)
    {
        Id = Key(p),
    };

    /// <summary>Фраза на кожну нагоду з тих, яких сьогодні ще не чули: спершу нові, далі — що звучала найдавніше.</summary>
    public IReadOnlyDictionary<string, PadelSay> Tonight(Func<string, bool> said)
    {
        lock (_lock)
            return _all.Values.Where(p => !said(Key(p))).GroupBy(p => p.At)
                .ToDictionary(g => g.Key, g => Say(g.OrderBy(p => p.HeardAt ?? DateTimeOffset.MinValue).ThenBy(p => p.Id).First()));
    }

    /// <summary>Прозвучала на корті — далі її видно всім. Чужий ключ (звичайний жарт) — нічого.</summary>
    public void Heard(string key)
    {
        if (!key.StartsWith(Mark, StringComparison.Ordinal) || !long.TryParse(key.AsSpan(Mark.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return;
        lock (_lock)
        {
            if (!_all.TryGetValue(id, out var p)) return;
            _all[id] = p = p with { HeardAt = _clock.UtcNow, Heard = p.Heard + 1 };
            try { Run("UPDATE padel_phrases SET heard_at = $at, heard = $n WHERE id = $id", ("$at", At(p.HeardAt!.Value)), ("$n", p.Heard), ("$id", id)); }
            catch (SqliteException e) { _log.LogWarning("Навчи Глека: фраза {Id} прозвучала, а в базу не лягло: {Err}", id, e.Message); }   // очко важливіше
        }
    }

    // ------------------------------------------------------------------ сторінка

    /// <summary>«7:6» → «6:7» (порядок не важить); подія — як є; не нагода — null.</summary>
    public static string? Moment(string? at)
    {
        at = at?.Trim() ?? "";
        if (Events.Contains(at)) return at;
        var m = Tally().Match(at);
        if (!m.Success) return null;
        int a = int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture), b = int.Parse(m.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
        return a + b == 0 ? null : $"{Math.Min(a, b)}:{Math.Max(a, b)}";
    }

    /// <summary>Один рядок без зайвого; порожньо чи самі знаки — null.</summary>
    static string? Clean(string? text)
    {
        var s = Spaces().Replace(text ?? "", " ").Trim();
        return s.Any(char.IsLetterOrDigit) ? s : null;
    }

    [GeneratedRegex(@"^([0-9]{1,2})\s*[:\-–—]\s*([0-9]{1,2})$")]
    private static partial Regex Tally();
    [GeneratedRegex(@"[\s\p{C}]+")]
    private static partial Regex Spaces();

    static string? Tone(string? voice) => voice switch { "glek" => "j", "polina" => "w", _ => null };

    static readonly PadelReply Nobody = PadelReply.No("Вчити Глека можуть лише акаунти — увійди на головній", 403);

    /// <summary>Свої — усі, чужі — ті, що вже звучали; адмін бачить усе.</summary>
    public object List(PadelWho who)
    {
        lock (_lock)
            return new
            {
                list = _all.Values.Where(p => who.Admin || p.Pid == who.Pid || p.Heard > 0).OrderByDescending(p => p.Id).Select(p => View(p, who)).ToArray(),
                left = who.Pid is null ? 0 : Math.Max(0, MaxPerPid - _all.Values.Count(p => p.Pid == who.Pid)),
                maxText = MaxText, maxSec = MaxSec,
            };
    }

    object View(Phrase p, PadelWho who) => new
    {
        id = p.Id, at = p.At, voice = p.Voice, text = p.Text, sec = p.Sec, by = _players.Name(p.Pid), mine = p.Pid == who.Pid,
        heard = p.Heard, heardAt = p.HeardAt, clip = _voice.Clip(Say(p)), can = who.Admin || p.Pid == who.Pid,
    };

    /// <summary>Чи ще можна послухати щось нове: те саме, скільки не питай, — одна проба.</summary>
    bool Try(string pid, string what)
    {
        var now = _clock.UtcNow;
        var list = _tries.TryGetValue(pid, out var l) ? l : _tries[pid] = [];
        list.RemoveAll(x => now - x.At > TryFor);
        if (list.Any(x => x.What == what)) return true;
        if (list.Count >= MaxTries) return false;
        list.Add((now, what));
        return true;
    }

    /// <summary>«▶ послухати» ще до того, як додав: кліп або null — озвучується, клієнт перепитає.</summary>
    public PadelReply Preview(PadelWho who, PadelTeachRequest b)
    {
        if (who.Pid is null) return Nobody;
        if (Clean(b.Text) is not { } text) return PadelReply.No("Спершу напиши, що казати");
        if (text.Length > MaxText) return PadelReply.No($"Задовго: до {MaxText} знаків");
        if (Tone(b.Voice) is not { } v) return PadelReply.No("Яким голосом?");
        if (!_voice.On) return PadelReply.No("Голос на сервері вимкнено");
        lock (_lock) if (!Try(who.Pid, v + text)) return PadelReply.No("Глек захрип. Передихне хвилин десять — і знову", 429);
        var say = new PadelSay("joke", text, 1, v);
        var clip = _voice.Clip(say);
        if (clip is null) _voice.Want([say], urgent: true);
        return new(new { ok = true, clip });
    }

    /// <summary>Свій запис із браузера: перегнати, обрізати тишу, вирівняти гучність під Глека й потримати, поки не додали.</summary>
    public async Task<PadelReply> Record(PadelWho who, Stream body, CancellationToken ct)
    {
        if (who.Pid is null) return Nobody;
        lock (_lock) if (!Try(who.Pid, "rec" + _clock.UtcNow.Ticks)) return PadelReply.No("Забагато проб. Передихни хвилин десять", 429);
        using var raw = new MemoryStream();
        var buf = new byte[64 * 1024];
        for (int n; (n = await body.ReadAsync(buf, ct)) > 0;)
        {
            if (raw.Length + n > MaxUpload) return PadelReply.No("Задовгий запис", 413);
            raw.Write(buf, 0, n);
        }
        if (raw.Length < 1024) return PadelReply.No("Запис порожній — спробуй ще раз");
        if (await Convert(raw.ToArray(), ct) is not { } mp3) return PadelReply.No("Не вийшло розібрати запис — спробуй ще раз");
        var sec = Seconds(mp3);
        if (sec < 0.3) return PadelReply.No("Нічого не чути — скажи ближче до мікрофона");
        var id = System.Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        lock (_lock)
        {
            var now = _clock.UtcNow;
            foreach (var k in _drafts.Where(x => x.Value.Pid == who.Pid || now - x.Value.At > DraftLife).Select(x => x.Key).ToList()) _drafts.Remove(k);
            _drafts[id] = new(who.Pid, mp3, sec, now);
        }
        return new(new { ok = true, rec = id, sec, clip = $"/api/padel/voice/{id}.mp3" });
    }

    public PadelReply Add(PadelWho who, PadelTeachRequest b)
    {
        if (who.Pid is null) return Nobody;
        if (Moment(b.At) is not { } at) return PadelReply.No("Коли це казати? Рахунок — двома числами: 7:6");
        var text = Clean(b.Text);
        if (text?.Length > MaxText) return PadelReply.No($"Задовго: до {MaxText} знаків");
        var own = b.Voice == "own";
        if (!own && Tone(b.Voice) is null) return PadelReply.No("Яким голосом?");
        if (!own && text is null) return PadelReply.No("Спершу напиши, що казати");
        Phrase p;
        lock (_lock)
        {
            Draft? draft = null;
            if (own && (b.Rec is null || !_drafts.TryGetValue(b.Rec, out draft) || draft.Pid != who.Pid)) return PadelReply.No("Спершу запиши голос");
            if (_all.Values.Count(x => x.Pid == who.Pid) >= MaxPerPid) return PadelReply.No($"Уже {MaxPerPid} фраз — прибери якусь стару");
            if (!own && _all.Values.Any(x => x.At == at && x.Voice == b.Voice && string.Equals(x.Text, text, StringComparison.OrdinalIgnoreCase)))
                return PadelReply.No("Глек таке вже знає");
            p = new(0, who.Pid, at, own ? "own" : b.Voice!, text ?? "", own ? b.Rec : null, draft?.Sec, _clock.UtcNow, null, 0);
            var id = Run("INSERT INTO padel_phrases(pid, at, voice, text, rec, sec, mp3, created_at) VALUES($p, $at, $v, $t, $r, $s, $m, $c); SELECT last_insert_rowid();",
                cmd => (long)cmd.ExecuteScalar()!,
                ("$p", p.Pid), ("$at", p.At), ("$v", p.Voice), ("$t", p.Text), ("$r", p.Rec), ("$s", p.Sec), ("$m", draft?.Mp3), ("$c", At(p.CreatedAt)));
            _all[id] = p = p with { Id = id };
            if (own) _drafts.Remove(b.Rec!);
        }
        _voice.Want([Say(p)], urgent: true);
        return new(new { ok = true, phrase = View(p, who) });
    }

    public PadelReply Delete(PadelWho who, long id)
    {
        lock (_lock)
        {
            if (!_all.TryGetValue(id, out var p) || (p.Pid != who.Pid && !who.Admin)) return PadelReply.No("Нема такої фрази", 404);
            Run("DELETE FROM padel_phrases WHERE id = $id", ("$id", id));
            _all.Remove(id);
        }
        return new(new { ok = true });
    }

    /// <summary>mp3 запису — доданого чи ще чернетки; null — нема такого.</summary>
    public byte[]? File(string rec)
    {
        lock (_lock)
        {
            if (_drafts.TryGetValue(rec, out var d)) return d.Mp3;
            if (!_all.Values.Any(p => p.Rec == rec)) return null;
        }
        return _db.With(c =>
        {
            using var q = c.CreateCommand();
            q.CommandText = "SELECT mp3 FROM padel_phrases WHERE rec = $r";
            q.Parameters.AddWithValue("$r", rec);
            return q.ExecuteScalar() as byte[];
        });
    }

    // ------------------------------------------------------------------ запис

    const int Kbps = 64;
    /// <summary>Скільки триває mp3 зі сталим бітрейтом <see cref="Kbps"/> — саме такий і робимо.</summary>
    static double Seconds(byte[] mp3) => Math.Min(MaxSec, Math.Round(mp3.Length * 8 / (Kbps * 1000.0), 1));

    /// <summary>
    /// Тишу на початку й у кінці зрізаємо, гучність — як у Глека (≈ −21 LUFS), не довше за <see cref="MaxSec"/>.
    /// </summary>
    static async Task<byte[]?> Ffmpeg(byte[] raw, YtDlpOptions yt, ILogger log, CancellationToken ct)
    {
        var dir = Directory.CreateTempSubdirectory("glek-");
        try
        {
            var (src, dst) = (Path.Combine(dir.FullName, "in"), Path.Combine(dir.FullName, "out.mp3"));
            await System.IO.File.WriteAllBytesAsync(src, raw, ct);
            const string cut = "silenceremove=start_periods=1:start_threshold=-42dB:start_silence=0.05";
            var psi = new ProcessStartInfo(Path.Combine(Paths.Resolve(yt.FfmpegDir), OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, WorkingDirectory = dir.FullName,
            };
            // Чужі байти — тож лише звичні формати й лише з файла, як у гімнах Лавки
            foreach (var a in (string[])
                     [
                         "-hide_banner", "-loglevel", "error", "-y", .. FfmpegAnthemCutter.InputGuard, "-t", "20", "-i", src, "-vn", "-map_metadata", "-1",
                         "-af", $"highpass=f=80,{cut},areverse,{cut},areverse,atrim=0:{MaxSec.ToString(CultureInfo.InvariantCulture)},asetpts=N/SR/TB,loudnorm=I=-21:TP=-2:LRA=11",
                         "-ac", "1", "-ar", "24000", "-c:a", "libmp3lame", "-b:a", Kbps + "k", "-write_xing", "0", "-id3v2_version", "0", dst,
                     ]) psi.ArgumentList.Add(a);
            Process? p;
            try { p = Process.Start(psi); }
            catch (Win32Exception e) { log.LogWarning("Навчи Глека: ffmpeg не запустився: {Err}", e.Message); return null; }
            if (p is null) return null;
            using var _ = p;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stop.CancelAfter(TimeSpan.FromSeconds(20));
            var err = p.StandardError.ReadToEndAsync(ct);
            try { await p.WaitForExitAsync(stop.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* уже вийшов */ }
                return null;
            }
            if (p.ExitCode == 0 && System.IO.File.Exists(dst)) return await System.IO.File.ReadAllBytesAsync(dst, ct);
            log.LogWarning("Навчи Глека: ffmpeg не розібрав запис ({Code}): {Err}", p.ExitCode, (await err).Trim());
            return null;
        }
        finally
        {
            try { dir.Delete(true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* тимчасова тека — хай полежить */ }
        }
    }

    // ------------------------------------------------------------------ API

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/phrases", (HttpContext c, PadelTaught t) => Results.Json(t.List(PadelWho.Of(c))));
        api.MapPost("/phrases", (HttpContext c, PadelTeachRequest b, PadelTaught t) => t.Add(PadelWho.Of(c), b).Http());
        api.MapPost("/phrases/preview", (HttpContext c, PadelTeachRequest b, PadelTaught t) => t.Preview(PadelWho.Of(c), b).Http());
        api.MapPost("/phrases/rec", async (HttpContext c, PadelTaught t) => (await t.Record(PadelWho.Of(c), c.Request.Body, c.RequestAborted)).Http());
        api.MapPost("/phrases/{id:long}/delete", (long id, HttpContext c, PadelTaught t) => t.Delete(PadelWho.Of(c), id).Http());
    }
}

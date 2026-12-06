using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Hlechyky;

public sealed class Presence
{
    readonly ConcurrentDictionary<string, string> _conns = new();
    readonly ConcurrentDictionary<string, byte> _listening = new();
    public void Set(string connId, string nick) => _conns[connId] = nick;
    public void Remove(string connId) { _conns.TryRemove(connId, out _); _listening.TryRemove(connId, out _); }
    /// <summary>Плеєр на сторінці грає (вкладка сама каже про «Врубити» і «Стоп»).</summary>
    /// <returns>Чи щось змінилося: повторне «граю» від тієї ж вкладки розсилки стану не варте.</returns>
    public bool SetListening(string connId, bool on) => on ? _listening.TryAdd(connId, 0) : _listening.TryRemove(connId, out _);
    /// <summary>Ніки, у яких зараз грає плеєр на сайті. ETS2 і VLC сюди не потрапляють — їх видно лише в лічильнику потоку.</summary>
    public List<string> Listening => _listening.Keys.Select(Get).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    /// <summary>Скільки вкладок сайту тягнуть потік: лічильник потоку (radio.liq) рахує кожну, тож решта його числа — ETS2, VLC тощо.</summary>
    public int ListeningTabs => _listening.Count;
    public string? Get(string connId) => _conns.TryGetValue(connId, out var n) ? n : null;
    public List<string> Online => _conns.Values.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    public int Count => Online.Count;
    /// <summary>Усі з'єднання ніка: гаманець, ачівка й персональний тост летять на всі відкриті вкладки.</summary>
    public IReadOnlyList<string> ConnectionsOf(string nick) =>
        string.IsNullOrEmpty(nick) ? [] : [.. _conns.Where(p => string.Equals(p.Value, nick, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key)];
    /// <summary>Чи є в цього ніка хоч одне живе з'єднання.</summary>
    public bool IsOnline(string nick) =>
        !string.IsNullOrEmpty(nick) && _conns.Values.Contains(nick, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The room: one queue, one now-playing, one auto-DJ. Keeps liquidsoap fed with exactly one
/// pending request per queue so transitions are gapless, and learns what is on air from
/// liquidsoap's track callbacks (plus a poll as a safety net). The queue is persisted, and on
/// start-up the engine adopts whatever liquidsoap still holds, so a server restart loses nothing.
/// </summary>
public sealed class RadioEngine : BackgroundService, IOnAir
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    readonly Db _db;
    readonly YtDlpService _ytdlp;
    readonly YtMusicClient _ytm;
    readonly Albums _albums;
    readonly SongLinks _links;
    readonly LiquidsoapClient _liq;
    readonly AutoDj _autoDj;
    readonly RoomTaste _taste;
    readonly LastFmClient _lastFm;
    readonly Presence _presence;
    readonly IHubContext<RadioHub> _hub;
    readonly ILogger<RadioEngine> _log;
    readonly IOptionsMonitor<SiteOptions> _site;
    readonly IOptionsMonitor<YtDlpOptions> _yt;
    readonly IOptionsMonitor<AutoDjOptions> _adj;
    readonly IOptionsMonitor<VoiceOptions> _voice;

    readonly object _lock = new();
    readonly List<QueueItem> _queue = new();
    QueueItem? _autoNext;
    Task? _autoPrepare;
    DateTime _autoRetryAt = DateTime.MinValue;
    readonly HashSet<string> _autoFailed = new();
    /// <summary>Items removed while liquidsoap already held them: liquidsoap will not drop a prefetched request, so we skip it the moment it starts.</summary>
    readonly HashSet<string> _skipOnStart = new();
    readonly Dictionary<string, int> _redispatches = new();
    NowPlaying _now = new();
    bool _liqOk;
    int _listeners;
    readonly SemaphoreSlim _dlGate = new(2, 2);
    readonly SemaphoreSlim _tickGate = new(1, 1);
    /// <summary>Тік попросили, поки інший ще йшов: той, хто тримає ворота, пройде ще раз (див. <see cref="TickAsync"/>).</summary>
    volatile bool _tickAgain;
    DateTime _lastListeners = DateTime.MinValue;
    DateTime _lastReconcile = DateTime.MinValue;
    long _liqUptime = -1;
    long _persistVer, _persistedVer;
    readonly object _persistLock = new();
    readonly Random _rng = new();
    /// <summary>«🎲 Рандом» увімкнено: наступну пісню з черги вибирає жереб (<see cref="ShuffleHead"/>).</summary>
    bool _shuffle;
    /// <summary>Трек, на який жереб уже впав: він стоїть на голові черги, доки не піде в liquidsoap, — двічі не кидаємо.</summary>
    string? _shufflePick;
    const string ShuffleKey = "radio:shuffle";

    // suggestions: built from what is on air right now; a new track on air means a new set. The
    // first one is what the auto-DJ takes when the queue runs dry.
    /// <summary>The panel has four fixed slots: the auto-DJ's next track (when there is one) plus suggestions.</summary>
    const int Slots = 4;
    int SuggestionTarget => Slots - (_autoNext is null ? 0 : 1);
    readonly List<QueueItem> _suggestions = new();
    readonly Dictionary<string, DateTime> _dismissed = new();
    Task? _suggestTask;
    DateTime _suggestRetryAt = DateTime.MinValue;
    /// <summary>Identity of the seed the current suggestions were built from: "t:{trackId}" or "none".</summary>
    string? _suggestSeedKey;
    TrackInfo? _suggestSeed;
    /// <summary>Під що саме підбирали: «те, що зараз грає», «останнє, що грало» чи «те, що тут замовляли».</summary>
    string _suggestSeedNote = "";

    public RadioEngine(Db db, YtDlpService ytdlp, YtMusicClient ytm, Albums albums, SongLinks links, LiquidsoapClient liq, AutoDj autoDj, RoomTaste taste, LastFmClient lastFm,
        Presence presence, IHubContext<RadioHub> hub, ILogger<RadioEngine> log,
        IOptionsMonitor<SiteOptions> site, IOptionsMonitor<YtDlpOptions> yt, IOptionsMonitor<AutoDjOptions> adj,
        IOptionsMonitor<VoiceOptions> voice)
    {
        _db = db; _ytdlp = ytdlp; _ytm = ytm; _albums = albums; _links = links; _liq = liq; _autoDj = autoDj; _taste = taste; _lastFm = lastFm; _presence = presence; _hub = hub; _log = log;
        _site = site; _yt = yt; _adj = adj; _voice = voice;
        // перемикач переживає перезапуск; нема запису — «цього ще не було», тобто по порядку
        try
        {
            _shuffle = _db.With(c =>
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT json FROM game_state WHERE key=$k";
                cmd.Parameters.AddWithValue("$k", ShuffleKey);
                return cmd.ExecuteScalar() as string;
            }) == "true";
        }
        catch (Exception ex) { _log.LogWarning(ex, "не прочитав перемикач рандому"); }
    }

    string Dj => _site.CurrentValue.DjName;
    string DjGen => _site.CurrentValue.DjNameGen;

    // ---------- snapshot / broadcast ----------

    /// <summary>Що грає зараз (user | autodj | spare | silence) — без знімка всього стану.</summary>
    public string NowSource { get { lock (_lock) return _now.Source; } }

    public StateSnapshot Snapshot()
    {
        lock (_lock)
        {
            var now = new NowPlaying
            {
                Track = _now.Track, Source = _now.Source, ItemId = _now.ItemId, RequestedBy = _now.RequestedBy, Reason = _now.Reason, Via = _now.Via,
                StartedAt = _now.StartedAt, DurationSec = _now.DurationSec, PlayId = _now.PlayId, SkipPending = _now.SkipPending,
                Likers = _now.Track is null ? new() : _db.Likers(_now.Track.Id),
            };
            return new StateSnapshot
            {
                Now = now,
                Queue = _queue.Select(ToDto).ToList(),
                AutoNext = _autoNext is { } a ? ToDto(a) : null,
                Suggestions = _suggestions.Select(ToDto).ToList(),
                SuggestSeed = _suggestSeed,
                SuggestSeedNote = _suggestSeedNote,
                Online = _presence.Online,
                ListeningNicks = _presence.Listening,
                ListeningTabs = _presence.ListeningTabs,
                LiquidsoapOk = _liqOk,
                Listeners = _listeners,
                StreamDelaySeconds = _site.CurrentValue.StreamDelaySeconds,
                SiteName = _site.CurrentValue.Name,
                DjName = Dj,
                DjNameGen = DjGen,
                StreamUrl = _site.CurrentValue.PublicStreamUrl,
                LastFmEnabled = _lastFm.Enabled,
                VoiceMaxSeconds = _voice.CurrentValue.Enabled ? Math.Clamp(_voice.CurrentValue.MaxSeconds, 5, 900) : 0,
                Shuffle = _shuffle,
            };
        }
    }

    static QueueItemDto ToDto(QueueItem i) => new(i.ItemId, i.Track, i.RequestedBy, i.Status.ToString().ToLowerInvariant(), i.Error, i.Kind, i.Reason, i.Via, i.AddedAt);

    async Task BroadcastAsync()
    {
        try { await _hub.Clients.All.SendAsync("state", Snapshot()); }
        catch (Exception ex) { _log.LogWarning(ex, "broadcast failed"); }
    }

    void Broadcast() => _ = BroadcastAsync();

    async Task ChatAsync(string nick, string text, string kind, string? topic = null)
    {
        try
        {
            var m = _db.AddChat(nick, text, kind, topic: topic);
            await _hub.Clients.All.SendAsync("chat", m);
        }
        catch (Exception ex) { _log.LogWarning(ex, "system chat failed"); }
    }

    /// <summary>
    /// Рядок Журналу про радіо («владік додає …»): живе на вкладці Журналу, а не серед людських повідомлень,
    /// і там його видно під фільтром «📻 Радіо».
    /// </summary>
    void SystemChat(string text) => _ = ChatAsync(_site.CurrentValue.Name, text, "system", "radio");

    /// <summary>
    /// Глек каже щось у Балачки (чат-бот, привітання чемпіона турніру); await — щоб бот знав, що рядок ліг.
    /// Про свої треки він у Балачки не пише: хто і чому поставив трек, видно в «Ефірі», а історію — у «Що вже було».
    /// </summary>
    public Task SayAsync(string text) => ChatAsync(Dj, text, "dj");

    /// <summary>A new track went on air. The chat bot listens in to decide whether to chip in.</summary>
    public event Action<TrackInfo>? TrackStarted;

    /// <summary>Writes the queue (order + who/why) to SQLite off the hot path; the newest snapshot always wins.</summary>
    void PersistQueue()
    {
        List<QueueItem> copy;
        long ver;
        lock (_lock)
        {
            copy = _queue.ToList();
            ver = ++_persistVer;
        }
        _ = Task.Run(() =>
        {
            lock (_persistLock)
            {
                if (ver <= _persistedVer) return;
                try { _db.SaveQueue(copy); _persistedVer = ver; }
                catch (Exception ex) { _log.LogWarning(ex, "persist queue failed"); }
            }
        });
    }

    // ---------- user actions ----------

    public async Task<(bool Ok, string Message)> AddAsync(string nick, bool isAdmin, string? input, SearchResult? pick, CancellationToken ct,
        string? via = null, string? reason = null, bool quiet = false)
    {
        // Кілька посилань одним шматком (чи посилання посеред слів) — кожне окремо, по порядку, а не пошук по всьому рядку.
        if (pick is null && Links.Split(input) is { Count: > 0 } links && (links.Count > 1 || links[0] != (input ?? "").Trim()))
            return await AddLinksAsync(nick, isAdmin, links, ct);
        TrackInfo track;
        try
        {
            // Посилання на альбом чи плейлист тут — від Глека-балакуна чи зі старої вкладки: сайт спершу показує
            // трекліст, а цей шлях закидає все по порядку.
            if (pick is null && await _albums.ResolveAsync(input ?? "", ct) is { } album)
            {
                var (ok, message, _) = AddAlbum(album, nick, isAdmin, shuffle: false);
                return (ok, message);
            }
            track = pick is not null ? AutoDj.ToTrack(pick) : await ResolveInputAsync(input ?? "", ct);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "resolve failed for {Input}", input);
            return (false, "Не вийшло розібрати: " + ex.Message);
        }
        return Enqueue(track, nick, isAdmin, via, reason, quiet);
    }

    /// <summary>Посилання по одному, у тому порядку, як їх вставили: у черзі вони стануть так само.</summary>
    async Task<(bool Ok, string Message)> AddLinksAsync(string nick, bool isAdmin, List<string> links, CancellationToken ct)
    {
        var done = new List<string>();
        var failed = new List<string>();
        foreach (var link in links)
        {
            var (ok, message) = await AddAsync(nick, isAdmin, link, null, ct);
            (ok ? done : failed).Add(message);
        }
        if (links.Count == 1) return (done.Count == 1, (done.Count == 1 ? done : failed)[0]);
        if (done.Count == 0) return (false, $"Жодне з {links.Count} посилань не зайшло: {failed[0]}");
        return (true, failed.Count == 0 ? $"Закинуто всі {links.Count}" : $"Закинуто {done.Count} з {links.Count}; не вийшло: {string.Join("; ", failed)}");
    }

    /// <summary>
    /// Альбом чи плейлист у чергу — по порядку або впереміш. Кожен трек проходить ті самі перевірки, що й звичайне
    /// замовлення (бан, ліміт довжини, «уже в черзі»), а в Журнал іде один рядок на весь альбом, не дюжина.
    /// <paramref name="only"/> — id треків, які людина лишила відміченими; null — усі, що знайшлися.
    /// </summary>
    public (bool Ok, string Message, int Count) AddAlbum(Album album, string nick, bool isAdmin, bool shuffle, IReadOnlyCollection<string>? only = null)
    {
        var picks = album.Tracks.Select(t => t.Match).OfType<SearchResult>()
            .Where(m => only is null || only.Contains(m.Id)).DistinctBy(m => m.Id).ToList();
        if (picks.Count == 0) return (false, album.Found == 0 ? "Жоден трек звідти не знайшовся в YouTube Music" : "Не вибрано жодного треку", 0);
        if (shuffle) picks = picks.OrderBy(_ => Random.Shared.Next()).ToList();
        var added = 0;
        var refused = new Dictionary<Refusal, int>();
        foreach (var p in picks)
        {
            var track = AutoDj.ToTrack(p);
            _db.UpsertTrack(track);   // до черги, щоб скачаний файл було куди записати
            if (Admit(track, nick, isAdmin, via: null, reason: null) is { } no) refused[no] = refused.GetValueOrDefault(no) + 1;
            else added++;
        }
        var notes = new List<string>();
        if (refused.GetValueOrDefault(Refusal.InQueue) is > 0 and var inQueue) notes.Add($"{inQueue} уже в черзі");
        if (refused.GetValueOrDefault(Refusal.OnAir) > 0) notes.Add("1 уже грає");
        if (refused.GetValueOrDefault(Refusal.Banned) is > 0 and var banned) notes.Add($"{banned} у бані");
        if (refused.GetValueOrDefault(Refusal.TooLong) is > 0 and var tooLong) notes.Add($"{tooLong} задовгі, ліміт {_yt.CurrentValue.MaxDurationSeconds / 60} хв");
        if (only is null && album.Tracks.Count - album.Found is > 0 and var missing) notes.Add($"{missing} не знайшлось у YouTube Music");
        var tail = notes.Count > 0 ? $" ({string.Join(", ", notes)})" : "";
        var from = album.Kind == "album" ? "альбому" : "плейлиста";
        if (added == 0) return (false, $"З {from} «{album.Title}» нічого не закинуто{tail}", 0);
        var what = album.Kind == "album" ? "альбом" : "плейлист";
        var by = album.Kind == "album" && album.Artist.Length > 0 ? $" — {album.Artist}" : "";
        Queued($"{nick} закидає {what} «{album.Title}»{by}: {Albums.Tracks(added)}{(shuffle ? " впереміш" : "")}");
        return (true, $"Закинуто {Albums.Tracks(added)} з {from} «{album.Title}»{tail}", added);
    }

    /// <summary>
    /// Голосове вже лежить готовим файлом у кеші, тож стає в чергу одразу як Ready: качати нема чого,
    /// тік просто відправить його в liquidsoap, коли дійде черга. Ліміт довжини в нього свій
    /// (Voice:MaxSeconds, ріжеться ще при перегонці), тому загальний ліміт треку тут не питаємо.
    /// </summary>
    /// <remarks>
    /// <paramref name="journal"/> = false — без рядка в Журналі: так у чергу лягає реклама, яку Глек сам ставить
    /// щокілька треків. Інакше «Дядько Глек записує голосове» займало б Журнал частіше за всі людські дії разом.
    /// <paramref name="next"/> = true — не в кінець, а наступним: одразу за треком, що вже пішов у liquidsoap. Так
    /// стає реклама: з кінця довгої черги вона не грала годинами, а джингл тим часом докидав нові.
    /// </remarks>
    public (bool Ok, string Message) AddVoice(TrackInfo track, string filePath, string nick, bool journal = true, bool next = false) =>
        Enqueue(track, nick, isAdmin: true, via: null, reason: null, quiet: !journal, filePath: filePath,
            chat: $"{nick} записує голосове ({Mmss(track.DurationSec)})", reply: $"Голосове закинуто ({Mmss(track.DurationSec)})", next: next);

    /// <summary>Чи стоїть у черзі (ще не заграв) трек, що підходить під умову, — джингл так питає, чи не чекає вже реклама.</summary>
    public bool InQueue(Func<TrackInfo, bool> match)
    {
        lock (_lock) return _queue.Any(q => match(q.Track));
    }

    (bool Ok, string Message) Enqueue(TrackInfo track, string nick, bool isAdmin, string? via, string? reason, bool quiet,
        string? filePath = null, string? chat = null, string? reply = null, bool next = false)
    {
        switch (Admit(track, nick, isAdmin, via, reason, filePath, next))
        {
            case Refusal.Banned: return (false, "Цей трек у бані. Викупити можна у вкладці «🚫 Бан»");
            case Refusal.TooLong:
                var max = _yt.CurrentValue.MaxDurationSeconds;
                return (false, $"Задовгий трек ({track.DurationSec / 60} хв), ліміт {max / 60} хв");
            case Refusal.InQueue: return (false, "Уже в черзі");
            case Refusal.OnAir: return (false, "Уже шкварить в ефірі");
        }
        _db.UpsertTrack(track);
        if (filePath is not null) _db.SetTrackFile(track.Id, filePath);
        Queued(quiet ? null : chat ?? (via == "suggestion" ? $"{nick} бере пораду {DjGen}: {track.Label}" : $"{nick} закидає {track.Label}"));
        return (true, reply ?? "Закинуто: " + track.Label);
    }

    enum Refusal { Banned, TooLong, InQueue, OnAir }

    /// <summary>
    /// Перевірки замовлення і місце в кінці черги (<paramref name="next"/> — наступним, за вже відправленими в
    /// liquidsoap: їх не посунеш). null — трек став; інакше чому ні.
    /// </summary>
    Refusal? Admit(TrackInfo track, string nick, bool isAdmin, string? via, string? reason, string? filePath = null, bool next = false)
    {
        if (_db.IsBanned(track.Id)) return Refusal.Banned;
        if (!isAdmin && track.DurationSec > _yt.CurrentValue.MaxDurationSeconds) return Refusal.TooLong;
        lock (_lock)
        {
            if (_queue.Any(q => q.Track.Id == track.Id)) return Refusal.InQueue;
            if (_now.Track?.Id == track.Id && _now.Source is "user" or "autodj") return Refusal.OnAir;
            var item = new QueueItem
            {
                Track = track, RequestedBy = nick, Via = via, Reason = reason,
                FilePath = filePath, Status = filePath is null ? ItemStatus.Queued : ItemStatus.Ready,
            };
            if (next) _queue.Insert(_queue.TakeWhile(q => q.Status == ItemStatus.Dispatched).Count(), item);
            else _queue.Add(item);
        }
        return null;
    }

    /// <summary>Черга поповнилась: зберегти, сказати в Журнал (якщо є що), показати всім і штовхнути тік — хай качає.</summary>
    void Queued(string? journal)
    {
        PersistQueue();
        if (journal is not null) SystemChat(journal);
        Broadcast();
        _ = TickSafeAsync();
    }

    static string Mmss(int sec) => $"{sec / 60}:{sec % 60:00}";

    /// <summary>Queue a track we already know (from likes, history, playlists) by id.</summary>
    public Task<(bool Ok, string Message)> AddKnownAsync(string trackId, string nick, bool isAdmin, CancellationToken ct, bool quiet = false)
    {
        var t = _db.GetTrack(trackId);
        if (t is null) return Task.FromResult((false, "Не знаю такого треку"));
        return AddAsync(nick, isAdmin, null, new SearchResult(t.Id, t.Title, t.Artist, t.Album, t.DurationSec, t.ThumbUrl), ct, quiet: quiet);
    }

    /// <summary>Queue several known tracks (a playlist), optionally shuffled. Returns how many actually got in.</summary>
    public async Task<int> AddManyAsync(IEnumerable<string> trackIds, string nick, bool isAdmin, bool shuffle, CancellationToken ct)
    {
        var ids = trackIds.ToList();
        if (shuffle) ids = ids.OrderBy(_ => _rng.Next()).ToList();
        var n = 0;
        foreach (var id in ids)
            if ((await AddKnownAsync(id, nick, isAdmin, ct, quiet: true)).Ok) n++;
        return n;
    }

    async Task<TrackInfo> ResolveInputAsync(string input, CancellationToken ct)
    {
        input = input.Trim();
        if (input.Length == 0) throw new InvalidOperationException("порожній запит");
        // Spotify-трек чи YouTube з YTM — спільний з пошуком Лавки крок; Spotify без пари в YTM кидає з поясненням
        if (await _links.ResolveLinkAsync(input, ct) is { } hit) return AutoDj.ToTrack(hit);
        if (Uri.TryCreate(input, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            return await _ytdlp.FetchInfoAsync(input, ct);
        var found = await _ytm.SearchSongsAsync(input, 1, ct);
        return found.Count > 0 ? AutoDj.ToTrack(found[0]) : throw new InvalidOperationException("нічого не знайшов");
    }

    public (bool Ok, string Message) Remove(string itemId, string nick, bool isAdmin)
    {
        QueueItem? item;
        lock (_lock)
        {
            item = _queue.FirstOrDefault(q => q.ItemId == itemId);
            if (item is null) return (false, "Нема такого в черзі");
            if (!isAdmin && !item.RequestedBy.Equals(nick, StringComparison.OrdinalIgnoreCase)) return (false, "Можна прибирати тільки свої треки");
            _queue.Remove(item);
        }
        DropFromLiquidsoap("userq", item);
        PersistQueue();
        SystemChat($"{nick} прибирає {item.Track.Label} з черги");
        Broadcast();
        _ = TickSafeAsync();
        return (true, "Прибрано");
    }

    /// <summary>
    /// Take a request away from liquidsoap. "remove" only works while the request still sits in the
    /// queue; once prefetched it stays alive, so in that case we remember to skip it as it starts.
    /// </summary>
    void DropFromLiquidsoap(string queue, QueueItem item)
    {
        if (item.Status != ItemStatus.Dispatched || item.Rid is null) return;
        var rid = item.Rid;
        _ = Task.Run(async () =>
        {
            var alive = true;
            try
            {
                await _liq.RemoveAsync(queue, rid);
                alive = (await _liq.AllRequestsAsync()).Contains(rid);
            }
            catch (Exception ex) { _log.LogDebug(ex, "remove {Rid} failed", rid); }
            if (alive)
            {
                lock (_lock) _skipOnStart.Add(item.ItemId);
                _log.LogInformation("liquidsoap keeps rid {Rid} ({Label}); will skip it on start", rid, item.Track.Label);
            }
        });
    }

    public (bool Ok, string Message) Move(string itemId, int toIndex, string nick, bool isAdmin)
    {
        lock (_lock)
        {
            var idx = _queue.FindIndex(q => q.ItemId == itemId);
            if (idx < 0) return (false, "Нема такого в черзі");
            var item = _queue[idx];
            if (item.Status == ItemStatus.Dispatched) return (false, "Цей трек уже наступний, його не посунеш");
            if (!isAdmin && !item.RequestedBy.Equals(nick, StringComparison.OrdinalIgnoreCase)) return (false, "Можна рухати тільки свої треки");
            var min = _queue.Count > 0 && _queue[0].Status == ItemStatus.Dispatched ? 1 : 0;
            toIndex = Math.Clamp(toIndex, min, _queue.Count - 1);
            _queue.RemoveAt(idx);
            _queue.Insert(toIndex, item);
            // у рандомі руками посунули на самий верх — граємо його, жереб не перекидає
            if (toIndex == min && !VoiceService.IsVoice(item.Track.Id)) _shufflePick = item.ItemId;
        }
        PersistQueue();
        Broadcast();
        return (true, "Ок");
    }

    /// <summary>«🎲 Рандом»: вмикає чи вимикає жереб для черги. Перемикач один на весь ефір, будь-хто може.</summary>
    public (bool Ok, string Message) SetShuffle(bool on, string nick)
    {
        lock (_lock)
        {
            if (_shuffle == on) return (true, on ? "🎲 Рандом уже ввімкнено" : "Рандом уже вимкнено — черга й так по порядку");
            _shuffle = on;
            _shufflePick = null;
        }
        try
        {
            _db.Exec("""
                INSERT INTO game_state(key, json, updated_at) VALUES($k, $j, $t)
                ON CONFLICT(key) DO UPDATE SET json = excluded.json, updated_at = excluded.updated_at
                """, ("$k", ShuffleKey), ("$j", on ? "true" : "false"), ("$t", DateTimeOffset.UtcNow.ToString("o")));
        }
        catch (Exception ex) { _log.LogWarning(ex, "не зберіг перемикач рандому"); }
        SystemChat(on ? $"{nick} вмикає 🎲 рандом: наступну пісню з черги вибирає жереб"
                      : $"{nick} вимикає 🎲 рандом: черга знову грає по порядку");
        Broadcast();
        _ = TickSafeAsync();
        return (true, on ? "🎲 Рандом: наступну пісню з черги вибирає жереб" : "Рандом вимкнено — черга грає по порядку");
    }

    /// <summary>
    /// Жереб «🎲 Рандому» для голови черги. Кидаємо, лише коли в liquidsoap ще нічого не пішло, і раз на трек:
    /// обраний (<paramref name="pick"/>) стає на голову, качається першим і стоїть там, доки не піде в ефір.
    /// Голосові (присвята, реклама, привіт) тримаються треку одразу за ними: їдуть на голову разом із ним, а
    /// голосове, що вже на голові, грає першим разом зі своїм треком — без жеребу.
    /// </summary>
    /// <returns>true — порядок черги змінився.</returns>
    public static bool ShuffleHead(List<QueueItem> queue, ref string? pick, Random rng)
    {
        if (queue.Count == 0 || queue.Any(q => q.Status == ItemStatus.Dispatched)) return false;
        var first = queue.FindIndex(q => !VoiceService.IsVoice(q.Track.Id));
        if (first < 0 || queue[first].ItemId == pick) return false;
        if (first > 0 || queue[0].Status == ItemStatus.Failed)
        {
            // на голові голосове — його трек іде слідом; на голові невдалий — тік його прибере, тоді й кинемо
            if (first > 0) pick = queue[first].ItemId;
            return false;
        }
        var pool = new List<int>();
        for (var i = 0; i < queue.Count; i++)
            if (!VoiceService.IsVoice(queue[i].Track.Id) && queue[i].Status != ItemStatus.Failed) pool.Add(i);
        var at = pool[rng.Next(pool.Count)];
        pick = queue[at].ItemId;
        if (at == 0) return false;
        var start = at;
        while (start > 0 && VoiceService.IsVoice(queue[start - 1].Track.Id)) start--;
        var block = queue.GetRange(start, at - start + 1);
        queue.RemoveRange(start, block.Count);
        queue.InsertRange(0, block);
        return true;
    }

    /// <summary>One click by anyone switches to the next track at once; there is no voting.</summary>
    public async Task<(bool Ok, string Message)> SkipAsync(string nick)
    {
        string? label;
        string queue;
        TrackInfo? quickAuto = null;
        string? seedId;
        lock (_lock)
        {
            if (!IsTrackSource(_now.Source)) return (false, "Зараз нема що скіпати");
            if (_now.SkipPending) return (true, "Уже перемикаю — ще мить");
            queue = _now.Source switch { "user" => "userq", "spare" => "spare", _ => "autoq" };
            label = _now.Track?.Label;
            // авто-трек скіпнули, ледь він заграв — це «не те», а не «вже набридло»
            if (_now.Source == "autodj" && _now.Track is not null && !VoiceService.IsVoice(_now.Track.Id)
                && DateTimeOffset.UtcNow - _now.StartedAt < TimeSpan.FromSeconds(_adj.CurrentValue.QuickSkipSeconds))
                quickAuto = _now.Track;
            seedId = _now.SeedId;
        }
        try { await _liq.SkipAsync(queue); }
        catch (Exception ex) { return (false, "Ой-йой, liquidsoap не відповідає: " + ex.Message); }
        lock (_lock)
        {
            _now.SkipPending = true;
            if (_now.PlayId > 0) _db.EndPlay(_now.PlayId, skipped: true, by: nick);
        }
        if (quickAuto is not null) _autoDj.Reject(quickAuto, seedId, "skip", nick);
        SystemChat($"{nick} скіпає {label}");
        Broadcast();
        return (true, "Скіп, перемикаю");
    }

    public (bool Liked, int Count, List<string> Likers) ToggleLike(string trackId, string nick)
    {
        var liked = _db.ToggleLike(trackId, nick);
        var likers = _db.Likers(trackId);
        if (liked)
        {
            var t = _db.GetTrack(trackId);
            if (t is not null) SystemChat($"{nick} ❤ {t.Label}");
        }
        Broadcast();
        return (liked, likers.Count, likers);
    }

    // ---------- бан: хто, за скільки і чи можна — вирішує TrackBans, тут лише ефір ----------

    string? IOnAir.TrackId
    {
        get { lock (_lock) return _now.Source is "user" or "autodj" ? _now.Track?.Id : null; }
    }

    void IOnAir.Journal(string text) => SystemChat(text);

    /// <summary>Трек щойно забанили: прибрати з черги й з наступного в Глека, скіпнути, якщо грає.</summary>
    async Task IOnAir.EvictAsync(string trackId)
    {
        List<QueueItem> removed;
        bool skipNow;
        QueueItem? auto = null;
        lock (_lock)
        {
            removed = _queue.Where(q => q.Track.Id == trackId).ToList();
            foreach (var r in removed) _queue.Remove(r);
            skipNow = _now.Track?.Id == trackId && _now.Source is "user" or "autodj";
            if (_autoNext?.Track.Id == trackId) { auto = _autoNext; _autoNext = null; }
        }
        foreach (var r in removed) DropFromLiquidsoap("userq", r);
        if (auto is not null) DropFromLiquidsoap("autoq", auto);
        if (skipNow)
        {
            try
            {
                await _liq.SkipAsync(_now.Source == "user" ? "userq" : "autoq");
                // як звичайний скіп: «перемикаю» на сторінці і в рейтингу трек не дограний
                lock (_lock)
                {
                    if (_now.Track?.Id == trackId && !_now.SkipPending)
                    {
                        _now.SkipPending = true;
                        if (_now.PlayId > 0) _db.EndPlay(_now.PlayId, skipped: true);
                    }
                }
            }
            catch { /* best effort */ }
        }
        PersistQueue();
        Broadcast();
        _ = TickSafeAsync();
    }

    // ---------- suggestion bar ----------

    /// <summary>"Не те": drops a suggestion, or the auto-DJ's already chosen next track (then the next suggestion takes its place).</summary>
    public (bool Ok, string Message) DismissSuggestion(string itemId, string nick)
    {
        QueueItem? s;
        QueueItem? auto = null;
        lock (_lock)
        {
            s = _suggestions.FirstOrDefault(x => x.ItemId == itemId);
            if (s is not null) _suggestions.Remove(s);
            else if (_autoNext?.ItemId == itemId) { s = auto = _autoNext; _autoNext = null; }
            if (s is null) return (false, "Гульк — і цієї пропозиції вже нема");
            _dismissed[s.Track.Id] = DateTime.UtcNow;
        }
        if (auto is not null) DropFromLiquidsoap("autoq", auto);
        _log.LogInformation("{Nick} dismissed {What} {Label}", nick, auto is null ? "suggestion" : "auto-next", s.Track.Label);
        if (s.Reason != "з нашого архіву") _autoDj.Reject(s.Track, s.SeedId, "dismiss", nick);
        if (auto is not null) SystemChat($"{nick} відхиляє {s.Track.Label}, {Dj} порпається далі");
        EnsureSuggestions();
        Broadcast();
        _ = TickSafeAsync();
        return (true, "Добре, пошукаю інше");
    }

    public async Task<(bool Ok, string Message)> AddSuggestionAsync(string itemId, string nick, bool isAdmin, CancellationToken ct)
    {
        QueueItem? s;
        lock (_lock) s = _suggestions.FirstOrDefault(x => x.ItemId == itemId);
        if (s is null) return (false, "Гульк — і цієї пропозиції вже нема");
        var t = s.Track;
        var r = await AddAsync(nick, isAdmin, null, new SearchResult(t.Id, t.Title, t.Artist, t.Album, t.DurationSec, t.ThumbUrl), ct, via: "suggestion", reason: s.Reason);
        if (r.Ok)
        {
            lock (_lock) _suggestions.Remove(s);
            EnsureSuggestions();
            Broadcast();
        }
        return r;
    }

    /// <summary>
    /// What the suggestions follow: the track on air (a spare one too — it is a track people like), else "none"
    /// (last played is used). A voice message is nobody's musical taste: while one is on air the key
    /// stays as it was, so the panel keeps the suggestions built from the last real track.
    /// </summary>
    string CurrentSeedKey() =>
        IsTrackSource(_now.Source) && _now.Track is not null
            ? VoiceService.IsVoice(_now.Track.Id) ? _suggestSeedKey ?? "none" : "t:" + _now.Track.Id
        : "none";

    /// <summary>У ефірі справжній трек: замовлення, вибір Глека чи трек запаски (не тиша).</summary>
    static bool IsTrackSource(string? source) => source is "user" or "autodj" or "spare";

    /// <summary>Keeps <see cref="SuggestionTarget"/> suggestions for the current seed; a new track on air throws the old set away.</summary>
    void EnsureSuggestions()
    {
        lock (_lock)
        {
            if (!_adj.CurrentValue.Enabled) return;
            var key = CurrentSeedKey();
            if (key != _suggestSeedKey)
            {
                _suggestions.Clear();
                _suggestSeed = null;
                _suggestSeedKey = key;
                _suggestRetryAt = DateTime.MinValue;
            }
            if (_suggestions.Count >= SuggestionTarget || DateTime.UtcNow < _suggestRetryAt) return;
            if (_suggestTask is { IsCompleted: false }) return;
            _suggestTask = FillSuggestionsAsync(key);
        }
    }

    /// <param name="key">The seed these suggestions are for; if it changed while we were looking, the result is thrown away.</param>
    async Task FillSuggestionsAsync(string key)
    {
        try
        {
            HashSet<string> exclude;
            int need;
            TrackInfo? seed;
            bool seedFromUser, fresh;
            lock (_lock)
            {
                exclude = _queue.Select(q => q.Track.Id).ToHashSet();
                exclude.UnionWith(_suggestions.Select(s => s.Track.Id));
                exclude.UnionWith(_autoFailed);
                var ttl = TimeSpan.FromHours(Math.Max(1, _adj.CurrentValue.NoRepeatHours));
                foreach (var (id, at) in _dismissed.ToList())
                {
                    if (DateTime.UtcNow - at > ttl) _dismissed.Remove(id);
                    else exclude.Add(id);
                }
                if (_now.Track is not null) exclude.Add(_now.Track.Id);
                if (_autoNext is not null) exclude.Add(_autoNext.Track.Id);
                need = SuggestionTarget - _suggestions.Count;
                fresh = _suggestions.Count == 0;
                seed = IsTrackSource(_now.Source) && !VoiceService.IsVoice(_now.Track?.Id) ? _now.Track : null;
                seedFromUser = seed is not null && _now.Source == "user";
            }
            if (need <= 0) return;
            seed ??= _autoDj.FallbackSeed();
            var o = _adj.CurrentValue;

            // Трек поставила людина — її вибір і є смак кімнати, від нього й шукаємо. А от коли в ефірі
            // вибір самого Глека (чи взагалі нічого), основа — два людські замовлення-якорі: від себе
            // він сідитись не має, інакше за ніч заїжджає невідомо куди. Власний вибір лише трохи
            // підмішується, щоб перехід не рвався, а після MaxSelfChain своїх поспіль — і того нема.
            var seeds = new List<AutoDj.Seed>();
            var chain = _db.AutoPlaysSinceUser();
            // зважаємо на відмови тих, хто зараз слухає: смак Smaug не має гнати владіка, коли її нема, і навпаки
            var listening = _presence.Listening;
            if (seedFromUser) seeds.Add(new AutoDj.Seed(seed!, 1));
            else
            {
                var taken = new HashSet<string>(exclude);
                taken.UnionWith(_autoDj.WornOutSeeds(listening));
                if (seed is not null) taken.Add(seed.Id);
                foreach (var weight in new[] { 1.0, 0.75 })
                {
                    if (_taste.Anchor(taken, listening) is not { } anchor) break;
                    seeds.Add(new AutoDj.Seed(anchor, weight));
                    taken.Add(anchor.Id);
                }
                if (seed is not null && (seeds.Count == 0 || (o.SelfSeedWeight > 0 && (o.MaxSelfChain <= 0 || chain < o.MaxSelfChain))))
                    seeds.Add(new AutoDj.Seed(seed, seeds.Count == 0 ? 1 : o.SelfSeedWeight));
            }

            var picks = new List<AutoDj.Pick>();
            // кожен N-й авто-трек — своє, давно забуте; рахуємо від останнього людського замовлення
            if (fresh && o.ArchiveEvery > 0 && (chain + 1) % o.ArchiveEvery == 0 && _autoDj.ArchivePick(exclude, listening) is { } fromArchive)
            {
                picks.Add(fromArchive);
                exclude.Add(fromArchive.Track.Id);
                need--;
            }
            if (need > 0)
            {
                var found = await _autoDj.PickManyAsync(new AutoDj.Seeds(seeds, seedFromUser ? 0.5 : 1, listening), exclude, need, CancellationToken.None);
                picks.AddRange(found);
                // суддя якості відсіяв усе — краще своє з архіву, ніж тиша чи сміття
                foreach (var p in found) exclude.Add(p.Track.Id);
                for (var i = found.Count; i < need && _autoDj.ArchivePick(exclude, listening) is { } more; i++)
                {
                    picks.Add(more);
                    exclude.Add(more.Track.Id);
                }
            }

            lock (_lock)
            {
                if (key != _suggestSeedKey) return; // the track changed meanwhile; these were built for the old one
                var main = seeds.FirstOrDefault()?.Track;
                _suggestSeed = main;
                _suggestSeedNote = main is null ? ""
                    : !seedFromUser && main.Id != seed?.Id ? "те, що тут замовляли"
                    : _now.Track is not null && _now.Track.Id == main.Id ? "те, що зараз грає"
                    : "останнє, що грало";
                if (picks.Count == 0) _suggestRetryAt = DateTime.UtcNow.AddSeconds(45);
                foreach (var p in picks)
                    if (_suggestions.Count < SuggestionTarget && _suggestions.All(s => s.Track.Id != p.Track.Id))
                        _suggestions.Add(new QueueItem { Track = p.Track, RequestedBy = "auto-DJ", Kind = "suggestion", Reason = p.Reason, SeedId = p.SeedId, PickSource = p.Source, Status = ItemStatus.Ready });
            }
            Broadcast();
            await TickSafeAsync(); // a queue that ran dry takes the first one straight away
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "suggestions failed");
            _suggestRetryAt = DateTime.UtcNow.AddSeconds(45);
        }
    }

    // ---------- liquidsoap events ----------

    public async Task OnLiquidsoapTrackAsync(Dictionary<string, string> m)
    {
        m.TryGetValue("rt_kind", out var kind);
        m.TryGetValue("rt_item", out var itemId);
        _log.LogInformation("liquidsoap track: kind={Kind} item={Item} title={Title}", kind, itemId, m.GetValueOrDefault("title"));
        if (kind == "spare") { await OnSpareTrackAsync(m); return; }
        if (kind is not ("user" or "autodj")) return; // silence is detected by polling
        var queue = kind == "user" ? "userq" : "autoq";

        QueueItem? item = null;
        long prevPlay;
        bool skipIt;
        lock (_lock)
        {
            if (_now.ItemId == itemId && itemId is not null)
            {
                // Callback and poll racing on a fresh track is normal; the same item starting again
                // after it has been playing for a while is liquidsoap replaying a request we pushed twice.
                if ((DateTimeOffset.UtcNow - _now.StartedAt).TotalSeconds < 15) return;
                _log.LogWarning("duplicate play of {Item} ({Title}); skipping it", itemId, m.GetValueOrDefault("title"));
                skipIt = true;
            }
            else skipIt = itemId is not null && _skipOnStart.Remove(itemId);
        }
        if (skipIt)
        {
            try { await _liq.SkipAsync(queue); } catch (Exception ex) { _log.LogWarning(ex, "skip of unwanted request failed"); }
            return;
        }

        lock (_lock)
        {
            prevPlay = _now.PlayId;
            if (kind == "user")
            {
                item = _queue.FirstOrDefault(q => q.ItemId == itemId);
                if (item is not null) _queue.Remove(item);
            }
            else if (_autoNext?.ItemId == itemId)
            {
                item = _autoNext;
                _autoNext = null;
            }
            var track = item?.Track ?? (m.TryGetValue("track_id", out var tid) ? _db.GetTrack(tid) : null);
            _now = new NowPlaying
            {
                Track = track, Source = kind, ItemId = itemId, StartedAt = DateTimeOffset.UtcNow,
                RequestedBy = item?.Kind == "user" ? item.RequestedBy : null,
                Reason = item?.Reason, Via = item?.Via, DurationSec = track?.DurationSec ?? 0, SeedId = item?.SeedId,
                PickSource = item?.PickSource,
            };
        }
        if (item?.Kind == "user") PersistQueue();
        await AfterTrackStartedAsync(prevPlay, kind, itemId);
    }

    /// <summary>Причина під треком запаски — видно на сайті, чому грає «старе».</summary>
    public const string SpareReason = "запаска з полиці: нове зараз не вантажиться, тож граю вже знайоме";

    /// <summary>
    /// Заграв трек запаски (liquidsoap узяв його сам, бо в черзі й у Глека порожньо). Для сайту це звичайний трек:
    /// його видно, лайкають, скіпають, з нього будуються поради, а джингл між такими ставить рекламу за своєю частотою.
    /// </summary>
    async Task OnSpareTrackAsync(Dictionary<string, string> m)
    {
        var tid = m.GetValueOrDefault("track_id");
        long prevPlay;
        string itemId;
        lock (_lock)
        {
            // зворотний виклик і опитування наввипередки на свіжому треку — це той самий трек
            if (_now.Source == "spare" && _now.Track?.Id == tid && (DateTimeOffset.UtcNow - _now.StartedAt).TotalSeconds < 15) return;
            prevPlay = _now.PlayId;
            var track = string.IsNullOrEmpty(tid) ? null : _db.GetTrack(tid);
            itemId = $"spare:{tid}:{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
            _now = new NowPlaying
            {
                Track = track, Source = "spare", ItemId = itemId, StartedAt = DateTimeOffset.UtcNow,
                Reason = SpareReason, DurationSec = track?.DurationSec ?? 0,
            };
        }
        await AfterTrackStartedAsync(prevPlay, "spare", itemId);
    }

    async Task AfterTrackStartedAsync(long prevPlay, string kind, string? itemId)
    {
        EnsureSuggestions(); // a new track on air: the old suggestions go, new ones are built from this one
        if (prevPlay > 0) _db.EndPlay(prevPlay, skipped: false);
        if (_now.Track is not null)
        {
            var pid = _db.StartPlay(_now.Track.Id, kind, _now.RequestedBy, _now.Reason, _now.Via,
                kind == "autodj" ? _now.PickSource : null, kind == "autodj" ? _now.SeedId : null);
            lock (_lock) _now.PlayId = pid;
        }
        if (_now.Track is { } onAir)
        {
            try { TrackStarted?.Invoke(onAir); }
            catch (Exception ex) { _log.LogWarning(ex, "track-started listener failed"); }
        }
        try
        {
            // the file's real length beats the catalogue's; liquidsoap knows it once the track is on air
            var remaining = await _liq.RemainingAsync();
            long durPlay = 0;
            var dur = remaining is > 1 ? (int)Math.Ceiling(remaining.Value) : 0;
            if (dur > 0) lock (_lock) { if (_now.ItemId == itemId) { _now.DurationSec = dur; durPlay = _now.PlayId; } }
            if (durPlay > 0) _db.SetPlayDuration(durPlay, dur);
        }
        catch { /* cosmetic */ }
        await BroadcastAsync();
        await TickSafeAsync();
    }

    // ---------- background loop ----------

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Delay(500, ct);
        try { await AdoptAsync(ct); }
        catch (Exception ex) { _log.LogWarning(ex, "adopt failed"); _db.EndOpenPlays(); }
        while (!ct.IsCancellationRequested)
        {
            await TickSafeAsync(ct);
            try { await PollAsync(ct); }
            catch (Exception ex) { _log.LogDebug(ex, "poll failed"); }
            try { await Task.Delay(3000, ct); }
            catch (OperationCanceledException) { }
        }
    }

    /// <summary>
    /// Start-up: restore the persisted queue and adopt what liquidsoap still holds (its pending
    /// requests and the track on air), so a server restart is invisible to listeners.
    /// </summary>
    async Task AdoptAsync(CancellationToken ct)
    {
        var persisted = _db.LoadQueue();
        var alive = new Dictionary<string, (string Rid, string Kind, Dictionary<string, string> Meta)>();
        Dictionary<string, string> onAir = new();
        double? remaining = null;
        try
        {
            _liqUptime = await _liq.UptimeSecondsAsync(ct);
            onAir = await _liq.CurrentMetadataAsync(ct);
            remaining = await _liq.RemainingAsync(ct);
            foreach (var rid in await _liq.AllRequestsAsync(ct))
            {
                var meta = await _liq.MetadataAsync(rid, ct);
                if (meta.GetValueOrDefault("rt_kind") is not ("user" or "autodj") || !meta.TryGetValue("rt_item", out var it)) continue;
                if (!alive.ContainsKey(it)) alive[it] = (rid, meta["rt_kind"], meta); // a second rid for the same item is a duplicate; the on-start guard skips it
            }
            _liqOk = true;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "liquidsoap not reachable at start-up; restoring the queue only");
        }

        var onAirItem = onAir.GetValueOrDefault("rt_kind") is "user" or "autodj" && remaining is not null ? onAir.GetValueOrDefault("rt_item") : null;
        var restored = 0;
        lock (_lock)
        {
            foreach (var p in persisted)
            {
                if (p.ItemId == onAirItem) continue;
                var item = new QueueItem { ItemId = p.ItemId, Track = p.Track, RequestedBy = p.RequestedBy, Kind = p.Kind, Reason = p.Reason, Via = p.Via, AddedAt = p.AddedAt };
                if (alive.TryGetValue(p.ItemId, out var a))
                {
                    item.Status = ItemStatus.Dispatched;
                    item.Rid = a.Rid;
                    item.FilePath = _ytdlp.FindCached(p.Track.Id);
                }
                if (p.Kind == "autodj") { if (item.Status == ItemStatus.Dispatched) _autoNext = item; }
                else { _queue.Add(item); restored++; }
            }
            foreach (var (it, a) in alive)
            {
                if (it == onAirItem || _queue.Any(q => q.ItemId == it) || _autoNext?.ItemId == it) continue;
                var tid = a.Meta.GetValueOrDefault("track_id") ?? "";
                var track = _db.GetTrack(tid) ?? new TrackInfo(tid, a.Meta.GetValueOrDefault("title") ?? "?", a.Meta.GetValueOrDefault("artist") ?? "", 0, null, $"https://music.youtube.com/watch?v={tid}", null);
                var item = new QueueItem
                {
                    ItemId = it, Track = track, RequestedBy = a.Kind == "user" ? "хтось" : "auto-DJ", Kind = a.Kind,
                    Status = ItemStatus.Dispatched, Rid = a.Rid, FilePath = _ytdlp.FindCached(tid),
                };
                if (a.Kind == "user") { _queue.Insert(0, item); restored++; }
                else _autoNext ??= item;
            }
        }

        if (onAirItem is not null)
        {
            var kind = onAir["rt_kind"];
            var tid = onAir.GetValueOrDefault("track_id") ?? "";
            var track = _db.GetTrack(tid);
            var p = persisted.FirstOrDefault(x => x.ItemId == onAirItem);
            var dur = track?.DurationSec ?? 0;
            var elapsed = dur > 0 && remaining is { } rem && rem <= dur ? dur - rem : 0;
            var pid = _db.OpenPlayId(tid);
            _db.EndOpenPlaysExcept(pid);
            // the on-air item has already left the queue; the previous process recorded who asked for it in the open play
            var play = pid > 0 ? _db.GetPlay(pid) : null;
            var by = p?.RequestedBy ?? play?.RequestedBy;
            var reason = p?.Reason ?? play?.Reason;
            var via = p?.Via ?? play?.Via;
            if (pid == 0 && track is not null) pid = _db.StartPlay(tid, kind, by, reason, via);
            lock (_lock)
            {
                _now = new NowPlaying
                {
                    Track = track, Source = kind, ItemId = onAirItem, StartedAt = DateTimeOffset.UtcNow.AddSeconds(-elapsed),
                    RequestedBy = kind == "user" ? by : null, Reason = reason, Via = via,
                    DurationSec = dur, PlayId = pid,
                };
            }
        }
        else if (onAir.GetValueOrDefault("rt_kind") == "spare" && remaining is not null && onAir.GetValueOrDefault("track_id") is { Length: > 0 } spareId)
        {
            var track = _db.GetTrack(spareId);
            var dur = track?.DurationSec ?? 0;
            var elapsed = dur > 0 && remaining is { } rem && rem <= dur ? dur - rem : 0;
            var pid = _db.OpenPlayId(spareId);
            _db.EndOpenPlaysExcept(pid);
            if (pid == 0 && track is not null) pid = _db.StartPlay(spareId, "spare", null, SpareReason, null);
            lock (_lock)
            {
                _now = new NowPlaying
                {
                    Track = track, Source = "spare", ItemId = $"spare:{spareId}:0", StartedAt = DateTimeOffset.UtcNow.AddSeconds(-elapsed),
                    Reason = SpareReason, DurationSec = dur, PlayId = pid,
                };
            }
        }
        else _db.EndOpenPlays();

        _log.LogInformation("adopted: {Restored} queued, {Alive} alive in liquidsoap, on air: {OnAir}", restored, alive.Count, _now.Track?.Label ?? _now.Source);
        PersistQueue();
        Broadcast();
    }

    async Task TickSafeAsync(CancellationToken ct = default)
    {
        try { await TickAsync(ct); }
        catch (Exception ex) { _log.LogWarning(ex, "tick failed"); }
    }

    /// <summary>
    /// Тік не стоїть у черзі за іншим тіком: зайнято — ставимо прапорець і йдемо, а той, хто тримає ворота, пройде ще раз.
    /// Раніше такий виклик просто губився: трек, закинутий, поки тік відправляв попередній, чекав наступного
    /// тіку з циклу, а то й кількох. Прапорець ставимо ДО спроби зайти — тоді власник воріт, відпустивши їх,
    /// побачить його напевно.
    /// </summary>
    async Task TickAsync(CancellationToken ct)
    {
        _tickAgain = true;
        // кілька проходів поспіль, не більше: решту підбере цикл за три секунди, а зациклитись тут не вийде
        for (var pass = 0; pass < 4 && _tickAgain && !ct.IsCancellationRequested; pass++)
        {
            if (!await _tickGate.WaitAsync(0, ct)) return;
            try
            {
                _tickAgain = false;
                await TickOnceAsync(ct);
            }
            finally
            {
                _tickGate.Release();
            }
        }
    }

    async Task TickOnceAsync(CancellationToken ct)
    {
        // «🎲 Рандом»: жереб — до скачування, щоб обраний трек качався першим
        bool shuffled;
        lock (_lock) shuffled = _shuffle && ShuffleHead(_queue, ref _shufflePick, _rng);
        if (shuffled)
        {
            PersistQueue();
            Broadcast();
        }

        List<QueueItem> toDownload;
        lock (_lock) toDownload = _queue.Where(q => q.Status == ItemStatus.Queued).Take(2).ToList();
        foreach (var item in toDownload) StartDownload(item);

        QueueItem? head;
        bool anyDispatched;
        lock (_lock)
        {
            anyDispatched = _queue.Any(q => q.Status == ItemStatus.Dispatched);
            head = _queue.FirstOrDefault();
        }
        if (!anyDispatched && head is not null)
        {
            if (head.Status == ItemStatus.Failed)
            {
                lock (_lock) _queue.Remove(head);
                PersistQueue();
                SystemChat($"От халепа — не вийшло завантажити {head.Track.Label}: {head.Error}");
                Broadcast();
            }
            else if (head.Status == ItemStatus.Ready)
            {
                await DispatchAsync("userq", head, ct);
            }
        }

        QueueItem? first = null;
        lock (_lock)
        {
            var needAuto = _adj.CurrentValue.Enabled && _autoNext is null && DateTime.UtcNow >= _autoRetryAt
                           && _queue.All(q => q.Status == ItemStatus.Dispatched)
                           && (_autoPrepare is null || _autoPrepare.IsCompleted);
            // the queue is about to run dry: the first suggestion becomes the auto-DJ's next track
            if (needAuto && _suggestions.Count > 0) { first = _suggestions[0]; _suggestions.RemoveAt(0); }
        }
        if (first is not null) _autoPrepare = PrepareAutoAsync(first);

        QueueItem? auto;
        lock (_lock) auto = _autoNext;
        if (auto is { Status: ItemStatus.Ready }) await DispatchAsync("autoq", auto, ct);
        else if (auto is { Status: ItemStatus.Failed })
        {
            lock (_lock) { _autoFailed.Add(auto.Track.Id); _autoNext = null; }
            // Людям у Журналі від цього ні холодно, ні жарко: Глек мовчки візьме інше. Причина потрібна лише адміну.
            _log.LogInformation("{Dj} не зміг скачати {Track}: {Error}", Dj, auto.Track.Label, auto.Error);
            Broadcast();
        }

        EnsureSuggestions();
    }

    async Task DispatchAsync(string queue, QueueItem item, CancellationToken ct)
    {
        if (item.FilePath is null) return;
        // Файл міг зникнути між скачуванням і ефіром або лежати поза кешем, який бачить контейнер.
        // Штовхнути liquidsoap такий шлях — найгірше, що можна зробити: він мовчки викине запит,
        // «main» лишиться без джерела й ефір поїде на запасну спотіфай-трансляцію.
        var path = File.Exists(item.FilePath) ? _liq.ContainerPath(item.FilePath) : null;
        if (path is null)
        {
            _log.LogWarning("файл {File} для {Label} недоступний liquidsoap", item.FilePath, item.Track.Label);
            _db.ForgetTrackFile(item.FilePath);
            lock (_lock)
            {
                item.FilePath = null;
                if (queue == "autoq") { item.Status = ItemStatus.Failed; item.Error = "файл зник із кешу"; }
                else item.Status = ItemStatus.Queued;   // качаємо наново, черга слухачів не пропадає
            }
            Broadcast();
            return;
        }
        var uri = LiquidsoapClient.Annotate(
            [("rt_kind", item.Kind), ("rt_item", item.ItemId), ("track_id", item.Track.Id), ("title", item.Track.Title), ("artist", item.Track.Artist)],
            path);
        string? rid;
        try { rid = await _liq.PushAsync(queue, uri, ct); }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "push to {Queue} failed", queue);
            _liqOk = false;
            return;
        }
        if (rid is null) return;
        lock (_lock)
        {
            item.Status = ItemStatus.Dispatched;
            item.Rid = rid;
        }
        _liqOk = true;
        _log.LogInformation("dispatched {Label} to {Queue} as rid {Rid}", item.Track.Label, queue, rid);
        Broadcast();
        // Людина закинула трек, а грає запаска: чекати, доки та дограє, нема чого. Голосові й реклама чекають (джингл
        // ставить рекламу саме між треками запаски), Глекові треки теж: запаска просто дограє своє.
        bool onSpare;
        lock (_lock) onSpare = _now.Source == "spare" && !_now.SkipPending;
        if (onSpare && queue == "userq" && item.Kind == "user" && !VoiceService.IsVoice(item.Track.Id))
        {
            try { await _liq.SkipAsync("spare", ct); }
            catch (Exception ex) { _log.LogWarning(ex, "skip of the spare track failed"); }
        }
    }

    void StartDownload(QueueItem item)
    {
        lock (_lock)
        {
            if (item.Status != ItemStatus.Queued) return;
            item.Status = ItemStatus.Downloading;
        }
        _ = Task.Run(async () =>
        {
            await _dlGate.WaitAsync();
            try
            {
                var path = await _ytdlp.DownloadAsync(item.Track, CancellationToken.None);
                _db.SetTrackFile(item.Track.Id, path);
                lock (_lock) { item.FilePath = path; item.Status = ItemStatus.Ready; }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "download failed for {Id}", item.Track.Id);
                lock (_lock) { item.Status = ItemStatus.Failed; item.Error = ex.Message; }
            }
            finally
            {
                _dlGate.Release();
            }
            Broadcast();
            await TickSafeAsync();
        });
    }

    /// <summary>Downloads the suggestion that became the auto-DJ's next track; the tick dispatches it once it is ready.</summary>
    async Task PrepareAutoAsync(QueueItem pick)
    {
        try
        {
            _db.UpsertTrack(pick.Track);
            // same ItemId as the suggestion card, so in the UI it just turns into "next" instead of being redrawn
            var item = new QueueItem { ItemId = pick.ItemId, Track = pick.Track, RequestedBy = "auto-DJ", Kind = "autodj", Reason = pick.Reason, SeedId = pick.SeedId, PickSource = pick.PickSource, Status = ItemStatus.Downloading };
            lock (_lock) _autoNext = item;
            Broadcast();
            await _dlGate.WaitAsync();
            try
            {
                var path = await _ytdlp.DownloadAsync(item.Track, CancellationToken.None);
                _db.SetTrackFile(item.Track.Id, path);
                lock (_lock) { item.FilePath = path; item.Status = ItemStatus.Ready; }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "auto-DJ download failed for {Id}", item.Track.Id);
                lock (_lock) { item.Status = ItemStatus.Failed; item.Error = ex.Message; }
            }
            finally
            {
                _dlGate.Release();
            }
            Broadcast();
            await TickSafeAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "auto-DJ prepare failed");
            _autoRetryAt = DateTime.UtcNow.AddSeconds(30);
        }
    }

    async Task PollAsync(CancellationToken ct)
    {
        double? remaining;
        Dictionary<string, string> meta;
        try
        {
            var uptime = await _liq.UptimeSecondsAsync(ct);
            if (_liqUptime >= 0 && uptime < _liqUptime) OnLiquidsoapRestarted();
            _liqUptime = uptime;
            remaining = await _liq.RemainingAsync(ct);
            meta = await _liq.CurrentMetadataAsync(ct);
            if (!_liqOk) { _liqOk = true; Broadcast(); }
        }
        catch
        {
            if (_liqOk) { _liqOk = false; Broadcast(); }
            return;
        }

        var kind = meta.GetValueOrDefault("rt_kind");
        if (remaining is not null && kind is "user" or "autodj")
        {
            string? current;
            lock (_lock) current = _now.ItemId;
            if (meta.TryGetValue("rt_item", out var it) && it != current) await OnLiquidsoapTrackAsync(meta);
        }
        else if (remaining is not null && kind == "spare")
        {
            bool known;
            lock (_lock) known = _now.Source == "spare" && _now.Track?.Id == meta.GetValueOrDefault("track_id");
            if (!known) await OnLiquidsoapTrackAsync(meta);
        }
        else if (remaining is null || kind == "silence")
        {
            var changed = false;
            lock (_lock)
            {
                if (IsTrackSource(_now.Source))
                {
                    _now = new NowPlaying { Source = "silence", StartedAt = DateTimeOffset.UtcNow };
                    changed = true;
                }
            }
            if (changed)
            {
                _db.EndOpenPlays();
                await PollListenersAsync(ct);
                Broadcast();
                await TickSafeAsync(ct);
            }
        }

        if (DateTime.UtcNow - _lastListeners > TimeSpan.FromSeconds(10))
        {
            _lastListeners = DateTime.UtcNow;
            await PollListenersAsync(ct);
        }
        if (DateTime.UtcNow - _lastReconcile > TimeSpan.FromSeconds(15))
        {
            _lastReconcile = DateTime.UtcNow;
            await ReconcileAsync(ct);
        }
    }

    /// <summary>liquidsoap restarted: every request it held is gone. Re-queue what was playing, forget the rids.</summary>
    void OnLiquidsoapRestarted()
    {
        lock (_lock)
        {
            foreach (var q in _queue.Where(q => q.Status == ItemStatus.Dispatched)) { q.Status = ItemStatus.Ready; q.Rid = null; }
            if (_autoNext is { Status: ItemStatus.Dispatched }) { _autoNext.Status = ItemStatus.Ready; _autoNext.Rid = null; }
            _skipOnStart.Clear();
            if (_now.Source is not ("user" or "autodj") || _now.Track is null) return;
            var played = (DateTimeOffset.UtcNow - _now.StartedAt).TotalSeconds;
            if (_now.DurationSec > 0 && _now.DurationSec - played < 15) return; // was about to end anyway
            var file = _ytdlp.FindCached(_now.Track.Id);
            var item = new QueueItem
            {
                Track = _now.Track, RequestedBy = _now.RequestedBy ?? "auto-DJ", Kind = _now.Source, Reason = _now.Reason, Via = _now.Via,
                SeedId = _now.SeedId, PickSource = _now.PickSource,
                Status = file is null ? ItemStatus.Queued : ItemStatus.Ready, FilePath = file,
            };
            if (_now.Source == "user") _queue.Insert(0, item);
            else if (_autoNext is null) _autoNext = item;
            _log.LogWarning("liquidsoap restarted while playing {Label}; re-queued", _now.Track.Label);
            _now = new NowPlaying { Source = "silence", StartedAt = DateTimeOffset.UtcNow };
        }
        _db.EndOpenPlays();
        PersistQueue();
    }

    /// <summary>
    /// A request we pushed is "lost" only when liquidsoap no longer knows it at all ("request.all").
    /// "&lt;queue&gt;.queue" is not enough: a prefetched request leaves that list while still alive,
    /// and re-pushing it is exactly how the same song used to play twice in a row.
    /// </summary>
    async Task ReconcileAsync(CancellationToken ct)
    {
        var alive = (await _liq.AllRequestsAsync(ct)).ToHashSet();
        var changed = false;
        var failed = new List<QueueItem>();
        QueueItem? dropped = null;
        lock (_lock)
        {
            foreach (var item in _queue.Where(q => q.Status == ItemStatus.Dispatched && q.Rid is not null).ToList())
            {
                if (alive.Contains(item.Rid!)) continue;
                var n = _redispatches.GetValueOrDefault(item.ItemId) + 1;
                _redispatches[item.ItemId] = n;
                if (n > 2)
                {
                    _queue.Remove(item);
                    failed.Add(item);
                    continue;
                }
                item.Status = ItemStatus.Ready;
                item.Rid = null;
                changed = true;
            }
            if (_autoNext is { Status: ItemStatus.Dispatched, Rid: { } arid } && !alive.Contains(arid))
            {
                // той самий запобіжник, що й для черги слухачів: без нього мертвий файл у Глека
                // штовхався по колу тисячі разів, а ефір усі ці години висів на спотіфай-запасній
                var n = _redispatches.GetValueOrDefault(_autoNext.ItemId) + 1;
                _redispatches[_autoNext.ItemId] = n;
                if (n > 2)
                {
                    _autoFailed.Add(_autoNext.Track.Id);
                    dropped = _autoNext;
                    _autoNext = null;
                }
                else
                {
                    _autoNext.Status = ItemStatus.Ready;
                    _autoNext.Rid = null;
                }
                changed = true;
            }
        }
        foreach (var f in failed) SystemChat($"Ой-йой, liquidsoap не взяв {f.Track.Label} — прибираю з черги");
        if (failed.Count > 0) { PersistQueue(); Broadcast(); }
        if (dropped is not null)
        {
            _log.LogWarning("liquidsoap не взяв {Track} (авто), {Dj} візьме інше", dropped.Track.Label, Dj);
            Broadcast();
        }
        if (changed)
        {
            _log.LogWarning("liquidsoap lost pending requests; re-dispatching");
            await TickSafeAsync(ct);
        }
    }

    /// <summary>Для рейтингу: хто слухав трек, що зараз в ефірі. Кличеться разом з опитуванням слухачів потоку, раз на ~10 секунд.</summary>
    void NoteListeners()
    {
        long pid;
        lock (_lock) pid = IsTrackSource(_now.Source) && !_now.SkipPending ? _now.PlayId : 0;
        if (pid <= 0) return;
        try { _db.NotePlayListeners(pid, _listeners, _presence.Listening); }
        catch (Exception ex) { _log.LogDebug(ex, "listeners note failed"); }
    }

    /// <summary>Треки, файли яких зараз потрібні: в ефірі, у черзі, наступний у Глека. TrackCache їх не чіпає.</summary>
    public List<string> BusyTrackIds()
    {
        lock (_lock)
        {
            var ids = _queue.Select(q => q.Track.Id).ToList();
            if (_autoNext is not null) ids.Add(_autoNext.Track.Id);
            if (_now.Track is not null) ids.Add(_now.Track.Id);
            return ids;
        }
    }

    /// <summary>Скільки людей тягне потік — питаємо сам liquidsoap (лічильник у radio.liq), раз на ~10 с.</summary>
    async Task PollListenersAsync(CancellationToken ct)
    {
        try
        {
            if (await _liq.ListenersAsync(ct) is not { } listeners) return;
            var changed = listeners != _listeners;
            _listeners = listeners;
            if (changed) Broadcast();
            NoteListeners();
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "listeners poll failed");
        }
    }
}

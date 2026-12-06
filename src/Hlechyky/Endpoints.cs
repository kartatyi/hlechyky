using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Hlechyky;

public static class Endpoints
{
    public sealed record AddRequest(string? Input, SearchResult? Pick);
    /// <summary>
    /// Url — посилання на альбом чи плейлист; Ids — лише ці треки (null — усі, що знайшлися); Shuffle — упереміш.
    /// Для «зберегти плейлистом»: Name — своя назва нового плейлиста (порожня — «Виконавець — Альбом»),
    /// PlaylistId — дописати в уже наявний плейлист сайту.
    /// </summary>
    public sealed record AlbumRequest(string? Url, bool Shuffle, List<string>? Ids, string? Name = null, long? PlaylistId = null);
    public sealed record MoveRequest(int ToIndex);
    public sealed record ShuffleRequest(bool On);
    public sealed record NameRequest(string? Name);
    public sealed record TrackRequest(string? TrackId);
    public sealed record SayRequest(string? Text);
    public sealed record QueueAllRequest(bool Shuffle);
    public sealed record AccountRequest(string? Nick, string? Password);
    /// <summary>Credential — ID-токен від кнопки Google; Nick — коли Google підтвердив, а ніка тут ще нема.</summary>
    public sealed record GoogleRequest(string? Credential, string? Nick);
    public sealed record PasswordRequest(string? Current, string? Password);

    static IResult Reply((bool Ok, string Message) r) =>
        r.Ok ? Results.Ok(new { ok = true, message = r.Message }) : Results.BadRequest(new { ok = false, message = r.Message });

    static IResult Fail(string message) => Results.BadRequest(new { ok = false, message });

    public static void MapHlechyky(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        // нічна година відбою: плашка вночі раз на пів хвилини перепитує, скільки лишилось (лише ті, кому /api/me дав night)
        api.MapGet("/night", (HttpContext c, Curfew curfew) => new { night = curfew.ForMe(c) });

        api.MapGet("/me", (HttpContext c, TrackBans bans, IGoogleVerifier google, Curfew curfew, IOptionsMonitor<ShardShopOptions> shop,
            IOptionsMonitor<Games.GamesOptions> games, IOptionsMonitor<Padel.PadelOptions> padel, IOptionsMonitor<Bets.BetsOptions> bets,
            IOptionsMonitor<Games.Impl.SlotsOptions> slots,
            IOptionsMonitor<Games.Impl.LelkaOptions> lelka, IOptionsMonitor<Games.Impl.KoloOptions> kolo,
            IOptionsMonitor<Games.Impl.KavunyOptions> kavuny, IOptionsMonitor<Games.Impl.PlinkoOptions> plinko, IOptionsMonitor<EconomyOptions> economy, IServiceProvider sp) => new
        {
            nick = Auth.Nick(c), role = Auth.Role(c), banPrice = bans.BanPrice,
            // множник заробітку (Economy:Boost): ігри, що самі рахують черепки за очки («Скільки?», «Де це?»), множать на нього
            boost = Math.Max(1, economy.CurrentValue.Boost),
            // вимкнене в конфігу — кнопок і вкладок нема: черепки за гривні (ShardShop:Buy / Sell, web/buy.js),
            // розділ «Ігри» (Games:Enabled; окремі ігри — позначкою off у каталозі) і Падельня (Padel:Enabled)
            shards = new { buy = shop.CurrentValue.Buy, sell = shop.CurrentValue.Sell },
            games = games.CurrentValue.Enabled,
            padel = padel.CurrentValue.Enabled,
            slots = slots.CurrentValue.Enabled,   // автомати (Slots:Enabled): false — лобі ховає «🍒 Слоти», оберт відмовляє
            lelka = lelka.CurrentValue.Enabled,   // Лелека (Lelka:Enabled): false — тайла нема, ставок не приймає
            kolo = kolo.CurrentValue.Enabled,     // Гончарне колесо (Kolo:Enabled): false — тайла нема, ставок не приймає
            kavuny = kavuny.CurrentValue.Enabled, // Кавуни на ярмарку (Kavuny:Enabled): false — тайла нема, раунду не почати
            plinko = plinko.CurrentValue.Enabled, // Горохова дошка (Plinko:Enabled): false — тайла нема, кидок відмовляє
            // 🎁 безкоштовні прокрути (Slots:Free): { bet, total, left, person } — значок у шапці; null — нема чи слоти вимкнені
            freeSpins = slots.CurrentValue.Enabled && Auth.IsUser(c) ? sp.GetService<Games.Impl.SlotFreeSpins>()?.View(Auth.Nick(c)) : null,
            // «🎲 Ставки»: сторінка з подіями й панель ставок на столах (Bets:Enabled + Bets:Events / Bets:Tables)
            bets = new { events = bets.CurrentValue.EventsOn, tables = bets.CurrentValue.TablesOn },
            night = curfew.ForMe(c),   // нічний відбій — лише тим, кого стосується; решті null
            account = Auth.IsUser(c),
            hasPassword = Auth.Me(c)?.HasPassword ?? false,
            google = Auth.Me(c)?.GoogleSub is not null,
            email = Auth.Me(c)?.Email,
            googleClientId = google.Enabled ? google.ClientId : null,
        });

        // ---- акаунти: нік займають один раз (паролем або через Google); гість — усе те ж, але як «гість Вася» ----

        // Хто зайшов — той і забирає з собою все, що нафармив гостем у цьому браузері (Auth.Nick до SignIn — ще гостьовий).
        static IResult Signed(HttpContext c, Accounts.Outcome r, Accounts accounts)
        {
            if (r.Account is null) return Results.Json(new { ok = false, message = r.Error, needNick = r.NeedNick, suggest = r.Suggest }, statusCode: r.Status);
            accounts.Adopt(r.Account, Auth.IsUser(c) ? null : Auth.Nick(c));
            Auth.SignIn(c, r.Account);
            return Results.Ok(new { ok = true, nick = r.Account.Nick, role = Auth.Role(c) });
        }

        api.MapPost("/account/register", (HttpContext c, AccountRequest req, Accounts accounts) => Signed(c, accounts.Register(req.Nick, req.Password), accounts));

        api.MapPost("/account/login", (HttpContext c, AccountRequest req, Accounts accounts) =>
        {
            if (Auth.TooManyTries(c)) return Fail("Забагато спроб — зачекай п'ять хвилин");
            var r = accounts.Login(req.Nick, req.Password);
            if (r.Account is null) Auth.CountMiss(c); else Auth.ForgetMisses(c);
            return Signed(c, r, accounts);
        });

        // Кнопка Google: свій — вхід, новий — спершу нік (needNick), з ніком — реєстрація без пароля.
        api.MapPost("/account/google", async (HttpContext c, GoogleRequest req, Accounts accounts, IGoogleVerifier google) =>
        {
            if (await google.VerifyAsync(req.Credential ?? "") is not { } who) return Results.Json(new { ok = false, message = "Google не підтвердив вхід — спробуй ще раз" }, statusCode: 401);
            return Signed(c, accounts.Google(who, req.Nick), accounts);
        });

        api.MapPost("/account/google/link", async (HttpContext c, GoogleRequest req, Accounts accounts, IGoogleVerifier google) =>
        {
            if (Auth.Me(c) is not { } me) return Fail("Спершу зайди в акаунт");
            if (await google.VerifyAsync(req.Credential ?? "") is not { } who) return Results.Json(new { ok = false, message = "Google не підтвердив вхід — спробуй ще раз" }, statusCode: 401);
            return Signed(c, accounts.LinkGoogle(me, who), accounts);
        });

        // Новий пароль — нова сіль, тож і нова кука: Signed кладе її, щоб ця ж вкладка не вилетіла.
        api.MapPost("/account/password", (HttpContext c, PasswordRequest req, Accounts accounts) =>
            Auth.Me(c) is { } me ? Signed(c, accounts.SetPassword(me, req.Current, req.Password), accounts) : Fail("Спершу зайди в акаунт"));

        // Нова сіль — старі сесії всюди мертві; ця вкладка лишається в акаунті (Signed кладе свіжу куку).
        api.MapPost("/account/logout-all", (HttpContext c, PasswordRequest req, Accounts accounts) =>
        {
            if (Auth.Me(c) is not { } me) return Fail("Спершу зайди в акаунт");
            if (Auth.TooManyTries(c)) return Fail("Забагато спроб — зачекай п'ять хвилин");
            var r = accounts.SignOutEverywhere(me, req.Current);
            if (r.Account is null) Auth.CountMiss(c); else Auth.ForgetMisses(c);
            return Signed(c, r, accounts);
        });

        api.MapPost("/account/logout", (HttpContext c) =>
        {
            Auth.SignOut(c);
            return Results.Ok(new { ok = true });
        });

        api.MapGet("/state", (RadioEngine e, Db db) => new { state = e.Snapshot(), chat = db.RecentChat(100) });

        // текст — пошук у YT Music; посилання на трек (Spotify, YouTube) — та сама пісня, яку взяв би ефір (записка #48)
        api.MapGet("/search", (string? q, SongLinks links, CancellationToken ct) => links.SearchAsync(q, ct));

        api.MapPost("/queue", async (HttpContext c, AddRequest req, RadioEngine e, CancellationToken ct) =>
            Reply(await e.AddAsync(Auth.Nick(c), Auth.IsAdmin(c), req.Input, req.Pick, ct)));

        api.MapPost("/queue/track/{trackId}", async (HttpContext c, string trackId, RadioEngine e, CancellationToken ct) =>
            Reply(await e.AddKnownAsync(trackId, Auth.Nick(c), Auth.IsAdmin(c), ct)));

        // ---- альбоми й плейлисти з посилання: спершу трекліст на огляд, далі в чергу чи в плейлист сайту ----

        // Розбір альбому триває секунду-дві, плейлиста на сотню треків — до пів хвилини; помилку віддаємо людською мовою.
        static async Task<(Album? Album, IResult? Error)> OpenAlbum(Albums albums, string? url, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(url)) return (null, Fail("Нема посилання"));
            try
            {
                var album = await albums.ResolveAsync(url, ct);
                // notAlbum — щоб сторінка, яка спитала про коротке spotify.link, закинула його як звичайний трек
                return album is null ? (null, Results.BadRequest(new { ok = false, message = "Це не схоже на альбом чи плейлист", notAlbum = true })) : (album, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            {
                return (null, Fail("Халепа: такого не знайшлось — посилання бите або плейлист приватний"));
            }
            catch (HttpRequestException ex) { return (null, Fail($"Халепа: сервіс відповів помилкою ({(int?)ex.StatusCode ?? 0}), спробуй ще раз")); }
            catch (OperationCanceledException) { return (null, Fail("Халепа: не дочекався відповіді, спробуй ще раз")); }
            catch (Exception ex) { return (null, Fail("Не вийшло відкрити: " + ex.Message)); }
        }

        api.MapGet("/album", async (string? url, Albums albums, CancellationToken ct) =>
        {
            var (album, error) = await OpenAlbum(albums, url, ct);
            return error ?? Results.Ok(album);
        });

        api.MapPost("/album/queue", async (HttpContext c, AlbumRequest req, Albums albums, RadioEngine e, CancellationToken ct) =>
        {
            var (album, error) = await OpenAlbum(albums, req.Url, ct);
            if (error is not null) return error;
            var r = e.AddAlbum(album!, Auth.Nick(c), Auth.IsAdmin(c), req.Shuffle, req.Ids);
            return r.Ok ? Results.Ok(new { ok = true, count = r.Count, message = r.Message }) : Fail(r.Message);
        });

        api.MapPost("/album/playlist", async (HttpContext c, AlbumRequest req, Albums albums, Db db, CancellationToken ct) =>
        {
            // куди дописувати, видно одразу — не варто пів хвилини розбирати плейлист, щоб потім сказати «нема такого»
            if (req.PlaylistId is { } pid && db.GetPlaylist(pid) is null) return Fail("Нема такого плейлиста");
            var (album, error) = await OpenAlbum(albums, req.Url, ct);
            if (error is not null) return error;
            var r = albums.SaveAsPlaylist(album!, Auth.Nick(c), req.Name, req.Ids, req.PlaylistId);
            return r.Ok ? Results.Ok(new { ok = true, id = r.Id, message = r.Message }) : Fail(r.Message);
        });

        // Голосове: тіло запиту — сирий запис із мікрофона, ffmpeg робить із нього mp3 у кеші,
        // далі воно стає в чергу як звичайний трек (файл уже є, качати нема чого).
        api.MapPost("/voice", async (HttpContext c, RadioEngine e, VoiceService voice, CancellationToken ct) =>
        {
            if (!voice.Enabled) return Fail("Голосові зараз вирубано");
            if (c.Request.ContentLength > voice.MaxUploadBytes) return Fail($"Задовгий запис, ліміт {voice.MaxUploadBytes / (1024 * 1024)} МБ");
            TrackInfo track;
            string path;
            try { (track, path) = await voice.SaveAsync(c.Request.Body, Auth.Nick(c), ct); }
            catch (Exception ex) { return Fail("Халепа з голосовим: " + ex.Message); }
            return Reply(e.AddVoice(track, path, Auth.Nick(c)));
        });

        api.MapGet("/voice/{name}", (string name, VoiceService voice) =>
        {
            var path = voice.FilePath(name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name);
            return path is null ? Results.NotFound() : Results.File(path, "audio/mpeg", enableRangeProcessing: true);
        });

        api.MapDelete("/queue/{itemId}", (HttpContext c, string itemId, RadioEngine e) =>
            Reply(e.Remove(itemId, Auth.Nick(c), Auth.IsAdmin(c))));

        api.MapPost("/queue/{itemId}/move", (HttpContext c, string itemId, MoveRequest req, RadioEngine e) =>
            Reply(e.Move(itemId, req.ToIndex, Auth.Nick(c), Auth.IsAdmin(c))));

        api.MapPost("/skip", async (HttpContext c, RadioEngine e) =>
            Reply(await e.SkipAsync(Auth.Nick(c))));

        // «🎲 Рандом» — для всіх, як і скіп: перемикач спільний на весь ефір
        api.MapPost("/shuffle", (HttpContext c, ShuffleRequest req, RadioEngine e) =>
            Reply(e.SetShuffle(req.On, Auth.Nick(c))));

        api.MapPost("/like/{trackId}", (HttpContext c, string trackId, RadioEngine e) =>
        {
            var r = e.ToggleLike(trackId, Auth.Nick(c));
            return Results.Ok(new { ok = true, liked = r.Liked, count = r.Count, likers = r.Likers });
        });

        // ---- бан-лист: адмін — будь-що і безкоштовно, решта — трек в ефірі за черепки, викуп теж за черепки ----

        api.MapGet("/bans", (HttpContext c, TrackBans bans) => new
        {
            banPrice = bans.BanPrice,
            unbanPrice = bans.UnbanPrice,
            balance = bans.Balance(Auth.Nick(c)),
            items = bans.List().Select(b => new { track = b.Track, by = b.By, price = b.Price, createdAt = b.CreatedAt }),
        });

        api.MapPost("/ban/{trackId}", async (HttpContext c, string trackId, TrackBans bans) =>
            Reply(await bans.BanAsync(trackId, Auth.Nick(c), Auth.IsAdmin(c))));

        api.MapDelete("/ban/{trackId}", (HttpContext c, string trackId, TrackBans bans) =>
            Reply(bans.Unban(trackId, Auth.Nick(c), Auth.IsAdmin(c))));

        api.MapPost("/suggest/{itemId}/add", async (HttpContext c, string itemId, RadioEngine e, CancellationToken ct) =>
            Reply(await e.AddSuggestionAsync(itemId, Auth.Nick(c), Auth.IsAdmin(c), ct)));

        api.MapPost("/suggest/{itemId}/skip", (HttpContext c, string itemId, RadioEngine e) =>
            Reply(e.DismissSuggestion(itemId, Auth.Nick(c))));

        // /history, /top і /rating — у PeopleEndpoints.cs, разом з рештою «Хто скільки».

        // Усі лайки, без стелі: вкладка сама ділить їх на «Мої» й «Усі».
        api.MapGet("/likes", (Db db) => db.LikedTracksDetailed().Select(x => new
        {
            track = x.Track,
            likes = x.Likes.Select(l => new { nick = l.Nick, at = l.At }),
        }));

        // ---- playlists: shared, anyone can add; only the creator or an admin can delete ----

        api.MapGet("/playlists", (Db db) => db.Playlists());

        api.MapPost("/playlists", (HttpContext c, NameRequest req, Db db) =>
        {
            var name = (req.Name ?? "").Trim();
            if (name.Length is 0 or > 40) return Fail("Назва від 1 до 40 символів");
            var id = db.CreatePlaylist(name, Auth.Nick(c));
            return Results.Ok(new { ok = true, id, message = $"Є! Плейлист «{name}» створено" });
        });

        api.MapDelete("/playlists/{id:long}", (HttpContext c, long id, Db db) =>
        {
            var p = db.GetPlaylist(id);
            if (p is null) return Fail("Нема такого плейлиста");
            if (!Auth.IsAdmin(c) && !p.CreatedBy.Equals(Auth.Nick(c), StringComparison.OrdinalIgnoreCase)) return Fail("Видаляти може тільки той, хто створив");
            db.DeletePlaylist(id);
            return Results.Ok(new { ok = true, message = "Плейлист видалено" });
        });

        api.MapGet("/playlists/{id:long}", (long id, Db db) =>
        {
            var p = db.GetPlaylist(id);
            return p is null ? Results.NotFound() : Results.Ok(new { playlist = p, tracks = db.PlaylistTracks(id).Select(x => new { track = x.Track, addedBy = x.AddedBy }) });
        });

        api.MapPost("/playlists/{id:long}/tracks", (HttpContext c, long id, TrackRequest req, Db db) =>
        {
            if (db.GetPlaylist(id) is null) return Fail("Нема такого плейлиста");
            var t = string.IsNullOrEmpty(req.TrackId) ? null : db.GetTrack(req.TrackId);
            if (t is null) return Fail("Не знаю такого треку");
            return db.AddToPlaylist(id, t.Id, Auth.Nick(c))
                ? Results.Ok(new { ok = true, message = $"Додано в плейлист: {t.Label}" })
                : Fail("Уже є в цьому плейлисті");
        });

        api.MapDelete("/playlists/{id:long}/tracks/{trackId}", (long id, string trackId, Db db) =>
        {
            db.RemoveFromPlaylist(id, trackId);
            return Results.Ok(new { ok = true, message = "Прибрано з плейлиста" });
        });

        api.MapPost("/playlists/{id:long}/queue", async (HttpContext c, long id, QueueAllRequest? req, RadioEngine e, Db db, CancellationToken ct) =>
        {
            var p = db.GetPlaylist(id);
            if (p is null) return Fail("Нема такого плейлиста");
            var ids = db.PlaylistTracks(id).Select(x => x.Track.Id).ToList();
            if (ids.Count == 0) return Fail("Плейлист порожній");
            var n = await e.AddManyAsync(ids, Auth.Nick(c), Auth.IsAdmin(c), req?.Shuffle ?? true, ct);
            return Results.Ok(new { ok = true, count = n, message = n == 0 ? "Усе з цього плейлиста вже в черзі або грає" : $"Закинуто {n} з плейлиста «{p.Name}»" });
        });

        // Голос Дядька Глека ззовні: адмін (або мозок бота під адмінським ключем) каже щось у чат від його імені.
        api.MapPost("/dj/say", async (HttpContext c, SayRequest req, RadioEngine e) =>
        {
            if (!Auth.IsAdmin(c)) return Results.StatusCode(403);
            var text = (req.Text ?? "").Trim();
            if (text.Length == 0) return Fail("Порожнє повідомлення");
            if (text.Length > 500) text = text[..500];
            await e.SayAsync(text);
            return Results.Ok(new { ok = true });
        });

        // Автодеплой: сюди стукає GitHub, коли збірка на main позеленіла (Deploy.cs → deploy.ps1)
        api.MapPost("/github/deploy", (HttpContext c, IOptionsMonitor<DeployOptions> opt, ILoggerFactory lf) =>
            Deploy.HandleAsync(c, opt.CurrentValue, lf.CreateLogger("Hlechyky.Deploy")));
        api.MapPost("/liq/track", async (HttpContext c, RadioEngine e) =>
        {
            var node = await JsonNode.ParseAsync(c.Request.Body);
            var dict = new Dictionary<string, string>();
            switch (node)
            {
                case JsonObject o:
                    foreach (var kv in o) dict[kv.Key] = kv.Value?.ToString() ?? "";
                    break;
                case JsonArray a:
                    foreach (var pair in a.OfType<JsonArray>())
                        if (pair.Count == 2) dict[pair[0]?.ToString() ?? ""] = pair[1]?.ToString() ?? "";
                    break;
            }
            await e.OnLiquidsoapTrackAsync(dict);
            return Results.Ok();
        });
    }
}

using Hlechyky.Games;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Hlechyky.Padel;

/// <summary>
/// Голос табло: Глек (Остап, той самий edge-tts і кеш, що в «Своїй грі») і жіночий голос (Поліна); хто каже й з яким
/// темпом — <see cref="PadelSay.V"/>. Кліп віддаємо лише для фраз, які сервер сам склав (і тих, яких його навчили), —
/// інакше <c>/api/padel/voice/…</c> став би озвучкою будь-чого за запитом.
/// </summary>
public interface IPadelVoice
{
    bool On { get; }
    /// <summary>
    /// URL готового кліпу або null. У чергу не ставить: вид збирають і для старих матчів (списки), а в чергу фразу кладе
    /// сама дія (<see cref="Want"/> з urgent).
    /// </summary>
    string? Clip(PadelSay p);
    /// <summary>Озвучити наперед (фрази можливих наступних очок, імена команд, службові).</summary>
    void Want(IEnumerable<PadelSay> parts, bool urgent = false);
    /// <summary>Файл кліпу за id, лише для своїх фраз.</summary>
    string? File(string id);
}

public sealed class TtsPadelVoice(TtsService tts, IOptionsMonitor<PadelOptions> options) : IPadelVoice
{
    const int Memory = 3000;
    /// <summary>Як говорить: чий голос і який темп (null — загальний <c>Tts:Rate</c>, ним Глек рахує).</summary>
    public readonly record struct Tone(string Voice, string? Rate);
    /// <summary>Свій запис з «Навчи Глека» — уже готовий mp3, озвучувати нема чого.</summary>
    public const string Own = "r";

    readonly object _lock = new();
    readonly Dictionary<string, (Tone Tone, string Text)> _texts = [];
    readonly Queue<string> _order = new();

    public bool On => options.CurrentValue.Voice && tts.Enabled;

    /// <summary>Рахунок — швидко, жарт — повільніше, мем — зі смаком; жіночий голос — трохи жвавіше за звичайний.</summary>
    public static Tone Of(string? v) => v switch
    {
        "w" => new("polina", "+20%"),
        "j" => new(Games.Impl.SvoyaPacks.VoiceName, "+30%"),
        "s" => new(Games.Impl.SvoyaPacks.VoiceName, "+15%"),
        _ => new(Games.Impl.SvoyaPacks.VoiceName, null),
    };

    static string Url(string id) => $"/api/padel/voice/{id}.mp3";

    string Remember(PadelSay p)
    {
        var id = PadelScore.VoiceId(p.V is null ? p.Text : p.V + "|" + p.Text);
        lock (_lock)
        {
            if (_texts.TryAdd(id, (Of(p.V), p.Text.Trim())))
            {
                _order.Enqueue(id);
                while (_order.Count > Memory) _texts.Remove(_order.Dequeue());
            }
        }
        return id;
    }

    public string? Clip(PadelSay p)
    {
        if (!On) return null;
        if (p.V == Own) return p.Rec is null ? null : Url(p.Rec);
        if (string.IsNullOrWhiteSpace(p.Text)) return null;
        var id = Remember(p);
        var tone = Of(p.V);
        return tts.TryGet(tone.Voice, p.Text, tone.Rate) is not null ? Url(id) : null;
    }

    public void Want(IEnumerable<PadelSay> parts, bool urgent = false)
    {
        if (!On) return;
        var list = parts.Where(p => p.V != Own && !string.IsNullOrWhiteSpace(p.Text)).DistinctBy(p => (p.V, p.Text)).ToList();
        foreach (var p in list) Remember(p);
        // urgent кладе на початок черги, тож ідемо з кінця — і перша частина фрази озвучиться першою
        if (urgent) list.Reverse();
        foreach (var p in list) { var tone = Of(p.V); tts.Enqueue(tone.Voice, [p.Text], urgent, tone.Rate); }
    }

    public string? File(string id)
    {
        (Tone Tone, string Text) x;
        lock (_lock) if (!_texts.TryGetValue(id, out x)) return null;
        return tts.TryGet(x.Tone.Voice, x.Text, x.Tone.Rate)?.FilePath;
    }
}

/// <summary>
/// Пінг лобі сайту: <c>wire.Lobby(Summary())</c> не частіше раз на секунду. Друге очко за пів секунди не губиться —
/// воно приїде одним відкладеним пінгом з уже свіжим видом.
/// </summary>
public sealed class PadelPing(IPadelWire wire, IClock clock)
{
    readonly object _lock = new();
    DateTimeOffset _sent = DateTimeOffset.MinValue;
    bool _pending;
    public Func<object>? Summary { get; set; }

    public void Ping()
    {
        TimeSpan wait;
        lock (_lock)
        {
            if (_pending) return;
            wait = _sent + TimeSpan.FromSeconds(1) - clock.UtcNow;
            if (wait > TimeSpan.Zero) _pending = true;
            else _sent = clock.UtcNow;
        }
        if (wait <= TimeSpan.Zero) Send();
        else _ = Later(wait);
    }

    async Task Later(TimeSpan wait)
    {
        await Task.Delay(wait > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait);
        lock (_lock) { _pending = false; _sent = clock.UtcNow; }
        Send();
    }

    void Send()
    {
        try { if (Summary is { } s) wire.Lobby(s()); } catch (Exception) { /* лобі — не головне; наступний пінг принесе */ }
    }
}

/// <summary>JSON для записів у базі Падельні: camelCase, як на дроті, null не пишемо.</summary>
public static class PadelJson
{
    public static readonly JsonSerializerOptions O = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Write<T>(T v) => JsonSerializer.Serialize(v, O);
    public static T? Read<T>(string s) => JsonSerializer.Deserialize<T>(s, O);
}

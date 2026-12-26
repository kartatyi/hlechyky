using System.Globalization;
using Hlechyky.Padel;

namespace Hlechyky.Tests.Padel;

/// <summary>
/// Годинник рахує сам — рушієм watch/padelnia/source/PadelScore.mc. Тут ті самі випадкові матчі, що й у його звірці
/// (source-check/Check.mc), і їхні контрольні суми. Впало — правила рахунку змінились: онови рушій годинника,
/// перенеси нові суми в Check.mc і прожени звірку в симуляторі (watch/README.md, «Звірка рушія»).
/// </summary>
public class PadelWatchScoreTests
{
    const int Mod = 1_000_003;

    static readonly int[] Sums = [687440, 317112, 802648, 130850, 912326, 513569, 585626, 295035, 710482, 165097, 163589, 902685, 381278, 304120, 636343, 729486, 222117, 970219, 392461, 638593, 31915, 137010, 748314, 430139, 557536, 870842, 807122];

    static IEnumerable<PadelRules> All()
    {
        yield return new("points", Total: 16);
        yield return new("points", Total: 21);
        yield return new("points");
        foreach (var d in new[] { "adv", "golden", "star" })
            foreach (var s in new[] { "1", "3", "3s", "free" })
                foreach (var to in new[] { 6, 4 }) yield return new("match", d, s, to);
    }

    static string Line(PadelState x, PadelRules r, List<PadelEvent> ev)
    {
        static string B(bool b) => b ? "1" : "0";
        var c = CultureInfo.InvariantCulture;
        var h = PadelScore.Hint(x, r);
        var power = ev.Any(e => e.K is "match" or "set") ? 3 : ev.Any(e => e.K == "game") ? 2 : 1;
        return string.Create(c, $"{x.Pts[0]},{x.Pts[1]}|{x.Games[0]},{x.Games[1]}|{x.Won[0]},{x.Won[1]}|")
            + string.Concat(x.Sets.Select(s => string.Create(c, $"{s.G[0]}:{s.G[1]};")))
            + string.Create(c, $"|{B(x.Tb)}{B(x.SuperTb)}{B(x.Over)}|{x.TbTo},{x.Deuces},{x.Srv},{x.TbSrv0},{x.Winner}|")
            + $"{PadelScore.Label(x, r, 0)}:{PadelScore.Label(x, r, 1)}|{Code(h?.Text)},{h?.Team}|{power}";
    }

    /// <summary>Підказки — кодами: сума не має залежати від кодування збірки годинника.</summary>
    static string Code(string? hint) => hint switch
    {
        null => "", "Останній розіграш" => "last", "Матч-бол" => "match", "Сет-бол" => "set", "⭐ Star point" => "star",
        "Золоте очко" => "gold", "Брейк-пойнт" => "break", "Супертайбрейк" => "stb", "Тайбрейк" => "tb", _ => "?" + hint,
    };

    static int Sum(PadelRules r, int seed)
    {
        var sum = 7;
        for (var game = 0; game < 2; game++)
        {
            var x = PadelScore.Fresh();
            for (var i = 0; i < 260 && !x.Over; i++)
            {
                seed = (seed * 1103 + 12345) % Mod;
                var ev = PadelScore.Step(x, seed / 7 % 100 < 50 ? 0 : 1, r);
                foreach (var ch in Line(x, r, ev)) sum = (sum * 31 + ch) % Mod;
            }
        }
        return sum;
    }

    [Fact]
    public void Engine_matches_the_sums_the_watch_was_checked_against()
    {
        var got = All().Select((r, i) => Sum(r, 1000 + i * 37)).ToArray();
        Assert.True(got.SequenceEqual(Sums), "Нові суми: " + string.Join(", ", got));
    }
}

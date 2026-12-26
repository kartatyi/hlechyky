import Toybox.Application;
import Toybox.Lang;
import Toybox.System;
import Toybox.Timer;
import Toybox.WatchUi;

//! Звірка рушія: ті самі випадкові матчі, що й у tests/Hlechyky.Tests/Padel/PadelWatchScoreTests.cs, ті самі суми.
//! Порціями по кілька очок за тік — довшу роботу годинник обриває сам.
class CheckApp extends Application.AppBase {
    const MOD = 1000003;
    const SUMS = [687440, 317112, 802648, 130850, 912326, 513569, 585626, 295035, 710482, 165097, 163589, 902685, 381278, 304120, 636343, 729486, 222117, 970219, 392461, 638593, 31915, 137010, 748314, 430139, 557536, 870842, 807122];

    hidden var _t as Timer.Timer = new Timer.Timer();
    hidden var _rules as Array<Dictionary> = [];
    hidden var _k as Number = 0;
    hidden var _game as Number = 0;
    hidden var _i as Number = 0;
    hidden var _seed as Number = 1000;
    hidden var _sum as Number = 7;
    hidden var _x as Dictionary = {};
    hidden var _bad as Number = 0;

    function initialize() { AppBase.initialize(); }

    function getInitialView() as [WatchUi.Views] or [WatchUi.Views, WatchUi.InputDelegates] {
        _rules.add({ "m" => 1, "d" => "adv", "s" => "1", "to" => 6, "n" => 16 });
        _rules.add({ "m" => 1, "d" => "adv", "s" => "1", "to" => 6, "n" => 21 });
        _rules.add({ "m" => 1, "d" => "adv", "s" => "1", "to" => 6, "n" => null });
        var ds = ["adv", "golden", "star"];
        var ss = ["1", "3", "3s", "free"];
        var ts = [6, 4];
        for (var a = 0; a < 3; a++) {
            for (var b = 0; b < 4; b++) {
                for (var c = 0; c < 2; c++) { _rules.add({ "m" => 0, "d" => ds[a], "s" => ss[b], "to" => ts[c], "n" => null }); }
            }
        }
        _x = fresh();
        _t.start(method(:tick), 50, true);
        return [new WatchUi.View()];
    }

    hidden function fresh() as Dictionary {
        return { "p" => [0, 0], "g" => [0, 0], "w" => [0, 0], "s" => [], "tb" => false, "to" => 7, "sb" => false, "d" => 0,
            "o" => ["A0", "B0", "A1", "B1"], "v" => 0, "v0" => 0, "over" => false, "win" => -1 };
    }

    function tick() as Void {
        for (var n = 0; n < 8; n++) {
            if (_k >= _rules.size()) { return; }
            if (_i >= 260 || _x["over"] == true) {
                _game += 1;
                _i = 0;
                _x = fresh();
                if (_game < 2) { continue; }
                var ok = _k < SUMS.size() && SUMS[_k] == _sum;
                if (!ok) { _bad += 1; System.println("FAIL " + _k + " " + _rules[_k] + ": " + _sum); }
                _k += 1;
                _game = 0;
                _sum = 7;
                _seed = 1000 + _k * 37;
                if (_k == _rules.size()) { System.println(_bad == 0 ? "PASS " + _k : "FAILED " + _bad + " з " + _k); System.exit(); }
                return;
            }
            _seed = (_seed * 1103 + 12345) % MOD;
            var r = _rules[_k];
            var ev = PadelScore.step(_x, _seed / 7 % 100 < 50 ? 0 : 1, r);
            var cs = line(_x, r, ev).toCharArray();
            for (var i = 0; i < cs.size(); i++) { _sum = (_sum * 31 + cs[i].toNumber()) % MOD; }
            _i += 1;
        }
    }

    hidden function bit(b) as String { return b == true ? "1" : "0"; }

    //! Підказки — кодами: сума не має залежати від кодування збірки.
    hidden function code(s as String) as String {
        var from = ["Останній розіграш", "Матч-бол", "Сет-бол", "Star point", "Золоте очко", "Брейк-пойнт", "Супертайбрейк", "Тайбрейк"];
        var to = ["last", "match", "set", "star", "gold", "break", "stb", "tb"];
        for (var i = 0; i < from.size(); i++) { if (s.equals(from[i])) { return to[i]; } }
        return "?";
    }

    hidden function line(x as Dictionary, r as Dictionary, ev as Array) as String {
        var p = x["p"] as Array;
        var g = x["g"] as Array;
        var w = x["w"] as Array;
        var sets = x["s"] as Array;
        var h = PadelScore.hint(x, r);
        var s = p[0] + "," + p[1] + "|" + g[0] + "," + g[1] + "|" + w[0] + "," + w[1] + "|";
        for (var i = 0; i < sets.size(); i++) { s += sets[i][0] + ":" + sets[i][1] + ";"; }
        return s + "|" + bit(x["tb"]) + bit(x["sb"]) + bit(x["over"]) + "|" + x["to"] + "," + x["d"] + "," + x["v"] + "," + x["v0"] + "," + x["win"] + "|"
            + PadelScore.label(x, r, 0) + ":" + PadelScore.label(x, r, 1) + "|" + (h == null ? "," : code(h[0] as String) + "," + h[1]) + "|" + PadelScore.strength(ev);
    }
}
